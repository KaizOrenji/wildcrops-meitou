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
Checks.Run(Path.GetFullPath(args[1]), args[2],Path.GetFullPath(args[3]),args.Length>4?Path.GetFullPath(args[4]):null);

static class Checks
{
    static readonly string[] Items = ["42309-changes_otto.mod", "42304-changes_otto.mod", "42307-changes_otto.mod",
        "1913-gamedata.base", "1965-gamedata.base", "42178-rebirth.mod"];
    const string HarvestHint = "Wild crops: search a plant to collect its harvest. Crops regrow after {1} days.";
    static int Cases;

    public static void Run(string modFolder, string mode, string original,string? vanilla)
    {
        if(mode=="missing"){MissingDependency(modFolder,original,vanilla);return;}
        bool baseline = mode == "baseline";
        bool french = mode == "fr";
        var data = new GameDatabase();
        var path = Path.Combine(modFolder, "WildCrops-Meitou.mod");
        var originalData=FcsReader.ReadFile(original);var ownData=FcsReader.ReadFile(path);
        data.Apply(originalData,"WildCrops.mod");data.Apply(ownData,"WildCrops-Meitou.mod");
        Check(originalData.Records.Count==28&&ownData.Records.Count==0&&ownData.Dependencies.Contains("WildCrops.mod"),"Original data loaded once; independent FCS has zero records");
        var fixtures = new FcsFile();
        if(vanilla is not null)foreach(var f in new[]{"gamedata.base","rebirth.mod"}){var vanillaFile=FcsReader.ReadFile(Path.Combine(vanilla,f));var selectedItems=new FcsFile();selectedItems.Records.AddRange(vanillaFile.Records.Where(x=>Items.Contains(x.StringId)));data.Apply(selectedItems,f);}
        foreach (var item in (vanilla is null?Items:[]).Append("test-keepsake"))
        {
            var record = new FcsRecord { Type = (int)FcsRecordType.Item, StringId = item, Name = item };
            record.Ints["inventory width"] = 1;
            record.Ints["inventory height"] = 1;
            record.Ints["stackable"] = 10;
            fixtures.Records.Add(record);
        }
        data.Apply(fixtures, "fixture.mod");
        var town = new TownSite(0, new TownData { Id = "test-town", Name = "Test town", Type = TownType.PointOfInterest }, new(600, 120, 600), default);
        var population = new PopulationData { Db = data, Sites = [town], Factions = [] };
        var assembly = typeof(ModHost).Assembly;
        var runtimeVersion = assembly.GetName().Version!;
        if (french) UseFrench();
        var host = ModHost.Load(new ModHostOptions([new ModInfo("WildCrops", original, ModSource.Local),new ModInfo("WildCrops-Meitou", path, ModSource.Local)], data, population, () => null,
            GameVersion: new CodeModVersion(runtimeVersion.Major, runtimeVersion.Minor, runtimeVersion.Build)));
        Console.WriteLine($"Runtime {runtimeVersion} from {assembly.Location}");
        Check(host.Mods.Count == 1 && host.Mods[0].Assemblies.Single().GetName().Name == "WildCrops.Meitou", "Meitou loads the packaged mod through its regular loader");
        Check(data.Find("113-WildCrops.mod") is { } wheat && wheat.GetInt("storage size height")>=10&&wheat.GetInt("storage size width")>=10,"Wheat container capacity repaired in memory while original FCS untouched");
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
    static void MissingDependency(string modFolder,string original,string? vanilla)
    {
        var db=new GameDatabase();var path=Path.Combine(modFolder,"WildCrops-Meitou.mod");db.Apply(FcsReader.ReadFile(path),"WildCrops-Meitou.mod");
        var population=new PopulationData{Db=db,Sites=[],Factions=[]};
        var host=ModHost.Load(new ModHostOptions([new ModInfo("WildCrops-Meitou",path,ModSource.Local)],db,population,()=>null,GameVersion:new CodeModVersion(0,53,0)));
        foreach(var notice in host.Notices)Console.WriteLine(notice);
        Check(host.Mods.Count==0&&host.Notices.Any(n=>n.Contains("WildCrops",StringComparison.OrdinalIgnoreCase)),"A missing original dependency cannot register the plant system or pretend the port is active");
        var originalData=FcsReader.ReadFile(original);
        foreach(var missing in new[]{"115-WildCrops.mod",Items[5]})
        {
            var incomplete=new GameDatabase();var buildings=new FcsFile();buildings.Records.AddRange(originalData.Records.Where(x=>x.StringId!=missing));incomplete.Apply(buildings,"WildCrops.mod");
            foreach(var fileName in new[]{"gamedata.base","rebirth.mod"}){var vanillaFile=FcsReader.ReadFile(Path.Combine(vanilla!,fileName));var records=new FcsFile();records.Records.AddRange(vanillaFile.Records.Where(x=>Items.Contains(x.StringId)&&x.StringId!=missing));incomplete.Apply(records,fileName);}
            var pop=new PopulationData{Db=incomplete,Sites=[],Factions=[]};
            var partial=ModHost.Load(new ModHostOptions([new ModInfo("WildCrops-Meitou",path,ModSource.Local)],incomplete,pop,()=>null,GameVersion:new CodeModVersion(0,53,0)));
            Check(partial.Mods.Count==0&&partial.Notices.Any(n=>n.Contains(missing,StringComparison.Ordinal)),"Partial dependency missing "+missing+" is rejected before systems register");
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
            string id = $"{i + 110}-WildCrops.mod";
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




