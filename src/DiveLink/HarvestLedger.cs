using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;

namespace BelowZeroDive
{
    // One durable decision per resource. Only the host writes this file.
    public sealed class HarvestLedger
    {
        public static readonly string[] Minerals={"Quartz","Salt","Titanium","Copper","Diamond","Lithium","Magnetite",
            "Gold","Silver","Lead","Nickel","Kyanite","Sulphur","AluminumOxide","UraniniteCrystal"};
        static readonly HashSet<string> minerals=new HashSet<string>(Minerals,StringComparer.Ordinal);
        public readonly List<string> Entries = new List<string>();
        readonly Dictionary<string,string> owners = new Dictionary<string,string>();
        public readonly Dictionary<string,string> Recipients=new Dictionary<string,string>();
        readonly string path;
        public HarvestLedger(string path)
        {
            this.path = path;
            if (!File.Exists(path)) return;
            // An interrupted append has no commit newline. Preserve all earlier grants.
            using(var file=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
                long end=file.Length;
                while(end>0){
                    file.Position=end-1;
                    if(file.ReadByte()==10)break;
                    end--;
                }
                if(end!=file.Length){file.SetLength(end);file.Flush(true);}
            }
            foreach (string line in File.ReadAllLines(path))
            {
                string[] f = line.Split('|');
                if ((f.Length != 2 && f.Length != 3) || (f.Length==3 && !ValidRecipient(f[2])) || !ValidKey(f[0]) || !ValidTicket(f[1]) || owners.ContainsKey(f[0]))
                    throw new InvalidDataException("Повреждён журнал добычи.");
                owners.Add(f[0], f[1]); Entries.Add(f[0]+"|"+f[1]);
                if(f.Length==3)Recipients.Add(f[0],f[2]);
            }
        }
        internal static bool ValidRecipient(string s){return ValidTicket(s) || (s!=null && s.StartsWith("B",StringComparison.Ordinal) && s.Length==33 && ValidTicket(s.Substring(1)));}
        public static bool ValidTicket(string s) { Guid id; return Guid.TryParseExact(s, "N", out id); }
        internal static readonly HashSet<string> OutcropTypes=new HashSet<string>(StringComparer.Ordinal){
            "LimestoneChunk","SandstoneChunk","BreakableLead","BreakableGold","BreakableSilver","BasaltChunk","ShaleChunk","ObsidianChunk","CalciumChunk"
        };
        internal static bool HandPlant(string kind){return kind=="GenericRibbon" || kind=="GenericRibbonSeed" || kind=="KelpRootPustule";}
        public static string MineralName(string token){
            if(token.StartsWith("Plant.",StringComparison.Ordinal))return HandPlant(token.Substring(6))?token.Substring(6):"";
            if(!token.StartsWith("Rock",StringComparison.Ordinal))return token;
            int dot=token.IndexOf('.');
            return dot>4 && !HandPlant(token.Substring(dot+1)) && OutcropTypes.Contains(token.Substring(4,dot-4))?token.Substring(dot+1):"";
        }
        public static bool ValidKey(string s)
        {
            string[] f = s.Split(':'); int n;
            if(f.Length==2 && f[0].StartsWith("Fish.",StringComparison.Ordinal)){Guid id;return ItemData.Fish(f[0].Substring(5)) && Guid.TryParseExact(f[1],"D",out id);}
            if (f.Length != 4 || !(minerals.Contains(MineralName(f[0])) || HandPlant(MineralName(f[0])))) return false;
            for(int i=1;i<4;i++) if (!int.TryParse(f[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n) || Math.Abs((long)n)>1000000) return false;
            return true;
        }
        public string Owner(string key) { string value; return owners.TryGetValue(key,out value) ? value : ""; }
        public bool Claim(string key, string ticket,string recipient=null)
        {
            if (!ValidKey(key) || !ValidTicket(ticket) || (recipient!=null && !ValidRecipient(recipient))) return false;
            if (owners.ContainsKey(key)) return owners[key] == ticket;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var f = new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read))
            {
                byte[] record = System.Text.Encoding.ASCII.GetBytes(key+"|"+ticket+(recipient==null?"":"|"+recipient)+"\n");
                f.Write(record,0,record.Length); f.Flush(true);
            }
            if(recipient!=null)Recipients.Add(key,recipient);
            owners.Add(key,ticket); Entries.Add(key+"|"+ticket);
            return true;
        }
    }
}
