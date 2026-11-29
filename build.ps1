param([string]$GameDirectory,[switch]$CompileTests,[switch]$TestsOnly,[switch]$PackageOnly,[ValidatePattern('^[A-Za-z0-9-]+/[A-Za-z0-9_.-]+$')][string]$ReleaseRepository='Dan1l0s/subnautica_below_zero_coop')
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
if(!$GameDirectory){
    $steam=(Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath
    $libraries=@($steam)+@([regex]::Matches([IO.File]::ReadAllText((Join-Path $steam 'steamapps/libraryfolders.vdf')),'"path"\s+"([^"]+)"')|ForEach-Object {$_.Groups[1].Value.Replace('\\','\')})
    $GameDirectory=$libraries|ForEach-Object {Join-Path $_ 'steamapps/common/SubnauticaZero'}|Where-Object {Test-Path (Join-Path $_ 'SubnauticaZero.exe')}|Select-Object -First 1
}
if(!$GameDirectory){throw 'Укажите -GameDirectory с папкой Steam-версии Below Zero.'}
$managed=Join-Path $GameDirectory 'SubnauticaZero_Data/Managed'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$version='5.4.23.6'
$hash='6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755'
$cache=Join-Path $PSScriptRoot '.cache'
$zip=Join-Path $cache "BepInEx-$version.zip"
New-Item -ItemType Directory -Force $cache,build,artifacts | Out-Null
if(!(Test-Path $zip)){ Invoke-WebRequest -UseBasicParsing "https://github.com/BepInEx/BepInEx/releases/download/v$version/BepInEx_win_x64_$version.zip" -OutFile $zip }
if((Get-FileHash $zip).Hash -ne $hash){throw 'Контрольная сумма BepInEx не совпала.'}
$buildRoot=(Resolve-Path build).Path
$payload=Join-Path $buildRoot 'payload'
if(!$TestsOnly -and !$PackageOnly){Expand-Archive -LiteralPath $zip -DestinationPath $payload -Force}
Copy-Item third_party/BepInEx-LICENSE.txt $payload -Force
Copy-Item LICENSE (Join-Path $payload 'DiveLink-LICENSE.txt') -Force
New-Item -ItemType Directory -Force "$payload/BepInEx/plugins"|Out-Null
$core="$payload/BepInEx/core"
$gameRefs=@('mscorlib','System','System.Core','netstandard','Assembly-CSharp','Assembly-CSharp-firstpass','UnityEngine','UnityEngine.CoreModule','UnityEngine.InputLegacyModule','UnityEngine.IMGUIModule','Unity.TextMeshPro','UnityEngine.TextRenderingModule','UnityEngine.JSONSerializeModule','UnityEngine.PhysicsModule','UnityEngine.AssetBundleModule','UnityEngine.AnimationModule','UnityEngine.UI','UnityEngine.UIModule','Unity.Timeline','UnityEngine.ScreenCaptureModule','UnityEngine.DirectorModule','Unity.Addressables','Unity.ResourceManager')|ForEach-Object {"/r:$managed/$_.dll"}
$gameRefs+=@("/r:$core/BepInEx.dll","/r:$core/0Harmony.dll")
function Compile([string[]]$Options){
    & $compiler /nologo /codepage:65001 @Options
    if($LASTEXITCODE -ne 0){throw 'Ошибка компиляции.'}
}
$plugin="$payload/BepInEx/plugins/DiveLink.dll"
if($TestsOnly -and !(Test-Path -LiteralPath $plugin)){throw 'Сначала соберите игровой плагин без параметра -TestsOnly.'}
if(!$TestsOnly -and !$PackageOnly){
    $sources=@(Get-ChildItem src/DiveLink/*.cs|ForEach-Object FullName)
    Compile (@('/noconfig','/nostdlib','/target:library',"/out:$plugin")+$gameRefs+$sources)
}
if(!$TestsOnly){
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive=Join-Path $buildRoot 'payload.zip'
    if(Test-Path $archive){Remove-Item -LiteralPath $archive}
    [IO.Compression.ZipFile]::CreateFromDirectory($payload,$archive)
    $forms=@("/resource:src/Launcher/Assets/BelowZero.jpg,below-zero-poster",'/target:winexe','/win32icon:src/Launcher/Assets/DiveLink.ico','/r:System.IO.Compression.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll')
    $launcher=Join-Path $buildRoot 'Launcher.exe'
    $shared=(Resolve-Path src/Launcher/Files.cs).Path
    $guestFiles=@('GuestSave','GuestInstall','GuestVault')|ForEach-Object {(Resolve-Path "src/DiveLink/$_.cs").Path}
    $repositoryPath=Join-Path $buildRoot 'release-repository.txt'
    [IO.File]::WriteAllText($repositoryPath,[string]$ReleaseRepository)
    Compile ($forms+@('/r:System.Net.Http.dll','/r:System.Web.Extensions.dll',"/resource:$repositoryPath,release-repository","/resource:$archive,payload","/out:$launcher",(Resolve-Path src/Launcher/ReleaseUpdate.cs).Path,$shared,(Resolve-Path src/Launcher/ProductVersion.cs).Path,(Resolve-Path src/Launcher/GamePoster.cs).Path,(Resolve-Path src/Launcher/Launcher.cs).Path)+$guestFiles)
    $setup=Join-Path (Resolve-Path artifacts) 'DiveLink-Setup-0.23.7.exe'
    Compile ($forms+@("/resource:$launcher,launcher","/out:$setup",$shared,(Resolve-Path src/Launcher/ProductVersion.cs).Path,(Resolve-Path src/Launcher/GamePoster.cs).Path,(Resolve-Path src/Launcher/Setup.cs).Path))
}
if($CompileTests -or $TestsOnly){
    Compile @('/target:library',"/out:$buildRoot/SilentAudio.dll","/r:$core/Mono.Cecil.dll",(Resolve-Path tests/SilentAudio.cs).Path)
    $gameRefs+=@("/r:$managed/FMODUnity.dll")
    Compile (@('/noconfig','/nostdlib','/target:library',"/out:$buildRoot/GameQA.dll","/r:$plugin")+$gameRefs+@((Resolve-Path tests/GameQA.cs).Path,(Resolve-Path tests/CatalogQA.cs).Path))
    Compile (@('/noconfig','/nostdlib','/target:library',"/out:$buildRoot/PairQA.dll","/r:$plugin")+$gameRefs+@((Resolve-Path tests/PairQA.cs).Path,(Resolve-Path tests/SoakQA.cs).Path,(Resolve-Path tests/RecoveryQA.cs).Path,(Resolve-Path tests/BaseCrashQA.cs).Path,(Resolve-Path tests/LinkNoise.cs).Path,(Resolve-Path tests/JourneyQA.cs).Path,(Resolve-Path tests/PartnerFilmQA.cs).Path,(Resolve-Path tests/HandlingQA.cs).Path,(Resolve-Path tests/LandQA.cs).Path,(Resolve-Path tests/SurvivalQA.cs).Path,(Resolve-Path tests/SharedLootQA.cs).Path,(Resolve-Path tests/ArchitectQA.cs).Path))
    Compile @('/r:System.Net.Http.dll','/r:System.Web.Extensions.dll',"/out:$buildRoot/UpdateCheck.exe",(Resolve-Path src/Launcher/ProductVersion.cs).Path,(Resolve-Path src/Launcher/ReleaseUpdate.cs).Path,(Resolve-Path tests/UpdateCheck.cs).Path)
    Compile @("/out:$buildRoot/LanCheck.exe",(Resolve-Path src/DiveLink/LanBrowser.cs).Path,(Resolve-Path tests/LanCheck.cs).Path)
    Compile @("/out:$buildRoot/NetCheck.exe",(Resolve-Path src/DiveLink/DiveLink.cs).Path,(Resolve-Path tests/NetCheck.cs).Path)
    $vaultSources=@('GuestSave','GuestInstall','GuestVault')|ForEach-Object {(Resolve-Path "src/DiveLink/$_.cs").Path}
    Compile (@("/out:$buildRoot/VaultCheck.exe",(Resolve-Path tests/VaultCheck.cs).Path)+$vaultSources)
    $ledger=@('CargoStore','ItemData','SnapshotStream','GuestEscrow','HarvestLedger')|ForEach-Object {(Resolve-Path "src/DiveLink/$_.cs").Path}
    Compile (@("/out:$buildRoot/Tests.exe",(Resolve-Path tests/Tests.cs).Path)+$ledger)
}
if(!$TestsOnly){Write-Host $setup}
