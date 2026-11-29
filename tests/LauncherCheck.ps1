param([string]$Screenshot)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$path=(Resolve-Path "$PSScriptRoot/../build/Launcher.exe").Path
$assembly=[Reflection.Assembly]::LoadFrom($path)
$form=[Activator]::CreateInstance($assembly.GetType('Launcher'),[object[]]@($true))
try{
    $form.Icon=[Drawing.Icon]::ExtractAssociatedIcon($path)
    $form.ShowInTaskbar=$false
    $form.StartPosition='Manual'
    $form.Location=[Drawing.Point]::new(-20000,-20000)
    $form.Show()
    $byCaption=@{}
    foreach($control in $form.Controls){$byCaption[$control.Text]=$control}
    if(!$byCaption['Проверить обновления'].Enabled -or !$byCaption['Проверить обновления'].Visible -or !$byCaption['GitHub проекта'].Visible -or !$byCaption['Запустить игру'].Visible -or $byCaption['Обновить сейчас'].Visible -or $byCaption['Обновить самому'].Visible){throw 'Unexpected launch screen'}
    if(@($form.Controls | Where-Object {$_ -is [Windows.Forms.TextBox]}).Count -ne 1){throw 'Unexpected session field in launcher'}
    $repo='Dan1l0s/subnautica_below_zero_coop'
    $asset=@{name='DiveLink-Setup-99.1.exe';size=1;digest='sha256:'+('0'*64);browser_download_url="https://github.com/$repo/releases/download/v99.1/DiveLink-Setup-99.1.exe"}
    $json=@{tag_name='v99.1';assets=@($asset)} | ConvertTo-Json -Depth 3
    $update=$assembly.GetType('ReleaseUpdate').GetMethod('Select',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,[object[]]@($json.PSObject.BaseObject,$repo))
    $form.GetType().GetMethod('ShowUpdate',[Reflection.BindingFlags]'NonPublic,Instance').Invoke($form,[object[]]@($update.PSObject.BaseObject))
    if(!$byCaption['Обновить сейчас'].Visible -or !$byCaption['Обновить самому'].Visible){throw 'Missing update choices'}
    if($Screenshot){
        $image=[Drawing.Bitmap]::new($form.Width,$form.Height)
        try{$form.DrawToBitmap($image,[Drawing.Rectangle]::new(0,0,$form.Width,$form.Height));$image.Save($Screenshot)}finally{$image.Dispose()}
    }
    'PASS launch screen, GitHub link and both update choices'
}finally{$form.Dispose()}
