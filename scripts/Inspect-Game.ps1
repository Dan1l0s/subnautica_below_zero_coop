param([string]$types,[string]$methods='.',[Parameter(Mandatory)][string]$GameDirectory)
[void][Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path (Split-Path $PSScriptRoot -Parent) 'build/payload/BepInEx/core/Mono.Cecil.dll')))
$a=[Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameDirectory 'SubnauticaZero_Data/Managed/Assembly-CSharp.dll'))
foreach($t in $a.MainModule.Types | Where-Object Name -match $types){$t.FullName; foreach($m in $t.Methods | Where-Object Name -match $methods){$m.FullName;if($env:DIVE_IL){foreach($i in $m.Body.Instructions){$i.ToString()}}}}
