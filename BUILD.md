# Build this standalone edition

Requires .NET 11 SDK and a local extraction of official [MeitouClient 0.53.0](https://github.com/VlcekM/MeitouClient/releases/tag/v0.53.0). Run from this directory (PowerShell):

```powershell
$meitou = 'C:\path\to\Meitou-0.53.0-win-x64'
dotnet build Source/Sources/WildCrops.csproj -c Release "-p:GameDir=$meitou" "-p:ReferenceDir=$meitou" -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$PWD=/src"
dotnet run --project Source/GenerateStandaloneFcs/GenerateStandaloneFcs.csproj -c Release "-p:GameDir=$meitou" -- WildCrops-Meitou.mod Workshop-description.txt
```

Package the generated WildCrops-Meitou.mod, compiled WildCrops.Meitou.dll, meitou.json, own locale, README, provenance and source. No original mod files, RE_Kenshi, vanilla game assets or Meitou libraries must be copied. Standalone FCS references only installed vanilla assets. No old Workshop identity metadata is shipped. The verification harness takes runtime folder, standalone mod folder, mode (`en`, `fr`, `missing`, `sidecar` or `perf`) and the user's own Kenshi `data` directory. It does not need the original Wild Crops mod.