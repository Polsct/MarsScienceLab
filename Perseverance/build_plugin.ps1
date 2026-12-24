# usage: build_plugin.ps1 -KspRoot <KSP install folder>   (or set the KSP_ROOT environment variable)
# MSLPerseverance.dll: Perseverance sampling rig, sample handling arm, sample tubes, Ingenuity and its delivery system.
# Built on MSLCuriosity.dll (the rover rig, components, experiments, MMRTG), which is compiled first.
param([string]$KspRoot=$env:KSP_ROOT, [switch]$Force)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\tools\plugin\csc_cached.ps1')
& (Join-Path $PSScriptRoot '..\Curiosity\build_plugin.ps1') -KspRoot $KspRoot -Force:$Force | Out-Null
$managed=Resolve-MSLManaged $KspRoot
$plugins=Join-Path $PSScriptRoot '..\GameData\MarsScienceLab\Plugins'
$dest=Join-Path $plugins 'MSLPerseverance.dll'
$refs=@('mscorlib.dll','System.dll','System.Core.dll','Assembly-CSharp.dll','Assembly-CSharp-firstpass.dll')
$argsList=@('-nologo','-noconfig','-nostdlib','-target:library','-optimize',('-out:'+$dest))
foreach($ref in $refs){$argsList+=('-r:'+(Join-Path $managed $ref))}
Get-ChildItem -LiteralPath $managed -Filter 'UnityEngine*.dll' | ForEach-Object {$argsList+=('-r:'+$_.FullName)}
$argsList+=('-r:'+(Join-Path $plugins 'MSLCuriosity.dll'))
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'plugin') -Filter '*.cs' | Sort-Object Name | ForEach-Object {$argsList+=$_.FullName}
$argsList+=(Join-Path $PSScriptRoot '..\tools\plugin\MSLModules.cs')
$argsList+=(Join-Path $PSScriptRoot '..\tools\plugin\MSLLocalization.cs')
$argsList+=(Join-Path $PSScriptRoot '..\tools\plugin\MSLVersion.cs')
Invoke-CscCached $dest $argsList -Force:$Force
Get-Item -LiteralPath $dest | Select-Object FullName,Length
