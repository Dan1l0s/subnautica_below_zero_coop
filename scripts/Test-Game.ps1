param([Parameter(Mandatory)][string]$GameDirectory,[switch]$Pair,[int]$TimeoutSeconds=150)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
& "$repo/build.ps1" -GameDirectory $GameDirectory -CompileTests
$tag='DiveQA-'+[guid]::NewGuid().ToString('N').Substring(0,12)
$test=New-Item -Type Directory -Path "$repo/build/$tag"
$roles=if($Pair){@('host','guest')}else{@('single')}
$jobs=@()
try{
    $env:SteamAppId='848450';$env:SteamGameId='848450';$env:DIVELINK_QA_SIGNALS=$test.FullName
    $sessionCode=[guid]::NewGuid().ToString('N').Substring(0,16)
    foreach($role in $roles){
        $env:DIVELINK_QA_ROLE=$role
        $dir=(New-Item -Type Directory -Path (Join-Path $test $role)).FullName
        foreach($n in 'MonoBleedingEdge','SubnauticaZero_Data'){New-Item -Type Junction -Path "$dir/$n" -Target (Join-Path $GameDirectory $n)|Out-Null}
        foreach($f in Get-ChildItem $GameDirectory -File|Where-Object Extension -in '.dll','.exe'){Copy-Item -LiteralPath $f.FullName -Destination $dir}
        Copy-Item "$repo/build/payload/*" $dir -Recurse -Force
        New-Item -Type Directory -Force "$dir/SNAppData/SavedGames","$dir/BepInEx/config"|Out-Null
        if($Pair){
            Copy-Item "$repo/build/PairQA.dll" "$dir/BepInEx/plugins/"
            $mode=if($role -eq 'host'){'host'}else{'join'}
            [IO.File]::WriteAllLines("$dir/BepInEx/config/DiveLinkLaunch.txt",@($mode,'127.0.0.1',$sessionCode))
        }else{Copy-Item "$repo/build/GameQA.dll" "$dir/BepInEx/plugins/"}
        $proc=Start-Process "$dir/SubnauticaZero.exe" -ArgumentList "-batchmode -nographics -logFile $tag.log" -WorkingDirectory $dir -WindowStyle Hidden -PassThru
        $jobs+=@{proc=$proc;dir=$dir;role=$role}
    }
    $until=[DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do{
        Start-Sleep -Milliseconds 600
        $done=0
        foreach($job in $jobs){
            $log="$($job.dir)/BepInEx/LogOutput.log"
            $match=if($Pair){"$($job.role)-pass"}else{"QA_DONE_$($job.proc.Id)"}
            if((Test-Path $log) -and (Select-String -LiteralPath $log -SimpleMatch -Pattern $match -Quiet)){$done++}
            elseif($job.proc.HasExited){throw "Test client exited: $($job.role)"}
        }
        if($done -eq $jobs.Count){Write-Host "PASS $($test.FullName)";return}
    }while([DateTime]::UtcNow -lt $until)
    throw "Timed out. Logs: $($test.FullName)"
}finally{
    foreach($job in $jobs){if(!$job.proc.HasExited){$job.proc.Kill();$job.proc.WaitForExit()}}
    $expected=@($jobs|ForEach-Object {Join-Path $_.dir 'SubnauticaZero.exe'})+@(Join-Path $GameDirectory 'SubnauticaZero.exe')
    foreach($p in Get-CimInstance Win32_Process -Filter "Name='SubnauticaZero.exe'"){
        if($p.ExecutablePath -in $expected -and $p.CommandLine.Contains($tag) -and $p.CommandLine.Contains('-nographics')){Stop-Process -Id $p.ProcessId -Force}
    }
    Remove-Item Env:DIVELINK_QA_ROLE,Env:DIVELINK_QA_SIGNALS -ErrorAction SilentlyContinue
}
