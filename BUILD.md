# Building this independent port

Requires .NET 11 SDK and a local extraction of [MeitouClient 0.53.0](https://github.com/VlcekM/MeitouClient/releases/tag/v0.53.0). Run from this directory (PowerShell):

```powershell
$meitou = 'C:\path\to\Meitou-0.53.0-win-x64'
dotnet build Source/Sources/WildCrops.csproj -c Release "-p:GameDir=$meitou" "-p:ReferenceDir=$meitou" -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$PWD=/src"
dotnet run --project Source/GenerateEmptyFcs/GenerateEmptyFcs.csproj -c Release "-p:GameDir=$meitou" -- WildCrops-Meitou.mod WildCrops.mod Workshop-description.txt
```

Package the generated code-only FCS, compiled WildCrops.Meitou.dll, meitou.json, own locale, README, provenance and source. Do not copy any original files, upstream DLLs, RE_Kenshi.json, game files or Meitou libraries. The original data remains a Workshop dependency. Test harness sources require the user's own original mod on disk and a local Meitou 0.53 runtime; WildCrops optionally exercises the user's own original vanilla data, not distributed.