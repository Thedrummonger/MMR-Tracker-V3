#requires -Version 7.4
param(
    [string]$Source = "$PSScriptRoot/../../../GameSources/mm-rando",
    [string]$Output = "$PSScriptRoot/../Data/catalogue.json"
)
$ErrorActionPreference = 'Stop'
$Source = (Resolve-Path -LiteralPath $Source).Path
$assemblies = 'MMR.Common', 'MMR.Yaz', 'MMR.Randomizer' | ForEach-Object {
    $assemblyPath = Join-Path $Source "MMR.Randomizer/bin/Release/net5.0/$_.dll"
    [void][System.Reflection.Assembly]::LoadFrom($assemblyPath)
    $assemblyPath
}
$references = @((Get-ChildItem "$PSHOME/ref/*.dll").FullName) + $assemblies
Add-Type -TypeDefinition (Get-Content -LiteralPath "$PSScriptRoot/ReadSource.csx" -Raw) -ReferencedAssemblies $references -CompilerOptions '/nowarn:1701,1702'
[MmrSourceReader]::Export([System.IO.Path]::GetFullPath($Output), (Join-Path $Source 'MMR.Web.Config/presets_default.json'))
