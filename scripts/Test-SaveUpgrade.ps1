param(
    [Parameter(Mandatory)][string]$GameDirectory,
    [Parameter(Mandatory)][string]$SeedWorld,
    [Parameter(Mandatory)][string]$PreviousPlugin
)
$ErrorActionPreference='Stop'
$previousRoot=$env:DIVELINK_QA_WORKDIR
$parent=if($previousRoot){$previousRoot}else{[IO.Path]::GetTempPath()}
$comparison=Join-Path $parent ("DiveUpgrade-"+[guid]::NewGuid().ToString("N"))
try{
    $runs=@{}
    foreach($version in 'previous','candidate'){
        $env:DIVELINK_QA_WORKDIR=Join-Path $comparison $version
        New-Item -ItemType Directory -Path $env:DIVELINK_QA_WORKDIR -Force|Out-Null
        $options=@{GameDirectory=$GameDirectory;SeedWorld=$SeedWorld;ExistingBuild=$true;TimeoutSeconds=190}
        if($version -eq 'previous'){$options.SeedPlugin=$PreviousPlugin}
        & "$PSScriptRoot/Test-Game.ps1" @options
        $runs[$version]=(Get-ChildItem -LiteralPath $env:DIVELINK_QA_WORKDIR -Directory -Filter 'DiveQA-*').FullName
    }
    foreach($role in 'host','guest'){
        $before=Get-Content -LiteralPath (Join-Path $runs.previous "$role-migration.txt")
        $after=Get-Content -LiteralPath (Join-Path $runs.candidate "$role-migration.txt")
        if(!$before -or !$after -or (Compare-Object $before $after)){throw "Save migration differs for $role"}
    }
    Write-Host "PASS $comparison"
}finally{$env:DIVELINK_QA_WORKDIR=$previousRoot}
