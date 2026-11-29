using System;
using System.IO;
using System.Collections;
using System.Linq;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA
{
    IEnumerator WildlifeTest(){
        var natural=FindObjectsOfType<Creature>().Where(c=>(c.transform.position-site).sqrMagnitude<=6400)
            .Select(c=>c.GetComponent<PrefabIdentifier>()).Where(id=>id && !string.IsNullOrEmpty(id.Id))
            .Select(id=>id.ClassId+" "+id.Id).OrderBy(s=>s,StringComparer.Ordinal).ToArray();
        File.WriteAllLines(Path.Combine(signals,role+"-native-wildlife"),natural);
        while(!Has("host-native-wildlife") || !Has("guest-native-wildlife"))yield return null;
        if(role=="guest"){
            var wildlife=typeof(Fleet).Assembly.GetType("BelowZeroDive.Wildlife");
            var active=AccessTools.Field(wildlife,"Active").GetValue(null);
            var encounters=(System.Collections.Generic.Dictionary<string,Creature>)AccessTools.Field(wildlife,"encounters").GetValue(active);
            var hostNatural=File.ReadAllLines(Path.Combine(signals,"host-native-wildlife"));
            float deadline=Time.realtimeSinceStartup+15;string chosen=null;
            while(chosen==null && Time.realtimeSinceStartup<deadline){
                foreach(var pair in encounters){
                    if(!pair.Value)continue;var uid=pair.Value.GetComponent<PrefabIdentifier>();
                    if(uid.Id!=pair.Key && Array.IndexOf(hostNatural,uid.ClassId+" "+pair.Key)>=0){chosen=pair.Key;break;}
                }
                yield return null;
            }
            if(chosen==null)throw new Exception("No native cross-slot wildlife binding out of "+encounters.Count);
            File.WriteAllText(Path.Combine(signals,"wild-target"),chosen);
            while(!Has("wild-damage"))yield return null;
            float targetHp=float.Parse(File.ReadAllText(Path.Combine(signals,"wild-damage")),System.Globalization.CultureInfo.InvariantCulture);
            deadline=Time.realtimeSinceStartup+14;
            while((!encounters.ContainsKey(chosen) || !encounters[chosen] || Math.Abs(encounters[chosen].GetComponent<LiveMixin>().health-targetHp)>.01f) && Time.realtimeSinceStartup<deadline)yield return null;
            if(!encounters.ContainsKey(chosen) || !encounters[chosen] || Math.Abs(encounters[chosen].GetComponent<LiveMixin>().health-targetHp)>.01f)throw new Exception("Damage to wild native animal not observed");
            Signal("guest-natural-encounter");
        }else{
            while(!Has("wild-target"))yield return null;
            UniqueIdentifier target;
            if(!UniqueIdentifier.TryGetIdentifier(File.ReadAllText(Path.Combine(signals,"wild-target")),out target))throw new Exception("Natural target unloaded");
            var live=target.GetComponent<LiveMixin>();float old=live.health;
            live.TakeDamage(Math.Min(2,old*.15f),target.transform.position,DamageType.Normal,null);
            if(live.health>=old)throw new Exception("Natural target immune to fixture damage");
            File.WriteAllText(Path.Combine(signals,"wild-damage"),live.health.ToString(System.Globalization.CultureInfo.InvariantCulture));
            while(!Has("guest-natural-encounter"))yield return null;
        }
        GameObject obj=null;
        string file=Path.Combine(signals,"shark-id");
        if(role=="host"){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.BruteShark,false);yield return asset;
            obj=CraftData.InstantiateFromPrefab(asset.GetResult(),TechType.BruteShark,true);
            obj.transform.position=site+Vector3.right*5;
            var uid=obj.GetComponent<PrefabIdentifier>();uid.Id=Guid.NewGuid().ToString("D");
            File.WriteAllText(file,uid.Id);
        }else{
            while(!File.Exists(file))yield return null;
            string targetId=File.ReadAllText(file);
            var wildlifeType=typeof(Fleet).Assembly.GetType("BelowZeroDive.Wildlife");
            var encounters=(System.Collections.Generic.Dictionary<string,Creature>)AccessTools.Field(wildlifeType,"encounters").GetValue(AccessTools.Field(wildlifeType,"Active").GetValue(null));
            yield return AwaitLoot(()=>encounters.ContainsKey(targetId) && encounters[targetId],"guest sees host shark",35);
            obj=encounters[targetId].gameObject;
        }
        var health=obj.GetComponent<LiveMixin>();yield return null;
        if(role=="host"){
            health.TakeDamage(7,obj.transform.position,DamageType.Normal,null);
            File.WriteAllText(Path.Combine(signals,"shark-health"),health.health.ToString(System.Globalization.CultureInfo.InvariantCulture));
            float before=health.health;
            while(!Has("guest-shark"))yield return null;
            while(health.health>=before)yield return null;
            Signal("host-received-strike");
            while(!Has("guest-read-strike"))yield return null;
            health.Kill(DamageType.Normal);
            while(!Has("guest-shark-dead"))yield return null;
        }else{
            while(!Has("shark-health"))yield return null;
            var expected=float.Parse(File.ReadAllText(Path.Combine(signals,"shark-health")),System.Globalization.CultureInfo.InvariantCulture);
            if(expected>=health.maxHealth)throw new Exception("Host shark did not take damage");
            float limit=Time.realtimeSinceStartup+18;
            while(Math.Abs(health.health-expected)>.01f && Time.realtimeSinceStartup<limit)yield return null;
            if(Math.Abs(health.health-expected)>.01f)throw new Exception("Wildlife snapshot missing: local "+health.health+" expected "+expected+" at "+obj.transform.position);
            Signal("guest-observed-shark");
            var blade=CraftData.GetPrefabForTechTypeAsync(TechType.Knife,false);yield return blade;
            var objKnife=CraftData.InstantiateFromPrefab(blade.GetResult(),TechType.Knife,true);
            var pickup=objKnife.GetComponent<Pickupable>();pickup.Pickup(false);
            var inventoryItem=Inventory.main.container.AddItem(pickup);
            Inventory.main.quickSlots.DeselectImmediate();if(Inventory.main.quickSlots.GetSlotBinding(0)!=TechType.Knife)Inventory.main.quickSlots.Bind(0,inventoryItem);Inventory.main.quickSlots.SelectImmediate(0);
            var knife=objKnife.GetComponent<Knife>();
            limit=Time.realtimeSinceStartup+5;
            while(Inventory.main.GetHeldTool()!=knife && Time.realtimeSinceStartup<limit)yield return null;
            if(Inventory.main.GetHeldTool()!=knife)throw new Exception("Unable to equip QA knife");
            float approach=Time.realtimeSinceStartup+1;
            while(Time.realtimeSinceStartup<approach){Player.main.SetPosition(obj.transform.position+Vector3.up);yield return null;}
            health.TakeDamage(knife.damage,obj.transform.position,knife.damageType,Player.main.gameObject);
            Signal("guest-shark");
            while(!Has("host-received-strike") || health.health>=expected)yield return null;
            Signal("guest-read-strike");
            while(health && health.IsAlive())yield return null;
            Signal("guest-shark-dead");
        }
        if(role=="host")Destroy(obj);
    }
    IEnumerator ExpeditionTest(){
        var first=TechType.PrecursorIonBattery;var second=TechType.ExosuitDrillArmModule;
        if(KnownTech.Contains(first)||KnownTech.Contains(second))throw new Exception("Expedition requires undiscovered tech");
        var page=new[]{"SeaMonkey","ArcticPeeper","BruteShark","Cryptosuchus"}.First(k=>{
            PDAEncyclopedia.EntryData d;return PDAEncyclopedia.GetEntryData(k,out d)&&!PDAEncyclopedia.ContainsEntry(k);
        });
        Signal(role+"-initial-tech");
        while(!Has("host-initial-tech")||!Has("guest-initial-tech"))yield return null;
        if(role=="host"){
            DayNightCycle.main.SetDayNightTime(.86f);
            KnownTech.Add(first,false,false);
            while(!KnownTech.Contains(second) || !PDAEncyclopedia.ContainsEntry(page))yield return null;
        }else{
            while(!KnownTech.Contains(first) || Math.Abs(DayNightCycle.main.GetDayScalar()-.86f)>.04f)yield return null;
            PDAEncyclopedia.Add(page,false,false);KnownTech.Add(second,false,false);
        }
        yield return LockerCraftTest();
        yield return HullTest();
        yield return WildlifeTest();
        var story=Story.StoryGoalManager.main;
        var location=story.locationGoalTracker.goalData.goals.Where(g=>g!=null && g.goalType==Story.GoalType.Story &&
            g.minStayDuration<5 && g.delay<5 && (g.preconditionGoals==null || g.preconditionGoals.All(story.IsGoalComplete)) && !story.IsGoalComplete(g.key))
            .OrderBy(g=>(g.position-site).sqrMagnitude).FirstOrDefault();
        if(role=="guest"){
            if(location==null)throw new Exception("No eligible native story location");
            Player.main.SetPosition(location.position);
            float deadline=Time.realtimeSinceStartup+25;
            while(!story.IsGoalComplete(location.key) && Time.realtimeSinceStartup<deadline){
                Player.main.SetPosition(location.position);
                yield return new WaitForSecondsRealtime(.2f);
            }
            if(!story.IsGoalComplete(location.key))throw new Exception("Native location tracker did not trigger "+location.key);
            File.WriteAllText(Path.Combine(signals,"story-location"),location.key);
            Player.main.SetPosition(site);
            story.OnGoalComplete(story.alanDownloadedGoal);
            while(!story.IsGoalComplete(story.alanTransferedGoal))yield return null;
            if(story.IsAlanOnboard())throw new Exception("AL-AN remained onboard after transfer");
        }else{
            while(!story.IsAlanOnboard())yield return null;
            if(Has("story-location")){
                while(!story.IsGoalComplete(File.ReadAllText(Path.Combine(signals,"story-location"))))yield return null;
                Signal("host-received-location");
            }
            story.OnGoalComplete(story.alanTransferedGoal);
        }
        SeaTruckMotor cab=null;
        if(role=="host")yield return CreateTrain(m=>cab=m);
        while(!cab){cab=FindObjectsOfType<SeaTruckMotor>().FirstOrDefault(m=>m.truckSegment.isMainCab);yield return null;}
        if(role=="host"){
            float before=cab.relay.GetPower();
            if(before<1)throw new Exception("Empty test power cells");
            Signal("power-ready");
            while(!Has("guest-powered-trip"))yield return null;
            yield return new WaitForSecondsRealtime(.5f);
            float debit=before-cab.relay.GetPower();
            if(debit<.05f || debit>2)throw new Exception("Unexpected pilot energy debit "+debit);
            Logger.LogInfo("Guest throttle used host power "+debit);
        }else{
            while(Train(cab).Count!=3 || !Has("power-ready") || !(bool)AccessTools.Method(typeof(SeaTruckMotor),"IsPowered").Invoke(cab,null))yield return null;
            cab.truckSegment.Enter(Player.main);Player.main.SetPosition(cab.truckSegment.enterPosition.position);
            yield return new WaitForSecondsRealtime(.5f);Wheel(cab);
            while(!cab.IsPiloted() || cab.IsBusyAnimating())yield return null;
            steering=true;qaThrottle=true;
            try{yield return new WaitForSecondsRealtime(3);}
            finally{steering=false;qaThrottle=false;MoveDirection.SetValue(null,Vector3.zero);}
            var fleet=Fleet.Active;string asked=(string)AccessTools.Field(typeof(Fleet),"asked").GetValue(fleet);
            var remote=(System.Collections.Generic.Dictionary<string,bool>)AccessTools.Field(typeof(Fleet),"remotePower").GetValue(fleet);
            var owner=AccessTools.Field(typeof(Fleet),"riding").GetValue(fleet);
            float metered=(float)AccessTools.Field(typeof(Fleet),"thrustSeconds").GetValue(Fleet.Active);
            if(metered<.4f)throw new Exception("No throttle: seconds="+metered+" pilot="+cab.IsPiloted()+" position="+cab.transform.position+" efficiency="+cab.powerEfficiencyFactor+" asked="+asked+" owner="+owner+" remote="+string.Join(",",remote.Select(k=>k.Key+"="+k.Value).ToArray())+" ticks="+qaMotorTicks+" busy="+cab.IsBusyAnimating()+" level="+Ocean.GetOceanLevel()+" timescale="+Time.timeScale);
            Signal("guest-powered-trip");
        }
        Signal(role+"-pass");
    }
    static readonly System.Reflection.FieldInfo MoveDirection=AccessTools.Field(typeof(GameInput),"moveDirection");
    static bool qaThrottle;
    static int qaMotorTicks;
    static void Thrust(SeaTruckMotor __instance){if(qaThrottle && __instance.IsPiloted()){qaMotorTicks++;MoveDirection.SetValue(null,Vector3.forward);}}
    IEnumerator DamagedTrain(string phase){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"two train clients",100);
        string marker=Path.Combine(signals,"loaded-cargo-section");
        if(role=="host" && phase!="reload"){
            SeaTruckMotor cab=null;
            yield return CreateTrain(v=>cab=v,new[]{TechType.SeaTruckSleeperModule,TechType.SeaTruckFabricatorModule,TechType.SeaTruckStorageModule});
            var tail=Train(cab).Last();
            var bin=tail.GetComponentsInChildren<StorageContainer>(true).First(b=>b.storageRoot);
            yield return AwaitLoot(()=>bin.container!=null,"cargo ready");
            var prefab=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return prefab;
            var item=Instantiate(prefab.GetResult()).GetComponent<Pickupable>();item.Pickup(false);bin.container.AddItem(item);
            File.WriteAllLines(marker+".tmp",new[]{tail.GetComponent<PrefabIdentifier>().Id,CargoStore.Id(bin.storageRoot.Id)});
            File.Move(marker+".tmp",marker);
        }
        yield return AwaitLoot(()=>File.Exists(marker),"section identifiers",90);
        var ids=File.ReadAllLines(marker);
        SeaTruckSegment cargo=null;
        yield return AwaitLoot(()=>{
            if(View()==null)return false;
            string raw=role=="host"?ids[0]:(string)AccessTools.Method(typeof(Fleet),"ReplicaUid").Invoke(Fleet.Active,new object[]{CargoStore.Id(ids[0]),View().world});
            cargo=FindObjectsOfType<SeaTruckSegment>().FirstOrDefault(v=>v.GetComponent<PrefabIdentifier>().Id==raw);
            return cargo && View()!=null && View().items.Count(i=>i.owner=="B"+ids[1] && ItemData.Type(i.kind)=="Quartz")==1;
        },"single quartz in cargo module",90);
        var health=cargo.GetComponent<LiveMixin>();
        if(phase!="reload"){
            var cab=FindObjectsOfType<SeaTruckMotor>().Single(v=>v.truckSegment.isMainCab);
            yield return AwaitLoot(()=>Train(cab).Count==4,"connected four-section train",60);
            Signal(role+"-saw-four");
            yield return AwaitLoot(()=>Has("host-saw-four") && Has("guest-saw-four"),"both saw expanded train",95);
            if(role=="host"){
                float before=health.health;health.TakeDamage(25,cargo.transform.position,DamageType.Normal,null);
                if(health.health>=before)throw new Exception("cargo absorbed no damage");
                var hpFile=Path.Combine(signals,"detached-hp");
                File.WriteAllText(hpFile+".tmp",health.health.ToString("R",System.Globalization.CultureInfo.InvariantCulture));File.Move(hpFile+".tmp",hpFile);
                cargo.frontConnection.Disconnect();cargo.transform.position-=cargo.transform.forward*9;
            }
        }
        yield return AwaitLoot(()=>Has("detached-hp") && !cargo.frontConnection.occupied &&
            Mathf.Abs(health.health-float.Parse(File.ReadAllText(Path.Combine(signals,"detached-hp")),System.Globalization.CultureInfo.InvariantCulture))<.01f,
            "damaged detached module on "+role,60);
        if(phase=="reload"){Signal(role+"-detached-restored");yield break;}
        Signal(role+"-saw-detached");
        yield return AwaitLoot(()=>Has("host-saw-detached") && Has("guest-saw-detached"),"both saw detached cargo");
        yield return SaveNativeCheckpoint(new Texture2D(2,2));
        Signal(role+"-pass");Application.Quit();
    }
    IEnumerator Recovery(string phase){
        SeaTruckMotor cab=null;
        if(role=="host" && phase=="new"){
            yield return CreateTrain(v=>cab=v);
            var bin=Train(cab)[1].GetComponentInChildren<StorageContainer>(true);
            while(bin.container==null)yield return null;
            var prefab=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return prefab;
            var quartz=Instantiate(prefab.GetResult()).GetComponent<Pickupable>();quartz.Pickup(false);bin.container.AddItem(quartz);
            File.WriteAllText(Path.Combine(signals,"cargo-id"),CargoStore.Id(bin.storageRoot.Id));
            File.WriteAllText(Path.Combine(signals,"cab-id"),cab.GetComponent<PrefabIdentifier>().Id);
        }
        while(!cab || Train(cab).Count!=3){cab=FindObjectsOfType<SeaTruckMotor>().FirstOrDefault(m=>m.truckSegment.isMainCab);yield return null;}
        Signal(role+"-"+phase+"-train");
        var rooms=Train(cab);
        var room=role=="host"?rooms[0]:rooms[2];
        if(phase=="new"){
            Player.main.ExitCurrentInterior();
            var startPoint=room.transform.TransformPoint(room.interiorBounds.position);
            cab.truckSegment.Enter(Player.main);Player.main.SetPosition(startPoint);Player.main.playerController.SetEnabled(true);
        }
        while(!(Player.main.currentInterior is SeaTruckSegment) ||
            !OrientedBounds.Contains(room.interiorBounds,room.transform.InverseTransformPoint(Player.main.transform.position)))yield return null;
        Signal(role+"-"+phase+"-inside");
        while(!File.Exists(Path.Combine(signals,"cargo-id")))yield return null;
        string box=File.ReadAllText(Path.Combine(signals,"cargo-id"));
        while(View()==null || !View().items.Any(item=>item.owner=="B"+box))yield return null;
        yield return new WaitForSecondsRealtime(1);
        CheckRoom(room);
        var baseline=Path.Combine(signals,role+"-position");
        var local=room.transform.InverseTransformPoint(Player.main.transform.position);
        if(phase=="new")File.WriteAllText(baseline,JsonUtility.ToJson(local));
        if(phase=="reload" && Vector3.Distance(local,JsonUtility.FromJson<Vector3>(File.ReadAllText(baseline)))>1)
            throw new Exception("Player moved over one metre inside saved room: "+local);
        VerifyCargo(cab,box);
        Signal(role+"-"+phase+"-berth");
        if(phase=="new"){
            while(!Has("host-new-berth") || !Has("guest-new-berth"))yield return null;
            yield return new WaitForSecondsRealtime(2);
            var image=new Texture2D(2,2);
            yield return SaveNativeCheckpoint(image);
            if(Environment.GetEnvironmentVariable("DIVELINK_QA_CLEAN_GUEST")=="1"){
                if(role=="guest"){
                    while((string)AccessTools.Field(typeof(DivePlugin),"vaultNotice").GetValue(FindObjectOfType<DivePlugin>())!="Сохранение друга записано у хоста.")yield return new WaitForSecondsRealtime(1);
                    Signal("guest-train-uploaded");
                }else while(!Has("guest-train-uploaded"))yield return null;
            }
            Signal(role+"-pass");Application.Quit();yield break;
        }
        if(phase=="reload" && role=="host"){
            while(!Has("guest-reload-berth"))yield return null;
            Wheel(cab);if(!cab.IsPiloted())throw new Exception("Host helm unavailable");
            var start=cab.transform.position;
            for(int i=1;i<=40;i++){
                cab.transform.position=start+cab.transform.forward*i*.25f;
                if(i==33){File.WriteAllText(Path.Combine(signals,"crash-position"),JsonUtility.ToJson(cab.transform.position));Signal("host-crash-now");}
                yield return new WaitForSecondsRealtime(.1f);
            }
            yield break;
        }
        if(phase=="reload" && role=="guest"){
            while(!Has("host-crash-now"))yield return null;
            yield return new WaitForSecondsRealtime(6);
            Signal("guest-survived-host-crash");
            while(!Has("host-crash-berth"))yield return null;
        }
        while(!Has("guest-survived-host-crash") || !Has("host-crash-berth"))yield return null;
        yield return new WaitForSecondsRealtime(2);
        VerifyCargo(cab,box);
        if(role=="host"){
            if(cab.GetComponent<PrefabIdentifier>().Id!=File.ReadAllText(Path.Combine(signals,"cab-id")))throw new Exception("Replacement cab");
            if(Vector3.Distance(cab.transform.position,JsonUtility.FromJson<Vector3>(File.ReadAllText(Path.Combine(signals,"crash-position"))))>3)throw new Exception("Train rolled back after crash");
            while(!Has("guest-at-wheel"))yield return null;
            while(!Has("guest-lost-helm"))yield return null;
            Wheel(cab);if(!cab.IsPiloted())throw new Exception("Driver lease survived disconnect");
            Signal("host-reclaimed-helm");
        }else{
            CheckRoom(room);
            cab.truckSegment.Enter(Player.main);Player.main.SetPosition(cab.truckSegment.enterPosition.position);
            yield return new WaitForSecondsRealtime(.5f);
            Wheel(cab);float end=Time.realtimeSinceStartup+4;
            while(!cab.IsPiloted()&&Time.realtimeSinceStartup<end)yield return null;
            if(!cab.IsPiloted())throw new Exception("Guest helm unavailable after reconnect");
            cab.transform.position+=cab.transform.forward*2;
            yield return new WaitForSecondsRealtime(.3f);
            Signal("guest-at-wheel");
            var h=new Harmony("local.divelink.qa.wire-loss");
            var tick=AccessTools.Method(typeof(DiveLink),"Tick");
            h.Patch(tick,prefix:new HarmonyMethod(typeof(PairQA),"DropNetwork"));
            try{
                yield return new WaitForSecondsRealtime(7);
                if(cab.IsPiloted())throw new Exception("Disconnected driver retained helm");
                Signal("guest-lost-helm");
                while(!Has("host-reclaimed-helm"))yield return null;
            }finally{h.Unpatch(tick,HarmonyPatchType.Prefix,h.Id);}
            yield return new WaitForSecondsRealtime(3);
            if(!(Player.main.currentInterior is SeaTruckSegment) || !OrientedBounds.Contains(cab.truckSegment.interiorBounds,cab.transform.InverseTransformPoint(Player.main.transform.position)))throw new Exception("Disconnected driver did not recover inside cab");
            Signal("guest-back-in-cab");
        }
        while(!Has("guest-back-in-cab"))yield return null;
        VerifyCargo(cab,box);Signal(role+"-recovery-pass");
    }
    static void CheckRoom(SeaTruckSegment room){
        var interior=Player.main.currentInterior as SeaTruckSegment;
        if(!interior || SeaTruckSegment.GetHead(interior)!=SeaTruckSegment.GetHead(room) ||
            !OrientedBounds.Contains(room.interiorBounds,room.transform.InverseTransformPoint(Player.main.transform.position)))
            throw new Exception("Player outside expected "+room.name);
    }
    static bool DropNetwork(){return false;}
    void VerifyCargo(SeaTruckMotor cab,string box){
        var v=View();
        if(FindObjectsOfType<SeaTruckMotor>().Count(m=>m.truckSegment.isMainCab)!=1 || Train(cab).Count!=3 ||
            !v.boxes.Any(b=>b.id==box) || v.items.Count(i=>i.kind=="Quartz")!=1 || v.items.Count(i=>i.owner=="B"+box&&i.kind=="Quartz")!=1 || Quartz()!=0)
            throw new Exception("Cargo check: cabs="+string.Join(",",FindObjectsOfType<SeaTruckMotor>().Where(m=>m.truckSegment.isMainCab).Select(m=>m.GetComponent<PrefabIdentifier>().Id).ToArray())+" chain="+Train(cab).Count+" boxes="+v.boxes.Length+" quartz="+v.items.Count(i=>i.kind=="Quartz")+" bin="+v.items.Count(i=>i.owner=="B"+box)+" backpack="+Quartz());
        var bins=Train(cab)[1].GetComponentsInChildren<StorageContainer>(true);
        if(role=="host" ? !bins.Any(b=>CargoStore.Id(b.storageRoot.Id)==box) : !bins.Any(b=>(Fleet.Active.BoxPosition(box,Vector3.positiveInfinity)-b.transform.position).sqrMagnitude<.001f))throw new Exception("Cargo locker binding changed");
        foreach(var bin in bins)
            if(bin.container!=null&&bin.container.GetCount(TechType.Quartz)!=0)throw new Exception("Duplicate native quartz");
    }
}
