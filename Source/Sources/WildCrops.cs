using System.Globalization;
using System.Numerics;
using System.Reflection;

using Meitou.Localisation;
using System.Text.Json;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace KenshiPorts.WildCrops;

public sealed class WildCrops : IMod
{
    public void Initialize(ModContext context)
    {
        // FCS dependencies may be omitted or altered by the editor; fail closed before mutating data or registering systems.
        for (int i=0;i<WildSystem.Items.Length;i++)
        {
            string plant=$"{110+i}-WildCrops.mod";
            if(context.Data.Find(plant) is not { Type: FcsRecordType.Building })
                throw new InvalidDataException($"Original WildCrops.mod is required and must be loaded first; missing building {plant}.");
            if(context.Data.Find(WildSystem.Items[i]) is not { Type: FcsRecordType.Item })
                throw new InvalidDataException($"Wild Crops requires the original crop item {WildSystem.Items[i]}.");
        }
        // The original wheat container is 6x4 while vanilla wheat needs 5x5. Expand only this record in memory; no original data is shipped.
        if (context.Data.Find("113-WildCrops.mod") is { Type: FcsRecordType.Building } wheat)
        {
            var patch=new FcsFile();
            var record=new FcsRecord{StringId=wheat.StringId,Type=(int)wheat.Type,Flags=1};
            record.Ints["storage size height"]=Math.Max(10,wheat.GetInt("storage size height"));
            record.Ints["storage size width"]=Math.Max(10,wheat.GetInt("storage size width"));
            patch.Records.Add(record);context.Data.Apply(patch,"WildCrops-Meitou storage compatibility");
        }
        var settings = WildSettings.Read(Path.Combine(context.Folder, "WildCrops.ini"));
        context.AddTranslations("wild-crops");
        context.AddSettings(settings);
        if (context.Language.StartsWith("fr", StringComparison.OrdinalIgnoreCase))
            context.AddUi(new FrenchCropText());
        context.AddSystem("wild-crops", _ => new WildSystem(context.Data, context.Population, settings, context.Tr), SystemAnchor.End);
        context.AddDebugCommand("Wild Crops: nearby test thicket", c => { c.Enqueue(new ForceThicket(c.Target) { Tick = c.Tick }); return context.Tr("A test thicket was requested at the camera target."); });
        context.Log("Wild Crops: original six plant/container records, stable terrain cells, crop loot and saved regrowth enabled.");
    }
}

public sealed class WildSettings
{
    [Setting("Enabled")] public bool Enabled { get; set; } = true;
    [Setting("Patch density (%)", Min=0, Max=100, Step=1)] public int Density { get; set; } = 18;
    [Setting("Regrow days", Min=1, Max=100, Step=1)] public int RegrowDays { get; set; } = 5;
    [Setting("Spawn radius", Min=500, Max=12000, Step=100)] public int SpawnRadius { get; set; } = 4000;
    [Setting("First discovery hint")] public bool Hint { get; set; } = true;
    public static WildSettings Read(string path)
    {
        var s = new WildSettings();
        if (!File.Exists(path)) return s;
        foreach (string raw in File.ReadLines(path))
        {
            var p=raw.Split('=',2); if(p.Length!=2 || !int.TryParse(p[1].Trim(), out int n)) continue;
            switch(p[0].Trim()) { case "Enabled": s.Enabled=n!=0; break; case "Density":s.Density=Math.Clamp(n,0,100);break;
                case "RegrowDays":s.RegrowDays=Math.Clamp(n,1,100);break;case "SpawnRadius":s.SpawnRadius=Math.Clamp(n,500,12000);break;case "Hint":s.Hint=n!=0;break; }
        }
        return s;
    }
}

public sealed record ForceThicket(Vector3 At) : SimCommand;
public sealed class PlantState
{
    public string Id { get; set; }="";
    public int Crop { get; set; }
    public Vector3 Position { get; set; }
    public float Yaw { get; set; }
    public int Remaining { get; set; }=3;
    public int Loose { get; set; }=1;
    public double HarvestedAt { get; set; }=-1;
}

