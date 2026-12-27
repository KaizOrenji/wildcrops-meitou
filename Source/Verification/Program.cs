using System.Numerics;
using Meitou.Game.Ui;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Localisation;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

var runtime = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var path = Path.Combine(runtime, name.Name + ".dll");
    return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
};
Checks.Run(Path.GetFullPath(args[1]), args[2],Path.GetFullPath(args[3]));

static class Checks
{
    static readonly string[] Buildings = ["dot_wildcrop_greenfruit","dot_wildcrop_cactus","dot_wildcrop_rice","dot_wildcrop_wheat","dot_wildcrop_hemp","dot_wildcrop_cotton"];
    static readonly string[] Materials=["18971-small_changes_otto.mod","2019-gamedata.base"];
    static readonly string[] Items = ["42309-changes_otto.mod", "42304-changes_otto.mod", "42307-changes_otto.mod",
        "1913-gamedata.base", "1965-gamedata.base", "42178-rebirth.mod"];
    const string HarvestHint = "Wild crops: search a plant to collect its harvest. Crops regrow after {1} days.";
    static int Cases;

    public static void Run(string modFolder, string mode, string vanilla)
    {
        if(mode=="missing"){MissingDependency(modFolder,vanilla);return;}
        bool baseline = mode == "baseline";
        bool french = mode == "fr";
        var data = new GameDatabase();
        var path = Path.Combine(modFolder, "WildCrops-Meitou.mod");
        var ownData=FcsReader.ReadFile(path);
        Check(ownData.Records.Count==12&&ownData.Dependencies.Count==0&&ownData.References.SequenceEqual(new[]{"gamedata.base","rebirth.mod"})&&ownData.Records.All(x=>x.StringId.StartsWith("dot_wildcrop_",StringComparison.Ordinal)),"Standalone FCS contains 12 independent IDs, no Workshop dependency, only vanilla file references");
        foreach(var f in new[]{"gamedata.base","rebirth.mod"}){var vanillaFile=FcsReader.ReadFile(Path.Combine(vanilla,f));var selectedVanilla=new FcsFile();selectedVanilla.Records.AddRange(vanillaFile.Records.Where(x=>Items.Contains(x.StringId)||Materials.Contains(x.StringId)));data.Apply(selectedVanilla,f);}
        data.Apply(ownData,"WildCrops-Meitou.mod");
        var fixtures=new FcsFile();var keepsake=new FcsRecord{Type=(int)FcsRecordType.Item,StringId="test-keepsake",Name="test-keepsake"};keepsake.Ints["inventory footprint width"]=1;keepsake.Ints["inventory footprint height"]=1;keepsake.Ints["stackable"]=10;fixtures.Records.Add(keepsake);data.Apply(fixtures,"fixture.mod");
        var town = new TownSite(0, new TownData { Id = "test-town", Name = "Test town", Type = TownType.PointOfInterest }, new(600, 120, 600), default);
        var population = new PopulationData { Db = data, Sites = [town], Factions = [] };
        var assembly = typeof(ModHost).Assembly;
        var runtimeVersion = assembly.GetName().Version!;
        if (french) UseFrench();
        var host = ModHost.Load(new ModHostOptions([new ModInfo("WildCrops-Meitou", path, ModSource.Local)], data, population, () => null,
            GameVersion: new CodeModVersion(runtimeVersion.Major, runtimeVersion.Minor, runtimeVersion.Build)));
        Console.WriteLine($"Runtime {runtimeVersion} from {assembly.Location}");
        Check(host.Mods.Count == 1 && host.Notices.Count==0 && host.Mods[0].Assemblies.Single().GetName().Name == "WildCrops.Meitou", "Meitou loads the packaged mod through its regular loader");
        Check(data.Find("dot_wildcrop_wheat") is { } wheat && wheat.GetInt("storage size height")>=10&&wheat.GetInt("storage size width")>=10,"Independently authored wheat container is large enough for vanilla wheat");
        Geometry(data,vanilla);
        var mod = host.Mods[0].Assemblies.Single(a => a.GetName().Name == "WildCrops.Meitou");
        var systemType = mod.GetType("KenshiPorts.WildCrops.WildSystem", throwOnError: true)!;
        var settingsType = mod.GetType("KenshiPorts.WildCrops.WildSettings", throwOnError: true)!;
        var itemFactory = new ItemFactory(data, GameConstants.FromDatabase(data));
        if(mode=="sidecar"){Sidecar(host,population,systemType);return;}

        ITickSystem MakeSystem(int density)
        {
            var settings = Activator.CreateInstance(settingsType)!;
            settingsType.GetProperty("Density")!.SetValue(settings, density);
            var constructor = systemType.GetConstructors().Single();
            return (ITickSystem)constructor.Invoke(constructor.GetParameters().Length == 3
                ? [data, population, settings] : [data, population, settings, null]);
        }

        if(mode=="perf")
        {
            foreach(var scenario in new[]{"explored","dense"})
            {
                var times=new List<double>();var allocations=new List<long>();string hash="";int active=0,reads=0;
                for(int trial=0;trial<4;trial++)
                {
                    var terrainPerf=new FixtureTerrain();var systemPerf=MakeSystem(scenario=="explored"?0:100);
                    if(scenario=="explored")
                    {
                        var farPlants=Enumerable.Range(0,50000).Select(i=>new{Id=$"wildcrop:{i+100}:30:0",Crop=i%6,Position=new{X=(i+100)*1200f+600,Y=120f,Z=36600f},Yaw=0f,Remaining=3,Loose=1,HarvestedAt=-1d}).ToArray();
                        using var stream=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new{Hinted=false,Plants=farPlants}));((IModSaveData)systemPerf).Read(stream);
                    }
                    using var worldPerf=new World(new WorldSettings{Seed=321,TickSeconds=1,PublishSnapshots=false},terrainPerf,[new ProductionSystem(population),systemPerf]);worldPerf.Player.Faction=0;
                    for(int i=0;i<8;i++)worldPerf.Characters.Spawn(new CharacterHot{Position=new(20+i,120,20),Alive=true},new CharacterCold{IsPlayer=true},0);
                    for(int i=0;i<4;i++)worldPerf.RunTick(false);
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();long start=GC.GetAllocatedBytesForCurrentThread();int initialReads=terrainPerf.Reads;
                    var watch=System.Diagnostics.Stopwatch.StartNew();for(int i=0;i<60;i++)worldPerf.RunTick(false);watch.Stop();
                    if(trial>0){times.Add(watch.Elapsed.TotalMilliseconds);allocations.Add(GC.GetAllocatedBytesForCurrentThread()-start);}
                    active=worldPerf.Buildings.Count;reads=terrainPerf.Reads-initialReads;hash=Convert.ToHexString(SHA256.HashData(Save(systemPerf)));
                    Console.WriteLine($"PERF {scenario} trial={trial} elapsed={watch.Elapsed.TotalMilliseconds:F3} alloc={GC.GetAllocatedBytesForCurrentThread()-start} active={active} reads={reads} hash={hash}");
                }
                times.Sort();allocations.Sort();Console.WriteLine($"MEDIAN {scenario} ms={times[1]:F3} allocated={allocations[1]} active={active} reads={reads} hash={hash}");
            }
            return;
        }
        (int Counts, int Active, int Reads, string Hash) Sample(ulong seed, int density, int threads, int players)
        {
            var ground = new FixtureTerrain();
            var production = new ProductionSystem(population);
            var system = MakeSystem(density);
            using var world = new World(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false },
                ground, [production, system]);
            world.Player.Faction = 0;
            for (int i = 0; i < players; i++)
                world.Characters.Spawn(new CharacterHot { Position = new(20, 120, 20), Alive = true },
                    new CharacterCold { IsPlayer = true }, 0);

            world.RunTick(false);
            var before = ground.Reads;
            for (int i = 0; i < 31; i++) world.RunTick(false);
            int reads = ground.Reads - before;
            var saved = Save(system);
            using var document = JsonDocument.Parse(saved);
            int count = document.RootElement.GetProperty("Plants").GetArrayLength();
            Check(count > 0 && world.Buildings.Count > 0, $"Seed {seed}, density {density} generates plants and activates nearby thickets");
            Check(world.Buildings.Count == world.Machines.Count && world.Machines.All.All(m => m.Storage?.Items.Count > 0),
                "Each active plant has a stocked storage container");
            return (count, world.Buildings.Count, reads, Convert.ToHexString(SHA256.HashData(saved)));
        }

        foreach (var seed in new ulong[] { 321, 7, 0x5EED, 190734 })
        {
            foreach (var density in new[] { 18, 75, 100 })
            {
                var solo = Sample(seed, density, 1, 1);
                var group = Sample(seed, density, 4, 8);
                Check(solo == group, "Identical plant state and terrain queries with one or eight overlapping players and one or four workers");
                Console.WriteLine($"DENSITY {seed} {density} {solo.Counts} {solo.Active} {solo.Reads} {solo.Hash}");
            }
        }

        var terrain = new FixtureTerrain();
        var system = MakeSystem(100);
        using var lifecycle = new World(new WorldSettings { Seed = 321, TickSeconds = 1, PublishSnapshots = false }, terrain,
            [new ProductionSystem(population), system]);
        lifecycle.Player.Faction = 0;
        var player = lifecycle.Characters.Spawn(new CharacterHot { Position = new(20, 120, 20), Alive = true }, new CharacterCold { IsPlayer = true }, 0);
        lifecycle.RunTick(false);
        lifecycle.RunTick(false);
        var selected = lifecycle.Machines.All.First();
        var selectedId = selected.Site;
        var fruit = selected.Storage!.Items.First();
        var plantedAt = lifecycle.Buildings.Find(selectedId)!.Position;
        var loose = lifecycle.GroundItems.All.Single(g => g.Slot == selectedId);
        foreach(var harvested in selected.Storage.Items.ToArray())selected.Storage.Remove(harvested);
        lifecycle.GroundItems.Take(loose.Id);
        lifecycle.RunTick(false);
        Save(system);
        Check(selected.Storage.Items.Count == 0 && !lifecycle.GroundItems.All.Any(g => g.Slot == selectedId), "Harvest is visible in container and loose crop state");
        lifecycle.GameHours += 120;
        lifecycle.RunTick(false);
        Check(selected.Storage.Items.Sum(i => i.Quantity) == 3 && lifecycle.GroundItems.All.Count(g => g.Slot == selectedId) == 1,
            "Harvest regrows after five game days");
        selected.Storage.Add(itemFactory.Create("test-keepsake", 1)!);


        lifecycle.Characters.Remove(player);
        lifecycle.RunTick(false);
        lifecycle.RunTick(false);
        Check(lifecycle.Buildings.Find(selectedId) is null && lifecycle.Machines.Find(selectedId) is null,
            "Leaving a thicket removes the plant and its machine through the engine registries");
        Check(lifecycle.GroundItems.All.Any(g => g.Item.Record == "test-keepsake"), "A foreign item left in a plant container drops on the ground");
        Check(!lifecycle.GroundItems.All.Any(g => g.Slot == selectedId), "Despawn removes the plant's loose crop");

        var save = Save(system);
        var loaded = MakeSystem(100);
        using (var stream = new MemoryStream(save)) ((IModSaveData)loaded).Read(stream);
        Check(save.SequenceEqual(Save(loaded)), "Save data survives a full round trip without changing any plant");
        byte[] Snapshot(ITickSystem system){var plants=systemType.GetProperty("Plants")!.GetValue(system)!;return JsonSerializer.SerializeToUtf8Bytes(plants,plants.GetType(),new JsonSerializerOptions{IncludeFields=true});}
        var before=Snapshot(loaded);
        var invalid=System.Text.Json.Nodes.JsonNode.Parse(save)!.AsObject();
        var plants=invalid["Plants"]!.AsArray();
        var duplicate=plants[0]!.DeepClone(); plants.Insert(1,duplicate);
        bool rejected=false;
        try{using var broken=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(invalid.ToJsonString()));((IModSaveData)loaded).Read(broken);}catch(Exception ex) when(ex is InvalidDataException or ArgumentException){rejected=true;}
        Check(rejected&&before.SequenceEqual(Snapshot(loaded)),"Malformed duplicate plant state is rejected without replacing the existing state");
        bool blocked=false;try{Save(loaded);}catch(InvalidDataException){blocked=true;}Check(blocked,"Invalid restore blocks writing instead of replacing opaque save data");
        using(var repaired=new MemoryStream(save))((IModSaveData)loaded).Read(repaired);
        var partial=System.Text.Json.Nodes.JsonNode.Parse(save)!.AsObject();
        var partialPlants=partial["Plants"]!.AsArray();partialPlants[^1]!["Crop"]=99;
        rejected=false;
        try{using var broken=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(partial.ToJsonString()));((IModSaveData)loaded).Read(broken);}catch(InvalidDataException){rejected=true;}
        Check(rejected&&before.SequenceEqual(Snapshot(loaded)),"Invalid last plant cannot erase or partially replace valid state");
        using(var repaired=new MemoryStream(save))((IModSaveData)loaded).Read(repaired);
        using var restored = new World(new WorldSettings { Seed = 321, TickSeconds = 1, PublishSnapshots = false }, new FixtureTerrain(),
            [new ProductionSystem(population), loaded]);
        restored.Player.Faction = 0;
        restored.Characters.Spawn(new CharacterHot { Position = new(20, 120, 20), Alive = true }, new CharacterCold { IsPlayer = true }, 0);
        restored.RunTick(false);
        restored.RunTick(false);
        Check(restored.Buildings.Find(selectedId)?.Position == plantedAt && restored.Machines.Find(selectedId)?.Storage?.Items.Sum(i => i.Quantity) == 3,
            "Reload restores the same harvest and coordinates");

        // Re-entry, temporary native machine loss, and migration from the old dependent series.
        var robust=MakeSystem(100);using var robustWorld=new World(new WorldSettings{Seed=321,TickSeconds=1,PublishSnapshots=false},new FixtureTerrain(),[new ProductionSystem(population),robust]);robustWorld.Player.Faction=0;
        CharacterId SpawnPlayer(World w)=>w.Characters.Spawn(new CharacterHot{Position=new(20,120,20),Alive=true},new CharacterCold{IsPlayer=true},0);
        var visitor=SpawnPlayer(robustWorld);robustWorld.RunTick(false);robustWorld.RunTick(false);
        var targetStore=robustWorld.Machines.All.First();string targetId=targetStore.Site;var cropId=targetStore.Storage!.Items.First().Record;
        foreach(var item in targetStore.Storage.Items.ToArray())targetStore.Storage.Remove(item);
        foreach(var ground in robustWorld.GroundItems.All.Where(g=>g.Slot==targetId).ToArray())robustWorld.GroundItems.Take(ground.Id);
        robustWorld.RunTick(false);robustWorld.Characters.Remove(visitor);robustWorld.RunTick(false);robustWorld.RunTick(false);
        Check(robustWorld.Buildings.Find(targetId) is null,"Harvested plant deactivates while player is away");
        robustWorld.GameHours+=120;visitor=SpawnPlayer(robustWorld);robustWorld.RunTick(false);
        Check(robustWorld.Machines.Find(targetId)?.Storage?.Items.Sum(i=>i.Quantity)==3&&robustWorld.GroundItems.All.Count(g=>g.Slot==targetId)==1,"Elapsed regrowth is available immediately on return, without an empty first scan");
        var snapshot=Save(robust);var remove=typeof(MachineRegistry).GetMethod("Remove",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,[typeof(string)])!;
        remove.Invoke(robustWorld.Machines,[targetId]);systemType.GetMethod("Synchronize")!.Invoke(robust,[robustWorld]);
        Check(snapshot.SequenceEqual(Save(robust)),"Temporary loss of a native machine does not count as a harvest or erase plant state");
        robustWorld.RunTick(false);
        Check(robustWorld.Machines.Find(targetId)?.Storage?.Items.Sum(i=>i.Quantity)==3,"Missing native machine is reconstructed from retained crop state");
        // A pre-0.3 save may have an old building reference surviving in the world alongside the unchanged plant sidecar. No original data loaded.
        var migrate=MakeSystem(0);using var legacyWorld=new World(new WorldSettings{Seed=321,TickSeconds=1,PublishSnapshots=false},new FixtureTerrain(),[new ProductionSystem(population)]);legacyWorld.Player.Faction=0;SpawnPlayer(legacyWorld);legacyWorld.RunTick(false);
        using(var stream=new MemoryStream(snapshot))((IModSaveData)migrate).Read(stream);
        string legacyId=$"{110+Array.IndexOf(Items,cropId)}-WildCrops.mod";var location=robustWorld.Buildings.Find(targetId)!.Position;
        var legacySite=new Meitou.Simulation.Construction.BuildSite{Id=targetId,Record=legacyId,Position=location,Owner=-1,Materials=[],Complete=true,Progress=1,Target=1};legacyWorld.Buildings.Add(legacySite);
        var legacyStorage=new Inventory(10,10);legacyStorage.Add(itemFactory.Create(cropId,3)!);legacyStorage.Add(itemFactory.Create("test-keepsake",1)!);
        var legacyMachine=new Machine{Site=targetId,Data=new Meitou.Data.Gameplay.Construction.MachineData{Id=legacyId,Name="Legacy fixture"},Storage=legacyStorage};
        typeof(MachineRegistry).GetMethod("Add",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(legacyWorld.Machines,[legacyMachine]);
        migrate.Schedule(legacyWorld);
        Check(ReferenceEquals(legacyWorld.Buildings.Find(targetId),legacySite)&&legacySite.Record==Buildings[Array.IndexOf(Items,cropId)],"Old plant record migrates in place to new standalone ID, retaining site identity and position");
        Check(legacyWorld.Machines.Find(targetId)?.Data.Id==legacySite.Record&&legacyWorld.Machines.Find(targetId)?.Storage?.Items.Sum(i=>i.Quantity)==3,"Migrated crop stock survives in actual new standalone storage");
        Check(legacyWorld.GroundItems.All.Any(g=>g.Item.Record=="test-keepsake"),"Migration drops a foreign item safely, rather than deleting it");
        var deposit=MakeSystem(0);using var depositWorld=new World(new WorldSettings{Seed=321,TickSeconds=1,PublishSnapshots=false},new FixtureTerrain(),[new ProductionSystem(population),deposit]);depositWorld.Player.Faction=0;SpawnPlayer(depositWorld);
        var onePlant=new{Hinted=false,Plants=new[]{new{Id="wildcrop:0:0:0",Crop=1,Position=new{X=600f,Y=120f,Z=600f},Yaw=0f,Remaining=3,Loose=1,HarvestedAt=-1d}}};
        using(var input=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(onePlant)))((IModSaveData)deposit).Read(input);
        depositWorld.RunTick(false);depositWorld.RunTick(false);var cactus=depositWorld.Machines.Find("wildcrop:0:0:0")!.Storage!;
        cactus.Remove(cactus.Items.First());depositWorld.RunTick(false); // start elapsed regrowth while stock is below the natural amount
        Check(cactus.Add(itemFactory.Create(Items[1],25)!),"Real vanilla cactus fits more than twenty deposited units in the 10x10 plant storage");
        var deposited=Save(deposit);var loadedDeposit=MakeSystem(0);using(var input=new MemoryStream(deposited))((IModSaveData)loadedDeposit).Read(input);
        Check(deposited.SequenceEqual(Save(loadedDeposit)),"Legitimate deposited crop count above twenty survives the native sidecar round trip");
        depositWorld.GameHours+=120;depositWorld.RunTick(false);
        Check(cactus.Items.Sum(i=>i.Quantity)>=25,"Regrowth does not destroy a player's same-crop deposit when it already exceeds natural yield");
        if (!baseline) Translation(host, data, modFolder, french);
        Console.WriteLine($"{Cases} checks passed");
    }

    static void Sidecar(ModHost host,PopulationData population,Type systemType)
    {
        const string modId="local.wildcrops.meitou",entry="wild-crops";
        var factory=host.Simulation!.Systems.Single(s=>s.Owner==modId);
        ITickSystem NewSystem()=>factory.Create(new SystemBuildContext(population,[]))!;
        World NewWorld(ITickSystem system)=>new(new WorldSettings{Seed=321,TickSeconds=1,PublishSnapshots=false},new FixtureTerrain(),[new ProductionSystem(population),system]);
        int Plants(ITickSystem system)=>((System.Collections.IDictionary)systemType.GetProperty("Plants")!.GetValue(system)!).Count;
        void AddPlayer(World w){w.Player.Faction=0;w.Characters.Spawn(new CharacterHot{Position=new(20,120,20),Alive=true},new CharacterCold{IsPlayer=true},0);}
        var native=typeof(ModHost).Assembly.GetType("Meitou.Modding.ModSaveFile")!;
        byte[] Envelope(byte[] content)=> (byte[])native.GetMethod("Write")!.Invoke(null,[new (string Name,byte[] Data)[]{(entry,content),("opaque-future-entry",new byte[]{0x00,0xF1,0x3B,0xFF})}])!;
        var known=NewSystem();using var source=NewWorld(known);AddPlayer(source);source.RunTick(false);source.RunTick(false);
        Check(host.OwnerOf(known)==(modId,entry)&&Plants(known)>0,"Actual ModHost factory tags the populated WildCrops system");
        var valid=new Dictionary<string,byte[]>();host.CaptureSaveData(source,valid);
        Check(valid.ContainsKey(modId),"Native CaptureSaveData writes a valid tagged sidecar");
        var nativeEntries=(Dictionary<string,byte[]>)native.GetMethod("Read")!.Invoke(null,[valid[modId]])!;
        var invalidJson=System.Text.Encoding.UTF8.GetBytes("{ malformed JSON");
        var invalidState=System.Text.Json.Nodes.JsonNode.Parse(nativeEntries[entry])!.AsObject(); invalidState["Plants"]!.AsArray()[^1]!["Crop"]=99;
        var invalidSemantic=System.Text.Encoding.UTF8.GetBytes(invalidState.ToJsonString());
        foreach(var (label,bad) in new[]{("syntax",invalidJson),("semantic",invalidSemantic)})
        {
            var envelope=Envelope(bad);var files=new Dictionary<string,byte[]>{{modId,envelope.ToArray()}};
            var fresh=NewSystem();using var target=NewWorld(fresh);AddPlayer(target);
            host.RestoreSaveData(target,files);host.CaptureSaveData(target,files);
            Check(files[modId].SequenceEqual(envelope),$"{label}: native recapture retains entire valid MTMD envelope with malformed payload and opaque entry byte-for-byte");
            target.RunTick(false);target.RunTick(false);
            Check(Plants(fresh)==0&&target.Buildings.Count==0,$"{label}: rejected save does not silently regenerate plants");
            host.CaptureSaveData(target,files);Check(files[modId].SequenceEqual(envelope),$"{label}: save remains unchanged after ticks");
            host.RestoreSaveData(target,valid);target.RunTick(false);
            Check(Plants(fresh)>0,$"{label}: successful valid restore re-enables normal plant state");
            var recaptured=new Dictionary<string,byte[]>();host.CaptureSaveData(target,recaptured);Check(recaptured.ContainsKey(modId),$"{label}: valid restore can be captured again");
            int previous=Plants(known);var pos=source.Buildings.Count;files[modId]=envelope.ToArray();host.RestoreSaveData(source,files);source.RunTick(false);
            Check(Plants(known)==previous&&source.Buildings.Count==pos,$"{label}: malformed restore retains an existing valid state without false repopulation");
            host.CaptureSaveData(source,files);Check(files[modId].SequenceEqual(envelope),$"{label}: native capture still preserves opaque bytes with previous state retained");
            host.RestoreSaveData(source,valid);
        }
        Console.WriteLine($"{Cases} sidecar checks passed");
    }
    static void Geometry(GameDatabase data,string vanilla)
    {
        for(int i=0;i<Buildings.Length;i++)
        {
            var building=data.Find(Buildings[i])!;
            var meshes=WorldObjectLayout.Building(data,building,"geometry-"+i,new(0,120,0),Quaternion.Identity);
            Check(meshes.Count==1&&meshes[0].Source.StringId==Buildings[i]+"_visual"&&meshes[0].Material is not null,"Native building layout resolves one vanilla crop mesh and material for "+Buildings[i]);
            string mesh=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(vanilla)!,meshes[0].MeshPath));
            Check(File.Exists(mesh)&&mesh.StartsWith(vanilla+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Geometry points to an existing installed vanilla asset, not a workshop file");
            using var ogre=Meitou.Data.Ogre.OgreMeshReader.Read(File.ReadAllBytes(mesh));
            Check(ogre.SubMeshes.Count>0,"Official OGRE decoder reads vanilla mesh "+Path.GetFileName(mesh));
            Check(Meitou.Data.Gameplay.Construction.MachineData.From(data,building) is {HasInventory:true,StorageWidth:10,StorageHeight:10},"Native storage data resolves for "+Buildings[i]);
        }
    }
    static void MissingDependency(string modFolder,string vanilla)
    {
        var path=Path.Combine(modFolder,"WildCrops-Meitou.mod");var own=FcsReader.ReadFile(path);
        foreach(var missing in new[]{Buildings[0],Buildings[5]+"_visual",Items[5]})
        {
            var db=new GameDatabase();var records=new FcsFile();records.Records.AddRange(own.Records.Where(x=>x.StringId!=missing));db.Apply(records,"WildCrops-Meitou.mod");
            foreach(var fileName in new[]{"gamedata.base","rebirth.mod"}){var vanillaFile=FcsReader.ReadFile(Path.Combine(vanilla,fileName));var items=new FcsFile();items.Records.AddRange(vanillaFile.Records.Where(x=>Items.Contains(x.StringId)&&x.StringId!=missing));db.Apply(items,fileName);}
            var pop=new PopulationData{Db=db,Sites=[],Factions=[]};var host=ModHost.Load(new ModHostOptions([new ModInfo("WildCrops-Meitou",path,ModSource.Local)],db,pop,()=>null,GameVersion:new CodeModVersion(0,53,0)));
            Check(host.Mods.Count==0&&host.Notices.Any(n=>n.Contains(missing,StringComparison.Ordinal)),"Missing standalone or vanilla record "+missing+" is rejected before systems register");
        }
        Console.WriteLine($"{Cases} dependency checks passed");
    }
    static void UseFrench() => Loc.Use(new GameLanguage("fr_FR", false, null, null, null, null));

    static void Translation(ModHost host, GameDatabase data, string modFolder, bool french)
    {
        var catalog = new ModTranslations();
        bool loaded = catalog.Add(modFolder, "wild-crops", french ? "fr_FR" : "en_GB");
        Check(loaded == french && catalog.Text(HarvestHint).StartsWith(french ? "Cultures sauvages." : "Wild crops:"),
            "The French catalogue applies only in the French locale");
        Check(host.UiExtensions.Count == (french ? 1 : 0), "French crop display names register only in French");
        var ui = new UiHost();
        var registrations = host.RegisterUi((extension, folder, texts) => ui.Register(extension, folder, texts));
        string[] expected = ["Plant sauvage de légumes verts", "Plant sauvage de cactus",
            "Plant sauvage de riz des marais", "Plant sauvage de blé", "Plant sauvage de chanvre", "Plant sauvage de coton"];
        for (int i = 0; i < expected.Length; i++)
        {
            string id = Buildings[i];
            string original = data.Find(id)!.Name;
            Check(ShownText.Record(id, original) == (french ? expected[i] : original),
                $"Displayed plant name matches the selected language for {id}");
        }
        foreach (var registration in registrations) registration.Dispose();
    }

    static byte[] Save(ITickSystem system)
    {
        using var stream = new MemoryStream();
        ((IModSaveData)system).Write(stream);
        return stream.ToArray();
    }

    static void Check(bool okay, string name)
    {
        if (!okay) throw new InvalidOperationException(name);
        Cases++;
        Console.WriteLine($"PASS {name}");
    }

    sealed class FixtureTerrain : IWalkability
    {
        public int Reads;
        public float GroundHeight(float x, float z)
        {
            Reads++;
            if (x < 0) return WorldWater.Height - 20;
            if (z < -2400) return 130 + x;
            return WorldWater.Height + 30;
        }
        public bool IsWalkable(float x, float z) => x >= 0 && z < 3850;
        public PathResult FindPath(Vector3 from, Vector3 to) => new([from, to]);
    }
}




