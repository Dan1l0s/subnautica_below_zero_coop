using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class Fleet {
        internal bool IsGuestPilot(Exosuit suit){return suit && list.Values.Any(c=>c.c==suit && c.helm.Driver==link.PeerProfile && c.helm.Until>Now && link.Visible);}
        internal Exosuit GuestDrill(Vector3 point){
            foreach(var craft in list.Values){
                var suit=craft.c as Exosuit;
                if(suit && craft.helm.Driver==link.PeerProfile && craft.helm.Until>Now && link.Visible &&
                   suit.HasDrill() && (suit.transform.position-point).sqrMagnitude<144)return suit;
            }
            return null;
        }
    }

    public sealed partial class Harvest {
        readonly Dictionary<string,Drillable> deposits=new Dictionary<string,Drillable>();
        readonly Dictionary<Drillable,string> depositKeys=new Dictionary<Drillable,string>();
        readonly Dictionary<string,Vector3> veinAnchors=new Dictionary<string,Vector3>();
        readonly Dictionary<string,float[]> damage=new Dictionary<string,float[]>();
        readonly SnapshotStream veins=new SnapshotStream();
        string veinFolder,veinAck=",0",hit="",hitId="",receipt="";
        float hitAt,refreshVeins;
        byte[] veinBytes=new byte[]{0};
        static string VeinKey(Drillable ore){
            var point=ore.transform.position;
            return CargoStore.Id(CraftData.GetTechType(ore.gameObject)+"|"+Mathf.RoundToInt(point.x*10)+"|"+Mathf.RoundToInt(point.y*10)+"|"+Mathf.RoundToInt(point.z*10));
        }
        void OpenVeins(string slot){
            if(ledger!=null){
                veinFolder=Path.Combine(Paths.ConfigPath,"DiveLink",slot,"drill-veins");
                Directory.CreateDirectory(veinFolder);
                foreach(string file in Directory.EnumerateFiles(veinFolder,"*.hp")){
                    var lines=File.ReadAllLines(file);
                    Vector3 point;string key=Path.GetFileNameWithoutExtension(file);
                    if(lines.Length!=2 || !CargoStore.Identifier(key) || !ParseCoordinates(lines[1].Split(','),0,out point))continue;
                    var saved=ParseHealth(lines[0]);if(saved!=null){veinAnchors[key]=point;damage[key]=saved;}
                }
            }
            foreach(var ore in UnityEngine.Object.FindObjectsOfType<Drillable>())Track(ore);
        }
        internal void Track(Drillable ore){
            if(!ore || ore.health==null || ore.health.Length==0 || depositKeys.ContainsKey(ore))return;
            string key=VeinKey(ore);depositKeys[ore]=key;deposits[key]=ore;veinAnchors[key]=ore.transform.position;
            float[] levels;
            if(!damage.TryGetValue(key,out levels) && veinFolder!=null){
                string path=Path.Combine(veinFolder,key+".hp");
                if(File.Exists(path)){levels=ParseHealth(File.ReadLines(path).FirstOrDefault()??"");if(levels!=null)damage[key]=levels;}
            }
            if(levels!=null)ApplyHealth(ore,levels);
            refreshVeins=0;
        }
        internal void Untrack(Drillable ore){
            string key;if(!depositKeys.TryGetValue(ore,out key))return;
            depositKeys.Remove(ore);Drillable known;if(deposits.TryGetValue(key,out known) && known==ore)deposits.Remove(key);
        }
        static float[] ParseHealth(string value){
            var parts=value.Split(':');if(parts.Length>128)return null;
            var levels=new float[parts.Length];
            for(int i=0;i<levels.Length;i++)if(!float.TryParse(parts[i],NumberStyles.Float,CultureInfo.InvariantCulture,out levels[i]) || !(levels[i]>=0 && levels[i]<=100000))return null;
            return levels;
        }
        static string EncodeHealth(float[] levels){return string.Join(":",Array.ConvertAll(levels,h=>h.ToString("R",CultureInfo.InvariantCulture)));}
        static readonly System.Reflection.FieldInfo visuals=AccessTools.Field(typeof(Drillable),"renderers");
        static void ApplyHealth(Drillable ore,float[] levels){
            var meshes=(MeshRenderer[])visuals.GetValue(ore);
            if(ore.health==null || ore.health.Length!=levels.Length || meshes==null || meshes.Length!=levels.Length)return;
            for(int i=0;i<levels.Length;i++){
                ore.health[i]=levels[i];
                if(meshes[i] && meshes[i].gameObject.activeSelf!=(levels[i]>0))meshes[i].gameObject.SetActive(levels[i]>0);
            }
            if(ore.deleteWhenDrilled && levels.All(v=>v==0))ore.gameObject.SetActive(false);
        }
        internal bool RequestHit(Drillable ore,Vector3 point,Exosuit suit){
            Track(ore);if(ledger!=null)return true;
            if(!link.Visible || !suit || Player.main.GetVehicle()!=suit || !depositKeys.ContainsKey(ore))return false;
            if(hitId!="" && Time.realtimeSinceStartup-hitAt<4)return false;
            hitId=Guid.NewGuid().ToString("N");hitAt=Time.realtimeSinceStartup;
            hit=hitId+","+depositKeys[ore]+","+Mathf.RoundToInt(point.x*10).ToString(CultureInfo.InvariantCulture)+","+Mathf.RoundToInt(point.y*10).ToString(CultureInfo.InvariantCulture)+","+Mathf.RoundToInt(point.z*10).ToString(CultureInfo.InvariantCulture);
            return false;
        }
        internal void RecordDrilling(Drillable ore){
            if(ledger==null || !ore || ore.health==null)return;
            string key;if(!depositKeys.TryGetValue(ore,out key))return;
            float[] old;if(damage.TryGetValue(key,out old) && old.SequenceEqual(ore.health))return;
            var next=(float[])ore.health.Clone();
            var pos=veinAnchors[key];
            var location=string.Join(",",new[]{Mathf.RoundToInt(pos.x*10),Mathf.RoundToInt(pos.y*10),Mathf.RoundToInt(pos.z*10)});
            Fleet.ReplaceRecord(Path.Combine(veinFolder,key+".hp"),EncodeHealth(next)+Environment.NewLine+location);
            damage[key]=next;refreshVeins=0;
        }
        string VeinFrame(){
            if(ledger==null)return veins.Request+"!"+hit;
            if(Time.realtimeSinceStartup>=refreshVeins){
                refreshVeins=Time.realtimeSinceStartup+1;
                var peer=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
                var rows=damage.Where(p=>(veinAnchors[p.Key]-peer).sqrMagnitude<=256*256)
                    .OrderBy(p=>(veinAnchors[p.Key]-peer).sqrMagnitude).Take(256).Select(p=>p.Key+","+EncodeHealth(p.Value));
                veinBytes=Encoding.ASCII.GetBytes("v"+string.Join(";",rows.ToArray()));
            }
            return veins.Serve(veinAck,()=>veinBytes)+"!"+receipt;
        }
        void ReadVeins(string frame){
            var parts=frame.Split('!');if(parts.Length!=2)return;
            if(ledger==null){
                if(parts[1]==hitId){hit="";hitId="";}
                veins.Receive(parts[0],bytes=>{
                    string body=Encoding.ASCII.GetString(bytes);if(!body.StartsWith("v"))return;
                    foreach(var row in body.Substring(1).Split(';')){
                        var fields=row.Split(',');if(fields.Length!=2 || !CargoStore.Identifier(fields[0]))continue;
                        var levels=ParseHealth(fields[1]);if(levels==null)continue;
                        damage[fields[0]]=levels;Drillable ore;if(deposits.TryGetValue(fields[0],out ore) && ore)ApplyHealth(ore,levels);
                    }
                });return;
            }
            veinAck=parts[0];var f=parts[1].Split(',');if(f.Length!=5 || !CargoStore.Identifier(f[0]) || recentHits.Contains(f[0]))return;
            Vector3 point;if(!ParseCoordinates(f,2,out point))return;
            Drillable target;var suit=Fleet.Active==null?null:Fleet.Active.GuestDrill(point);
            if(!suit || !deposits.TryGetValue(f[1],out target) || !target || (target.transform.position-point).sqrMagnitude>144)return;
            recentHits.Enqueue(f[0]);if(recentHits.Count>128)recentHits.Dequeue();receipt=f[0];
            GameObject piece=null;target.OnDrill(point,suit,out piece);
        }
        readonly Queue<string> recentHits=new Queue<string>();
    }
    [HarmonyPatch(typeof(Drillable),"TryPickupItem")]
    static class GuestPilotMiningCargo {
        static bool Prefix(Pickupable __0,Exosuit ___drillingExo,ref bool __result){
            if(Fleet.Active==null || !Fleet.Active.IsGuestPilot(___drillingExo))return true;
            var bin=___drillingExo.storageContainer.container;
            __result=__0 && __0.isPickupable && bin.HasRoomFor(__0);
            if(__result){__0.Initialize();bin.UnsafeAdd(new InventoryItem(__0));}
            return false;
        }
    }
    [HarmonyPatch(typeof(Drillable),"Start")]
    static class RegisterOre {static void Postfix(Drillable __instance){if(Harvest.Active!=null)Harvest.Active.Track(__instance);}}
    [HarmonyPatch(typeof(Drillable),"OnDestroy")]
    static class ForgetOre {static void Prefix(Drillable __instance){if(Harvest.Active!=null)Harvest.Active.Untrack(__instance);}}
    [HarmonyPatch(typeof(Drillable),"OnDrill")]
    static class SharedDrillHit {
        static bool Prefix(Drillable __instance,Vector3 __0,Exosuit __1){return Harvest.Active==null || Harvest.Active.RequestHit(__instance,__0,__1);}
        static void Postfix(Drillable __instance){if(Harvest.Active!=null)Harvest.Active.RecordDrilling(__instance);}
    }
}
