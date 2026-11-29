using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace BelowZeroDive
{
    internal static class GuestInstall
    {
        internal static string Account(){
            object value=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess","ActiveUser",null);
            if(!(value is int)||(int)value==0)throw new IOException("Для восстановления нужен вход друга в Steam.");
            using(var sha=SHA256.Create()){
                var bytes=sha.ComputeHash(Encoding.ASCII.GetBytes("DiveLink.Steam."+unchecked((uint)(int)value).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                return BitConverter.ToString(bytes,0,16).Replace("-","").ToLowerInvariant();
            }
        }
        internal static string Restore(byte[] bytes,string saves,string config,string destination=null){
            string original=GuestSave.Read(bytes,null);
            string slot=destination??original;
            Directory.CreateDirectory(saves);Directory.CreateDirectory(config);
            var target=Path.Combine(saves,slot);
            if(Directory.Exists(target))throw new IOException("Кооперативный слот уже существует: "+slot);
            var staging=Path.Combine(saves,Path.GetRandomFileName());
            Directory.CreateDirectory(staging);
            try{
                GuestSave.Read(bytes,staging);
                var side=Path.Combine(staging,"mod");
                var rebind=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(slot!=original){
                    foreach(string folder in Directory.GetDirectories(side,original+"*")){
                        string name=Path.GetFileName(folder);
                        if(name==original || name.StartsWith(original+"-",StringComparison.Ordinal))
                            Directory.Move(folder,Path.Combine(side,slot+name.Substring(original.Length)));
                    }
                    string delivery=Path.Combine(side,"delivery-slots");
                    if(Directory.Exists(delivery))foreach(string receipt in Directory.GetFiles(delivery,"*.id",SearchOption.AllDirectories)){
                        var old=File.ReadAllText(receipt);
                        if(old!=original && !old.StartsWith(original+"-",StringComparison.Ordinal))continue;
                        File.WriteAllText(receipt,slot+old.Substring(original.Length));
                        string dest=Path.Combine(config,receipt.Substring(side.Length+1));
                        if(File.Exists(dest) && File.ReadAllText(dest)==old)rebind.Add(dest);
                    }
                }
                foreach(var file in Directory.GetFiles(side,"*",SearchOption.AllDirectories)){
                    string dest=Path.Combine(config,file.Substring(side.Length+1));
                    for(var p=new DirectoryInfo(Path.GetDirectoryName(dest));p!=null;p=p.Parent)
                        if(p.Exists && (p.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked restore destination.");
                    if(File.Exists(dest) && ((File.GetAttributes(dest)&FileAttributes.ReparsePoint)!=0 || !rebind.Contains(dest) && !File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(file))))
                        throw new IOException("Локальный профиль отличается от копии хоста.");
                }
                foreach(var file in Directory.GetFiles(side,"*",SearchOption.AllDirectories)){
                    string dest=Path.Combine(config,file.Substring(side.Length+1));
                    if(File.Exists(dest) && !rebind.Contains(dest))continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    var tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{File.Copy(file,tmp);if(rebind.Contains(dest))File.Replace(tmp,dest,null);else File.Move(tmp,dest);}finally{if(File.Exists(tmp))File.Delete(tmp);}
                }
                var bag=Path.Combine(config,slot,"resume-bag");
                if(File.Exists(bag))File.WriteAllText(Path.Combine(config,slot,"resume-token"),Guid.NewGuid().ToString("N"));
                Directory.Move(Path.Combine(staging,"native"),target);
                return slot;
            }finally{Directory.Delete(staging,true);}
        }
        static void CheckTree(string path){
            if(!Directory.Exists(path))return;
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked save directory.");
            foreach(var child in Directory.GetFileSystemEntries(path)){
                if((File.GetAttributes(child)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked save content.");
                if(Directory.Exists(child))CheckTree(child);
            }
        }
        static bool OtherWorld(string path,long start){
            if(!Directory.Exists(path))return File.Exists(path);
            CheckTree(path);
            string info=Path.Combine(path,"gameinfo.json");
            if(!File.Exists(info))return true;
            try{return GuestSave.TimeFromJson(File.ReadAllText(info),"startTicks")!=start;}
            catch(InvalidDataException){return true;}
        }
        internal static string Resume(byte[] bytes,string saves,string config){
            string slot=GuestSave.Read(bytes,null);
            Directory.CreateDirectory(saves);Directory.CreateDirectory(config);
            var archive=Path.Combine(Directory.GetParent(Path.GetFullPath(saves)).FullName,"DiveLinkGuestBackups");
            Directory.CreateDirectory(archive);
            string target=Path.Combine(saves,slot),previous=Path.Combine(archive,slot);
            using(var guard=new FileStream(Path.Combine(saves,".divelink.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                long start=GuestSave.NativeTime(bytes,"startTicks");
                string map=Path.Combine(archive,"guest-"+start+".slot");
                if(File.Exists(map)){
                    string mapped=File.ReadAllText(map);
                    if(!System.Text.RegularExpressions.Regex.IsMatch(mapped,@"\Aslot[0-9]{4,8}\z"))throw new InvalidDataException("Invalid local slot map.");
                    slot=mapped;
                }
                if(OtherWorld(Path.Combine(saves,slot),start) || (!Directory.Exists(Path.Combine(saves,slot)) && OtherWorld(Path.Combine(archive,slot),start))){
                    for(int i=0;;i++){
                        slot="slot"+i.ToString("D4",System.Globalization.CultureInfo.InvariantCulture);
                        if(!Directory.Exists(Path.Combine(saves,slot)) && !File.Exists(Path.Combine(saves,slot)) &&
                            !Directory.Exists(Path.Combine(archive,slot)) && !Directory.Exists(Path.Combine(config,slot)))break;
                    }
                    var tmp=map+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{File.WriteAllText(tmp,slot);if(File.Exists(map))File.Replace(tmp,map,null);else File.Move(tmp,map);}
                    finally{if(File.Exists(tmp))File.Delete(tmp);}
                }
                target=Path.Combine(saves,slot);previous=Path.Combine(archive,slot);
                CheckTree(target);CheckTree(previous);
                if(!Directory.Exists(target) && Directory.Exists(previous))Directory.Move(previous,target);
                if(!Directory.Exists(target))return Restore(bytes,saves,config,slot);
                var staging=Path.Combine(saves,Path.GetRandomFileName());
                try{
                    string upstream=Path.Combine(staging,"s"),side=Path.Combine(staging,"c");
                    Restore(bytes,upstream,side,slot);
                    string localId=Path.Combine(config,"diver.id");
                    string localInfo=Path.Combine(target,"gameinfo.json");
                    if(!File.Exists(localInfo)||
                        File.Exists(localId) && File.ReadAllText(localId)!=File.ReadAllText(Path.Combine(side,"diver.id"))||
                        GuestSave.TimeFromJson(File.ReadAllText(localInfo),"startTicks")!=GuestSave.NativeTime(bytes,"startTicks"))
                        throw new IOException("Место гостевого слота занято другим миром или профилем.");
                    foreach(var file in Directory.GetFiles(side,"*",SearchOption.AllDirectories)){
                        string dest=Path.Combine(config,file.Substring(side.Length+1));
                        for(var parent=new DirectoryInfo(Path.GetDirectoryName(dest));parent!=null;parent=parent.Parent)
                            if(parent.Exists && (parent.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked cache directory.");
                        if(File.Exists(dest) && (File.GetAttributes(dest)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked cache file.");
                        if(File.Exists(dest)&&File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(file)))continue;
                        if(File.Exists(dest) && !(dest.EndsWith("resume-token")||dest.EndsWith("resume-bag")||dest.EndsWith("arrival")||dest.EndsWith("berth")||dest.EndsWith(".pose")||dest.EndsWith("guest.tech")))
                            throw new IOException("Квитанция сохранения отличается от записи хоста.");
                    }
                    foreach(var file in Directory.GetFiles(side,"*",SearchOption.AllDirectories)){
                        string dest=Path.Combine(config,file.Substring(side.Length+1));
                        if(File.Exists(dest)&&File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(file)))continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        var tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                        try{File.Copy(file,tmp);if(File.Exists(dest))File.Replace(tmp,dest,null);else File.Move(tmp,dest);}
                        finally{if(File.Exists(tmp))File.Delete(tmp);}
                    }
                    // Keep the replaced native slot available until the next completed preflight.
                    if(Directory.Exists(previous)){
                        if(!File.Exists(Path.Combine(previous,".divelink-cache")))throw new IOException("Папка резервного слота занята.");
                        Directory.Delete(previous,true);
                    }
                    Directory.Move(target,previous);
                    try{
                        File.WriteAllText(Path.Combine(previous,".divelink-cache"),slot);
                        Directory.Move(Path.Combine(upstream,slot),target);
                    }catch{if(!Directory.Exists(target))Directory.Move(previous,target);throw;}
                    return slot;
                }finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
            }
        }
    }
}
