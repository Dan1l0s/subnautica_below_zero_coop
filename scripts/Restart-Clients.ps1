param([string]$TestDir,[array]$Jobs,[string]$Code,[string]$Tag,[int]$Timeout,[switch]$SavedBuild)
$ErrorActionPreference='Stop'
$running=@{}
function Start-Client([string]$Role,[string]$Phase){
    $dir=Join-Path $TestDir $Role
    $env:DIVELINK_QA_RECOVERY=$Phase;$env:DIVELINK_QA_ROLE=$Role
    $mode=if($Role -eq 'host'){'host'}else{'join'}
    $launch=@($mode,'127.0.0.1',$Code)
    if($env:DIVELINK_QA_CLEAN_GUEST -eq '1' -and $Role -eq 'guest' -and $Phase -eq 'crash'){$launch+='slot0000'}
    if($env:DIVELINK_QA_LAN_MENU -ne "1"){[IO.File]::WriteAllLines("$dir/BepInEx/config/DiveLinkLaunch.txt",$launch)}
    if($desktop -and ($env:DIVELINK_QA_DAMAGED_TRAIN -eq '1' -or $env:DIVELINK_QA_CHARGERS -eq '1' -or $env:DIVELINK_QA_LAN_MENU -eq '1')){
        $p=$desktop.Start($dir,"-screen-fullscreen 0 -screen-width 800 -screen-height 450 -job-worker-count 4 -logFile $Tag-$Phase.log")
    }else{
        $p=Start-Process "$dir/SubnauticaZero.exe" -ArgumentList "-batchmode -nographics -noaudio -job-worker-count 4 -logFile $Tag-$Phase.log" -WorkingDirectory $dir -WindowStyle Hidden -PassThru
    }
    $running[$Role]=$p;$p.PriorityClass='BelowNormal'
}
function Wait-Signal([string]$Name){
    $limit=[DateTime]::UtcNow.AddSeconds($Timeout)
    while(!(Test-Path (Join-Path $TestDir $Name))){
        foreach($role in $running.Keys){
            $failure=Join-Path $TestDir "$role-failed"
            if(Test-Path $failure){throw (Get-Content -LiteralPath $failure -Raw)}
        }
        foreach($p in $running.Values){if($p.HasExited){throw "Client exited while waiting for $Name"}}
        if([DateTime]::UtcNow -gt $limit){throw "Missing $Name in $TestDir"}
        Start-Sleep -Milliseconds 350
    }
}
$restoreLauncher=Join-Path $TestDir "compiled/Launcher.exe"
if(!(Test-Path $restoreLauncher)){$restoreLauncher=Join-Path $PSScriptRoot "../build/Launcher.exe"}
$guestDir=Join-Path $TestDir 'guest'
function Restore-CleanGuest {
            $guestDir=(Resolve-Path -LiteralPath (Join-Path $TestDir 'guest')).Path
            $testRoot=(Resolve-Path -LiteralPath $TestDir).Path
            if([IO.Path]::GetDirectoryName($guestDir) -ne $testRoot){throw 'Unexpected recovery directory'}
            foreach($relative in 'saves','BepInEx/config/DiveLink','temp'){
                $source=(Resolve-Path -LiteralPath (Join-Path $guestDir $relative)).Path
                if(!$source.StartsWith($guestDir+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected guest test input'}
                Move-Item -LiteralPath $source -Destination ($source+'.pre-crash')
            }
            & $restoreLauncher --verify-restore 127.0.0.1 $Code "$guestDir/saves" "$guestDir/BepInEx/config/DiveLink" $env:DIVELINK_QA_PORT | Out-Null
            if(!(Test-Path -LiteralPath "$guestDir/saves/slot0000/gameinfo.json")){throw 'Clean guest restore failed'}
}
try{
    foreach($job in $Jobs){if(!$job.proc.WaitForExit(30000)){throw 'Clean quit timed out'}}
    if($env:DIVELINK_QA_LAN_MENU -eq '1'){
        Start-Client host reload
        Wait-Signal host-lan-restored-world
        $solo=Join-Path $TestDir 'guest/saves/slot0000/gameinfo.json'
        $raw=[IO.File]::ReadAllText($solo)
        $occupied=[regex]::Replace($raw,'("startTicks"\s*:\s*)\d+', '${1}999')
        if($occupied -eq $raw){throw 'Could not stage an occupied test slot'}
        [IO.File]::WriteAllText($solo,$occupied)
        Start-Client guest reload
        Wait-Signal guest-lan-restored
        Wait-Signal host-lan-restored
        if([IO.File]::ReadAllText($solo) -cne $occupied -or !(Test-Path (Join-Path $TestDir 'guest/saves/slot0001/gameinfo.json'))){throw 'Guest save collision on LAN restore'}
        return
    }
    if($env:DIVELINK_QA_CHARGERS -eq '1'){
        Start-Client host reload
        Wait-Signal host-charger-save-restored
        Start-Client guest reload
        Wait-Signal guest-charger-save-restored
        return
    }
    if($env:DIVELINK_QA_DAMAGED_TRAIN -eq '1'){
        Start-Client host reload
        Wait-Signal host-detached-restored
        Start-Client guest reload
        Wait-Signal guest-detached-restored
        return
    }
    if($env:DIVELINK_QA_DRILL_SLOT -eq '1'){
        Start-Client host reload
        Wait-Signal host-drill-world
        Start-Client guest reload
        Wait-Signal host-drill-reloaded
        Wait-Signal guest-drill-reloaded
        return
    }
    if($SavedBuild){
        foreach($signal in 'saved-cabin-uid','host-loaded-saved-slot','guest-loaded-saved-slot','host-saved-train-pass','guest-saved-train-pass'){
            $previous=Join-Path $TestDir $signal
            if(Test-Path -LiteralPath $previous){Remove-Item -LiteralPath $previous}
        }
        $env:DIVELINK_QA_SAVED_BUILD='1'
        Start-Client host saved-build
        Wait-Signal host-loaded-saved-slot
        Start-Client guest saved-build
        Wait-Signal host-saved-train-pass
        Wait-Signal guest-saved-train-pass
        return
    }
    Start-Client host reload
    Wait-Signal host-reload-berth
    Start-Client guest reload
    Wait-Signal host-crash-now
    $running.host.Kill();$running.host.WaitForExit();$running.Remove('host')
    if($env:DIVELINK_QA_BASE -eq '1' -or $env:DIVELINK_QA_GROUND -eq '1'){
        $running.guest.Kill();$running.guest.WaitForExit();$running.Remove('guest')
        Start-Client host crash
        Wait-Signal host-crash-locker
        if($env:DIVELINK_QA_CLEAN_GUEST -eq '1'){
            Restore-CleanGuest
        }
        Start-Client guest crash
        Wait-Signal host-recovery-pass
        Wait-Signal guest-recovery-pass
        foreach($p in $running.Values){$p.Kill();$p.WaitForExit()}
        $running.Clear()
        Start-Client host after-removal
        if($env:DIVELINK_QA_GROUND -eq '1'){Wait-Signal host-ground-rejoined}else{Wait-Signal host-removal-persisted}
        if($env:DIVELINK_QA_CLEAN_GUEST -eq '1'){
            & $restoreLauncher --verify-restore 127.0.0.1 $Code "$guestDir/saves" "$guestDir/BepInEx/config/DiveLink" $env:DIVELINK_QA_PORT | Out-Null
            if($LASTEXITCODE){throw 'Cached guest refresh failed'}
        }
        Start-Client guest after-removal
        Wait-Signal host-removal-persisted
        Wait-Signal guest-removal-persisted
        return
    }
    Wait-Signal guest-survived-host-crash
    if($env:DIVELINK_QA_CLEAN_GUEST -eq '1'){
        $running.guest.Kill();$running.guest.WaitForExit();$running.Remove('guest')
    }
    Start-Client host crash
    if($env:DIVELINK_QA_CLEAN_GUEST -eq '1'){
        Wait-Signal host-crash-berth
        Restore-CleanGuest
        Start-Client guest crash
    }
    Wait-Signal host-recovery-pass
    Wait-Signal guest-recovery-pass
}finally{Remove-Item Env:DIVELINK_QA_SAVED_BUILD -ErrorAction SilentlyContinue;foreach($p in $running.Values){if(!$p.HasExited){$p.Kill();$p.WaitForExit()}}}
