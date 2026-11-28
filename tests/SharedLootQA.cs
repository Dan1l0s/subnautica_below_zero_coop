using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using BelowZeroDive;

public partial class PairQA {
    static bool giveEdge,selectQuartz;
    static bool QuartzButton(string label,GUILayoutOption[] options){
        var clicked=GUILayout.Button(label,options);
        if(!selectQuartz || Event.current.type!=EventType.Repaint || !GUI.enabled || !label.StartsWith(Language.main.Get("Quartz")+"  ×",StringComparison.Ordinal))return clicked;
        selectQuartz=false;return true;
    }
    static IEnumerable<CodeInstruction> InventoryRows(IEnumerable<CodeInstruction> code){
        var button=AccessTools.Method(typeof(GUILayout),"Button",new[]{typeof(string),typeof(GUILayoutOption[])});
        foreach(var op in code){
            if(op.Calls(button))op.operand=AccessTools.Method(typeof(PairQA),"QuartzButton");
            yield return op;
        }
    }
    IEnumerator ClickQuartzRow(){
        var ui=new Harmony("local.divelink.qa.quartzrow");
        ui.Patch(AccessTools.Method(typeof(SharedStation),"Contents"),transpiler:new HarmonyMethod(typeof(PairQA),"InventoryRows"));
        try{selectQuartz=true;yield return AwaitLoot(()=>!selectQuartz,"quartz button in open panel");}
        finally{selectQuartz=false;ui.UnpatchSelf();}
    }
    static void InventoryKeyEdge(ref bool __result){
        if(giveEdge){__result=true;giveEdge=false;}
    }
    IEnumerator AwaitLoot(Func<bool> ready,string step,float seconds=18){
        float end=Time.realtimeSinceStartup+seconds;
        while(!ready() && Time.realtimeSinceStartup<end)yield return null;
        if(!ready())throw new Exception(role+" failed "+step+" pos="+Player.main.transform.position);
    }
    IEnumerator SharedLootTrip(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        yield return EquipDiveTank();
        var station=SharedStation.Active;
        var t=typeof(SharedStation);
        var where=AccessTools.Field(t,"focus");
        var locker=CraftData.GetPrefabForTechTypeAsync(TechType.SmallLocker,false);yield return locker;
        var point=site+Vector3.right*3;
        var unit=Instantiate(locker.GetResult(),point,Quaternion.identity);
        var furniture=unit.GetComponentInChildren<Constructable>(true);
        furniture._constructed=true;furniture.constructedAmount=1;
        var uid=furniture.GetComponent<UniqueIdentifier>();uid.Id="7433fe72-df63-41b5-af79-ad5b53e6bd18";
        var id=CargoStore.Id(uid.Id);var bin=unit.GetComponentInChildren<StorageContainer>(true);
        var bag=Inventory.main.container;int baseline=Quartz();
        Player.main.SetPosition(point+Vector3.back*2);
        yield return AwaitLoot(()=>View()!=null && View().boxes.Any(b=>b.id==id),"locker discovery");
        bin.OnHandClick(Player.main.GetComponent<GUIHand>());
        if(!station.ShowsPanel || (string)where.GetValue(station)!=id)throw new Exception("Native locker click opened wrong inventory");
        Signal(role+"-opened-locker");
        while(!Has("host-opened-locker") || !Has("guest-opened-locker"))yield return null;
        var close=AccessTools.Method(t,"Close");
        if(role=="host"){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return asset;
            var quartz=CraftData.InstantiateFromPrefab(asset.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>();
            quartz.Pickup(false);bag.AddItem(quartz);
            yield return ClickQuartzRow();
        }
        yield return AwaitLoot(()=>View().items.Count(i=>i.owner=="B"+id && i.kind=="Quartz")==1,"one quartz stored");
        close.Invoke(station,null);bin.OnHandClick(Player.main.GetComponent<GUIHand>());
        if(!station.ShowsPanel || (string)where.GetValue(station)!=id || Quartz()!=baseline)throw new Exception("Reopened locker mismatch");
        Signal(role+"-reopened-quartz");
        while(!Has("host-reopened-quartz") || !Has("guest-reopened-quartz"))yield return null;
        if(role=="guest"){
            yield return ClickQuartzRow();
            yield return AwaitLoot(()=>Quartz()==baseline+1,"quartz delivered to guest");
        }
        close.Invoke(station,null);
        var mark=site+Vector3.back*4;
        Player.main.SetPosition(mark+(role=="host"?Vector3.zero:Vector3.back*2));
        Signal(role+"-at-transfer");
        while(!Has("guest-at-transfer") || !Has("host-at-transfer"))yield return null;
        if(role=="guest"){
            var link=(DiveLink)AccessTools.Field(t,"link").GetValue(station);
            var look=AccessTools.Field(t,"look");
            float until=Time.realtimeSinceStartup+8;
            while((string)look.GetValue(station)!=link.PeerProfile && Time.realtimeSinceStartup<until){
                MainCameraControl.main.LookAt(new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z));yield return null;
            }
            if(Player.main.GetPDA().isInUse || (string)look.GetValue(station)!=link.PeerProfile){
                var camera=MainCameraControl.main.GetComponentInChildren<Camera>();if(!camera)camera=Camera.main;
                var dest=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);RaycastHit hit;
                string barrier=camera && Physics.Raycast(camera.transform.position,camera.transform.forward,out hit,5,~0,QueryTriggerInteraction.Ignore)?hit.collider.name:"-";
                throw new Exception("Partner targeting: peer="+dest+" player="+Player.main.transform.position+" aim="+(camera?camera.transform.position.ToString()+"/"+camera.transform.forward:"null")+" barrier="+barrier+" together="+AccessTools.PropertyGetter(t,"Together").Invoke(station,null)+" look="+look.GetValue(station)+" PDA="+Player.main.GetPDA().isInUse+" cinematic="+Player.main.cinematicModeActive+" scale="+Time.timeScale);
            }
            var hook=new Harmony("local.divelink.qa.inventorykey");
            hook.Patch(AccessTools.Method(t,"InventoryKeyDown"),postfix:new HarmonyMethod(typeof(PairQA),"InventoryKeyEdge"));
            try{
                giveEdge=true;float deadline=Time.realtimeSinceStartup+5;
                while(!station.ShowsPanel && Time.realtimeSinceStartup<deadline){MainCameraControl.main.LookAt(new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z));yield return null;}
                if(!station.ShowsPanel)throw new Exception("E backpack failed: keyPending="+giveEdge+" look="+look.GetValue(station)+" peer="+link.PeerProfile+" PDA="+Player.main.GetPDA().isInUse);
            }
            finally{giveEdge=false;hook.UnpatchSelf();}
            if((string)where.GetValue(station)!=link.PeerProfile || Player.main.GetPDA().isInUse)throw new Exception("Wrong inventory after E");
            yield return ClickQuartzRow();
            close.Invoke(station,null);
        }
        yield return AwaitLoot(()=>Quartz()==baseline+(role=="host"?1:0) && View().items.All(i=>i.owner!="B"+id),"final quartz count");
        yield return new WaitForSecondsRealtime(3);
        if(Quartz()!=baseline+(role=="host"?1:0) || bin.container.count!=0)throw new Exception("Unexpected quartz copy");
        Signal(role+"-quartz-returned");
        yield return FishMotionTrip();
        Signal(role+"-pass");
    }
    IEnumerator SchoolTrip(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"two players",120);
        yield return EquipDiveTank();
        var center=site+Vector3.up;
        ReturnToWater(center+Vector3.back*2);
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.ArcticPeeper,false);yield return asset;
        var school=new Dictionary<string,Creature>();
        for(int i=0;i<20;i++){
            var pos=center+new Vector3((i%5-2)*.55f,(i/5-1.5f)*.45f,1);
            var c=Instantiate(asset.GetResult(),pos,Quaternion.identity).GetComponent<Creature>();
            var uid=c.GetComponent<PrefabIdentifier>();
            uid.Id=Guid.NewGuid().ToString("D");school.Add(uid.Id,c);
        }
        var type=AccessTools.TypeByName("BelowZeroDive.Wildlife");
        var live=AccessTools.Field(type,"Active").GetValue(null);
        var matches=(Dictionary<string,Creature>)AccessTools.Field(type,"encounters").GetValue(live);
        Signal(role+"-school");
        yield return AwaitLoot(()=>Has("guest-school") && Has("host-school"),"dense school");
        var trace=new List<string>();
        float until=Time.realtimeSinceStartup+17;
        while(Time.realtimeSinceStartup<until){
            long ticks=DateTime.UtcNow.Ticks;
            foreach(var pair in role=="host"?school:matches){
                if(!pair.Value)continue;
                var v=pair.Value.transform.position;
                trace.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,"{0},{1},{2:F3},{3:F3},{4:F3}",ticks,pair.Key,v.x,v.y,v.z));
            }
            yield return new WaitForSecondsRealtime(.06f);
        }
        File.WriteAllLines(Path.Combine(signals,role+"-school.csv"),trace.ToArray());
        if(role=="host"){
            var chosen=school.Values.OrderBy(c=>(c.transform.position-Player.main.transform.position).sqrMagnitude).First();
            MainCameraControl.main.LookAt(chosen.transform.position);
            yield return null;
            var screen=Camera.main.WorldToViewportPoint(chosen.transform.position);
            if(screen.z<0 || Mathf.Abs(screen.x-.5f)>.45f || Mathf.Abs(screen.y-.5f)>.45f)throw new Exception("Host target outside viewport "+screen);
            File.WriteAllText(Path.Combine(signals,"school-target"),chosen.GetComponent<PrefabIdentifier>().Id);
        }
        yield return AwaitLoot(()=>Has("school-target"),"host chose fish");
        var id=File.ReadAllText(Path.Combine(signals,"school-target"));
        Creature target;
        var map=role=="host"?school:matches;
        if(!map.TryGetValue(id,out target) || !target)throw new Exception("Missing chosen fish identity");
        int before=Inventory.main.container.GetCount(TechType.ArcticPeeper);
        if(role=="guest"){
            var pickup=target.GetComponent<Pickupable>();
            float limit=Time.realtimeSinceStartup+12;bool clicked=false;
            while(target && target.isActiveAndEnabled && Time.realtimeSinceStartup<limit){
                var eye=Camera.main.transform.position;
                if(Vector3.Distance(eye,target.transform.position)>2)
                    Player.main.SetPosition(target.transform.position-Vector3.forward*1.4f);
                MainCameraControl.main.LookAt(target.transform.position);
                yield return null;
                var hand=Player.main.GetComponent<GUIHand>();
                var aimed=hand.GetActiveTarget();
                if(aimed && aimed.GetComponentInParent<Creature>()==target){
                    pickup.OnHandClick(hand);clicked=true;
                }
            }
            if(!clicked)throw new Exception("Guest could not target host fish with camera ray");
            yield return AwaitLoot(()=>Inventory.main.container.GetCount(TechType.ArcticPeeper)==before+1,"one catch in backpack");
        }
        yield return AwaitLoot(()=>!target || !target.isActiveAndEnabled,"original fish removed");
        if(role=="host" && (school.Values.Count(c=>c && c.isActiveAndEnabled)!=19 || Inventory.main.container.GetCount(TechType.ArcticPeeper)!=before))
            throw new Exception("Catch affected another fish or host inventory");
        Signal(role+"-school-done");yield return AwaitLoot(()=>Has("host-school-done") && Has("guest-school-done"),"both verified catch");
        Signal(role+"-pass");
    }
    IEnumerator FishMotionTrip(){
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.ArcticPeeper,false);yield return asset;
        var center=site+Vector3.up;
        var fish=Instantiate(asset.GetResult(),center+Vector3.forward*2,Quaternion.identity);
        var ident=fish.GetComponent<PrefabIdentifier>();ident.Id="353f1dbd-60ab-4d12-b555-65d553daef60";
        Player.main.SetPosition(center+Vector3.back*2);
        Signal(role+"-test-fish");
        while(!Has("host-test-fish") || !Has("guest-test-fish"))yield return null;
        float start=Time.realtimeSinceStartup;float lastAngle=0,reverse=0,longest=0,lastProgress=start+3,maxStep=0,travel=0;
        Vector3 previous=fish.transform.position;
        var wildlife=AccessTools.TypeByName("BelowZeroDive.Wildlife");
        var wildlifeInstance=AccessTools.Field(wildlife,"Active").GetValue(null);
        var matches=(Dictionary<string,Creature>)AccessTools.Field(wildlife,"encounters").GetValue(wildlifeInstance);
        var observed=FindObjectsOfType<Creature>().Where(c=>c && c.gameObject!=fish && Vector3.Distance(c.transform.position,center)<35 && c.GetComponent<PrefabIdentifier>()).ToArray();
        var trace=new List<string>();float nextSample=start+3;
        var body=fish.GetComponent<Rigidbody>();
        if(role=="host")body.isKinematic=true;
        while(Time.realtimeSinceStartup-start<14){
            float now=Time.realtimeSinceStartup;float angle=(now-start)*1.0f;
            if(role=="host")fish.transform.position=center+new Vector3(2*Mathf.Sin(angle),0,2*Mathf.Cos(angle));
            var pos=fish.transform.position;var diff=pos-center;
            float heading=Mathf.Atan2(diff.x,diff.z)*Mathf.Rad2Deg;
            if(now>start+3){
                float step=Mathf.DeltaAngle(lastAngle,heading);
                travel+=step;if(step<0)reverse-=step;
                maxStep=Mathf.Max(maxStep,Vector3.Distance(previous,pos));
                longest=Mathf.Max(longest,now-lastProgress);
                if(step>.02f)lastProgress=now;
            }
            if(now>=nextSample){
                nextSample=now+.1f;
                var peers=role=="host"?observed.Where(c=>c).Select(c=>new KeyValuePair<string,Creature>(c.GetComponent<PrefabIdentifier>().Id,c)):matches;
                long timestamp=DateTime.UtcNow.Ticks;
                foreach(var pair in peers){
                    var animal=pair.Value;if(!animal || animal.gameObject==fish || !animal.isActiveAndEnabled || Vector3.Distance(animal.transform.position,center)>40)continue;
                    var v=animal.transform.position;
                    trace.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,"{0},{1},{2:F3},{3:F3},{4:F3}",timestamp,pair.Key,v.x,v.y,v.z));
                }
            }
            previous=pos;lastAngle=heading;yield return null;
        }
        File.WriteAllLines(Path.Combine(signals,role+"-native-fish.csv"),trace.ToArray());
        string stats=string.Format(System.Globalization.CultureInfo.InvariantCulture,"netDegrees={0:F1} reverseDegrees={1:F1} maxFrameMeters={2:F3} longestPauseSeconds={3:F3}",travel,reverse,maxStep,longest);
        File.WriteAllText(Path.Combine(signals,role+"-fish-motion"),stats);
        if(travel<500 || reverse>18 || longest>.7f || maxStep>.85f)throw new Exception("Fish motion "+role+" "+stats);
        while(!Has("host-fish-motion") || !Has("guest-fish-motion"))yield return null;
    }
}
