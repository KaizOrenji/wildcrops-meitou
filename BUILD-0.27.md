# Local 0.27.0 build

Use .NET 11 SDK and MeitouClient 0.27.0. In this directory:

```powershell
$runtime = 'C:\path\to\Meitou-0.27.0'
$project = Get-ChildItem -Path Source -Recurse -Filter 'WildCrops.csproj' | Select-Object -First 1
dotnet build $project.FullName -c Release "-p:GameDir=$runtime" "-p:ReferenceDir=$runtime" -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$PWD=/src"
```

UniformScrubber uses its existing InternalAccess attribute and a compile-only publicized metadata reference when required by the compiler; never execute that reference or distribute game DLLs. Corresponding source, licence and FCS generator are inside Source. The exact local 0.27 .mod and DLL are supplied here; no other runtime binaries are required in the mod folder.