param([string]$TestDir,[array]$Jobs,[string]$Code,[string]$Tag,[int]$Timeout,[switch]$SavedBuild)
$ErrorActionPreference='Stop'
$running=@{}
function Start-Client([string]$Role,[string]$Phase){
    $dir=Join-Path $TestDir $Role
    $env:DIVELINK_QA_RECOVERY=$Phase;$env:DIVELINK_QA_ROLE=$Role
    $mode=if($Role -eq 'host'){'host'}else{'join'}
    [IO.File]::WriteAllLines("$dir/BepInEx/config/DiveLinkLaunch.txt",@($mode,'127.0.0.1',$Code))
    $p=Start-Process "$dir/SubnauticaZero.exe" -ArgumentList "-batchmode -nographics -noaudio -job-worker-count 4 -logFile $Tag-$Phase.log" -WorkingDirectory $dir -WindowStyle Hidden -PassThru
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
try{
    foreach($job in $Jobs){if(!$job.proc.WaitForExit(30000)){throw 'Clean quit timed out'}}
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
        Start-Client guest crash
        Wait-Signal host-recovery-pass
        Wait-Signal guest-recovery-pass
        foreach($p in $running.Values){$p.Kill();$p.WaitForExit()}
        $running.Clear()
        Start-Client host after-removal
        if($env:DIVELINK_QA_GROUND -eq '1'){Wait-Signal host-ground-rejoined}else{Wait-Signal host-removal-persisted}
        Start-Client guest after-removal
        Wait-Signal host-removal-persisted
        Wait-Signal guest-removal-persisted
        return
    }
    Wait-Signal guest-survived-host-crash
    Start-Client host crash
    Wait-Signal host-recovery-pass
    Wait-Signal guest-recovery-pass
}finally{Remove-Item Env:DIVELINK_QA_SAVED_BUILD -ErrorAction SilentlyContinue;foreach($p in $running.Values){if(!$p.HasExited){$p.Kill();$p.WaitForExit()}}}
