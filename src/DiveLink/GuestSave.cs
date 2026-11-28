using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BelowZeroDive
{
    // Disk format shared by the game and the pre-launch restore. Only game data can be installed.
    internal static class GuestSave
    {
        internal const int Limit = 256 * 1024 * 1024;
        const string Id = "[0-9a-fA-F]{32}";
        const string Slot = "slot[0-9]{4,8}";
        static readonly Regex Allowed = new Regex(@"\A(?:native/(?:gameinfo\.json|global-objects\.bin|scene-objects\.bin|screenshot\.jpg|screenshots/[A-Za-z0-9 _.-]{1,96}\.(?:jpg|png)|CellsCache/baked-batch-cells-[0-9-]+-grp[0-9]+\.zip)|mod/(?:diver\.id|delivery-slots/"+Id+"/"+Id+@"\.id|"+Slot+@"(?:-[0-9]+)?/(?:resume-bag|arrival|native-start\.id|build-v1/"+Id+@"/out/[0-9]{19}-"+Id+@"\.edit|offers-v1/"+Id+@"\.(?:done|offer)|voyage/"+Id+@"/(?:berth|"+Id+@"\.pose|builder/"+Id+@"\.uid)|expedition/"+Id+@"/guest\.tech)))\z");
        static void AddTree(string directory,string prefix,SortedDictionary<string,string> files){
            if(!Directory.Exists(directory))return;
            if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected linked save directory.");
            foreach(string path in Directory.GetFiles(directory)){
                string name=prefix+"/"+Path.GetFileName(path);
                if(Allowed.IsMatch(name) && !name.EndsWith("/arrival",StringComparison.Ordinal) && !name.EndsWith("/resume-bag",StringComparison.Ordinal)){
                    if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected linked save file.");
                    files.Add(name,path);
                }
            }
            foreach(string path in Directory.GetDirectories(directory))
                AddTree(path,prefix+"/"+Path.GetFileName(path),files);
        }
        internal static byte[] Capture(string saves,string slot,string data,string logical,string world){
            if(!Regex.IsMatch(slot,"\\A"+Slot+"\\z")||!Regex.IsMatch(logical,"\\A"+slot+"(?:-[0-9]+)?\\z")||!Regex.IsMatch(world,"\\A"+Id+"\\z"))throw new InvalidDataException("Invalid checkpoint binding.");
            var files=new SortedDictionary<string,string>(StringComparer.Ordinal);
            AddTree(Path.Combine(saves,slot),"native",files);
            var profile=File.ReadAllText(Path.Combine(data,"diver.id"));
            if(!Regex.IsMatch(profile,"\\A"+Id+"\\z"))throw new InvalidDataException("Invalid diver.");
            files.Add("mod/diver.id",Path.Combine(data,"diver.id"));
            string marker=Path.Combine(data,slot,"native-start.id");
            if(slot!=logical && File.Exists(marker))files.Add("mod/"+slot+"/native-start.id",marker);
            AddTree(Path.Combine(data,logical),"mod/"+logical,files);
            string receipt="delivery-slots/"+profile+"/"+world+".id";
            if(File.Exists(Path.Combine(data,receipt)))files.Add("mod/"+receipt,Path.Combine(data,receipt));
            var nativeFiles=files.Where(p=>p.Key.StartsWith("native/",StringComparison.Ordinal)).ToDictionary(p=>p.Value,p=>File.GetLastWriteTimeUtc(p.Value));
            using(var buffer=new MemoryStream())using(var w=new BinaryWriter(buffer)){
                w.Write(1);w.Write(slot);w.Write(files.Count);
                foreach(var pair in files){
                    using(var f=new FileStream(pair.Value,FileMode.Open,FileAccess.Read,FileShare.Read)){
                        if(f.Length>Limit-buffer.Length-1024)throw new InvalidDataException("Guest save too large.");
                        w.Write(pair.Key);w.Write((int)f.Length);f.CopyTo(buffer);
                    }
                }
                if(nativeFiles.Any(p=>File.GetLastWriteTimeUtc(p.Key)!=p.Value))throw new IOException("Native save changed during capture.");
                var result=buffer.ToArray();Read(result,null);return result;
            }
        }
        internal static long TimeFromJson(string json,string field){
            var match=Regex.Match(json,"\""+field+"\"\\s*:\\s*([0-9]+)");
            long ticks;if(match.Success && long.TryParse(match.Groups[1].Value,out ticks) && ticks>0)return ticks;
            throw new InvalidDataException("Native save has no timestamp.");
        }
        internal static long NativeTime(byte[] bytes,string field){
            using(var input=new MemoryStream(bytes))using(var r=new BinaryReader(input)){
                r.ReadInt32();r.ReadString();int count=r.ReadInt32();
                for(int i=0;i<count;i++){
                    string name=r.ReadString();int size=r.ReadInt32();
                    if(name=="native/gameinfo.json"){
                        if(size>1024*1024)throw new InvalidDataException();
                        return TimeFromJson(Encoding.UTF8.GetString(r.ReadBytes(size)),field);
                    }
                    input.Position+=size;
                }
            }
            throw new InvalidDataException("Native save has no timestamp.");
        }
        internal static byte[] WithGuestState(byte[] bytes,Func<string,string> arrival,Func<string,string> backpack){
            using(var input=new MemoryStream(bytes))using(var r=new BinaryReader(input)){
                int version=r.ReadInt32();string slot=r.ReadString();int count=r.ReadInt32();
                var entries=new List<ArraySegment<byte>>();string profile=null,oldBag=null;
                for(int i=0;i<count;i++){
                    int start=(int)input.Position;string name=r.ReadString();int size=r.ReadInt32();
                    if(name=="mod/diver.id" && size==32)profile=Encoding.ASCII.GetString(bytes,(int)input.Position,size);
                    if(name=="mod/"+slot+"/resume-bag")oldBag=Encoding.ASCII.GetString(bytes,(int)input.Position,size);
                    input.Position+=size;
                    if(name!="mod/"+slot+"/resume-bag" && name!="mod/"+slot+"/arrival")entries.Add(new ArraySegment<byte>(bytes,start,(int)input.Position-start));
                }
                Guid uid;if(!Guid.TryParseExact(profile,"N",out uid))throw new InvalidDataException();
                var side=new Dictionary<string,string>();
                string pos=arrival==null?null:arrival(profile);
                string bag=backpack==null?null:backpack(profile);
                if(oldBag!=null && (bag==null || BagTime(oldBag)>BagTime(bag)))bag=oldBag;
                if(bag!=null)side.Add("resume-bag",bag);
                if(pos!=null)side.Add("arrival",pos);
                if(side.Count==0 && entries.Count==count)return bytes;
                using(var output=new MemoryStream())using(var w=new BinaryWriter(output)){
                    w.Write(version);w.Write(slot);w.Write(entries.Count+side.Count);
                    foreach(var e in entries)w.Write(e.Array,e.Offset,e.Count);
                    foreach(var pair in side){
                        var data=Encoding.ASCII.GetBytes(pair.Value);w.Write("mod/"+slot+"/"+pair.Key);w.Write(data.Length);w.Write(data);
                    }
                    return output.ToArray();
                }
            }
        }
        static long BagTime(string text){
            var data=Convert.FromBase64String(text);if(data.Length<9||(data[0]!=1 && data[0]!=2))throw new InvalidDataException();
            return BitConverter.ToInt64(data,1);
        }
        internal static string Read(byte[] bytes,string staging){
            if(bytes.Length>Limit)throw new InvalidDataException();
            using(var input=new MemoryStream(bytes))using(var r=new BinaryReader(input)){
                if(r.ReadInt32()!=1)throw new InvalidDataException();
                string slot=r.ReadString();int count=r.ReadInt32();
                if(!Regex.IsMatch(slot,"\\A"+Slot+"\\z")||count<4||count>24000)throw new InvalidDataException();
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for(int i=0;i<count;i++){
                    var name=r.ReadString();int size=r.ReadInt32();
                    if(name.Length>220||!Allowed.IsMatch(name)||!seen.Add(name)||size<0||size>input.Length-input.Position||
                        (name.StartsWith("mod/slot",StringComparison.Ordinal)&&!name.StartsWith("mod/"+slot+"/",StringComparison.Ordinal)&&!name.StartsWith("mod/"+slot+"-",StringComparison.Ordinal)))throw new InvalidDataException();
                    if(staging==null){input.Position+=size;continue;}
                    var path=Path.Combine(staging,name);Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using(var w=new FileStream(path,FileMode.CreateNew)){
                        var chunk=new byte[65536];while(size>0){int n=r.Read(chunk,0,Math.Min(size,chunk.Length));w.Write(chunk,0,n);size-=n;}w.Flush(true);
                    }
                }
                if(input.Position!=input.Length||!seen.Contains("mod/diver.id")||!seen.Contains("native/global-objects.bin")||!seen.Contains("native/scene-objects.bin")||!seen.Contains("native/gameinfo.json"))throw new InvalidDataException("Incomplete native guest save.");
                return slot;
            }
        }
    }
}
