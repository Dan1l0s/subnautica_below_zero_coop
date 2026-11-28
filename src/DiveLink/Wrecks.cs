using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class Fleet
    {
        readonly Dictionary<LiveMixin,string> hullIds=new Dictionary<LiveMixin,string>();
        readonly Dictionary<string,float> recordedHulls=new Dictionary<string,float>();
        readonly HashSet<string> wrecks=new HashSet<string>();
        string hullDirectory;
        void OpenHulls(){
            if(hullDirectory!=null)return;
            var path=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"voyage",world,"hulls");
            if(Directory.Exists(path)){
                foreach(string file in Directory.GetFiles(path,"*.hp")){
                    string id=Path.GetFileNameWithoutExtension(file);float hp;
                    if(!CargoStore.Identifier(id) || !float.TryParse(File.ReadAllText(file),NumberStyles.Float,CultureInfo.InvariantCulture,out hp) ||
                        !(hp>=0 && hp<100000))throw new InvalidDataException("Повреждена запись о корпусе");
                    recordedHulls[id]=hp;
                    if(hp==0)wrecks.Add(id);
                }
            }
            hullDirectory=path;
        }
        void BindHull(Craft craft){
            var health=Hull(craft.c);if(!health)return;
            if(wrecks.Contains(craft.id)){DiscardWreck(craft.id);return;}
            hullIds[health]=craft.id;
            float hp;
            if(recordedHulls.TryGetValue(craft.id,out hp) && hp>0)health.health=Math.Min(health.maxHealth,hp);
            else if(health.health<health.maxHealth)HullChanged(health,false);
        }
        internal void SaveHull(LiveMixin hull,bool died){
            if(!host || hullDirectory==null || !hull)return;
            string id;float before;
            if(!hullIds.TryGetValue(hull,out id))return;
            float hp=died?0:hull.health;
            if(!(hp>=0 && hp<=hull.maxHealth) || wrecks.Contains(id) || (recordedHulls.TryGetValue(id,out before) && before==hp))return;
            ReplaceRecord(Path.Combine(hullDirectory,id+".hp"),F(hp));
            recordedHulls[id]=hp;
            if(died || hp==0)wrecks.Add(id);
        }
        void DiscardWreck(string id){
            Craft craft;if(!list.TryGetValue(id,out craft))return;
            if(craft.c){
                if(craft.c==riding || craft.c==waiting)Reset(true);
                var player=Player.main;
                var room=player?player.currentInterior as SeaTruckSegment:null;
                if(room && (room==craft.c || (SeaTruckSegment.GetHead(room) && SeaTruckSegment.GetHead(room).motor==craft.c)))LeaveTrain(SeaTruckSegment.GetHead(room),player);
                if(braced==craft)ReleasePassenger();
                var hull=Hull(craft.c);if(hull)hullIds.Remove(hull);
                var ident=craft.c.GetComponentInParent<PrefabIdentifier>();
                UnityEngine.Object.Destroy(ident?ident.gameObject:craft.c.gameObject);
            }
            list.Remove(id);hulls.Remove(id);catalogIds.Remove(id);
        }
        internal void HullChanged(LiveMixin hull,bool dead){
            try{SaveHull(hull,dead);}
            catch(IOException e){Debug.LogWarning("Dive Link: "+e.Message);}
            catch(UnauthorizedAccessException e){Debug.LogWarning("Dive Link: "+e.Message);}
        }
    }
    [HarmonyPatch(typeof(LiveMixin),"TakeDamage")]
    static class HullDamage{
        static void Postfix(LiveMixin __instance){if(Fleet.Active!=null)Fleet.Active.HullChanged(__instance,false);}
    }
    [HarmonyPatch(typeof(LiveMixin),"AddHealth")]
    static class HullRepair{
        static void Postfix(LiveMixin __instance){if(Fleet.Active!=null)Fleet.Active.HullChanged(__instance,false);}
    }
    [HarmonyPatch(typeof(LiveMixin),"Kill")]
    static class HullDeath{
        static void Prefix(LiveMixin __instance){if(Fleet.Active!=null)Fleet.Active.HullChanged(__instance,true);}
    }
}