public sealed class WildSystem(GameDatabase data, PopulationData population, WildSettings settings, Func<string, string>? translate = null) : ITickSystem, IModSaveData, IStateHashed
{
    public static readonly string[] Items=["42309-changes_otto.mod","42304-changes_otto.mod","42307-changes_otto.mod","1913-gamedata.base","1965-gamedata.base","42178-rebirth.mod"];
    public const float Cell=1200;
    // Remove through the engine registry so its views and storage priorities stay in sync.
    static readonly Func<MachineRegistry, string, bool> RemoveMachine =
        typeof(MachineRegistry).GetMethod("Remove", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
            .CreateDelegate<Func<MachineRegistry, string, bool>>();
    readonly ItemFactory _items=new(data,GameConstants.FromDatabase(data));
    readonly Dictionary<string,PlantState> _plants=new(StringComparer.Ordinal);
    readonly Dictionary<string,int> _loose=new(StringComparer.Ordinal);
    readonly HashSet<string> _active=new(StringComparer.Ordinal);
    readonly HashSet<(int X, int Z)> _scannedCells = [];
    bool _hinted;
    bool _saveReadBlocked;
    World? _world;
    long _next;
    public IReadOnlyDictionary<string,PlantState> Plants=>_plants;
    public void Inputs(World world,IReadOnlyList<SimCommand> commands)
    {
        if(_saveReadBlocked)return;
        _world=world;
        foreach(var c in commands.OfType<ForceThicket>()) Generate(world,(int)MathF.Floor(c.At.X/Cell),(int)MathF.Floor(c.At.Z/Cell),true);
    }
    public static ulong CellKey(int x,int z) => Rng.StableHash(x.ToString(CultureInfo.InvariantCulture)+":"+z.ToString(CultureInfo.InvariantCulture));
    public static int Species(string biome, ulong roll)
    {
        string n=biome.ToLowerInvariant();
        if(n.Contains("ash")||n.Contains("deadland")||n.Contains("iron valley")) return -1;
        if(n.Contains("swamp")||n.Contains("coast"))return 2;
        if(n.Contains("desert")||n.Contains("dune")||n.Contains("skinner"))return 1;
        if(n.Contains("forest")||n.Contains("vain"))return (roll&1)==0?4:0;
        return (roll % 3) switch
        {
            0 => n.Contains("canyon") || n.Contains("crag") ? 1 : 0,
            1 => 3,
            _ => 5
        };
    }
    public void Schedule(World world)
    {
        if(_saveReadBlocked)return;
        _world=world;
        if(world.Tick<_next)return;
        _next=world.Tick+Math.Max(1,(long)(1/world.TickSeconds));
        Synchronize(world);
        var players=new List<Vector3>(); var hot=world.Characters.Previous;
        for(int i=0;i<hot.Length;i++) if(hot[i].Alive&&world.Characters.Cold(i) is { IsPlayer:true }) players.Add(hot[i].Position);
        var wanted=new HashSet<string>(StringComparer.Ordinal);
        _scannedCells.Clear();
        if(settings.Enabled) foreach(var centre in players)
        {
            int r=(int)MathF.Ceiling(settings.SpawnRadius/Cell);
            int cx=(int)MathF.Floor(centre.X/Cell),cz=(int)MathF.Floor(centre.Z/Cell);
            for (int x = cx - r; x <= cx + r; x++)
                for (int z = cz - r; z <= cz + r; z++)
                    if (_scannedCells.Add((x, z))) Generate(world, x, z, false);
        }
        var production = world.Systems.OfType<ProductionSystem>().FirstOrDefault();
        foreach(var p in _plants.Values)
        {
            if(!settings.Enabled||!players.Any(a=>Vector2.DistanceSquared(new(a.X,a.Z),new(p.Position.X,p.Position.Z))<settings.SpawnRadius*(float)settings.SpawnRadius))continue;
            wanted.Add(p.Id); Spawn(world, p, production);
        }
        foreach(string id in _active.Where(id=>!wanted.Contains(id)).ToArray()) Despawn(world,id);
        if(!_hinted&&settings.Hint&&wanted.Count>0){const string hint = "Wild crops: search a plant to collect its harvest. Crops regrow after {1} days.";world.Post(Loc.Format(translate?.Invoke(hint) ?? hint, settings.RegrowDays));_hinted=true;}
    }
    void Generate(World world,int x,int z,bool forced)
    {
        ulong key=CellKey(x,z); ulong hash=Rng.Hash(world.Seed,key,(RngPurpose)0xEA173C21,0);
        if(!forced&&Rng.Float(hash)*100>=settings.Density)return;
        float cx=(x+.5f)*Cell,cz=(z+.5f)*Cell;
        string group=population.BiomeGroupAt(new(cx,cz)) is { } groupId?data.Find(groupId)?.Name??groupId:"plains";
        int crop=Species(group,hash);if(crop<0&&!forced)return;if(crop<0)crop=0;
        int count=3+(int)((hash>>8)%5);
        for(int j=0;j<count;j++)
        {
            string id=$"wildcrop:{x}:{z}:{j}";if(_plants.ContainsKey(id))continue;
            ulong q=Rng.Hash(world.Seed,key,(RngPurpose)0xEA173C21,(ulong)j+1);
            float px=cx+(Rng.Float(q)-.5f)*300,pz=cz+(Rng.Float(q^0x9E3779B97F4A7C15)-.5f)*300;
            float y=world.Walkability.TerrainHeight(px,pz);
            if(!forced&&!Suitable(world,px,y,pz))continue;
            _plants.Add(id,new PlantState{Id=id,Crop=crop,Position=new(px,y,pz),Yaw=Rng.Float(q^12345)*MathF.Tau,Remaining=2+(int)((q>>16)%3)});
        }
    }
    bool Suitable(World world,float x,float y,float z)
    {
        if(!float.IsFinite(y)||y<=WorldWater.Height+.5f||!world.Walkability.IsWalkable(x,z))return false;
        float dx=Math.Abs(world.Walkability.TerrainHeight(x+10,z)-world.Walkability.TerrainHeight(x-10,z));
        float dz=Math.Abs(world.Walkability.TerrainHeight(x,z+10)-world.Walkability.TerrainHeight(x,z-10));
        if(MathF.Sqrt(dx*dx+dz*dz)>9.3f)return false;
        var p=new Vector2(x,z);
        if(population.Sites.Any(s=>Vector2.DistanceSquared(p,new(s.Position.X,s.Position.Z))<s.Town.Radius*s.Town.Radius))return false;
        if(world.Buildings.All.Any(b=>!b.Id.StartsWith("wildcrop:",StringComparison.Ordinal)&&Vector3.DistanceSquared(new(x,y,z),b.Position)<150*150))return false;
        return true;
    }
    public void Synchronize(World world)
    {
        foreach(string id in _active.ToArray())
        {
            if(!_plants.TryGetValue(id,out var p))continue;
            int remaining=world.Machines.Find(id)?.Storage?.Items.Where(i=>i.Record==Items[p.Crop]).Sum(i=>i.Quantity)??0;
            int loose=_loose.TryGetValue(id,out int ground)&&world.GroundItems.Find(ground) is not null?1:0;
            if((remaining<p.Remaining||loose<p.Loose)&&p.HarvestedAt<0)p.HarvestedAt=world.GameHours;
            p.Remaining=remaining;p.Loose=loose;
            if(p.HarvestedAt>=0&&world.GameHours-p.HarvestedAt>=settings.RegrowDays*24d)
            {
                p.Remaining=3;p.Loose=1;p.HarvestedAt=-1;
                if(world.Machines.Find(id)?.Storage is {} inv)
                {
                    foreach(var i in inv.Items.Where(i=>i.Record==Items[p.Crop]).ToArray())inv.Remove(i);
                    if(_items.Create(Items[p.Crop],p.Remaining) is {} item)inv.Add(item);
                    p.Remaining=inv.Items.Where(i=>i.Record==Items[p.Crop]).Sum(i=>i.Quantity);
                }
                if(!_loose.TryGetValue(id,out ground)||world.GroundItems.Find(ground) is null)PlaceLoose(world,p);
            }
        }
    }
    void Spawn(World world, PlantState p, ProductionSystem? production)
    {
        if(!_active.Add(p.Id))return;
        var site=world.Buildings.Find(p.Id);
        if(site is null)
        {
            site=new BuildSite{Id=p.Id,Record=$"{110+p.Crop}-WildCrops.mod",Position=p.Position,Rotation=Quaternion.CreateFromAxisAngle(Vector3.UnitY,p.Yaw),Owner=-1,Materials=[],Complete=true,Progress=1,Target=1,Name=data.Find($"{110+p.Crop}-WildCrops.mod")?.Name??"Wild crop"};
            world.Buildings.Add(site);
        }
        var machine=production?.Ensure(world, site);
        if(machine?.Storage is {} inv) { if(inv.Items.Count==0&&p.Remaining>0&&_items.Create(Items[p.Crop],p.Remaining) is {} item)inv.Add(item); p.Remaining=inv.Items.Where(i=>i.Record==Items[p.Crop]).Sum(i=>i.Quantity); }
        var lying=world.GroundItems.All.FirstOrDefault(i=>i.Slot==p.Id);
        if(lying is not null)_loose[p.Id]=lying.Id; else if(p.Loose>0)PlaceLoose(world,p);
    }
    void PlaceLoose(World world,PlantState p)
    {
        if(_items.Create(Items[p.Crop],1) is {} fruit)_loose[p.Id]=world.GroundItems.Place(fruit,p.Position+new Vector3(20,0,15),p.Yaw,p.Id,-1);
    }
    void Despawn(World world,string id)
    {
        if(_loose.Remove(id,out int ground))world.GroundItems.Take(ground);
        if(world.Machines.Find(id)?.Storage is {} inv && _plants.TryGetValue(id,out var p)) foreach(var item in inv.Items.Where(i=>i.Record!=Items[p.Crop]).ToArray()) world.GroundItems.Drop(item,p.Position,0);
        RemoveMachine(world.Machines, id);
        if(world.Buildings.Find(id) is {} site)world.Buildings.Remove(site);
        _active.Remove(id);
    }
    public void Write(Stream stream)
    {
        // ModHost preserves the whole prior MTMD file when this system declines to write.
        if(_saveReadBlocked)throw new InvalidDataException("Wild Crops save is read-only after an invalid restore; original mod data retained.");
        if(_world is {} w)Synchronize(w);
        JsonSerializer.Serialize(stream,new State{Hinted=_hinted,Plants=_plants.Values.OrderBy(p=>p.Id,StringComparer.Ordinal).ToList()},Options);
    }
    public void Read(Stream stream)
    {
        // Fail closed until every saved entry has been validated and committed.
        _saveReadBlocked=true;
        var state=JsonSerializer.Deserialize<State>(stream,Options)??throw new InvalidDataException("Wild Crops state missing");
        if(state.Plants is null || state.Plants.Count>200000)throw new InvalidDataException("Wild Crops state invalid or too large");
        var validated=new Dictionary<string,PlantState>(StringComparer.Ordinal);
        foreach(var p in state.Plants)
        {
            if(p is null||p.Crop is <0 or >5||!float.IsFinite(p.Position.X)||!float.IsFinite(p.Position.Y)||!float.IsFinite(p.Position.Z)||!float.IsFinite(p.Yaw)||!double.IsFinite(p.HarvestedAt)||p.Remaining<0||p.Remaining>20||p.Loose is <0 or >1||p.Id is null||!p.Id.StartsWith("wildcrop:",StringComparison.Ordinal)||!validated.TryAdd(p.Id,p))throw new InvalidDataException("Invalid or duplicate plant state");
        }
        // Validate every entry before replacing the current in-memory state.
        _plants.Clear(); foreach(var (id,plant) in validated)_plants.Add(id,plant);
        _active.Clear();_loose.Clear();_hinted=state.Hinted;_next=0;_saveReadBlocked=false;
    }
    static readonly JsonSerializerOptions Options=new(){IncludeFields=true};
    public sealed class State{public bool Hinted{get;set;}public List<PlantState> Plants{get;set;}=[];}
    public void Hash(ref StateHasher h)
    {
        h.Add(_saveReadBlocked);
        foreach(var p in _plants.Values.OrderBy(p=>p.Id,StringComparer.Ordinal)){h.Add(Rng.StableHash(p.Id));h.Add(p.Crop);h.Add(p.Position);h.Add(p.Remaining);h.Add(p.Loose);h.Add(BitConverter.DoubleToInt64Bits(p.HarvestedAt));}
    }
}




