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
        var recipes=(TechType[])AccessTools.Method(typeof(SharedStation),"Recipes").Invoke(null,null);
        if(recipes.Length<=6 || Array.IndexOf(recipes,TechType.ComputerChip)<0)throw new Exception("Missing fabricator recipes");
        Logger.LogInfo("Stock locker recipes: "+string.Join(",",recipes.Select(t=>t.ToString()).ToArray()));
        Base habitat=null;StorageContainer bin=null;PowerRelay relay=null;
        if(role=="host"){
            yield return CreateHabitat(created=>habitat=created);
            foreach(var type in new[]{TechType.SmallLocker,TechType.Fabricator}){
                var asset=CraftData.GetPrefabForTechTypeAsync(type,false);yield return asset;
                var obj=Instantiate(asset.GetResult(),habitat.GetComponent<SubRoot>().modulesRoot,false);
                obj.transform.position=habitat.GetComponent<SubRoot>().modulesRoot.position+Vector3.right*(type==TechType.SmallLocker?1:2);
                var c=obj.GetComponent<Constructable>();c._constructed=false;c.constructedAmount=1;c.SetIsInside(true);c.SetState(true,true);
                if(type==TechType.SmallLocker)bin=obj.GetComponentInChildren<StorageContainer>(true);
            }
            var source=new GameObject("QA fabricator supply").AddComponent<PowerSource>();source.transform.SetParent(habitat.transform,false);
            source.maxPower=500;source.power=450;relay=habitat.GetComponent<PowerRelay>();relay.AddInboundPower(source);
            while(!relay.IsPowered())yield return null;
        }
        while(!habitat){habitat=FindObjectsOfType<Base>().FirstOrDefault(b=>b.isPlaced && !b.isGhost && (b.transform.position-site).sqrMagnitude<400);yield return null;}
        var sub=habitat.GetComponent<SubRoot>();
        Player.main.SetCurrentSub(sub);
        foreach(var recipe in recipes){
            if(role=="host"){
                KnownTech.Add(recipe,false,false);
                // Add only missing ingredients, retaining products from earlier recipes in the same locker.
                foreach(var ingredient in TechData.GetIngredients(recipe)){
                    int present=View().items.Count(i=>ItemData.Type(i.kind)==ingredient.techType.ToString() && i.owner=="B"+CargoStore.Id(bin.GetComponentInParent<Constructable>().GetComponent<UniqueIdentifier>().Id));
                    var asset=CraftData.GetPrefabForTechTypeAsync(ingredient.techType,false);yield return asset;
                    for(int i=present;i<ingredient.amount;i++){
                        var item=CraftData.InstantiateFromPrefab(asset.GetResult(),ingredient.techType,true).GetComponent<Pickupable>();
                        item.Pickup(false);if(bin.container.AddItem(item)==null)throw new Exception("Crafting fixture could not add "+item.GetTechType());
                    }
                }
                float before=relay.GetPower();Signal("fabricator-"+recipe);
                while(!Has("guest-made-"+recipe)){
                    if(Has("describe-"+recipe)){
                        var station=SharedStation.Active;
                        Logger.LogInfo("Craft "+recipe+" relay="+relay.GetPower()+" ready="+AccessTools.Method(typeof(SharedStation),"CanUseFabricator").Invoke(null,new object[]{habitat,bin})+" response="+AccessTools.Field(typeof(SharedStation),"response").GetValue(station)+" view="+View().items.Length);
                        throw new Exception("Guest craft did not finish: "+recipe);
                    }
                    yield return null;
                }
                if(Math.Abs(relay.GetPower()-(before-5))>.1)throw new Exception("Wrong energy charge for "+recipe);
            }else{
                BoxView box=null;ItemView[] available=null;
                while(true){
                    if(Has("fabricator-"+recipe) && View()!=null){
                        box=View().boxes.FirstOrDefault(v=>v.tech==(int)TechType.SmallLocker && v.fabricator);
                        if(box!=null){
                            available=View().items.Where(i=>i.owner=="B"+box.id).ToArray();
                            if(TechData.GetIngredients(recipe).All(cost=>available.Count(i=>ItemData.Type(i.kind)==cost.techType.ToString())>=cost.amount))break;
                        }
                    }
                    yield return null;
                }
                // Keep the operator at the test locker while the host receives their updated position.
                var operatorPosition=box.pos+Vector3.up;
                float approach=Time.realtimeSinceStartup+.9f;
                while(Time.realtimeSinceStartup<approach){Player.main.SetPosition(operatorPosition);yield return null;}
                var selected=TechData.GetIngredients(recipe).SelectMany(cost=>available.Where(i=>ItemData.Type(i.kind)==cost.techType.ToString())
                    .OrderBy(i=>i.id,StringComparer.Ordinal).Take(cost.amount)).ToArray();
                var inputs=string.Join(":",selected.Select(i=>i.id+"."+i.version).ToArray());
                var request=AccessTools.Method(typeof(SharedStation),"Request");
                var args=new object[]{box.id,CargoStore.Id(View().world+"|"+box.id+"|"+recipe+"|"+inputs),0,"craft:"+recipe+":"+inputs};
                request.Invoke(SharedStation.Active,args);
                int expected=available.Count(i=>i.kind==recipe.ToString())+TechData.GetCraftAmount(recipe);
                float deadline=Time.realtimeSinceStartup+12;
                while(View().items.Count(i=>i.owner=="B"+box.id && i.kind==recipe.ToString())!=expected){
                    Player.main.SetPosition(operatorPosition);
                    if(Time.realtimeSinceStartup>deadline){
                        Signal("describe-"+recipe);
                        throw new Exception("Craft result missing: "+recipe+" distance="+Vector3.Distance(Player.main.transform.position,box.pos)+" inputs="+inputs+" ledger="+View().items.Length+" status="+AccessTools.Field(typeof(SharedStation),"status").GetValue(SharedStation.Active));
                    }
                    yield return null;
                }
                request.Invoke(SharedStation.Active,args);yield return new WaitForSecondsRealtime(1.5f);
                if(selected.Any(spent=>!View().items.Any(i=>i.id==spent.id && i.owner=="C"+(string)args[1] && i.version==spent.version+1)) ||
                    View().items.Count(i=>i.owner=="B"+box.id)!=available.Length-selected.Length+TechData.GetCraftAmount(recipe))
                    throw new Exception("Inputs or outputs diverged for "+recipe);
                Signal("guest-made-"+recipe);
            }
        }
        Player.main.SetCurrentSub(null);
    }
    IEnumerator HullTest(){
        var habitat=FindObjectsOfType<Base>().First(b=>b.isPlaced && !b.isGhost && (b.transform.position-site).sqrMagnitude<400);
        var flood=habitat.GetComponent<BaseFloodSim>();
        var levels=AccessTools.Field(typeof(BaseFloodSim),"cellWaterLevel");
        if(role=="host"){
            var leak=habitat.GetComponentsInChildren<Leakable>(true).First(l=>l.liveMixin && l.GetComponentsInChildren<VFXSubLeakPoint>(true).Length>0);
            var health=leak.liveMixin;
            health.TakeDamage(health.maxHealth*.8f,leak.transform.position,DamageType.Normal,null);
            AccessTools.Method(typeof(Leakable),"UpdateLeakPoints").Invoke(leak,null);
            if(leak.GetLeakCount()<1)throw new Exception("Hull damage failed to open a native leak");
            float limit=Time.realtimeSinceStartup+15;
            while(!((float[])levels.GetValue(flood)).Any(w=>w>.005f)){
                if(Time.realtimeSinceStartup>limit)throw new Exception("Open leak did not flood a cell");
                yield return null;
            }
            Signal("host-hull-leaking");while(!Has("guest-hull-wet"))yield return null;
            health.AddHealth(health.maxHealth);AccessTools.Method(typeof(Leakable),"UpdateLeakPoints").Invoke(leak,null);
            if(leak.GetLeakCount()!=0)throw new Exception("Hull repair did not seal native leaks");
            Signal("host-hull-repaired");while(!Has("guest-hull-dry"))yield return null;
        }else{
            while(!Has("host-hull-leaking") || !((float[])levels.GetValue(flood)).Any(w=>w>.005f))yield return null;
            Signal("guest-hull-wet");
            while(!Has("host-hull-repaired") || ((float[])levels.GetValue(flood)).Any(w=>w>.001f))yield return null;
            Signal("guest-hull-dry");
        }
    }
    IEnumerator CheckCellPair(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"both loaded worlds",120);
        ReturnToWater(site);
        if(role=="host")yield return CreateHabitat(b=>{});
        Base habitat=null;
        yield return AwaitLoot(()=>{habitat=FindObjectsOfType<Base>().FirstOrDefault(b=>b.isPlaced && !b.isGhost && (b.transform.position-site).sqrMagnitude<400);return habitat;}, "shared habitat for lighting",45);
        yield return CheckCellLighting(habitat);
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_ADJACENT_CELL")=="1"){
            var activeLights=(BaseCellLighting[])AccessTools.Field(typeof(Base),"cellLighting").GetValue(habitat);
            var target=habitat.GetCellPointFromIndex(Array.FindIndex(activeLights,light=>light));
            var adjacent=target+new Int3(0,0,1);
            int index=habitat.GetCellIndex(adjacent);
            var previous=habitat.cells[index];
            Signal(role+"-before-neighbour");
            yield return AwaitLoot(()=>Has("host-before-neighbour") && Has("guest-before-neighbour"),"initial shared layout");
            if(role=="host"){
                habitat.SetCorridor(adjacent,Base.NorthMask|Base.SouthMask,false);
                habitat.RebuildGeometry();
                Signal("host-added-neighbour");
            }else{
                yield return AwaitLoot(()=>Has("host-added-neighbour"),"host rebuilt adjacent corridor");
                if(habitat.cells[index]!=previous)throw new Exception("Fixture missed the stale layout");
                habitat.SetPowered(target,false);
            }
            float deadline=Time.realtimeSinceStartup+45;
            while(habitat.cells[index]==previous || !habitat.unpowered[habitat.GetCellIndex(target)]){
                if(Time.realtimeSinceStartup>deadline)throw new Exception("Adjacent edit on "+role+" target="+target+" neighbour="+previous+" to "+habitat.cells[index]+" dark="+habitat.unpowered[habitat.GetCellIndex(target)]);
                yield return null;
            }
            Signal(role+"-observed-neighbour-and-switch");
            yield return AwaitLoot(()=>Has("host-observed-neighbour-and-switch") && Has("guest-observed-neighbour-and-switch"),"both edits converged");
        }
        Signal(role+"-pass");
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
        yield return CheckCellLighting(habitat);
    }
    IEnumerator CheckCellLighting(Base habitat){
        yield return AwaitLoot(()=>View()!=null && View().utilities!=null && View().utilities.Any(u=>u.unpowered!=null),"cell power in world snapshot",45);
        var lamps=(BaseCellLighting[])AccessTools.Field(typeof(Base),"cellLighting").GetValue(habitat);
        int index=Array.FindIndex(lamps,lamp=>lamp);
        if(index<0)throw new Exception("No controllable base cell");
        var point=habitat.GetCellPointFromIndex(index);
        Signal(role+"-cell-loaded");
        yield return AwaitLoot(()=>Has("guest-cell-loaded") && Has("host-cell-loaded"),"both loaded cell lighting",90);
        if(!lamps[index].cellPowered)throw new Exception("Expected lit base cell before switch");
        if(role=="guest")habitat.SetPowered(point,false);
        yield return AwaitLoot(()=>!lamps[index].cellPowered,"guest switched cell off on "+role,30);
        Signal(role+"-cell-dark");
        yield return AwaitLoot(()=>Has("guest-cell-dark") && Has("host-cell-dark"),"both observed dark cell",30);
        if(role=="host")habitat.SetPowered(point,true);
        yield return AwaitLoot(()=>lamps[index].cellPowered,"host restored cell lighting on "+role,30);
        Signal(role+"-cell-lit");
    }
    static PowerSource Supply(Base b){
        var source=new GameObject("QA power after load").AddComponent<PowerSource>();
        source.transform.SetParent(b.transform,false);source.maxPower=135;source.power=90;
        b.GetComponent<PowerRelay>().AddInboundPower(source);return source;
    }
    IEnumerator CraftBeforeCut(Base habitat,string box){
        var relay=habitat.GetComponent<PowerRelay>();
        if(role=="host"){
            var source=Supply(habitat);
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Fabricator,false);yield return asset;
            var fab=Instantiate(asset.GetResult(),habitat.GetComponent<SubRoot>().modulesRoot,false);
            var furniture=fab.GetComponent<Constructable>();furniture._constructed=false;furniture.constructedAmount=1;furniture.SetIsInside(true);furniture.SetState(true,true);
            var bin=habitat.GetComponentsInChildren<Constructable>().Single(c=>c.techType==TechType.SmallLocker).GetComponentInChildren<StorageContainer>(true);
            fab.transform.position=bin.transform.position+Vector3.right;
            KnownTech.Add(TechType.CopperWire,false,false);
            var copper=CraftData.GetPrefabForTechTypeAsync(TechType.Copper,false);yield return copper;
            for(int i=0;i<2;i++){
                var item=CraftData.InstantiateFromPrefab(copper.GetResult(),TechType.Copper,true).GetComponent<Pickupable>();
                item.Pickup(false);if(bin.container.AddItem(item)==null)throw new Exception("Crafting fixture could not add "+item.GetTechType());
            }
            while(!Has("guest-withdrew-wire"))yield return null;
            if(Math.Abs(relay.GetPower()-85)>.1f)throw new Exception("Wrong charge before cut");
            relay.RemoveInboundPower(source);Destroy(source.gameObject);Destroy(fab);
            Signal("host-verified-craft");
        }else{
            while(!View().boxes.Any(b=>b.id==box && b.fabricator) || View().items.Count(i=>i.owner=="B"+box && i.kind=="Copper")!=2)yield return null;
            var inputs=string.Join(":",View().items.Where(i=>i.owner=="B"+box && i.kind=="Copper").OrderBy(i=>i.id,StringComparer.Ordinal).Select(i=>i.id+"."+i.version).ToArray());
            var request=AccessTools.Method(typeof(SharedStation),"Request");
            request.Invoke(SharedStation.Active,new object[]{box,CargoStore.Id(View().world+"|"+box+"|CopperWire|"+inputs),0,"craft:CopperWire:"+inputs});
            while(!View().items.Any(i=>i.owner=="B"+box && i.kind=="CopperWire"))yield return null;
            var wire=View().items.Single(i=>i.owner=="B"+box && i.kind=="CopperWire");
            request.Invoke(SharedStation.Active,new object[]{box,wire.id,wire.version,"take"});
            while(Inventory.main.container.GetCount(TechType.CopperWire)!=1)yield return null;
            Signal("guest-withdrew-wire");
        }
        while(!Has("host-verified-craft"))yield return null;
    }
    IEnumerator BaseCrash(string phase){
        if(role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_CLEAN_GUEST")=="1"){
            Inventory.main.container.onRemoveItem+=item=>{
                if(item.item && item.item.GetTechType()==TechType.Quartz)
                    File.AppendAllText(Path.Combine(signals,"quartz-removals.txt"),phase+" "+DateTime.UtcNow.ToString("O")+" "+Environment.StackTrace+Environment.NewLine);
            };
        }
        if(role=="host" && phase=="reload"){
            Base b=null;yield return CreateHabitat(v=>b=v);
            File.WriteAllText(Path.Combine(signals,"habitat-id"),b.GetComponent<UniqueIdentifier>().Id);
        }
        Base habitat=null;
        while(phase!="new" && !habitat){habitat=FindObjectsOfType<Base>().FirstOrDefault(b=>b.isPlaced&&!b.isGhost&&(b.transform.position-site).sqrMagnitude<400);yield return null;}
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
                var verifyUntil=Time.realtimeSinceStartup+18;
                string diagnostics=Path.Combine(signals,"after-removal-quartz.txt");
                do{
                    var quartz=View().items.Single(i=>i.kind=="Quartz");
                    var rawQuartz=SharedStation.NativeId(View().world,quartz);
                    var got=Story.StoryGoalManager.main.completedGoals.Contains("DiveLink.Received."+rawQuartz);
                    UniqueIdentifier instance;bool exists=UniqueIdentifier.TryGetIdentifier(rawQuartz,out instance);
                    File.AppendAllText(diagnostics,"count="+Quartz()+" owner="+quartz.owner+" received="+got+" object="+(exists && instance?instance.name:"-")+Environment.NewLine);
                    if(Quartz()!=0)break;
                    yield return new WaitForSecondsRealtime(.5f);
                }while(Time.realtimeSinceStartup<verifyUntil);
                if(Quartz()!=1)throw new Exception("Quartz count after dismantling: "+Quartz());
                while(Inventory.main.container.GetCount(TechType.CopperWire)<1)yield return null;
                if(Inventory.main.container.GetCount(TechType.CopperWire)!=1)throw new Exception("Wire duplicated after rollback");
            }else{
                var source=Supply(habitat);
                while(source.power>85.1f)yield return null;
                yield return new WaitForSecondsRealtime(3);
                if(Math.Abs(source.power-85)>.1f)throw new Exception("Power charge replayed more than once");
                Signal("host-restored-energy-debit");
            }
            while(!Story.StoryGoalManager.main.IsAlanOnboard())yield return null;
            Signal(role+"-restored-story");
            Signal(role+"-removal-persisted");yield break;
        }
        if(phase=="new"){
            Signal(role+"-base-ready");
            while(!Has("guest-base-ready")||!Has("host-base-ready"))yield return null;
            bool cleanGuest=Environment.GetEnvironmentVariable("DIVELINK_QA_CLEAN_GUEST")=="1";
            if(cleanGuest && role=="guest"){
                var task=CraftData.GetPrefabForTechTypeAsync(TechType.Diamond,false);yield return task;
                var gem=CraftData.InstantiateFromPrefab(task.GetResult(),TechType.Diamond,true).GetComponent<Pickupable>();
                gem.Pickup(false);Inventory.main.container.AddItem(gem);
                File.WriteAllText(Path.Combine(signals,"guest-diamond-id"),gem.GetComponent<UniqueIdentifier>().Id);
                var checkpointPosition=Player.main.transform.position;
                File.WriteAllText(Path.Combine(signals,"guest-checkpoint-pos"),JsonUtility.ToJson(checkpointPosition));
            }
            var image=new Texture2D(2,2);yield return SaveNativeCheckpoint(image);
            if(cleanGuest){
                if(role=="guest"){
                    while((string)AccessTools.Field(typeof(DivePlugin),"vaultNotice").GetValue(FindObjectOfType<DivePlugin>())!="Сохранение друга записано у хоста.")yield return new WaitForSecondsRealtime(1);
                    Signal("guest-checkpoint-confirmed");
                }else while(!Has("guest-checkpoint-confirmed"))yield return null;
            }
            Signal(role+"-pass");Application.Quit();yield break;
        }
        if(phase=="crash" && role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_CLEAN_GUEST")=="1"){
            float bagLimit=Time.realtimeSinceStartup+24;
            while(Inventory.main.container.GetCount(TechType.AluminumOxide)<1 && Time.realtimeSinceStartup<bagLimit)yield return null;
            var gems=Inventory.main.container.GetItems(TechType.Diamond);
            if(gems==null || gems.Count!=1 || gems[0].item.GetComponent<UniqueIdentifier>().Id!=File.ReadAllText(Path.Combine(signals,"guest-diamond-id")))throw new Exception("Clean guest backpack or unique identity differs");
            var drift=Vector3.Distance(Player.main.transform.position,JsonUtility.FromJson<Vector3>(File.ReadAllText(Path.Combine(signals,"guest-crash-position"))));
            File.WriteAllText(Path.Combine(signals,"guest-clean-position-delta"),drift.ToString("R"));
            if(drift>2)throw new Exception("Clean guest arrival drift "+drift);
            var rubies=Inventory.main.container.GetItems(TechType.AluminumOxide);
            if(rubies==null||rubies.Count!=1||rubies[0].item.GetComponent<UniqueIdentifier>().Id!=File.ReadAllText(Path.Combine(signals,"guest-live-ruby")))throw new Exception("Fresh guest did not recover the unsaved ruby");
            Signal("guest-clean-backpack-restored");
        }
        if(phase=="reload" && role=="host")Signal("host-reload-berth");
        // Keep a separate native mineral in the rollback so a lost inventory save must replay its delivery.
        var saltPrefab=CraftData.GetPrefabForTechTypeAsync(TechType.Salt,false);yield return saltPrefab;
        var saltObj=Instantiate(saltPrefab.GetResult(),site+Vector3.forward*2,Quaternion.identity);
        var salt=saltObj.GetComponent<Pickupable>();var rigid=saltObj.GetComponent<Rigidbody>();
        if(rigid)rigid.isKinematic=true;
        Player.main.SetPosition(saltObj.transform.position+Vector3.up);
        yield return new WaitForSecondsRealtime(2);
        if(phase=="reload"){
            Signal(role+"-salt-loaded");
            while(!Has("host-salt-loaded") || !Has("guest-salt-loaded"))yield return null;
            // The other client can finish loading much later. Approach the actual
            // pickup again after both are ready and let the peer receive that position.
            ReturnToWater(saltObj.transform.position+Vector3.up);
            Signal(role+"-approached-salt");
            yield return AwaitLoot(()=>Has("guest-approached-salt") && Has("host-approached-salt"),"both divers approached salt",60);
            yield return new WaitForSecondsRealtime(2);
            if(role=="guest"){
                if(!saltObj.activeInHierarchy || Vector3.Distance(Player.main.transform.position,saltObj.transform.position)>3)
                    throw new Exception("Salt not within reach after reload: visible="+saltObj.activeInHierarchy+" diver="+Player.main.transform.position+" salt="+saltObj.transform.position);
                salt.OnHandClick(Player.main.GetComponent<GUIHand>());
                yield return AwaitLoot(()=>Inventory.main.container.GetCount(TechType.Salt)==1,"shared salt in native backpack after reload",20);
                Signal("guest-salt-in-native-backpack");
            }else yield return AwaitLoot(()=>Has("guest-salt-in-native-backpack"),"guest picked up salt after reload",40);
        }else{
            if(role=="guest")while(Inventory.main.container.GetCount(TechType.Salt)<1)yield return null;
            while(saltObj.activeSelf)yield return null;
            if(Inventory.main.container.GetCount(TechType.Salt)!=(role=="guest"?1:0))throw new Exception("Rollback duplicated salt");
            Signal(role+"-salt-rollback");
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
            if(role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_CLEAN_GUEST")=="1"){
                var asset=CraftData.GetPrefabForTechTypeAsync(TechType.AluminumOxide,false);yield return asset;
                var ruby=CraftData.InstantiateFromPrefab(asset.GetResult(),TechType.AluminumOxide,true).GetComponent<Pickupable>();
                ruby.Pickup(false);Inventory.main.container.AddItem(ruby);
                string rubyId=ruby.GetComponent<UniqueIdentifier>().Id;File.WriteAllText(Path.Combine(signals,"guest-live-ruby"),rubyId);
                var hostConfig=Path.Combine(signals,"host","BepInEx","config","DiveLink");
                while(!Directory.GetFiles(hostConfig,"*.bag",SearchOption.AllDirectories).Any(path=>System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(File.ReadAllText(path))).Contains(rubyId)))yield return new WaitForSecondsRealtime(.2f);
                var disk=Path.Combine(root,"saves",SaveLoadManager.main.GetCurrentSlot(),"scene-objects.bin");
                if(System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(disk)).Contains(rubyId))throw new Exception("Ruby already present in native checkpoint");
                Signal("guest-ruby-confirmed-before-native-save");
                yield return new WaitForSecondsRealtime(1);
                File.WriteAllText(Path.Combine(signals,"guest-crash-position"),JsonUtility.ToJson(Player.main.transform.position));
            }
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
        var staleSave=new Texture2D(2,2);yield return SaveNativeCheckpoint(staleSave);Signal(role+"-saved-old-locker");
        while(!Has("host-saved-old-locker") || !Has("guest-saved-old-locker"))yield return null;
        if(role=="guest")Story.StoryGoalManager.main.OnGoalComplete(Story.StoryGoalManager.main.alanDownloadedGoal);
        while(!Story.StoryGoalManager.main.IsAlanOnboard())yield return null;
        yield return CraftBeforeCut(habitat,box);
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
