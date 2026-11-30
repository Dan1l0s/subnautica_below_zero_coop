param([Parameter(Mandatory)][string]$GameDirectory,[switch]$Pair,[switch]$Soak,[switch]$FurnitureAudit,[switch]$BayAudit,[switch]$FleetBuilds,[switch]$OtherVehicles,[switch]$LanMenu,[switch]$DrillTransfer,[switch]$VehicleFittings,[switch]$Recovery,[switch]$BaseRecovery,[switch]$CleanGuest,[switch]$CleanTrain,[string]$SeedWorld,[string]$SeedPlugin,[switch]$SeedAfterRemoval,[ipaddress]$ConnectAddress='127.0.0.1',[ValidateRange(1,65535)][int]$ListenPort,[switch]$Expedition,[switch]$Catalog,[switch]$ExistingBuild,[switch]$LinkNoise,[switch]$ManualPlay,[switch]$Visible,[switch]$Rendering,[switch]$Record,[switch]$Campaign,[switch]$PartnerFilm,[switch]$Coast,[switch]$Handling,[switch]$Chair,[switch]$CabinTrip,[switch]$Fruit,[switch]$GroundItems,[switch]$QuartzDrop,[switch]$School,[switch]$SharedLoot,[switch]$Bed,[switch]$Respawn,[switch]$Transfer,[switch]$Architect,[switch]$Research,[switch]$Journey,[switch]$Landing,[switch]$Trail,[switch]$Spires,[switch]$WormHit,[switch]$WormPair,[switch]$Tower,[switch]$LateTower,[switch]$Frozen,[switch]$Gate,[switch]$Credits,[switch]$Caches,[switch]$Traverse,[switch]$Predator,[switch]$Sanctuary,[switch]$Outcrop,[int]$TimeoutSeconds=150)
$ErrorActionPreference='Stop'
if($Campaign){$Pair=$true;$Landing=$true;$Transfer=$true;$Credits=$true;if(!$PSBoundParameters.ContainsKey('TimeoutSeconds')){$TimeoutSeconds=1800}}
if($ManualPlay){$Pair=$true;$Visible=$true}
if($PartnerFilm){$Pair=$true;$Record=$true}
if($LateTower){$Tower=$true}
if($WormHit){$WormPair=$true}
if($WormPair){$Spires=$true}
if($Credits){$Gate=$true;if(!$PSBoundParameters.ContainsKey('TimeoutSeconds') -and !$Campaign){$TimeoutSeconds=1000}}
# Native animation events and skinned meshes need a graphics device on the silent test desktop.
if($Soak -or $Frozen -or $Campaign -or $Credits -or $WormPair){$Rendering=$true}
if($QuartzDrop -or $School -or $SharedLoot){$Pair=$true}
if($CabinTrip){$Pair=$true}
if($Chair){$Handling=$true}
if($Coast -or $Handling -or $Caches -or $Gate -or $Frozen -or $Tower -or $Spires -or $FurnitureAudit -or $BayAudit -or $FleetBuilds){$Pair=$true}
if($Soak){$Pair=$true;$Landing=$true;if(!$PSBoundParameters.ContainsKey('TimeoutSeconds')){$TimeoutSeconds=1200}}
if($Transfer){$Architect=$true}
if($Record -or $Fruit -or $GroundItems -or $Bed -or $Respawn -or $Architect -or $Research -or $Journey -or $Landing -or $Trail -or $Traverse -or $Predator -or $Sanctuary -or $Outcrop){$Pair=$true}
if($SeedWorld){$Pair=$true;$SeedWorld=(Resolve-Path -LiteralPath $SeedWorld).Path}
if($LanMenu){$Pair=$true;$Recovery=$true}
if($DrillTransfer){$OtherVehicles=$true;$Recovery=$true}
if($VehicleFittings){$Pair=$true}
if($CleanGuest){$BaseRecovery=$true}
if($CleanTrain){$Recovery=$true}
if($BaseRecovery){$Recovery=$true}
if($OtherVehicles -or $Recovery -or $Expedition -or $LinkNoise){$Pair=$true}
$repo=Split-Path $PSScriptRoot -Parent
if(!$ExistingBuild){& "$repo/build.ps1" -GameDirectory $GameDirectory -CompileTests}
$tag='DiveQA-'+[guid]::NewGuid().ToString('N').Substring(0,12)
$qaRoot=if($env:DIVELINK_QA_WORKDIR){$env:DIVELINK_QA_WORKDIR}else{"$repo/build"}
$test=New-Item -Type Directory -Path (Join-Path $qaRoot $tag)
$compiled=New-Item -Type Directory -Path "$test/compiled"
Copy-Item "$repo/build/payload" $compiled -Recurse
foreach($name in 'PairQA.dll','GameQA.dll','SilentAudio.dll','Launcher.exe'){Copy-Item "$repo/build/$name" $compiled}
$roles=if($Pair){@('host','guest')}else{@('single')}
$jobs=@()
if($Visible){
    Add-Type -AssemblyName System.Windows.Forms
    if(!('DiveQaWindow' -as [type])){
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class DiveQaWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect{public int left,top,right,bottom;}
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr window,int x,int y,int width,int height,bool repaint);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern bool SetWindowText(IntPtr window,string title);
}
"@
    }
    [void][DiveQaWindow]::SetThreadDpiAwarenessContext([IntPtr](-4))
    $area=[Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $tile=[int]($area.Width/$roles.Count)
    $width=$tile-30
    $height=[Math]::Min($area.Height-90,[int]($width*0.57))
    $env:DIVELINK_QA_WIDTH="$width";$env:DIVELINK_QA_HEIGHT="$height"
}
function Set-TestWindow($job){
    if(!$Visible){return}
    $job.proc.Refresh()
    $handle=$job.proc.MainWindowHandle
    if($handle -eq 0){return}
    $x=$area.Left+10
    if($job.role -eq 'guest'){$x+=$tile}
    $rect=New-Object DiveQaWindow+Rect
    if([DiveQaWindow]::GetWindowRect($handle,[ref]$rect) -and
       ($rect.left -ne $x -or $rect.top -ne $area.Top+20 -or $rect.right-$rect.left -gt $tile-8)){
        [void][DiveQaWindow]::MoveWindow($handle,$x,($area.Top+20),($tile-20),($height+38),$true)
    }
}
$leaseName=if($env:DIVELINK_QA_LEASE){$env:DIVELINK_QA_LEASE}else{"Local\DiveLinkBelowZeroQaClients"}
$pairLease=[Threading.Mutex]::new($false,$leaseName)
try{
    try{[void]$pairLease.WaitOne()}catch [Threading.AbandonedMutexException]{}
    # Avoid the system ephemeral range used by Steam while the host is booting.
    for($attempt=0;$attempt -lt 20;$attempt++){
        $candidate=if($ListenPort){$ListenPort}else{Get-Random -Minimum 16000 -Maximum 28000}
        try{$probe=[Net.Sockets.UdpClient]::new($candidate);$probe.Dispose();break}
        catch [Net.Sockets.SocketException]{if($ListenPort -or $attempt -eq 19){throw}}
    }
    $env:DIVELINK_QA_PORT=[string]$candidate
    if($SeedWorld){$env:DIVELINK_QA_SAVED_BUILD="1";$env:DIVELINK_QA_RECOVERY="saved-build"}
    if($SeedAfterRemoval){
        $env:DIVELINK_QA_BASE="1";$env:DIVELINK_QA_RECOVERY="after-removal"
        Remove-Item Env:DIVELINK_QA_SAVED_BUILD -ErrorAction SilentlyContinue
        foreach($marker in Get-ChildItem -LiteralPath $SeedWorld -File | Where-Object { $_.Name -in @("guest-locker-id","habitat-id") -or $_.Name -like "refund-*" }){
            Copy-Item -LiteralPath $marker.FullName -Destination $test.FullName
        }
    }
    if($Campaign){$env:DIVELINK_QA_CAMPAIGN="1"}
    if($PartnerFilm){$env:DIVELINK_QA_PARTNER_FILM="1"}
    if($WormHit){$env:DIVELINK_QA_WORM_HIT="1"}
    if($WormPair){$env:DIVELINK_QA_WORM_PAIR="1"}
    if($Credits){$env:DIVELINK_QA_CREDITS="1"}
    if($QuartzDrop -or $School -or $SharedLoot){$Pair=$true}
if($CabinTrip){$Pair=$true}
if($Chair){$env:DIVELINK_QA_CHAIR="1"}
    if($Coast){$env:DIVELINK_QA_COAST="1"}
    if($Handling){$env:DIVELINK_QA_HANDLING="1"}
    if($Caches){$env:DIVELINK_QA_CACHES="1"}
    if($Gate){$env:DIVELINK_QA_GATE="1"}
    if($Frozen){$env:DIVELINK_QA_FROZEN="1"}
    if($Tower){$env:DIVELINK_QA_TOWER="1"}
    if($LateTower){$env:DIVELINK_QA_LATE_TOWER="1"}
    if($Spires){$env:DIVELINK_QA_SPIRES="1"}
    if($FleetBuilds){$env:DIVELINK_QA_FLEET_BUILDS='1'}
    if($BayAudit){$env:DIVELINK_QA_BAY='1'}
    if($FurnitureAudit){$env:DIVELINK_QA_FURNITURE='1'}
    if($Soak){$env:DIVELINK_QA_SOAK='1'}
    if($Record){$env:DIVELINK_QA_RECORD="1";$env:DIVELINK_QA_WIDTH="800";$env:DIVELINK_QA_HEIGHT="450"}
    if($Fruit){$env:DIVELINK_QA_FRUIT="1"}
    if($CabinTrip){$env:DIVELINK_QA_CABIN_TRIP="1"}
    if($QuartzDrop){$env:DIVELINK_QA_QUARTZ_DROP="1"}
    if($School){$env:DIVELINK_QA_SCHOOL="1"}
    if($SharedLoot){$env:DIVELINK_QA_SHARED_LOOT="1"}
    if($GroundItems){$env:DIVELINK_QA_GROUND="1"}
    if($Bed){$env:DIVELINK_QA_BED="1"}
    if($Respawn){$env:DIVELINK_QA_RESPAWN="1"}
    if($Transfer){$env:DIVELINK_QA_TRANSFER="1"}
    if($Architect){$env:DIVELINK_QA_ARCHITECT="1"}
    if($Research){$env:DIVELINK_QA_RESEARCH="1"}
    if($Outcrop){$env:DIVELINK_QA_OUTCROP="1"}
    if($Sanctuary){$env:DIVELINK_QA_SANCTUARY="1"}
    if($Predator){$env:DIVELINK_QA_PREDATOR="1"}
    if($Traverse){$env:DIVELINK_QA_TRAVERSE="1"}
    if($Trail){$env:DIVELINK_QA_TRAIL="1"}
    if($Landing){$env:DIVELINK_QA_LANDING="1"}
    if($Journey){$env:DIVELINK_QA_JOURNEY="1"}
    if($BaseRecovery){$env:DIVELINK_QA_BASE="1"}
    if($LanMenu){$env:DIVELINK_QA_LAN_MENU='1'}
    if($DrillTransfer){$env:DIVELINK_QA_DRILL_SLOT='1'}
    if($VehicleFittings){$env:DIVELINK_QA_FITTINGS='1'}
    if($CleanGuest -or $CleanTrain){$env:DIVELINK_QA_CLEAN_GUEST="1"}
    if($Recovery){$env:DIVELINK_QA_RECOVERY="new"}
    if($LinkNoise){$env:DIVELINK_QA_NOISE="1"}
    if($Catalog){$env:DIVELINK_QA_CATALOG="1"}
    if($Expedition){$env:DIVELINK_QA_EXPEDITION="1"}
    $env:DIVELINK_QA_VEHICLES=if($OtherVehicles){'1'}else{'0'}
    $env:SteamAppId='848450';$env:SteamGameId='848450';$env:DIVELINK_QA_SIGNALS=$test.FullName
    $desktop=$null
    if(!$Visible -and ($Rendering -or $Record)){
        if(!('QaDesktop' -as [type])){Add-Type -Path "$PSScriptRoot/QaDesktop.cs"}
        $desktop=[QaDesktop]::new($tag)
    }
    if($ManualPlay){$env:DIVELINK_MANUAL_PLAY="1"}
    $sessionCode=[guid]::NewGuid().ToString('N').Substring(0,16)
    foreach($role in $roles){
        if($role -eq 'guest'){
            $startLimit=[DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
            while(!(Test-Path (Join-Path $test $(if($LateTower){"host-tower-verified"}elseif($Landing -or $Sanctuary -or $Soak){"host-menu"}else{"host-ready"})))){
                if((Test-Path (Join-Path $test "host-failed")) -or $jobs[0].proc.HasExited -or [DateTime]::UtcNow -ge $startLimit){throw "Host failed to load: $test"}
                Set-TestWindow $jobs[0]
                Start-Sleep -Milliseconds 500
            }
        }
        $env:DIVELINK_QA_ROLE=$role
        $dir=(New-Item -Type Directory -Path (Join-Path $test $role)).FullName
        foreach($n in 'MonoBleedingEdge','SubnauticaZero_Data'){New-Item -Type Junction -Path "$dir/$n" -Target (Join-Path $GameDirectory $n)|Out-Null}
        foreach($f in Get-ChildItem $GameDirectory -File|Where-Object Extension -in '.dll','.exe'){Copy-Item -LiteralPath $f.FullName -Destination $dir}
        Copy-Item "$compiled/payload/*" $dir -Recurse -Force
        New-Item -Type Directory -Force "$dir/SNAppData/SavedGames","$dir/BepInEx/config"|Out-Null
        New-Item -Type Directory -Force "$dir/BepInEx/patchers"|Out-Null
        Copy-Item "$compiled/SilentAudio.dll" "$dir/BepInEx/patchers/"
        if($SeedPlugin){Copy-Item -LiteralPath $SeedPlugin -Destination "$dir/BepInEx/plugins/DiveLink.dll" -Force}
        if($SeedWorld){
            Copy-Item -LiteralPath "$SeedWorld/$role/saves" -Destination "$dir/saves" -Recurse
            Copy-Item -LiteralPath "$SeedWorld/$role/BepInEx/config/DiveLink" -Destination "$dir/BepInEx/config/DiveLink" -Recurse
        }
        if($Pair){
            Copy-Item "$compiled/PairQA.dll" "$dir/BepInEx/plugins/"
            $mode=if($role -eq 'host'){'host'}else{'join'}
            if(!$LanMenu){[IO.File]::WriteAllLines("$dir/BepInEx/config/DiveLinkLaunch.txt",@($mode,$ConnectAddress.ToString(),$sessionCode))}
        }else{Copy-Item "$compiled/GameQA.dll" "$dir/BepInEx/plugins/"}
        $display=if($Record -or $Rendering){"-screen-fullscreen 0 -screen-width 800 -screen-height 450"}elseif($Visible){"-screen-fullscreen 0 -screen-width $width -screen-height $height"}else{"-batchmode -nographics -noaudio"}
        $style=if($Visible){'Normal'}else{'Hidden'}
        if($desktop){$proc=$desktop.Start($dir,"$display -job-worker-count 4 -logFile $tag.log")}else{
        $proc=Start-Process "$dir/SubnauticaZero.exe" -ArgumentList "$display -job-worker-count 4 -logFile $tag.log" -WorkingDirectory $dir -WindowStyle $style -PassThru
        }
        $jobs+=@{proc=$proc;dir=$dir;role=$role}
        if(!$Visible -and !$proc.HasExited){$proc.PriorityClass=[Diagnostics.ProcessPriorityClass]::BelowNormal}
        if($Visible){
            $limit=[DateTime]::UtcNow.AddSeconds(20)
            do{$proc.Refresh();if($proc.MainWindowHandle -ne 0){break};Start-Sleep -Milliseconds 200}while(!$proc.HasExited -and [DateTime]::UtcNow -lt $limit)
            if($proc.MainWindowHandle -ne 0){
                Set-TestWindow $jobs[-1]
                [void][DiveQaWindow]::SetWindowText($proc.MainWindowHandle,"Dive Link - $role")
            }
        }
    }
    $until=[DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do{
        Start-Sleep -Milliseconds 600
        $done=0
        foreach($job in $jobs){
            Set-TestWindow $job
            $failure=Join-Path $test.FullName "$($job.role)-failed"
            if(Test-Path $failure){throw (Get-Content -LiteralPath $failure -Raw)}
            $log="$($job.dir)/BepInEx/LogOutput.log"
            $match=if($SeedAfterRemoval){"$($job.role)-removal-persisted"}elseif($Pair){"$($job.role)-pass"}else{"QA_DONE_$($job.proc.Id)"}
            if(($Pair -and (Test-Path (Join-Path $test $match))) -or (!$Pair -and (Test-Path $log) -and (Select-String -LiteralPath $log -SimpleMatch -Pattern $match -Quiet))){$done++}
            elseif($job.proc.HasExited){throw "Test client exited: $($job.role)"}
        }
        if($done -eq $jobs.Count){
            if($ManualPlay){
                foreach($job in $jobs){Set-TestWindow $job;Write-Host "$($job.role) PID $($job.proc.Id)"}
                $jobs=@()
                Write-Host "Manual session ready in $($test.FullName)"
                return
            }
            if($QuartzDrop){
                & python "$PSScriptRoot/Measure-QuartzDrop.py" $test.FullName
                if($LASTEXITCODE -ne 0){throw "Quartz flight check failed: $($test.FullName)"}
            }
            if($School){
                & python "$PSScriptRoot/Measure-School.py" $test.FullName
                if($LASTEXITCODE -ne 0){throw "School position check failed: $($test.FullName)"}
            }
            if($Recovery){& "$PSScriptRoot/Restart-Clients.ps1" -TestDir $test.FullName -Jobs $jobs -Code $sessionCode -Tag $tag -Timeout $TimeoutSeconds};Write-Host "PASS $($test.FullName)";return}
    }while([DateTime]::UtcNow -lt $until)
    throw "Timed out. Logs: $($test.FullName)"
}finally{
    foreach($job in $jobs){if(!$job.proc.HasExited){$job.proc.Kill();$job.proc.WaitForExit()}}
    if($desktop){$desktop.Dispose()}
    $expected=@($jobs|ForEach-Object {Join-Path $_.dir 'SubnauticaZero.exe'})+@(Join-Path $GameDirectory 'SubnauticaZero.exe')
    foreach($p in Get-CimInstance Win32_Process -Filter "Name='SubnauticaZero.exe'"){
        if($p.ExecutablePath -in $expected -and $p.CommandLine.Contains($tag)){Stop-Process -Id $p.ProcessId -Force}
    }
    Remove-Item Env:DIVELINK_QA_LAN_MENU,Env:DIVELINK_QA_DRILL_SLOT,Env:DIVELINK_QA_FITTINGS,Env:DIVELINK_MANUAL_PLAY,Env:DIVELINK_QA_QUARTZ_DROP,Env:DIVELINK_QA_SCHOOL,Env:DIVELINK_QA_SHARED_LOOT,Env:DIVELINK_QA_CABIN_TRIP,Env:DIVELINK_QA_LATE_TOWER,Env:DIVELINK_QA_SAVED_BUILD,Env:DIVELINK_QA_CLEAN_GUEST,Env:DIVELINK_QA_CAMPAIGN,Env:DIVELINK_QA_WORM_HIT,Env:DIVELINK_QA_COAST,Env:DIVELINK_QA_CREDITS,Env:DIVELINK_QA_CHAIR,Env:DIVELINK_QA_HANDLING,Env:DIVELINK_QA_CACHES,Env:DIVELINK_QA_GATE,Env:DIVELINK_QA_PARTNER_FILM,Env:DIVELINK_QA_WORM_PAIR,Env:DIVELINK_QA_FROZEN,Env:DIVELINK_QA_TOWER,Env:DIVELINK_QA_SPIRES,Env:DIVELINK_QA_FLEET_BUILDS,Env:DIVELINK_QA_BAY,Env:DIVELINK_QA_FURNITURE,Env:DIVELINK_QA_SOAK,Env:DIVELINK_QA_FRUIT,Env:DIVELINK_QA_GROUND,Env:DIVELINK_QA_BED,Env:DIVELINK_QA_RESPAWN,Env:DIVELINK_QA_TRANSFER,Env:DIVELINK_QA_ARCHITECT,Env:DIVELINK_QA_RESEARCH,Env:DIVELINK_QA_PORT,Env:DIVELINK_QA_RECORD,Env:DIVELINK_QA_JOURNEY,Env:DIVELINK_QA_LANDING,Env:DIVELINK_QA_TRAIL,Env:DIVELINK_QA_TRAVERSE,Env:DIVELINK_QA_PREDATOR,Env:DIVELINK_QA_SANCTUARY,Env:DIVELINK_QA_OUTCROP,Env:DIVELINK_QA_ROLE,Env:DIVELINK_QA_SIGNALS,Env:DIVELINK_QA_WIDTH,Env:DIVELINK_QA_HEIGHT,Env:DIVELINK_QA_VEHICLES,Env:DIVELINK_QA_RECOVERY,Env:DIVELINK_QA_BASE,Env:DIVELINK_QA_EXPEDITION,Env:DIVELINK_QA_CATALOG,Env:DIVELINK_QA_NOISE -ErrorAction SilentlyContinue
    $pairLease.ReleaseMutex()
    $pairLease.Dispose()
}
