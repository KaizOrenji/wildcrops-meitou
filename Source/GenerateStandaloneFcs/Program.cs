using Meitou.Data.Fcs;
using System.Text.Json;
if(args.Length!=2)throw new ArgumentException("Output .mod and UTF-8 description file required.");
var description=File.ReadAllText(args[1]).Trim();
// Independently authored minimal storage buildings. All geometry/materials are references to installed vanilla assets.
var kinds=new[]{("greenfruit","Wild greenfruit","Crop_Zuchini2.mesh","18971-small_changes_otto.mod"),("cactus","Wild cactus","Crop_Cactus2.mesh","18971-small_changes_otto.mod"),("rice","Wild swamp rice","Crop_Seaweed2.mesh","18971-small_changes_otto.mod"),("wheat","Wild wheatstraw","Crop_Wheat2.mesh","18971-small_changes_otto.mod"),("hemp","Wild hemp","Crop_Hemp2.mesh","2019-gamedata.base"),("cotton","Wild cotton","Crop_Cotton2.mesh","18971-small_changes_otto.mod")};
var file=new FcsFile{Author="KaizOrenji",Description=description};
file.References.Add("gamedata.base");file.References.Add("rebirth.mod");
foreach(var (kind,name,mesh,material) in kinds)
{
    string id="dot_wildcrop_"+kind,partId=id+"_visual";
    var part=new FcsRecord{Type=(int)FcsRecordType.BuildingPart,StringId=partId,Name=name+" visual"};
    part.Filenames["phs or mesh"]=@".\data\buildings\Crops\Meshes\"+mesh;
    part.References["material"]=[new FcsReference(material,0,100,0)];
    var building=new FcsRecord{Type=(int)FcsRecordType.Building,StringId=id,Name=name};
    building.Bools["has inventory"]=true;building.Bools["is exterior furniture"]=true;building.Bools["match slope"]=true;
    building.Ints["storage size width"]=10;building.Ints["storage size height"]=10;building.Ints["itemtype limit"]=(int)FcsRecordType.Item;
    building.Ints["path mode"]=0;building.Floats["scale"]=1;building.Floats["building height"]=60;
    building.Strings["description"]="A wild plant that may be searched for its crop.";
    building.References["parts"]=[new FcsReference(partId,0,100,0)];
    file.Records.Add(part);file.Records.Add(building);
}
FcsWriter.WriteFile(file,args[0]);
var read=FcsReader.ReadFile(args[0]);
if(read.Records.Count!=12||read.Dependencies.Count!=0||!read.References.SequenceEqual(file.References)||read.Author!="KaizOrenji"||read.Description!=description||!read.Records.Zip(file.Records).All(p=>JsonSerializer.Serialize(p.First)==JsonSerializer.Serialize(p.Second)))throw new InvalidDataException("Standalone crop FCS round-trip failed");
Console.WriteLine(JsonSerializer.Serialize(new{read.Author,read.Description,Dependencies=read.Dependencies.ToArray(),References=read.References.ToArray(),Records=read.Records.Count,Ids=read.Records.Select(x=>x.StringId).ToArray()}));
