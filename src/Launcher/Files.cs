using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Reflection;

internal static class Files
{
    internal static string Home { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DiveLinkBZ"); } }
    internal static void WriteAtomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(tmp,bytes);
            if(File.Exists(path)) File.Replace(tmp,path,null); else File.Move(tmp,path);
        }
        finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static string Hash(byte[] b){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(b)).Replace("-","");}
    static bool SameLicenseText(byte[] left,byte[] right)
    {
        int i=0,j=0;
        while(i<left.Length && j<right.Length){
            if(left[i]==13 && i+1<left.Length && left[i+1]==10)i++;
            if(right[j]==13 && j+1<right.Length && right[j+1]==10)j++;
            if(left[i++]!=right[j++])return false;
        }
        return i==left.Length && j==right.Length;
    }
    internal static void Deploy(string game)
    {
        if(!File.Exists(Path.Combine(game,"SubnauticaZero.exe")))throw new IOException("Выберите папку с SubnauticaZero.exe.");
        var changes=new Dictionary<string,byte[]>();
        var originals=new Dictionary<string,byte[]>();
        string receipt=Path.Combine(game,"BepInEx","config","DiveLink-installed.sha256");
        string prior=File.Exists(receipt)?File.ReadAllText(receipt).Trim():"";
        string installed=null;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("payload"))
        using(var zip=new ZipArchive(stream))
        foreach(var entry in zip.Entries)
        {
            if(entry.Name.Length==0)continue;
            string root=Path.GetFullPath(game).TrimEnd('\\')+"\\";
            string path=Path.GetFullPath(Path.Combine(root,entry.FullName));
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            using(var data=new MemoryStream())
            {
                using(var src=entry.Open())src.CopyTo(data);
                byte[] next=data.ToArray(),old=File.Exists(path)?File.ReadAllBytes(path):null;
                bool plugin=entry.FullName.Replace('\\','/')=="BepInEx/plugins/DiveLink.dll";
                if(plugin)installed=Hash(next);
                if(old!=null)
                {
                    string digest=Hash(old);
                    if(digest==Hash(next))continue;
                    if((entry.FullName=="BepInEx-LICENSE.txt" || entry.FullName=="DiveLink-LICENSE.txt") &&
                        SameLicenseText(old,next))continue;
                    if(!(plugin && (digest==prior || digest=="FD37E966937869C3E9A57534E2707FE46B154B3BC5D2AF792EF9E44E00DDA800" || digest=="3902E31D8ECD7B4EF4784422765F6F0C93B6642D76BB51E0881F2782E7DF9B72" || digest=="969333E38E250DFD59FF45C61F2950F9B061F831E2349F0DC5110A7001E0A086" || digest=="3BFA1F94C318316D57D2CD706908832F149718B83E756CA589E03F33DEA68399" || digest=="2273AE84AAFBFA4EA9BB3A917CC6F366E665AF33048EB2335F076FAEF4FFCF25" || digest=="79B1C7E49093FCD9DA1B1C0519FC5216A60F381F30F9B06D7DD641357B77631B" || digest=="4B4291EFF1A84DAF4A20122BD8DC6FB377FBA9418CEAC52371CB15B1FFA40E2A" || digest=="A66EDB955670C80BD40C3145B1635666718F45519A5016034B0BD31A9413C05D" || digest=="1401465FEDE04668EFA3D547D705783A3BC7C0E5C59D204FA071CECF00F2C4A9" || digest=="CD1665BE3E8A33C287805E81F7AD212E48685F0EF25C3CCA7254F2D28DE00504" || digest=="FB9EA31AC8D6BCC5A02B191A06B3DDB92594F9B6AE5A214ACB99944B5FD3F094" || digest=="D99DACF3C2598F1652B5FE58390A977A3D59B85B59A7425226A7A5148D8C6D12" || digest=="2E6A25237123DA3D918F0C6710BF719951ABF20A77C15796601F5B05E66461AF" || digest=="A272B89446429520D55944CBA108CAB3E2871F1397C123AC1DCBAE9C09A163B4" || digest=="3AE6854DE1DD3F16C277EBA3BFD5F9DFFC091A0D4B214AF3006B116C6DD8C9B3" || digest=="B5A37377B04CF3D7F60041F79DFB15B50A8B531A563790854BA075713A9BDAF5" || digest=="51B5D44B4C4A7B926CA0E25247869F0140B8919FE0F9E2CA3478F9422220ED31" || digest=="1F73E2A00777173E31A45FDE37E375C6AEF824972D1052F304A1409A2F65D083" || digest=="57E13EAFB60B64F7E3474A8B356801F5FD486EFC08E57A33812D491BAD8E3368" || digest=="F9B24A9D5B4C639B366F340DCD659FCBD3497E284B545A5BA9A995C2751CCCF1" || digest=="5F732058B14922C2804C9C14E90E95401BB92EB36F954FC640187458CC091079" || digest=="062812A6C4DFE9796FCB653011AAABD870CFF291039A1439DEC96953CD72C921" || digest=="5212089C79DE4848211ED6639629C8B958F39883E4F3012B4A6CE41438EA4A06" || digest=="F73672869EB41C9206A9FEA2BD945CA2DA162AC1FA03775E295C2327299E7323" || digest=="E868F6792241CE16AEACE5246CB7D42D54C690B458F7176720D040B77DA6B95D")))
                        throw new IOException("В папке уже есть другая версия файла "+entry.FullName+". Установка остановлена до записи.");
                }
                changes[path]=next;originals[path]=old;
            }
        }
        var done=new Stack<string>();
        try{foreach(var pair in changes){WriteAtomic(pair.Key,pair.Value);done.Push(pair.Key);}
            if(installed!=null && prior!=installed)WriteAtomic(receipt,System.Text.Encoding.ASCII.GetBytes(installed));}
        catch{while(done.Count>0){string path=done.Pop();if(originals[path]==null)File.Delete(path);else WriteAtomic(path,originals[path]);}throw;}
    }
}
