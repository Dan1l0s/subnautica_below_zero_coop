param([Parameter(Mandatory)][string]$GameDirectory,[Parameter(Mandatory)][string]$Report)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
[void][Reflection.Assembly]::LoadFrom((Resolve-Path "$root/build/payload/BepInEx/core/Mono.Cecil.dll"))
$game=[Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameDirectory 'SubnauticaZero_Data/Managed/Assembly-CSharp.dll'))
$plugin=[Mono.Cecil.AssemblyDefinition]::ReadAssembly((Resolve-Path "$root/build/payload/BepInEx/plugins/DiveLink.dll"))
try{
    $references=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach($ref in $plugin.MainModule.GetTypeReferences()){
        if($ref.Scope.Name -eq $game.Name.Name){[void]$references.Add($ref.FullName.Split('/')[0])}
    }
    $methods=@{}
    foreach($member in $plugin.MainModule.GetMemberReferences()){
        if($member -is [Mono.Cecil.MethodReference] -and $member.DeclaringType.Scope.Name -eq $game.Name.Name){
            $type=$member.DeclaringType.FullName.Split('/')[0]
            if(!$methods.ContainsKey($type)){$methods[$type]=[Collections.Generic.HashSet[string]]::new()}
            [void]$methods[$type].Add($member.FullName)
        }
    }
    $rows=foreach($type in $game.MainModule.Types){
        if($type.Name -eq '<Module>'){continue}
        [pscustomobject]@{
            GameType=$type.FullName
            DeclaredMethods=$type.Methods.Count
            DirectTypeReference=$references.Contains($type.FullName)
            DirectMethodReferences=if($methods.ContainsKey($type.FullName)){$methods[$type.FullName].Count}else{0}
        }
    }
    $rows|Sort-Object GameType|Export-Csv -LiteralPath $Report -Delimiter "`t" -NoTypeInformation -Encoding UTF8
    "Game types: $($rows.Count). Direct type references: $(@($rows|Where-Object DirectTypeReference).Count)."
}finally{$plugin.Dispose();$game.Dispose()}
