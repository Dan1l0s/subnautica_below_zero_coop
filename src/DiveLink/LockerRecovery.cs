using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;

namespace BelowZeroDive
{
    public sealed partial class Construction
    {
        sealed class LockerRecord{public string raw,parent;public BoxView box;}
        Queue<LockerRecord> lockerRecords;
        float nextRestore;
        bool restoring;
        string LockerPath(string key){return Path.Combine(folder,World,"lockers",key+".build");}

        string ParentPath(string raw){return Path.Combine(folder,World,"parents",CargoStore.Id(raw)+".plan");}
        void RememberParent(Base habitat){
            string raw=Raw(habitat);
            var plan=FloorPlan.Read(habitat,Key(habitat));
            if(plan==null)return;
            var image=new StationView{world=World,bases=new[]{plan},boxes=new BoxView[0],items=new ItemView[0]};
            Fleet.ReplaceRecord(ParentPath(raw),Convert.ToBase64String(image.Pack()));
        }
        IEnumerator RestoreParent(LockerRecord child,FloorPlan plan){
            try{yield return NativeBase(plan,child.parent,created=>{});}
            finally{restoring=false;nextRestore=Time.realtimeSinceStartup+1;}
        }
        IEnumerator PlaceLocker(string raw,Base habitat,BoxView box,Action<Constructable> done){
            var asset=CraftData.GetPrefabForTechTypeAsync((TechType)box.tech,false);yield return asset;
            if(closed || !habitat || IsRemoved(box.id) || !asset.GetResult())yield break;
            var template=asset.GetResult().GetComponent<Constructable>();
            if(!template || template is ConstructableBase)yield break;
            UniqueIdentifier old;
            if(UniqueIdentifier.TryGetIdentifier(raw,out old) && old){
                var c=old.GetComponent<Constructable>();
                if(c && c.constructed && c.techType==(TechType)box.tech && c.GetComponentInParent<Base>()==habitat)done(c);
                yield break;
            }
            var sub=habitat.GetComponent<SubRoot>();if(!sub || !sub.modulesRoot)yield break;
            var obj=UnityEngine.Object.Instantiate(asset.GetResult(),sub.modulesRoot,false);
            obj.transform.SetPositionAndRotation(box.pos,box.rot);
            obj.GetComponent<UniqueIdentifier>().Id=raw;
            var locker=obj.GetComponent<Constructable>();
            bool prior=Applying;Applying=true;
            try{locker.constructedAmount=1;locker.SetIsInside(true);locker.SetState(true,true);}
            finally{Applying=prior;}
            done(locker);
        }
        readonly Dictionary<string,string> removedLockers=new Dictionary<string,string>();
        public bool IsRemoved(string key){return removedLockers.ContainsKey(key);}
        public string[] RemovedIds(){return removedLockers.Values.Concat(deletedBases).ToArray();}
        public bool Dismantle(Constructable locker,string recipient){
            if(!host || !locker || !locker.constructed || !locker.GetComponentInParent<Base>() ||
                !Furniture(locker.techType))return false;
            string reason;if(!locker.CanDeconstruct(out reason))return false;
            string raw=Raw(locker),id=Key(locker);
            if(IsRemoved(id))return false;
            string[] refund=GameModeManager.GetOption<bool>(GameOption.CraftingRequiresResources)?
                TechData.GetIngredients(locker.techType).SelectMany(x=>Enumerable.Repeat(x.techType.ToString(),x.amount)).ToArray():new string[0];
            Fleet.ReplaceRecord(LockerPath(id),"removed|"+raw+"|"+recipient+"|"+string.Join(",",refund));
            removedLockers[id]=raw;
            SharedStation.Active.Salvage(raw,recipient,refund);
            UnityEngine.Object.Destroy(locker.gameObject);return true;
        }
        static void RemoveLoaded(string raw){
            UniqueIdentifier old;if(!UniqueIdentifier.TryGetIdentifier(raw,out old)||!old)return;
            var locker=old.GetComponent<Constructable>();
            if(locker && Furniture(locker.techType) && locker.GetComponentInParent<Base>())
                UnityEngine.Object.Destroy(locker.gameObject);
        }
        void MirrorLockers(){
            if(latest==null)return;
            if(latest.removed!=null)foreach(var raw in latest.removed)RemoveLoaded(raw);
            foreach(var box in latest.boxes){
                if(string.IsNullOrEmpty(box.raw))continue;
                Base b;UniqueIdentifier old;
                if(!habitats.TryGetValue(box.parent,out b)||!b||UniqueIdentifier.TryGetIdentifier(box.raw,out old)&&old||!loading.Add(box.id))continue;
                runner.StartCoroutine(MirrorLocker(box,b));
            }
        }
        IEnumerator MirrorLocker(BoxView box,Base b){
            try{yield return PlaceLocker(box.raw,b,box,c=>{});}finally{loading.Remove(box.id);}
        }
        float nextSweep;
        void RecoverLockers(){
            if(restoring || closed || Time.realtimeSinceStartup<nextRestore || !LargeWorldStreamer.main ||
                !LargeWorldStreamer.main.IsReady() || SaveLoadManager.main.isLoading || WaitScreen.IsWaiting)return;
            if(lockerRecords==null)LoadLockerRecords();
            if(Time.realtimeSinceStartup>=nextSweep){
                nextSweep=Time.realtimeSinceStartup+1;
                foreach(var raw in removedLockers.Values)RemoveLoaded(raw);
            }
            int count=lockerRecords.Count;
            while(count-->0){
                var record=lockerRecords.Dequeue();
                if(deletedBases.Contains(record.parent))continue;
                if(IsRemoved(record.box.id))continue;
                UniqueIdentifier parent;
                if(!UniqueIdentifier.TryGetIdentifier(record.parent,out parent)||!parent||!parent.GetComponent<Base>()){
                    lockerRecords.Enqueue(record);
                    string planPath=ParentPath(record.parent);
                    if(!File.Exists(planPath) || !Player.main || (record.box.pos-Player.main.transform.position).sqrMagnitude>6400)continue;
                    var image=StationView.Unpack(Convert.FromBase64String(File.ReadAllText(planPath)));
                    var plan=image.bases.Single();
                    if(image.world!=World || plan.id!=CargoStore.Id(record.parent))throw new InvalidDataException("Неверная привязка комнаты");
                    restoring=true;runner.StartCoroutine(RestoreParent(record,plan));return;
                }
                restoring=true;runner.StartCoroutine(RestoreLocker(record,parent.GetComponent<Base>()));return;
            }
            nextRestore=Time.realtimeSinceStartup+1;
        }
        void LoadLockerRecords(){
            var records=new Queue<LockerRecord>();
            string dir=Path.Combine(folder,World,"lockers");
            foreach(string path in Directory.Exists(dir)?Directory.GetFiles(dir,"*.build"):new string[0]){
                var f=File.ReadAllText(path).Split('|');
                if(f.Length==4 && f[0]=="removed"){
                    if(!CargoStore.Identifier(f[2]) || CargoStore.Id(f[1])!=Path.GetFileNameWithoutExtension(path))throw new InvalidDataException();
                    removedLockers[CargoStore.Id(f[1])]=f[1];
                    SharedStation.Active.Salvage(f[1],f[2],f[3].Length==0?new string[0]:f[3].Split(','));
                }else{
                    if(f.Length!=3)throw new InvalidDataException("Повреждена запись о шкафе");
                    var state=StationView.Unpack(Convert.FromBase64String(f[2]));var box=state.boxes.Single();
                    if(state.world!=World || KeyMismatch(path,f[1],box))throw new InvalidDataException("Неверная привязка шкафа");
                    records.Enqueue(new LockerRecord{parent=f[0],raw=f[1],box=box});
                }
            }
            lockerRecords=records;
        }
        static bool KeyMismatch(string path,string raw,BoxView box){
            return CargoStore.Id(raw)!=box.id || Path.GetFileNameWithoutExtension(path)!=box.id ||
                !Furniture((TechType)box.tech);
        }
        IEnumerator RestoreLocker(LockerRecord record,Base parent){
            bool done=false;
            try{yield return PlaceLocker(record.raw,parent,record.box,c=>done=true);}
            finally{restoring=false;if(!done && !closed){lockerRecords.Enqueue(record);nextRestore=Time.realtimeSinceStartup+1;}}
        }
    }
    [HarmonyPatch(typeof(Constructable),"DeconstructAsync")]
    static class SharedLockerRemoval{
        static IEnumerator Completed(IOut<bool> result,IOut<string> reason){result.Set(false);reason.Set("");yield break;}
        static bool Prefix(Constructable __instance,IOut<bool> __0,IOut<string> __1,ref IEnumerator __result){
            if(!__instance.constructed || (__instance is ConstructableBase || !Construction.Furniture(__instance.techType)) ||
                !__instance.GetComponentInParent<Base>() || SharedStation.Active==null || !SharedStation.Active.AskDismantle(__instance))return true;
            __result=Completed(__0,__1);return false;
        }
    }
}
