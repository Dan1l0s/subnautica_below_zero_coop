using System;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA
{
    IEnumerator LockerCraftTest(){
        Base b=null;
        if(role=="host"){
            yield return CreateHabitat(created=>b=created);
            foreach(var type in new[]{TechType.SmallLocker,TechType.Fabricator}){
                var asset=CraftData.GetPrefabForTechTypeAsync(type,false);yield return asset;
                var obj=Instantiate(asset.GetResult(),b.GetComponent<SubRoot>().modulesRoot,false);
                obj.transform.position=b.GetComponent<SubRoot>().modulesRoot.position+Vector3.right*(type==TechType.SmallLocker?1:2);
                var c=obj.GetComponent<Constructable>();c._constructed=false;c.constructedAmount=1;c.SetIsInside(true);c.SetState(true,true);
                if(type==TechType.SmallLocker){
                    var quartz=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return quartz;
                    for(int i=0;i<2;i++){
                        var item=CraftData.InstantiateFromPrefab(quartz.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>();
                        item.Pickup(false);obj.GetComponentInChildren<StorageContainer>(true).container.AddItem(item);
                    }
                }
            }
            var source=new GameObject("QA fabricator supply").AddComponent<PowerSource>();source.transform.SetParent(b.transform,false);
            source.maxPower=135;source.power=90;var relay=b.GetComponent<PowerRelay>();relay.AddInboundPower(source);
            KnownTech.Add(TechType.Glass,false,false);
            while(!relay.IsPowered())yield return null;
            Signal("fabricator-ready");while(!Has("guest-made-glass"))yield return null;
            if(Math.Abs(relay.GetPower()-85)>.1)throw new Exception("Wrong fabricator energy charge: "+relay.GetPower());
        }else{
            while(!Has("fabricator-ready") || View()==null || View().items.Count(i=>i.kind=="Quartz")!=2)yield return null;
            var box=View().boxes.Single(v=>v.tech==(int)TechType.SmallLocker);
            Player.main.SetPosition(box.pos+Vector3.up);
            yield return new WaitForSecondsRealtime(1);
            var inputs=string.Join(":",View().items.Where(i=>i.owner=="B"+box.id).OrderBy(i=>i.id,StringComparer.Ordinal).Select(i=>i.id+"."+i.version).ToArray());
            var request=AccessTools.Method(typeof(SharedStation),"Request");
            var args=new object[]{box.id,CargoStore.Id(View().world+"|"+box.id+"|Glass|"+inputs),0,"craft:Glass:"+inputs};
            request.Invoke(SharedStation.Active,args);
            while(!View().items.Any(i=>i.kind=="Glass"))yield return null;
            request.Invoke(SharedStation.Active,args);yield return new WaitForSecondsRealtime(3);
            if(View().items.Count(i=>i.owner=="B"+box.id)!=1 || View().items.Single(i=>i.owner=="B"+box.id).kind!="Glass")
                throw new Exception("Crafted output or source materials diverged");
            Signal("guest-made-glass");
        }
    }
    IEnumerator CheckBaseUtilities(Base habitat){
        var relay=habitat.GetComponent<PowerRelay>();var flood=habitat.GetComponent<BaseFloodSim>();
        if(!relay||!flood)throw new Exception("Base has no native relay or flood simulator");
        var levels=AccessTools.Field(typeof(BaseFloodSim),"cellWaterLevel");
        while(levels.GetValue(flood)==null)yield return null;
        var grid=(float[])levels.GetValue(flood);
        if(role=="host"){
            var source=new GameObject("QA base supply").AddComponent<PowerSource>();
            source.transform.SetParent(habitat.transform,false);
            source.maxPower=135;source.power=90;relay.AddInboundPower(source);
            // Hold the host flood fixture steady while the two clients compare its grid.
            flood.enabled=false;for(int i=0;i<grid.Length;i++)grid[i]=.4f;
            Signal("base-powered");
            while(!Has("guest-read-power"))yield return null;
            float used;if(!PowerSystem.ConsumeEnergy(relay,15,out used)||Math.Abs(used-15)>.1f)throw new Exception("Native drain failed");
            for(int i=0;i<grid.Length;i++)grid[i]=0;Signal("base-drained");
            while(!Has("guest-read-drain"))yield return null;
        }else{
            while(!Has("base-powered") || Math.Abs(relay.GetPower()-90)>.1f || Math.Abs(relay.GetMaxPower()-135)>.1f ||
                !grid.Any(v=>Math.Abs(v-.4f)<.001f))yield return null;
            Signal("guest-read-power");
            while(!Has("base-drained") || Math.Abs(relay.GetPower()-75)>.1f || grid.Any(v=>Math.Abs(v)>.001f))yield return null;
            Signal("guest-read-drain");
        }
    }
    IEnumerator BaseCrash(string phase){
        if(role=="host" && phase=="new"){
            Base b=null;yield return CreateHabitat(v=>b=v);
            File.WriteAllText(Path.Combine(signals,"habitat-id"),b.GetComponent<UniqueIdentifier>().Id);
        }
        Base habitat=null;
        while(!habitat){habitat=FindObjectsOfType<Base>().FirstOrDefault(b=>b.isPlaced&&!b.isGhost&&(b.transform.position-site).sqrMagnitude<400);yield return null;}
        if(phase=="after-removal"){
            var raw=File.ReadAllText(Path.Combine(signals,"guest-locker-id"));
            while(View()==null || View().removed==null || Array.IndexOf(View().removed,raw)<0 ||
                habitat.GetComponentsInChildren<Constructable>(true).Any(c=>c.GetComponent<UniqueIdentifier>() && c.GetComponent<UniqueIdentifier>().Id==raw))yield return null;
            if(role=="guest"){
                foreach(var ingredient in TechData.GetIngredients(TechType.SmallLocker)){
                    int expected=int.Parse(File.ReadAllText(Path.Combine(signals,"refund-"+ingredient.techType)));
                    while(Inventory.main.container.GetCount(ingredient.techType)<expected)yield return null;
                    if(Inventory.main.container.GetCount(ingredient.techType)!=expected)throw new Exception("Salvage duplicated after restart");
                }
                if(Quartz()!=1)throw new Exception("Quartz lost after dismantling");
            }
            Signal(role+"-removal-persisted");yield break;
        }
        if(phase=="new"){
            Signal(role+"-base-ready");
            while(!Has("guest-base-ready")||!Has("host-base-ready"))yield return null;
            var image=new Texture2D(2,2);yield return SaveLoadManager.main.SaveToTemporaryStorageAsync(image);
            Destroy(image);yield return SaveLoadManager.main.SaveToDeepStorageAsync();
            Signal(role+"-pass");Application.Quit();yield break;
        }
        var pos=habitat.GetComponent<SubRoot>().modulesRoot.position+Vector3.right;
        Player.main.SetPosition(pos+Vector3.up);
        if(phase=="reload" && role=="host")Signal("host-reload-berth");
        if(phase=="reload" && role=="guest"){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.SmallLocker,false);yield return asset;
            var go=Instantiate(asset.GetResult(),habitat.GetComponent<SubRoot>().modulesRoot,false);
            go.transform.position=pos;
            var locker=go.GetComponent<Constructable>();locker._constructed=false;locker.constructedAmount=1;locker.SetIsInside(true);locker.SetState(true,true);
            string raw=locker.GetComponent<UniqueIdentifier>().Id;
            File.WriteAllText(Path.Combine(signals,"guest-locker-id"),raw);
            while(View()==null || !View().boxes.Any(v=>v.id==CargoStore.Id(raw)))yield return null;
            var prefab=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return prefab;
            var item=CraftData.InstantiateFromPrefab(prefab.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>();
            item.Pickup(false);Inventory.main.container.AddItem(item);
            AccessTools.Method(typeof(SharedStation),"OfferNative").Invoke(SharedStation.Active,new object[]{item,CargoStore.Id(raw)});
        }
        while(!Has("guest-locker-id"))yield return null;
        string uid=File.ReadAllText(Path.Combine(signals,"guest-locker-id")),box=CargoStore.Id(uid);
        while(View()==null||!View().items.Any(i=>i.owner=="B"+box))yield return null;
        if(View().items.Count(i=>i.kind=="Quartz")!=1 || Quartz()!=0)throw new Exception("Unexpected initial ownership");
        if(role=="host" || phase=="crash"){
            var lockers=habitat.GetComponentsInChildren<Constructable>(true).Where(c=>c.techType==TechType.SmallLocker && c.constructed).ToArray();
            float limit=Time.realtimeSinceStartup+10;
            while(lockers.Length==0 && Time.realtimeSinceStartup<limit){
                yield return null;lockers=habitat.GetComponentsInChildren<Constructable>(true).Where(c=>c.techType==TechType.SmallLocker&&c.constructed).ToArray();
            }
            if(role=="host" && habitat.GetComponent<UniqueIdentifier>().Id!=File.ReadAllText(Path.Combine(signals,"habitat-id")) || lockers.Length!=1 ||
                lockers[0].GetComponent<UniqueIdentifier>().Id!=uid || Vector3.Distance(lockers[0].transform.position,pos)>.1f ||
                lockers[0].GetComponentInChildren<StorageContainer>(true).container.GetCount(TechType.Quartz)!=0)
                throw new Exception("Saved physical locker or its contents differ");
        }
        if(phase=="reload"){
            Signal(role+"-before-crash");
            if(role=="host"){while(!Has("guest-before-crash"))yield return null;Signal("host-crash-now");}
            yield break;
        }
        if(role=="host"){Signal("host-crash-locker");while(!Has("guest-took-quartz"))yield return null;}
        else{
            var locker=habitat.GetComponentsInChildren<Constructable>(true).Single(c=>c.techType==TechType.SmallLocker);
            string reason;
            if(locker.CanDeconstruct(out reason))throw new Exception("Full locker can be dismantled");
            var item=View().items.Single(i=>i.owner=="B"+box);
            var request=AccessTools.Method(typeof(SharedStation),"Request");
            request.Invoke(SharedStation.Active,new object[]{box,item.id,item.version,"take"});
            while(Quartz()!=1)yield return null;
            request.Invoke(SharedStation.Active,new object[]{box,item.id,item.version,"take"});
            yield return new WaitForSecondsRealtime(3);
            if(Quartz()!=1)throw new Exception("Duplicate withdrawal after crash");
            Signal("guest-took-quartz");
        }
        while(View().items.Any(i=>i.owner=="B"+box))yield return null;
        if(View().items.Count(i=>i.kind=="Quartz")!=1)throw new Exception("Unexpected final ownership");
        var staleSave=new Texture2D(2,2);yield return SaveLoadManager.main.SaveToTemporaryStorageAsync(staleSave);
        Destroy(staleSave);yield return SaveLoadManager.main.SaveToDeepStorageAsync();Signal(role+"-saved-old-locker");
        while(!Has("host-saved-old-locker") || !Has("guest-saved-old-locker"))yield return null;
        if(role=="guest"){
            var locker=habitat.GetComponentsInChildren<Constructable>(true).Single(c=>c.techType==TechType.SmallLocker);
            Player.main.SetPosition(locker.transform.position+Vector3.up);
            var recipe=TechData.GetIngredients(TechType.SmallLocker).ToArray();
            var before=recipe.ToDictionary(x=>x.techType,x=>Inventory.main.container.GetCount(x.techType));
            yield return locker.DeconstructAsync(new TaskResult<bool>(),new TaskResult<string>());
            while(locker)yield return null;
            foreach(var ingredient in recipe){
                while(Inventory.main.container.GetCount(ingredient.techType)<before[ingredient.techType]+ingredient.amount)yield return null;
                File.WriteAllText(Path.Combine(signals,"refund-"+ingredient.techType),(before[ingredient.techType]+ingredient.amount).ToString());
                if(Inventory.main.container.GetCount(ingredient.techType)!=before[ingredient.techType]+ingredient.amount)throw new Exception("Duplicate salvage");
            }
            Signal("locker-dismantled");
        }
        while(!Has("locker-dismantled") || View().boxes.Any(b=>b.id==box))yield return null;
        if(habitat.GetComponentsInChildren<Constructable>(true).Any(c=>c.techType==TechType.SmallLocker))throw new Exception("Locker survived removal");
        yield return CheckBaseUtilities(habitat);
        Signal(role+"-recovery-pass");
    }
}
