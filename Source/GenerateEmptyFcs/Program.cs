using Meitou.Data.Fcs;
if(args.Length!=2)throw new ArgumentException("Output .mod and dependency filename required.");
var empty=new FcsFile{Author="KaizOrenji",Description="Independent Meitou code-only compatibility mod; data comes from the original Workshop dependency."};
empty.Dependencies.Add(Path.GetFileName(args[1]));FcsWriter.WriteFile(empty,args[0]);
var read=FcsReader.ReadFile(args[0]);if(read.Records.Count!=0||!read.Dependencies.Contains(Path.GetFileName(args[1])))throw new InvalidDataException("Empty file round-trip failed");