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
        readonly string path;
        public HarvestLedger(string path)
        {
            this.path = path;
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path))
            {
                string[] f = line.Split('|');
                if (f.Length != 2 || !ValidKey(f[0]) || !ValidTicket(f[1]) || owners.ContainsKey(f[0]))
                    throw new InvalidDataException("Повреждён журнал добычи.");
                owners.Add(f[0], f[1]); Entries.Add(line);
            }
        }
        public static bool ValidTicket(string s) { Guid id; return Guid.TryParseExact(s, "N", out id); }
        public static bool ValidKey(string s)
        {
            string[] f = s.Split(':'); int n;
            if (f.Length != 4 || !minerals.Contains(f[0])) return false;
            for(int i=1;i<4;i++) if (!int.TryParse(f[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n) || Math.Abs((long)n)>1000000) return false;
            return true;
        }
        public string Owner(string key) { string value; return owners.TryGetValue(key,out value) ? value : ""; }
        public bool Claim(string key, string ticket)
        {
            if (!ValidKey(key) || !ValidTicket(ticket)) return false;
            if (owners.ContainsKey(key)) return owners[key] == ticket;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var f = new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read))
            {
                byte[] record = System.Text.Encoding.ASCII.GetBytes(key+"|"+ticket+"\n");
                f.Write(record,0,record.Length); f.Flush(true);
            }
            owners.Add(key,ticket); Entries.Add(key+"|"+ticket);
            return true;
        }
    }
}
