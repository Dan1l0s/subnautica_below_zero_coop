using System;
using System.Collections;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class Fleet {
        internal static bool VehicleType(TechType tech){
            return tech==TechType.SeaTruck || tech==TechType.Exosuit || tech==TechType.Hoverbike || IsModule(tech);
        }
        string OriginPath(string id,string session){
            return Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"voyage",session,"builder",id+".uid");
        }
        string ReplicaUid(string id,string session){
            string file=OriginPath(id,session);
            return File.Exists(file)?File.ReadAllText(file):new Guid(CargoStore.Id(session+"craft"+id)).ToString("D");
        }
        internal void Crafted(GameObject obj,TechType tech){
            if(host || closed || world==null || !VehicleType(tech) || !obj)return;
            runner.StartCoroutine(PublishBuild(obj,tech,world));
        }
        IEnumerator PublishBuild(GameObject obj,TechType tech,string session){
            // The vehicle bay assigns the launch transform after the craft notification.
            yield return null;
            if(closed || world!=session || !obj || Construction.Active==null)yield break;
            var c=Get(obj,tech);if(!c)yield break;
            var uid=c.GetComponentInParent<PrefabIdentifier>();Guid raw;
            if(!uid || !Guid.TryParse(uid.Id,out raw))yield break;
            string id=CargoStore.Id(uid.Id);
            ReplaceRecord(OriginPath(id,session),uid.Id);
            Construction.Active.QueueVehicle(uid.Id,new BoxView{id=id,tech=(int)tech,pos=c.transform.position,rot=c.transform.rotation});
        }
        internal IEnumerator ReceiveBuild(string raw,BoxView record,Action<bool> finish){
            if(!host || !VehicleType((TechType)record.tech) || wrecks.Contains(record.id))yield break;
            var tech=(TechType)record.tech;var session=world;
            var task=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return task;
            if(closed || world!=session || !task.GetResult())yield break;
            UniqueIdentifier existing;GameObject obj;
            if(UniqueIdentifier.TryGetIdentifier(raw,out existing) && existing)obj=existing.gameObject;
            else{
                obj=UnityEngine.Object.Instantiate(task.GetResult(),record.pos,record.rot);
                var identity=obj.GetComponent<PrefabIdentifier>();
                if(!identity){UnityEngine.Object.Destroy(obj);yield break;}
                identity.Id=raw;
                CrafterLogic.NotifyCraftEnd(obj,tech);
                LargeWorldEntity.Register(obj);
            }
            var c=Get(obj,tech);if(!c)yield break;
            Register(c,tech);nextScan=0;finish(true);
        }
    }
    [HarmonyPatch(typeof(CrafterLogic),"NotifyCraftEnd")]
    static class ShareFabricatedVehicle {
        static void Postfix(GameObject __0,TechType __1){if(Fleet.Active!=null)Fleet.Active.Crafted(__0,__1);}
    }
}
