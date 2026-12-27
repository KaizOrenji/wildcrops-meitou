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
        string[] expected = ["Plant sauvage de l�gumes verts", "Plant sauvage de cactus",
            "Plant sauvage de riz des marais", "Plant sauvage de bl�", "Plant sauvage de chanvre", "Plant sauvage de coton"];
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




