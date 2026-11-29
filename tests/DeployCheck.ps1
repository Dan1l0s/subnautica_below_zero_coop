param([string]$Launcher="$PSScriptRoot/../build/Launcher.exe")
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path $Launcher))
$deploy=$assembly.GetType('Files').GetMethod('Deploy',[Reflection.BindingFlags]'NonPublic,Static')
$root=Join-Path (Split-Path (Resolve-Path $Launcher)) ('deploy-check-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
[IO.File]::WriteAllBytes((Join-Path $root 'SubnauticaZero.exe'),[byte[]]@())
$deploy.Invoke($null,[object[]]@($root.PSObject.BaseObject))
$utf8=[Text.UTF8Encoding]::new($false,$true)
foreach($name in 'BepInEx-LICENSE.txt','DiveLink-LICENSE.txt'){
    $license=Join-Path $root $name
    $text=[IO.File]::ReadAllText($license,$utf8).Replace("`r`n","`n")
    foreach($separator in "`n","`r`n"){
        $expected=$text.Replace("`n",$separator)
        [IO.File]::WriteAllText($license,$expected,$utf8)
        $deploy.Invoke($null,[object[]]@($root.PSObject.BaseObject))
        if([IO.File]::ReadAllText($license,$utf8) -cne $expected){throw "Replaced $name"}
    }
    [IO.File]::AppendAllText($license,'changed',$utf8)
    $blocked=$false
    try{$deploy.Invoke($null,[object[]]@($root.PSObject.BaseObject))}catch{
        $cause=$_.Exception.GetBaseException()
        if($cause -isnot [IO.IOException] -or !$cause.Message.Contains($name)){throw}
        $blocked=$true
    }
    if(!$blocked){throw "Unexpected replacement of edited $name"}
    [IO.File]::WriteAllText($license,$text,$utf8)
}
'PASS existing LF and CRLF license files and conflicting text'
