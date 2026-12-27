using Meitou.Data.Fcs;
using System.Text.Json;
if(args.Length==2&&args[0]=="--inspect") {
    var f=FcsReader.ReadFile(args[1]);
    Console.WriteLine(JsonSerializer.Serialize(new { f.Author,f.Description,Dependencies=f.Dependencies.ToArray(),Records=f.Records.Count })); return;
}
if(args.Length!=3)throw new ArgumentException("Output .mod, dependency filename and UTF-8 description file required.");
var description=File.ReadAllText(args[2]).Trim();
var dep=Path.GetFileName(args[1]);
var empty=new FcsFile{Author="KaizOrenji",Description=description};
empty.Dependencies.Add(dep); FcsWriter.WriteFile(empty,args[0]);
var read=FcsReader.ReadFile(args[0]);
if(read.Records.Count!=0||!read.Dependencies.SequenceEqual(new[]{dep})||read.Author!="KaizOrenji"||read.Description!=description)throw new InvalidDataException("Empty file round-trip failed");
Console.WriteLine(JsonSerializer.Serialize(new {read.Author,read.Description,Dependencies=read.Dependencies.ToArray(),Records=read.Records.Count}));