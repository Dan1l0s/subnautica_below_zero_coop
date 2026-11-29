param([Parameter(Mandatory)][string]$Tag)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if($Tag -cnotmatch '^v([0-9]+\.[0-9]+(?:\.[0-9]+)?)$'){throw 'Expected vMAJOR.MINOR or vMAJOR.MINOR.PATCH'}
$release=$Matches[1]
$current=[regex]::Match((Get-Content src/Launcher/ProductVersion.cs -Raw),'const string Current="([^"]+)"').Groups[1].Value
if($current -cne $release){throw "Tag $Tag differs from launcher version $current"}
$refs=(New-Item -Force -ItemType Directory build/ci-refs/SubnauticaZero_Data/Managed).FullName
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Add-References($package,$version,$framework,$sha){
    $archive=Join-Path (Split-Path $refs -Parent) "$package-$version.nupkg"
    Invoke-WebRequest -UseBasicParsing "https://nuget.bepinex.dev/v3/package/$package/$version/$package.$version.nupkg" -OutFile $archive
    if((Get-FileHash $archive).Hash -ne $sha){throw "Unexpected hash for $package"}
    $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    try{
        foreach($entry in $zip.Entries){
            if($entry.FullName -match "^lib/$framework/[^/]+\.dll$"){
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $refs $entry.Name),$true)
            }
        }
    }finally{$zip.Dispose()}
}
Add-References 'unityengine.modules' '2019.4.36' 'net45' 'D0C02C6B1B1F65FA88F9481201C8AA4D35B8A97EB85123A5EA0D30486DE74011'
Add-References 'subnautica.belowzero.gamelibs' '53115.0.0-r.0' 'net472' 'B049E25CB11E8558E83431C75B3C6359C9C585FE3F6C55416FF6B40CF250D4A1'
$framework=Join-Path $env:WINDIR Microsoft.NET/Framework64/v4.0.30319
foreach($lib in 'mscorlib','System','System.Core','netstandard'){Copy-Item "$framework/$lib.dll" $refs -Force}
./build.ps1 -GameDirectory (Split-Path (Split-Path $refs -Parent) -Parent) -CompileTests
foreach($test in 'Tests','NetCheck','VaultCheck','LanCheck','UpdateCheck'){
    & "./build/$test.exe"
    if($LASTEXITCODE){throw "$test failed ($LASTEXITCODE)"}
}
& "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File "$PSScriptRoot/../tests/LauncherCheck.ps1"
if($LASTEXITCODE){throw 'Launcher UI check failed'}
& "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/../tests/DeployCheck.ps1"
if($LASTEXITCODE){throw 'Installer upgrade check failed'}
if(!(Test-Path "artifacts/DiveLink-Setup-$release.exe")){throw 'Expected installer missing'}
