using System;
using System.IO;
using System.Collections;
using System.Linq;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA
{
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
        var story=Story.StoryGoalManager.main;
        if(role=="guest"){
            story.OnGoalComplete(story.alanDownloadedGoal);
            while(!story.IsGoalComplete(story.alanTransferedGoal))yield return null;
            if(story.IsAlanOnboard())throw new Exception("AL-AN remained onboard after transfer");
        }else{
            while(!story.IsAlanOnboard())yield return null;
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
            yield return SaveLoadManager.main.SaveToTemporaryStorageAsync(image);
            Destroy(image);yield return SaveLoadManager.main.SaveToDeepStorageAsync();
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
