param([string]$GameDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
& "$root/build.ps1" -GameDirectory $GameDirectory -CompileTests
foreach($exe in 'NetCheck.exe','Tests.exe'){& "$root/build/$exe";if($LASTEXITCODE){throw "$exe failed"}}
