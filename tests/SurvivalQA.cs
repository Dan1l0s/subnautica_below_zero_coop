using System;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA {
    static bool WeatherLease(){
        var type=AccessTools.TypeByName("BelowZeroDive.Expedition");
        var weather=AccessTools.Field(type,"Weather").GetValue(AccessTools.Field(type,"Active").GetValue(null));
        return (bool)AccessTools.PropertyGetter(weather.GetType(),"FollowsHost").Invoke(weather,null);
    }
    IEnumerator GroundRollback(string phase){
        var own=role=="guest"?TechType.Quartz:TechType.Battery;
        var other=role=="guest"?"host":"guest";
        var bag=Inventory.main.container;
        var state=AccessTools.Field(typeof(LooseCargo),"state");
        if(phase=="new"){
            yield return EquipDiveTank();
            Player.main.SetPosition(site+(role=="host"?Vector3.right:Vector3.left));
            var prefab=CraftData.GetPrefabForTechTypeAsync(own,false);yield return prefab;
            var item=CraftData.InstantiateFromPrefab(prefab.GetResult(),own,true).GetComponent<Pickupable>();
            if(own==TechType.Battery)item.GetComponent<Battery>().charge=37;
            item.Pickup(false);bag.AddItem(item);
            File.WriteAllText(Path.Combine(signals,role+"-original"),item.GetComponent<UniqueIdentifier>().Id);
            var image=new Texture2D(2,2);
            yield return SaveNativeCheckpoint(image);
            Signal(role+"-baseline-saved");
            while(!Has(other+"-baseline-saved"))yield return null;
            Signal(role+"-pass");Application.Quit();yield break;
        }
        string raw=File.ReadAllText(Path.Combine(signals,role+"-original"));
        if(phase=="reload"){
            Signal(role+"-reload-berth");
            while(!Has(other+"-reload-berth"))yield return null;
            var item=bag.GetItems(own).First(x=>x.item.GetComponent<UniqueIdentifier>().Id==raw).item;
            if(!(bool)AccessTools.Method(typeof(Inventory),"InternalDropItem").Invoke(Inventory.main,new object[]{item,true,false}))throw new Exception("Cannot drop restored item");
            while(FindObjectsOfType<LooseCargo>().Length!=2)yield return null;
            Signal(role+"-floor-committed");
            while(!Has(other+"-floor-committed"))yield return null;
            if(role=="host")Signal("host-crash-now");
            yield break;
        }
        if(phase=="crash"){
            if(role=="host")Signal("host-crash-locker");
            while(FindObjectsOfType<LooseCargo>().Length!=2)yield return null;
            if(bag.GetCount(own)!=0)throw new Exception("Native rollback duplicated original "+own);
            Signal(role+"-floor-reloaded");
            while(!Has(other+"-floor-reloaded"))yield return null;
            string id=CargoStore.Id(File.ReadAllText(Path.Combine(signals,other+"-original")));
            var cargo=FindObjectsOfType<LooseCargo>().First(c=>((ItemView)state.GetValue(c)).id==id);
            Player.main.SetPosition(cargo.transform.position+Vector3.up);
            var target=role=="guest"?TechType.Battery:TechType.Quartz;
            cargo.OnHandClick(Player.main.GetComponent<GUIHand>());
            cargo.OnHandClick(Player.main.GetComponent<GUIHand>());
            while(bag.GetCount(target)!=1)yield return null;
            Signal(role+"-recovery-pass");yield break;
        }
        if(role=="host")Signal("host-ground-rejoined");
        if(role=="guest")while(!Has("host-ground-rejoined"))yield return null;
        var wanted=role=="guest"?TechType.Battery:TechType.Quartz;
        float end=Time.realtimeSinceStartup+30;
        while((bag.GetCount(wanted)!=1 || bag.GetCount(own)!=0) && Time.realtimeSinceStartup<end)yield return null;
        yield return new WaitForSecondsRealtime(3);
        if(bag.GetCount(wanted)!=1 || bag.GetCount(own)!=0 || FindObjectsOfType<LooseCargo>().Length!=0)throw new Exception("Loose cargo rollback mismatch "+role);
        if(wanted==TechType.Battery && Mathf.Abs(bag.GetItems(wanted).First().item.GetComponent<Battery>().charge-37)>.01f)throw new Exception("Rollback changed battery charge");
        Signal(role+"-removal-persisted");
    }
    IEnumerator ComparePod(){
        var pod=FindObjectOfType<LifepodDrop>();
        if(!pod){
            var request=UWE.PrefabDatabase.GetPrefabAsync("5c6464c0-96e8-45dc-92ba-a68adb32017a");yield return request;
            GameObject prefab;if(!request.TryGetPrefab(out prefab))throw new Exception("Missing native drop pod");
            pod=Instantiate(prefab,site+Vector3.left*8,Quaternion.Euler(0,33,0)).GetComponent<LifepodDrop>();
            pod.dropComplete=true;
        }
        while(!pod.dropComplete)yield return null;
        var exit=pod.GetComponentsInChildren<Transform>(true).FirstOrDefault(t=>t.name.IndexOf("exit",StringComparison.OrdinalIgnoreCase)>=0);
        if(!exit)throw new Exception("Native pod exit missing");
        var file=Path.Combine(signals,"pod-exit");
        if(role=="host")File.WriteAllText(file,JsonUtility.ToJson(new BoxView{pos=exit.position,rot=exit.rotation}));
        while(!File.Exists(file))yield return null;
        if(role=="guest"){
            var tr=pod.transform;
            tr.SetPositionAndRotation(tr.position+Vector3.right*8,Quaternion.AngleAxis(163,Vector3.up)*tr.rotation);
            var reference=JsonUtility.FromJson<BoxView>(File.ReadAllText(file));
            float limit=Time.realtimeSinceStartup+18;
            while(Time.realtimeSinceStartup<limit && (Vector3.Distance(reference.pos,exit.position)>.02f || Quaternion.Angle(reference.rot,exit.rotation)>.2f))yield return null;
            if(Vector3.Distance(reference.pos,exit.position)>.02f || Quaternion.Angle(reference.rot,exit.rotation)>.2f)
                throw new Exception("Native pod exit pose differs: "+exit.name+" "+exit.position+" host "+reference.pos);
            Signal("guest-verified-pod-exit");
        }
        while(!Has("guest-verified-pod-exit"))yield return null;
    }
    IEnumerator HandPlantTrip(){
        var type=TechType.GenericRibbon;
        var prefab=CraftData.GetPrefabForTechTypeAsync(type,false);yield return prefab;
        var point=site+Vector3.right*2;
        var plant=Instantiate(prefab.GetResult(),point,Quaternion.identity);
        Player.main.SetPosition(point+Vector3.up);
        int before=Inventory.main.container.GetCount(type);
        Signal(role+"-ribbon-present");
        while(!Has("host-ribbon-present") || !Has("guest-ribbon-present"))yield return null;
        yield return new WaitForSecondsRealtime(2);
        if(role=="host"){
            var hand=Player.main.GetComponent<GUIHand>();
            var fruit=plant.GetComponentInChildren<PickPrefab>();
            if(fruit)fruit.OnHandClick(hand);
            else plant.GetComponentInChildren<Pickupable>().OnHandClick(hand);
            float start=Time.realtimeSinceStartup;
            yield return AwaitLoot(()=>Inventory.main.container.GetCount(type)==before+1,"ribbon collected by host");
            File.WriteAllText(Path.Combine(signals,"host-ribbon-pickup-seconds"),(Time.realtimeSinceStartup-start).ToString("F3"));
            Signal("host-picked-ribbon");
        }else{
            while(!Has("host-picked-ribbon"))yield return null;
            yield return AwaitLoot(()=>!plant || !plant.activeInHierarchy ||
                (!plant.GetComponentInChildren<PickPrefab>() && !plant.GetComponentInChildren<Pickupable>()),"guest plant disappeared");
            if(Inventory.main.container.GetCount(type)!=before)throw new Exception("Guest received a duplicate ribbon");
            Signal("guest-ribbon-removed");
        }
        while(!Has("guest-ribbon-removed"))yield return null;
    }
    IEnumerator CompareMinerals(){
        yield return HandPlantTrip();
        var point=site+new Vector3(1.4f,.7f,1.5f);
        var type=role=="host"?TechType.Quartz:TechType.Diamond;
        var asset=CraftData.GetPrefabForTechTypeAsync(type,false);yield return asset;
        var obj=Instantiate(asset.GetResult(),point,Quaternion.identity);
        var rigid=obj.GetComponent<Rigidbody>();if(rigid)rigid.isKinematic=true;
        Signal(role+"-natural-fixture");
        while(!Has("host-natural-fixture") || !Has("guest-natural-fixture"))yield return null;
        if(role=="guest"){
            float limit=Time.realtimeSinceStartup+35;
            while(Time.realtimeSinceStartup<limit){
                if(!obj.activeSelf && FindObjectsOfType<Pickupable>().Any(item=>item.GetTechType()==TechType.Quartz && Vector3.Distance(item.transform.position,point)<.3f))break;
                yield return new WaitForSecondsRealtime(.25f);
            }
            if(obj.activeSelf || !FindObjectsOfType<Pickupable>().Any(item=>item.GetTechType()==TechType.Quartz && Vector3.Distance(item.transform.position,point)<.3f))throw new Exception("Guest mineral population differs from host");
            Signal("guest-verified-quartz");
        }
        while(!Has("guest-verified-quartz"))yield return null;
        var areaFile=Path.Combine(signals,"sampled-seafloor");
        if(role=="host"){
            BreakableResource rock=null;
            var naturalObjects=AccessTools.Method(typeof(Harvest),"Natural");
            var keyOf=AccessTools.Method(typeof(Harvest),"RockKey");
            foreach(var dive in new[]{new Vector3(60,-31,-67),new Vector3(83,-39,-51),new Vector3(36,-33,-39),new Vector3(71,-30,-88)}){
                Player.main.SetPosition(dive+Vector3.up*2);
                AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
                yield return new WaitForSecondsRealtime(4);
                var deposits=((System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string,GameObject>>)
                    naturalObjects.Invoke(Harvest.Active,new object[]{dive})).Where(p=>p.Value && p.Value.activeInHierarchy).ToArray();
                rock=FindObjectsOfType<BreakableResource>().Where(r=>r && Vector3.Distance(r.transform.position,dive)<100 && keyOf.Invoke(null,new object[]{r})!=null)
                    .OrderByDescending(r=>deposits.Count(p=>Vector3.Distance(p.Value.transform.position,r.transform.position)<26)).FirstOrDefault();
                if(rock)break;
            }
            if(!rock)throw new Exception("Survey did not encounter a supported natural outcrop in four streamed cells");
            File.WriteAllText(areaFile,JsonUtility.ToJson(new BoxView{pos=rock.transform.position}));
        }
        while(!File.Exists(areaFile))yield return null;
        var seafloor=JsonUtility.FromJson<BoxView>(File.ReadAllText(areaFile)).pos;
        Player.main.SetPosition(seafloor+Vector3.up*2+(role=="guest"?Vector3.right:Vector3.zero));
        AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
        yield return new WaitForSecondsRealtime(5);
        var natural=AccessTools.Method(typeof(Harvest),"Natural");
        Func<string[]> population=()=>((System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string,GameObject>>)
            natural.Invoke(Harvest.Active,new object[]{seafloor})).Where(pair=>pair.Value && pair.Value.activeInHierarchy &&
                Vector3.Distance(pair.Value.transform.position,seafloor)<30).Select(pair=>pair.Key).Distinct().OrderBy(key=>key,StringComparer.Ordinal).ToArray();
        var listPath=Path.Combine(signals,"host-native-resources");
        if(role=="host")File.WriteAllLines(listPath,population());
        while(!File.Exists(listPath))yield return null;
        var expected=File.ReadAllLines(listPath);
        var supported=(System.Collections.Generic.HashSet<string>)AccessTools.Field(typeof(HarvestLedger),"OutcropTypes").GetValue(null);
        if(expected.Length<2 || !expected.Any(k=>supported.Contains(k.Split(':')[0])))throw new Exception("No streamed outcrops in natural loot comparison");
        if(role=="guest"){
            float deadline=Time.realtimeSinceStartup+20;
            while(!population().SequenceEqual(expected) && Time.realtimeSinceStartup<deadline)yield return new WaitForSecondsRealtime(.3f);
            var actual=population();File.WriteAllLines(Path.Combine(signals,"guest-native-resources"),actual);
            if(!actual.SequenceEqual(expected))throw new Exception("Mineral/outcrop population mismatch, missing="+string.Join(",",expected.Except(actual).Take(4).ToArray())+" extra="+string.Join(",",actual.Except(expected).Take(4).ToArray()));
            Signal("guest-compared-native-population");
        }
        while(!Has("guest-compared-native-population"))yield return null;
    }
    IEnumerator QuartzDropTrip(){
        yield return EquipDiveTank();
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"two divers",120);
        var origin=new Vector3(45,-6,-75);
        ReturnToWater(origin+Vector3.right*(role=="host"?-1.6f:1.6f));
        var prefab=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return prefab;
        int initial=Quartz();
        if(role=="host"){
            var q=CraftData.InstantiateFromPrefab(prefab.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>();
            q.Pickup(false);Inventory.main.container.AddItem(q);
        }
        var drop=AccessTools.Method(typeof(Inventory),"InternalDropItem");
        var state=AccessTools.Field(typeof(LooseCargo),"state");
        foreach(string sender in new[]{"host","guest"}){
            bool throwing=role==sender;
            ReturnToWater(origin+Vector3.right*(throwing?-1.6f:1.6f));
            MainCameraControl.main.LookAt(origin+Vector3.forward*5);
            yield return new WaitForSecondsRealtime(.8f);
            Signal(role+"-watch-"+sender);
            yield return AwaitLoot(()=>Has("host-watch-"+sender) && Has("guest-watch-"+sender),"ready for throw");
            if(throwing){
                if(Quartz()!=initial+1)throw new Exception("Missing quartz before throw");
                var item=Inventory.main.container.GetItems(TechType.Quartz).Last().item;
                var id=CargoStore.Id(item.GetComponent<UniqueIdentifier>().Id);
                if(!(bool)drop.Invoke(Inventory.main,new object[]{item,true,false}))throw new Exception("Native drop rejected");
                File.WriteAllText(Path.Combine(signals,sender+"-throw-id"),id);
            }
            yield return AwaitLoot(()=>Has(sender+"-throw-id"),"drop identity");
            string wanted=File.ReadAllText(Path.Combine(signals,sender+"-throw-id"));
            Func<LooseCargo[]> visible=()=>FindObjectsOfType<LooseCargo>().Where(c=>((ItemView)state.GetValue(c)).id==wanted).ToArray();
            yield return AwaitLoot(()=>visible().Length==1,"one visible quartz");
            var target=visible()[0];
            Signal(role+"-visible-"+sender);
            yield return AwaitLoot(()=>Has("host-visible-"+sender) && Has("guest-visible-"+sender),"both observe sinking");
            var trace=new System.Collections.Generic.List<string>();
            var start=Time.realtimeSinceStartup;var first=target.transform.position;var prev=first;float maxStep=0,up=0;
            var reference=throwing && role=="host"?CraftData.InstantiateFromPrefab(prefab.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>():null;
            if(reference){
                reference.Pickup(false);
                reference.Drop(first+Vector3.forward*2,Vector3.zero,true);
            }
            float referenceY=reference?reference.transform.position.y:0;
            while(Time.realtimeSinceStartup-start<2.5f){
                if(!target)throw new Exception("Falling quartz vanished");
                var v=target.transform.position;
                trace.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,"{0},{1:F4},{2:F4},{3:F4}",DateTime.UtcNow.Ticks,v.x,v.y,v.z));
                maxStep=Mathf.Max(maxStep,Vector3.Distance(prev,v));up+=Mathf.Max(0,v.y-prev.y);prev=v;
                yield return null;
            }
            File.WriteAllLines(Path.Combine(signals,role+"-"+sender+"-trajectory.csv"),trace.ToArray());
            float fall=first.y-prev.y;
            File.WriteAllText(Path.Combine(signals,role+"-"+sender+"-motion"),"fall="+fall+" maxStep="+maxStep+" upward="+up+
                (reference?" nativeFall="+(referenceY-reference.transform.position.y):""));
            if(reference){
                float nativeFall=referenceY-reference.transform.position.y;
                Destroy(reference.gameObject);
                if(nativeFall<.5f)throw new Exception("Native control did not sink in open water");
                File.WriteAllText(Path.Combine(signals,"native-quartz-depth"),nativeFall.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            yield return AwaitLoot(()=>Has("native-quartz-depth"),"native reference");
            float nativeDistance=float.Parse(File.ReadAllText(Path.Combine(signals,"native-quartz-depth")),System.Globalization.CultureInfo.InvariantCulture);
            if(Mathf.Abs(fall-nativeDistance)>nativeDistance*.25f)throw new Exception("Fall differs from native control: "+fall+" vs "+nativeDistance);
            if(fall<.20f || maxStep>.5f || up>.20f)throw new Exception("Quartz trajectory failed: "+fall+" / "+maxStep+" / "+up);
            if(Quartz()!=initial)throw new Exception("Inventory retained a copy during drop");
            Signal(role+"-tracked-"+sender);
            yield return AwaitLoot(()=>Has("host-tracked-"+sender) && Has("guest-tracked-"+sender),"both measured");
            if(!throwing){
                var hand=Player.main.GetComponent<GUIHand>();
                float end=Time.realtimeSinceStartup+12;bool clicked=false;
                while(target && !clicked && Time.realtimeSinceStartup<end){
                    Player.main.SetPosition(target.transform.position+Vector3.back*1.2f);
                    MainCameraControl.main.LookAt(target.transform.position);
                    yield return null;
                    var aimed=hand.GetActiveTarget();
                    if(aimed && aimed.GetComponentInParent<LooseCargo>()==target){
                        target.OnHandClick(hand);target.OnHandClick(hand);clicked=true;
                    }
                }
                if(!clicked)throw new Exception("Could not target falling quartz with native hand");
            }
            yield return AwaitLoot(()=>visible().Length==0 && Quartz()==initial+(throwing?0:1),"one owner after pickup",25);
            yield return new WaitForSecondsRealtime(2);
            if(visible().Length!=0 || Quartz()!=initial+(throwing?0:1))throw new Exception("Duplicate after repeat pickup");
            Signal(role+"-claimed-"+sender);
            yield return AwaitLoot(()=>Has("host-claimed-"+sender) && Has("guest-claimed-"+sender),"one pickup both sides");
        }
        Signal(role+"-pass");
    }
    IEnumerator GroundItems(){
        yield return EquipDiveTank();
        while(!Has("host-ready")||!Has("guest-ready"))yield return null;
        yield return ComparePod();
        yield return CompareMinerals();
        Player.main.SetPosition(site+(role=="host"?Vector3.right:Vector3.left));
        yield return new WaitForSecondsRealtime(1);
        var kind=role=="host"?TechType.Quartz:TechType.Battery;
        var asset=CraftData.GetPrefabForTechTypeAsync(kind,false);yield return asset;
        var obj=CraftData.InstantiateFromPrefab(asset.GetResult(),kind,true);
        if(kind==TechType.Battery)obj.GetComponent<Battery>().charge=37;
        var pickup=obj.GetComponent<Pickupable>();pickup.Pickup(false);
        int count=Inventory.main.container.GetCount(kind);
        Inventory.main.container.AddItem(pickup);
        var uid=CargoStore.Id(obj.GetComponent<UniqueIdentifier>().Id);
        File.WriteAllText(Path.Combine(signals,role+"-drop-id"),uid);
        var drop=AccessTools.Method(typeof(Inventory),"InternalDropItem");
        if(!(bool)drop.Invoke(Inventory.main,new object[]{pickup,true,false}) || Inventory.main.container.GetCount(kind)!=count)
            throw new Exception("Native backpack did not commit drop "+kind);
        var other=role=="host"?"guest":"host";
        while(!Has(other+"-drop-id"))yield return null;
        string desired=File.ReadAllText(Path.Combine(signals,other+"-drop-id"));
        var partnerItem=role=="host"?TechType.Battery:TechType.Quartz;
        int before=Inventory.main.container.GetCount(partnerItem);
        float end=Time.realtimeSinceStartup+16;
        LooseCargo target=null;
        var state=AccessTools.Field(typeof(LooseCargo),"state");
        while(!target && Time.realtimeSinceStartup<end){
            target=FindObjectsOfType<LooseCargo>().FirstOrDefault(t=>((ItemView)state.GetValue(t)).id==desired);
            yield return null;
        }
        if(!target || target.GetComponentsInChildren<MeshRenderer>().Length==0)throw new Exception("Physical pickup not visible "+partnerItem);
        Player.main.SetPosition(target.transform.position+Vector3.back*1.2f);
        MainCameraControl.main.LookAt(target.transform.position);
        Signal(role+"-sees-ground-item");
        while(!Has("host-sees-ground-item")||!Has("guest-sees-ground-item"))yield return null;
        yield return new WaitForSecondsRealtime(.6f);
        if(!target.GetComponent<Rigidbody>())throw new Exception("Loose cargo has no physics body");
        Player.main.SetPosition(target.transform.position+Vector3.back*.75f);
        yield return new WaitForSecondsRealtime(.25f);
        target.OnHandClick(Player.main.GetComponent<GUIHand>());
        target.OnHandClick(Player.main.GetComponent<GUIHand>());
        end=Time.realtimeSinceStartup+15;
        while(Inventory.main.container.GetCount(partnerItem)==before && Time.realtimeSinceStartup<end)yield return null;
        if(Inventory.main.container.GetCount(partnerItem)!=before+1)throw new Exception("Loose item was lost or duplicated");
        if(partnerItem==TechType.Battery && !Inventory.main.container.GetItems(partnerItem).Any(x=>Math.Abs(x.item.GetComponent<Battery>().charge-37)<.01f))throw new Exception("Loose battery lost charge");
        yield return new WaitForSecondsRealtime(3);
        if(FindObjectsOfType<LooseCargo>().Any(t=>((ItemView)state.GetValue(t)).id==desired))throw new Exception("Claimed drop still visible");
        Signal(role+"-recovered-item");
        while(!Has("host-recovered-item") || !Has("guest-recovered-item"))yield return null;
        Signal(role+"-pass");
    }
    IEnumerator FruitTrip(){
        yield return EquipDiveTank();
        while(!Has("host-ready")||!Has("guest-ready"))yield return null;
        var land=new Vector3(-305,19,263);
        Player.main.SetPosition(land+Vector3.up*2);AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
        if(role=="host")DayNightCycle.main.SetDayNightTime(.45f);
        yield return new WaitForSecondsRealtime(5);
        if(role=="host"){
            RaycastHit hit;
            if(!Physics.Raycast(land+Vector3.forward*4+Vector3.up*8,Vector3.down,out hit,30,~0,QueryTriggerInteraction.Ignore))throw new Exception("Missing ground at pepper site");
            File.WriteAllText(Path.Combine(signals,"pepper-site"),JsonUtility.ToJson(hit.point));
        }
        while(!Has("pepper-site"))yield return null;
        var point=JsonUtility.FromJson<Vector3>(File.ReadAllText(Path.Combine(signals,"pepper-site")));
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.HeatFruitPlant,false);yield return asset;
        var tree=Instantiate(asset.GetResult(),point,Quaternion.identity);
        var plant=tree.GetComponentInChildren<FruitPlant>(true);
        if(!plant)throw new Exception("Pepper plant prefab has no fruit producer");
        yield return new WaitForSecondsRealtime(1);
        if(plant.fruits==null || plant.fruits.Length==0)throw new Exception("Pepper plant has no harvestable fruit");
        plant.fruitSpawnEnabled=true;plant.fruitSpawnInterval=14;
        var fruit=plant.fruits.First(f=>f && !f.destroyOnPicked && ItemData.Fruit(f.pickTech.ToString()));
        fruit.SetPickedState(false);
        var bag=Inventory.main.container;int before=bag.GetCount(fruit.pickTech);
        Player.main.SetPosition(point+new Vector3(role=="host"?1.5f:-1.5f,1.1f,-2.3f));
        MainCameraControl.main.LookAt(fruit.transform.position);
        yield return new WaitForSecondsRealtime(1);
        MainCameraControl.main.LookAt(fruit.transform.position);
        Signal(role+"-plant-ready");
        while(!Has("host-plant-ready")||!Has("guest-plant-ready"))yield return null;
        fruit.OnHandClick(Player.main.GetComponent<GUIHand>());
        float until=Time.realtimeSinceStartup+9;
        while(!fruit.GetPickedState() && Time.realtimeSinceStartup<until)yield return null;
        if(!fruit.GetPickedState())throw new Exception("Shared pepper remained on stem");
        yield return new WaitForSecondsRealtime(4);
        File.WriteAllText(Path.Combine(signals,role+"-first-fruit"),(bag.GetCount(fruit.pickTech)-before).ToString());
        while(!Has("host-first-fruit") || !Has("guest-first-fruit"))yield return null;
        if(int.Parse(File.ReadAllText(Path.Combine(signals,"host-first-fruit")))+int.Parse(File.ReadAllText(Path.Combine(signals,"guest-first-fruit")))!=1)throw new Exception("One fruit produced multiple awards");
        until=Time.realtimeSinceStartup+25;
        while(fruit.GetPickedState() && Time.realtimeSinceStartup<until)yield return null;
        if(fruit.GetPickedState())throw new Exception("Harvested fruit did not regrow");
        Signal(role+"-regrown");
        while(!Has("host-regrown") || !Has("guest-regrown"))yield return null;
        if(bag.GetCount(fruit.pickTech)==before)fruit.OnHandClick(Player.main.GetComponent<GUIHand>());
        until=Time.realtimeSinceStartup+12;
        while((!fruit.GetPickedState() || bag.GetCount(fruit.pickTech)!=before+1) && Time.realtimeSinceStartup<until)yield return null;
        if(!fruit.GetPickedState() || bag.GetCount(fruit.pickTech)!=before+1)throw new Exception("Second harvest did not reach other backpack");
        var pair=plant.fruits.Where(f=>f && f!=fruit && !f.destroyOnPicked && ItemData.Fruit(f.pickTech.ToString())).Take(2).ToArray();
        if(pair.Length==2){
            plant.fruitSpawnInterval=7;
            if(role=="host"){
                foreach(var next in pair){next.SetPickedState(false);next.OnHandClick(Player.main.GetComponent<GUIHand>());}
            }
            until=Time.realtimeSinceStartup+5;
            while(pair.Any(f=>!f.GetPickedState()) && Time.realtimeSinceStartup<until)yield return null;
            if(pair.Any(f=>!f.GetPickedState()))throw new Exception("Concurrent harvest of two stems missing");
            until=Time.realtimeSinceStartup+40;
            while(pair.All(f=>f.GetPickedState()) && Time.realtimeSinceStartup<until)yield return null;
            if(pair.Count(f=>!f.GetPickedState())!=1)throw new Exception("Both fruits returned in one regrowth period");
            while(pair.Any(f=>f.GetPickedState()) && Time.realtimeSinceStartup<until)yield return null;
            if(pair.Any(f=>f.GetPickedState()))throw new Exception("Second stem failed to regrow");
            Signal(role+"-two-stems-regrown");
        }
        Signal(role+"-pass");
    }
    IEnumerator BedTrip(){
        yield return EquipDiveTank();
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var beach=new Vector3(-305,19,263);
        Player.main.SetPosition(beach+Vector3.up);
        AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
        yield return new WaitForSecondsRealtime(6);
        var origin=Player.main.transform.position+Vector3.forward*2;
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Bed1,false);yield return asset;
        var obj=Instantiate(asset.GetResult(),origin,Quaternion.identity);
        var bed=obj.GetComponentInChildren<Bed>(true);
        var c=obj.GetComponentInChildren<Constructable>();
        if(c)c.SetState(true);
        Player.main.SetPosition(origin+Vector3.right*1.3f+Vector3.up*.5f);
        Player.main.timeLastSleep=-100000;
        MainCameraControl.main.LookAt(origin);
        yield return new WaitForSecondsRealtime(1);
        Signal(role+"-beside-bed");
        while(!Has("host-beside-bed")||!Has("guest-beside-bed"))yield return null;
        var hand=Player.main.GetComponent<GUIHand>();
        if(role=="guest"){
            bed.OnHandClick(hand);yield return new WaitForSecondsRealtime(1);
            if(Player.main.cinematicModeActive || DayNightCycle.main.IsInSkipTimeMode())throw new Exception("One player advanced the clock");
            Signal("guest-voted");
        }else{
            while(!Has("guest-voted"))yield return null;
            bed.OnHandClick(hand);
        }
        float limit=Time.realtimeSinceStartup+15;
        while(!DayNightCycle.main.IsInSkipTimeMode() && Time.realtimeSinceStartup<limit)yield return null;
        if(!DayNightCycle.main.IsInSkipTimeMode())throw new Exception("Native sleep did not begin "+role+" at "+Player.main.transform.position+" bed "+origin+" underwater="+Player.main.IsUnderwater());
        Signal(role+"-asleep");
        double start=DayNightCycle.main.timePassed;
        limit=Time.realtimeSinceStartup+20;
        while((Player.main.cinematicModeActive || DayNightCycle.main.IsInSkipTimeMode()) && Time.realtimeSinceStartup<limit)yield return null;
        if(Player.main.cinematicModeActive || DayNightCycle.main.timePassed-start<60 || !Player.main.IsAlive())throw new Exception("Wake failed or clock did not advance");
        Signal(role+"-awake");
        while(!Has("host-awake") || !Has("guest-awake"))yield return null;
        Signal(role+"-pass");
    }
    IEnumerator SurvivalRespawn(){
        yield return EquipDiveTank();
        while(!Has("host-ready")||!Has("guest-ready"))yield return null;
        var network=(DiveLink)AccessTools.Field(typeof(SharedStation),"link").GetValue(SharedStation.Active);
        Base habitat=null;yield return CreateHabitat(b=>habitat=b);
        var home=habitat.GetComponent<SubRoot>();
        if(!home.GetRespawnPoint()){
            var berth=new GameObject("QA respawn berth");berth.transform.SetParent(home.transform,false);
            berth.transform.position=habitat.GridToWorld(new Int3(1,1,1))+Vector3.up;berth.AddComponent<RespawnPoint>();
        }
        foreach(string victim in new[]{"guest","host"}){
            var player=Player.main;
            player.ExitCurrentInterior();
            AccessTools.Method(typeof(Player),"TrySetRespawnPoint").Invoke(player,new object[]{home});
            Player.main.SetPosition(site+(role=="host"?Vector3.right:Vector3.left));
            int original=Inventory.main.container.GetCount(TechType.Quartz);
            if(role==victim){
                var prefab=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return prefab;
                for(int i=0;i<3;i++){
                    var mineral=CraftData.InstantiateFromPrefab(prefab.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>();
                    mineral.Pickup(false);Inventory.main.container.AddItem(mineral);mineral.destroyOnDeath=true;
                }
                yield return new WaitForSecondsRealtime(1);
                player.liveMixin.TakeDamage(player.liveMixin.maxHealth*2,player.transform.position,DamageType.Normal,null);
                if(player.IsAlive())throw new Exception("Expected native death");
                while(!Has(victim+"-death-observed"))yield return null;
                float until=Time.realtimeSinceStartup+30;
                while((!Player.main.IsAlive() || Player.main.cinematicModeActive || Player.main.liveMixin.health<=0) && Time.realtimeSinceStartup<until)yield return null;
                if(!Player.main.IsAlive() || Player.main.liveMixin.health<=0)throw new Exception("Native respawn failed");
                int lost=original+3-Inventory.main.container.GetCount(TechType.Quartz);
                if(lost<1 || lost>original+3)throw new Exception("Native death did not drop quartz "+lost);
                File.WriteAllText(Path.Combine(signals,victim+"-lost-quartz"),lost.ToString());
                Signal(victim+"-revived");
            }else{
                float until=Time.realtimeSinceStartup+12;
                while(network.RemoteAlive && Time.realtimeSinceStartup<until)yield return null;
                if(network.RemoteAlive || !network.Visible || !player.IsAlive())throw new Exception("Remote death state missing");
                Signal(victim+"-death-observed");
                while(!Has(victim+"-revived") || !network.RemoteAlive)yield return null;
                int lost=int.Parse(File.ReadAllText(Path.Combine(signals,victim+"-lost-quartz")));
                var type=AccessTools.Field(typeof(LooseCargo),"kind");
                until=Time.realtimeSinceStartup+35;
                while(Inventory.main.container.GetCount(TechType.Quartz)<original+lost && Time.realtimeSinceStartup<until){
                    foreach(var cargo in FindObjectsOfType<LooseCargo>())if((TechType)type.GetValue(cargo)==TechType.Quartz){
                        Player.main.SetPosition(cargo.transform.position+Vector3.up);
                        cargo.OnHandClick(Player.main.GetComponent<GUIHand>());
                    }
                    yield return new WaitForSecondsRealtime(.6f);
                }
                if(Inventory.main.container.GetCount(TechType.Quartz)!=original+lost)throw new Exception("Death scatter pickup mismatch "+victim+" lost="+lost);
                Signal(victim+"-death-loot-recovered");
            }
            Signal(role+"-survived-"+victim);
            while(!Has("host-survived-"+victim)||!Has("guest-survived-"+victim))yield return null;
        }
        Signal(role+"-pass");
    }
    static int scanNotices;
    static void CaptureScanNotice(string __0){
        if(__0!=null && __0.StartsWith("Новый скан:",StringComparison.Ordinal))scanNotices++;
    }
    IEnumerator ResearchTrip(){
        var noticeHook=new Harmony("local.divelink.qa.scannotice");
        noticeHook.Patch(AccessTools.Method(typeof(ErrorMessage),"AddMessage"),postfix:new HarmonyMethod(typeof(PairQA),"CaptureScanNotice"));

        yield return EquipDiveTank();
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var manager=WeatherManager.main;
        while(manager.GetTargetWeather()==null || !manager.GetCurrentWeatherProfile())yield return null;
        if(role=="host"){
            var data=manager.allWeatherEventDatas.First(e=>e && e.parameters!=null && e.parameters.snowIntensity>.1f);
            manager.ActivateScriptedWeatherEvent(data,false);
            File.WriteAllText(Path.Combine(signals,"forecast"),data.weatherId);
        }else{
            while(!Has("forecast"))yield return null;
            float limit=Time.realtimeSinceStartup+15;
            string eventName=File.ReadAllText(Path.Combine(signals,"forecast"));
            while((manager.GetTargetWeather().eventData.weatherId!=eventName || !WeatherLease()) && Time.realtimeSinceStartup<limit)yield return null;
            if(manager.GetTargetWeather().eventData.weatherId!=eventName || !WeatherLease())
                throw new Exception("Forecast mismatch "+eventName+" / "+manager.GetTargetWeather().eventData.weatherId+" profile="+manager.GetCurrentWeatherProfile().name);
            Signal("guest-weather");
        }
        while(!Has("guest-weather"))yield return null;
        var scanAsset=CraftData.GetPrefabForTechTypeAsync(TechType.Scanner,false);yield return scanAsset;
        var handTool=CraftData.InstantiateFromPrefab(scanAsset.GetResult(),TechType.Scanner,true).GetComponent<ScannerTool>();
        var toolItem=handTool.GetComponent<Pickupable>();toolItem.Pickup(false);
        var slot=Inventory.main.container.AddItem(toolItem);
        Inventory.main.quickSlots.DeselectImmediate();
        if(Inventory.main.quickSlots.GetSlotBinding(0)!=TechType.Scanner)Inventory.main.quickSlots.Bind(0,slot);
        Inventory.main.quickSlots.SelectImmediate(0);
        yield return new WaitForSecondsRealtime(1);
        if(Inventory.main.GetHeldTool()!=handTool)throw new Exception("Scanner not equipped");
        if(handTool.GetComponent<EnergyMixin>().IsDepleted())yield return handTool.GetComponent<EnergyMixin>().SpawnDefaultAsync(1f,new TaskResult<bool>());
        TechType kind=TechType.SeaglideFragment;
        var entry=PDAScanner.GetEntryData(kind);
        if(entry==null || entry.totalFragments<2 || KnownTech.Contains(entry.blueprint))throw new Exception("Invalid starting blueprint "+kind);
        var asset=CraftData.GetPrefabForTechTypeAsync(kind,false);yield return asset;
        for(int i=0;i<entry.totalFragments;i++){
            var point=site+Vector3.forward*(2+i*2);
            GameObject obj=null;
            if(role=="host")obj=Instantiate(asset.GetResult(),point,Quaternion.identity);
            else{
                var stray=Instantiate(asset.GetResult(),point+Vector3.right*4,Quaternion.identity);
                yield return AwaitLoot(()=>{
                    var match=FindObjectsOfType<PrefabIdentifier>().FirstOrDefault(tag=>CraftData.GetTechType(tag.gameObject)==kind && Vector3.Distance(tag.transform.position,point)<.15f);
                    if(match)obj=match.gameObject;
                    return obj && !stray.activeInHierarchy;
                },"host fragment replicated and guest-only fragment removed",30);
            }
            Signal(role+"-fragment-placement-"+i);
            while(!Has("host-fragment-placement-"+i) || !Has("guest-fragment-placement-"+i))yield return null;
            Player.main.SetPosition(point+Vector3.back*2+Vector3.up*.25f);
            MainCameraControl.main.LookAt(point);
            yield return new WaitForSecondsRealtime(1);
            if(role==(i%2==0?"guest":"host")){
                PDAScanner.scanTarget.Initialize(obj);
                float end=Time.realtimeSinceStartup+12;
                PDAScanner.Result r;
                do{if(PDAScanner.scanTarget.gameObject!=obj)PDAScanner.scanTarget.Initialize(obj);
                    r=(PDAScanner.Result)AccessTools.Method(typeof(ScannerTool),"Scan").Invoke(handTool,null);if(r==PDAScanner.Result.Done || r==PDAScanner.Result.Researched)break;yield return null;}while(Time.realtimeSinceStartup<end);
                if(r!=PDAScanner.Result.Done && r!=PDAScanner.Result.Researched)throw new Exception("Native scan failed "+r+" "+PDAScanner.scanTarget.techType+" charge="+handTool.GetComponent<EnergyMixin>().charge+" drawn="+handTool.isDrawn+" progress="+PDAScanner.scanTarget.progress);
                Signal("scan-"+i);
            }else{
                while(!Has("scan-"+i))yield return null;
            }
            float until=Time.realtimeSinceStartup+12;
            PDAScanner.Entry partial;
            if(i+1<entry.totalFragments){
                while((!PDAScanner.GetPartialEntryByKey(kind,out partial) || partial.unlocked!=i+1) && Time.realtimeSinceStartup<until)yield return null;
                if(!PDAScanner.GetPartialEntryByKey(kind,out partial) || partial.unlocked!=i+1)throw new Exception("Missing shared fragment "+i);
                if(obj && obj.activeInHierarchy){PDAScanner.scanTarget.Initialize(obj);if(PDAScanner.Scan()!=PDAScanner.Result.Known)throw new Exception("Duplicate fragment accepted");}
            }else{
                while(!KnownTech.Contains(entry.blueprint) && Time.realtimeSinceStartup<until)yield return null;
                if(!KnownTech.Contains(entry.blueprint) || !PDAScanner.ContainsCompleteEntry(kind))throw new Exception("Missing shared blueprint");
            }
            yield return AwaitLoot(()=>scanNotices==i+1,"one native scan notification per fragment");
            Signal(role+"-confirmed-"+i);
            while(!Has("host-confirmed-"+i) || !Has("guest-confirmed-"+i))yield return null;
        }
        Player.main.SetPosition(site+(role=="host"?Vector3.right:Vector3.left));
        MainCameraControl.main.LookAt(site+(role=="host"?Vector3.left:Vector3.right)+Vector3.up*.4f);
        yield return new WaitForSecondsRealtime(1);
        var station=SharedStation.Active;
        var network=(DiveLink)AccessTools.Field(typeof(SharedStation),"link").GetValue(station);
        AccessTools.Method(typeof(SharedStation),"Open").Invoke(station,new object[]{network.PeerProfile});
        int before=Inventory.main.container.GetCount(TechType.Scanner);
        if(!station.ShowsPanel)throw new Exception("Partner backpack closed");
        Signal(role+"-bag-open");
        while(!Has("host-bag-open")||!Has("guest-bag-open"))yield return null;
        yield return new WaitForSecondsRealtime(2);
        if(role=="host"){
            Inventory.main.quickSlots.DeselectImmediate();
            AccessTools.Method(typeof(SharedStation),"OfferNative").Invoke(station,new object[]{toolItem,network.PeerProfile});
        }
        float expiry=Time.realtimeSinceStartup+12;
        int expected=before+(role=="host"?-1:1);
        while(Inventory.main.container.GetCount(TechType.Scanner)!=expected && Time.realtimeSinceStartup<expiry)yield return null;
        if(Inventory.main.container.GetCount(TechType.Scanner)!=expected)throw new Exception("Scanner handoff failed");
        yield return new WaitForSecondsRealtime(2);
        AccessTools.Method(typeof(SharedStation),"Close").Invoke(station,null);
        Signal(role+"-handed-scanner");
        Signal(role+"-pass");
    }
}
