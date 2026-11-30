using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace BelowZeroDive
{
    public sealed class CargoItem
    {
        public string Id, Kind, Owner;
        public int Version;
    }

    // Each rename publishes one complete decision. A process crash may leave a temporary
    // file, which is never replayed. A damaged committed record stops the session.
    public sealed class CargoStore : IDisposable
    {
        readonly string directory;
        readonly FileStream lease;
        readonly Dictionary<string,CargoItem> items = new Dictionary<string,CargoItem>();
        readonly Dictionary<string,string> powerOrders=new Dictionary<string,string>();
        public IEnumerable<KeyValuePair<string,string>> PowerOrders{get{return powerOrders;}}
        int sequence;
        public readonly string World;
        public IEnumerable<CargoItem> Items { get { return items.Values; } }
        public CargoItem Find(string id){CargoItem item;return items.TryGetValue(id,out item)?item:null;}

        public static string Id(string source)
        {
            using(var hash=SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(source))).Replace("-","").Substring(0,32);
        }
        public static bool Identifier(string id){Guid g;return id!=null && Guid.TryParseExact(id,"N",out g);}
        public static bool Mineral(string kind){return ItemData.Valid(kind);}
        static readonly HashSet<string> plain=new HashSet<string>(StringComparer.Ordinal){"GenericRibbon","GenericRibbonSeed","KelpRootPustule","Quartz","Titanium","Copper","Salt","Magnetite","Lithium","Diamond","Gold","Silver","Lead","Nickel","Kyanite","Sulphur","AluminumOxide","UraniniteCrystal","Glass","EnameledGlass","PlasteelIngot","TitaniumIngot","CopperWire","WiringKit","AdvancedWiringKit","ComputerChip","Silicone","Lubricant","Aerogel","FiberMesh","AramidFibers","HydrochloricAcid","Polyaniline","SyntheticFibers","Benzene","Magnesium","StalkerTooth","PrecursorIonCrystal","Knife","Fins","UltraGlideFins","Compass","ReinforcedDiveSuit","ReinforcedGloves","FireExtinguisherEmpty","FirstAidKit","Rebreather","SnowStalkerFur","CoralChunk","TableCoralSample","WaterPurificationTablet"};
        public static bool Plain(string kind){return plain.Contains(kind);}
        public CargoStore(string directory)
        {
            this.directory=directory;
            Directory.CreateDirectory(directory);
            lease=new FileStream(Path.Combine(directory,"active.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            try{
                string identity=Path.Combine(directory,"world.id");
                if(!File.Exists(identity)) Publish(identity,Guid.NewGuid().ToString("N"));
                World=File.ReadAllText(identity);
                if(!Identifier(World))throw new InvalidDataException("Повреждён идентификатор мира.");
                string[] logs=Directory.GetFiles(directory,"*.txn");Array.Sort(logs,StringComparer.Ordinal);
                foreach(string file in logs){
                    if(Path.GetFileName(file)!=Filename(sequence+1))throw new InvalidDataException("Пропущена операция склада.");
                    string[] rec=File.ReadAllText(file).Split('|');
                    if((rec.Length==7 || rec.Length==8) && rec[0]=="craft"){
                        int count;
                        if(Id(string.Join("|",rec,0,rec.Length-1))!=rec[rec.Length-1] || !int.TryParse(rec[4],out count) ||
                            !ApplyRecipe(rec[1],rec[2],rec[3],count,rec[5],false,null,rec.Length==8?rec[6]:null))
                            throw new InvalidDataException("Повреждена запись изготовления.");
                        continue;
                    }
                    if(rec.Length!=6 || Id(string.Join("|",rec,0,5))!=rec[5])throw new InvalidDataException("Повреждён журнал склада.");
                    int version;
                    if(!int.TryParse(rec[4],out version) || !CanApply(rec[0],rec[1],rec[2],rec[3],version))
                        throw new InvalidDataException("Нарушен порядок операций склада.");
                    Apply(rec[0],rec[1],rec[3],version);
                }
            }catch{lease.Dispose();throw;}
        }
        public bool Shared(string box){return Identifier(box) && File.Exists(Path.Combine(directory,box+".box"));}
        public void Share(string box,string pose){if(!Identifier(box))throw new InvalidDataException();if(!Shared(box))Publish(Path.Combine(directory,box+".box"),Id(pose)+"|"+pose);}
        public Dictionary<string,string> ReadBoxes(){
            var result=new Dictionary<string,string>();
            foreach(string path in Directory.GetFiles(directory,"*.box")){
                string id=Path.GetFileNameWithoutExtension(path),record=File.ReadAllText(path);
                int split=record.IndexOf('|');
                if(!Identifier(id)||split<0||Id(record.Substring(split+1))!=record.Substring(0,split))throw new InvalidDataException("Повреждена запись о шкафе.");
                result.Add(id,record.Substring(split+1));
            }
            return result;
        }
        static string Filename(int n){return n.ToString("D10",System.Globalization.CultureInfo.InvariantCulture)+".txn";}
        internal static void Publish(string path,string data)
        {
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            byte[] bytes=Encoding.ASCII.GetBytes(data);
            try{
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes,0,bytes.Length);f.Flush(true);}
                File.Move(tmp,path);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        internal static bool DropOwner(string value){return value!=null && value.Length==33 && value[0]=='D' && Identifier(value.Substring(1));}
        static bool Owner(string owner){return owner.Length==33 && (owner[0]=='B'||owner[0]=='P'||owner[0]=='N'||owner[0]=='D'||owner[0]=='V') && Identifier(owner.Substring(1));}
        bool CanApply(string id,string kind,string from,string to,int v){
            if(!Identifier(id)||!Mineral(kind)||!Owner(to)||v<0||v==int.MaxValue)return false;
            CargoItem item=Find(id);
            if(from==to){
                if(item==null || item.Owner!=from || (from[0]!='B' && from[0]!='V') || item.Version!=v || !ItemData.Battery(ItemData.Type(kind)))return false;
                var old=item.Kind.Split('!');var next=kind.Split('!');
                return old.Length==2 && next.Length==2 && old[0]==next[0] && (from[0]=='V'?ItemData.Amount(next[1])!=ItemData.Amount(old[1]):ItemData.Amount(next[1])>ItemData.Amount(old[1]));
            }
            if(item==null)return from=="-" && v==0;
            return from[0]!='N' && from[0]!='C' && item.Owner==from && item.Kind==kind && item.Version==v;
        }
        void Apply(string id,string kind,string to,int version){
            items[id]=new CargoItem{Id=id,Kind=kind,Owner=to,Version=version+1};sequence++;
        }
        public bool Move(string id,string kind,string from,string to,int expectedVersion)
        {
            if(!CanApply(id,kind,from,to,expectedVersion))return false;
            string record=string.Join("|",new[]{id,kind,from,to,expectedVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)});
            Publish(Path.Combine(directory,Filename(sequence+1)),record+"|"+Id(record));
            Apply(id,kind,to,expectedVersion);return true;
        }
        // Keep spent input identities to suppress items resurrected by an older native save.
        // All consumed inputs and all outputs share one durable sequence number.
        public bool Recipe(string order,string owner,string kind,int count,string inputs,Func<bool> charge,string powerBase=null){
            return ApplyRecipe(order,owner,kind,count,inputs,true,charge,powerBase);
        }
        bool ApplyRecipe(string order,string owner,string kind,int count,string inputs,bool write,Func<bool> charge,string powerBase){
            if(powerBase!=null && !Identifier(powerBase))return false;
            if(!Identifier(order)||!Owner(owner)||owner[0]!='B'||!Plain(kind)||count<1||count>16)return false;
            var tokens=inputs.Split(':');if(tokens.Length>64)return false;
            var spent=new List<CargoItem>();
            foreach(var token in tokens){
                var pair=token.Split('.');int version;
                if(pair.Length!=2||!Identifier(pair[0])||!int.TryParse(pair[1],out version))return false;
                var item=Find(pair[0]);
                if(item==null||item.Owner!=owner||item.Version!=version||spent.Contains(item))return false;
                spent.Add(item);
            }
            var products=Enumerable.Range(0,count).Select(i=>Id("craft|"+order+"|"+i)).ToArray();
            if(products.Any(id=>Find(id)!=null))return false;
            if(write){
                if(charge!=null && !charge())return false;
                string record=string.Join("|",new[]{"craft",order,owner,kind,count.ToString(),inputs});
                if(powerBase!=null)record+="|"+powerBase;
                Publish(Path.Combine(directory,Filename(sequence+1)),record+"|"+Id(record));
            }
            if(powerBase!=null)powerOrders.Add(order,powerBase);
            foreach(var item in spent){item.Owner="C"+order;item.Version++;}
            foreach(var id in products)items[id]=new CargoItem{Id=id,Kind=kind,Owner=owner,Version=1};
            sequence++;return true;
        }
        public void Dispose(){lease.Dispose();}
    }
}
