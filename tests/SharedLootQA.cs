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
    static bool giveEdge;
    IEnumerator SwitchQuartz(bool fromBag){
        var inventory=Inventory.main;
        yield return AwaitLoot(()=>Player.main.GetPDA().isOpen && inventory.GetUsedStorageCount()==1,"native PDA open");
        var container=fromBag?inventory.container:inventory.GetUsedStorage(0) as ItemsContainer;
        yield return AwaitLoot(()=>container.GetCount(TechType.Quartz)>0,"quartz in native grid");
        var item=container.GetItems(TechType.Quartz).First();
        if((inventory.GetAllItemActions(item)&ItemAction.Switch)==0)throw new Exception("No native transfer action");
        var containerField=AccessTools.Field(typeof(uGUI_ItemsContainer),"container");
        var iconsField=AccessTools.Field(typeof(uGUI_ItemsContainer),"icons");
        uGUI_ItemsContainer grid=null;uGUI_ItemIcon icon=null;
        yield return AwaitLoot(()=>{
            grid=FindObjectsOfType<uGUI_ItemsContainer>().FirstOrDefault(v=>v.isActiveAndEnabled && containerField.GetValue(v)==container);
            if(!grid)return false;
            icon=((Dictionary<uGUI_ItemIcon,InventoryItem>)iconsField.GetValue(grid)).FirstOrDefault(entry=>entry.Value==item).Key;
            return icon;
        },"visible native quartz icon");
        if(!fromBag){
            ScreenCapture.CaptureScreenshot(Path.Combine(signals,"shared-storage-pda.png"));
            yield return new WaitForSecondsRealtime(.3f);
            var bagGrid=FindObjectsOfType<uGUI_ItemsContainer>().First(v=>containerField.GetValue(v)==inventory.container);
            AccessTools.Method(typeof(uGUI_ItemsContainer),"OnBeginDrag").Invoke(grid,new object[]{icon});
            if(!ItemDragManager.isDragging || ItemDragManager.draggedItem!=item)throw new Exception("Native quartz drag did not start");
            AccessTools.Method(typeof(uGUI_ItemsContainer),"OnDrop",new[]{typeof(InventoryItem)}).Invoke(bagGrid,new object[]{null});
        }else{
            grid.OnPointerClick(icon,0);
        }
    }
    IEnumerator ShutPda(){
        Player.main.GetPDA().Close();
        yield return AwaitLoot(()=>!Player.main.GetPDA().isInUse && !SharedStation.Active.ShowsPanel,"close native storage");
        yield return new WaitForSecondsRealtime(1);
        if(SharedStation.Active.ShowsPanel || Inventory.main.GetUsedStorageCount()!=0)throw new Exception("Storage survived PDA close");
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

        if(role=="host"){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return asset;
            var quartz=CraftData.InstantiateFromPrefab(asset.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>();
            quartz.Pickup(false);bag.AddItem(quartz);
            yield return SwitchQuartz(true);
        }
        yield return AwaitLoot(()=>View().items.Count(i=>i.owner=="B"+id && i.kind=="Quartz")==1,"one quartz stored");
        yield return ShutPda();bin.OnHandClick(Player.main.GetComponent<GUIHand>());
        if(!station.ShowsPanel || (string)where.GetValue(station)!=id || Quartz()!=baseline)throw new Exception("Reopened locker mismatch");
        Signal(role+"-reopened-quartz");
        while(!Has("host-reopened-quartz") || !Has("guest-reopened-quartz"))yield return null;
        if(role=="guest"){
            yield return SwitchQuartz(false);
            yield return AwaitLoot(()=>Quartz()==baseline+1,"quartz delivered to guest");
        }
        yield return ShutPda();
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
            if((string)where.GetValue(station)!=link.PeerProfile || !Player.main.GetPDA().isInUse)throw new Exception("Wrong inventory after E");
            yield return SwitchQuartz(true);
            yield return ShutPda();
        }
        yield return AwaitLoot(()=>Quartz()==baseline+(role=="host"?1:0) && View().items.All(i=>i.owner!="B"+id),"final quartz count");
        yield return new WaitForSecondsRealtime(3);
        if(Quartz()!=baseline+(role=="host"?1:0) || bin.container.count!=0)throw new Exception("Unexpected quartz copy");
        Signal(role+"-quartz-returned");
        yield return FishMotionTrip();
        Signal(role+"-pass");
    }
    IEnumerator PlaceNativeRoom(TechType kind,Base target=null){
        var slots=Inventory.main.quickSlots;
        var tools=Inventory.main.container.GetItems(TechType.Builder);
        if(tools==null || tools.Count==0){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Builder,false);yield return asset;
            var pickup=CraftData.InstantiateFromPrefab(asset.GetResult(),TechType.Builder,true).GetComponent<Pickupable>();
            pickup.Pickup(false);Inventory.main.container.AddItem(pickup);tools=Inventory.main.container.GetItems(TechType.Builder);
        }
        slots.DeselectImmediate();slots.Bind(0,tools.First());slots.SelectImmediate(0);
        yield return new WaitForSecondsRealtime(.6f);
        // An offscreen client has no focused menu. Start the same preview selected by the build menu.
        var buildAsset=CraftData.GetPrefabForTechTypeAsync(kind,true);yield return buildAsset;
        AccessTools.Method(typeof(Builder),"Begin").Invoke(null,new object[]{kind,buildAsset.GetResult()});
        bool placed=false;
        for(int attempt=0;attempt<64 && !placed;attempt++){
            Vector3 eye,aim;
            if(target){
                var cell=target.GetComponentsInChildren<BaseDeconstructable>().First().transform;
                var direction=Quaternion.AngleAxis(90*(attempt%4),Vector3.up)*target.transform.forward;
                aim=cell.position+Vector3.up*(attempt/16);
                eye=aim+direction*(4+attempt/4%4);
            }else{
                var top=site+new Vector3((attempt%4-1)*6,4,(attempt/4-2)*5);
                RaycastHit ground;
                if(!Physics.Raycast(top,Vector3.down,out ground,55,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))continue;
                eye=ground.point+Vector3.up*(5+attempt%3*2)+Vector3.back*3;
                aim=ground.point+Vector3.up*2;
                if(attempt>=32){eye=ground.point+Vector3.up*14;aim=eye+Vector3.forward*8;}
            }
            Player.main.SetPosition(eye);
            for(int frame=0;frame<10 && !placed;frame++){
                MainCameraControl.main.LookAt(aim);
                Builder.Update();
                var preview=Builder.GetGhostModel();
                if(Builder.canPlace && (!target || (preview && preview.GetComponent<BaseGhost>().TargetBase==target)))placed=Builder.TryPlace();
                yield return null;
            }
        }
        if(!placed)throw new Exception("Native builder rejected "+Builder.GetGhostModel()+" / "+Inventory.main.GetHeldTool()+" / "+kind+" at "+Player.main.transform.position);
        Builder.End();
        var shell=FindObjectsOfType<ConstructableBase>().FirstOrDefault(c=>c.techType==kind && !c.constructed);
        if(!shell)throw new Exception("No placed construction shell for "+kind);
        float end=Time.realtimeSinceStartup+12;
        while(shell && !shell.constructed && Time.realtimeSinceStartup<end){shell.Construct();yield return null;}
        if(shell && !shell.constructed)throw new Exception("Native construction stopped at "+shell.constructedAmount);
    }
    Base[] LocalHabitats(){
        return FindObjectsOfType<Base>().Where(b=>!b.isGhost && Vector3.Distance(b.transform.position,site)<70).ToArray();
    }
    static void VerifySpareGridCapacity(Base original){
        var cells=original.cells;var faces=original.faces;var links=original.links;var glass=original.isGlass;
        var id=CargoStore.Id("padded-corridor");
        var expected=FloorPlan.Read(original,id);
        try{
            // The game keeps excess capacity when the footprint shrinks.
            Array.Resize(ref original.cells,cells.Length*2);Array.Resize(ref original.faces,faces.Length*2);
            Array.Resize(ref original.links,links.Length*2);Array.Resize(ref original.isGlass,glass.Length*2);
            var plan=FloorPlan.Read(original,id);
            var view=new StationView{world=id,boxes=new BoxView[0],items=new ItemView[0],bases=new[]{plan}};
            var decoded=StationView.Unpack(view.Pack()).bases.Single();
            if(!decoded.cells.SequenceEqual(expected.cells) || !decoded.faces.SequenceEqual(expected.faces) ||
                !decoded.links.SequenceEqual(expected.links) || !decoded.glass.SequenceEqual(expected.glass))
                throw new Exception("Spare grid capacity changed the replicated corridor");
        }finally{original.cells=cells;original.faces=faces;original.links=links;original.isGlass=glass;}
    }
    IEnumerator BuilderRoundTrip(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"both clients",120);
        ReturnToWater(site+Vector3.up*4+Vector3.right*(role=="host"?7:0));
        MainCameraControl.main.LookAt(Player.main.transform.position+Vector3.forward*5);
        yield return new WaitForSecondsRealtime(2);
        if(role=="guest")yield return PlaceNativeRoom(TechType.BaseCorridorI);
        yield return AwaitLoot(()=>LocalHabitats().Length==1,"guest corridor on "+role,30);
        var original=LocalHabitats()[0];
        VerifySpareGridCapacity(original);
        yield return AwaitLoot(()=>original.GetComponentsInChildren<BaseDeconstructable>().Length>0,"visible native corridor geometry");
        Signal(role+"-saw-corridor");
        yield return AwaitLoot(()=>Has("host-saw-corridor") && Has("guest-saw-corridor"),"both see corridor",75);
        bool extend=Environment.GetEnvironmentVariable("DIVELINK_QA_EXTEND")=="1";
        if(extend){
            if(role=="guest")yield return PlaceNativeRoom(TechType.BaseCorridorI,original);
            yield return AwaitLoot(()=>original && original.GetComponentsInChildren<BaseDeconstructable>().Length==2,"two connected corridors on "+role,60);
            VerifySpareGridCapacity(original);
            Signal(role+"-saw-extension");
            yield return AwaitLoot(()=>Has("host-saw-extension") && Has("guest-saw-extension"),"both see extension",75);
        }
        string dismantler=Environment.GetEnvironmentVariable("DIVELINK_QA_GUEST_DISMANTLE")=="1"?"guest":"host";
        for(int remaining=extend?2:1;remaining>0;remaining--){
            if(role==dismantler){
                original.GetComponentsInChildren<BaseDeconstructable>().First().Deconstruct();
                yield return null;
                var shell=FindObjectsOfType<ConstructableBase>().First(c=>c.techType==TechType.BaseCorridorI);
                float until=Time.realtimeSinceStartup+12;
                while(shell && Time.realtimeSinceStartup<until){
                    var reason=new TaskResult<string>();var allowed=new TaskResult<bool>();
                    yield return shell.DeconstructAsync(allowed,reason);
                    yield return null;
                }
                if(shell)throw new Exception("Native deconstruction stopped at "+shell.constructedAmount);
            }
            if(remaining>1){
                yield return AwaitLoot(()=>original && original.GetComponentsInChildren<BaseDeconstructable>().Length==1,"one section left on "+role,30);
                Signal(role+"-saw-shorter");
                yield return AwaitLoot(()=>Has("host-saw-shorter") && Has("guest-saw-shorter"),"both see shorter base",60);
            }
        }
        yield return AwaitLoot(()=>!original && LocalHabitats().Length==0,"old corridor gone on "+role,30);
        Signal(role+"-old-gone");
        yield return AwaitLoot(()=>Has("host-old-gone") && Has("guest-old-gone"),"both observed removal");
        if(role=="host")yield return PlaceNativeRoom(TechType.BaseCorridorGlassI);
        yield return AwaitLoot(()=>LocalHabitats().Length==1 && LocalHabitats()[0].GetComponentsInChildren<BaseDeconstructable>().Any(d=>(TechType)AccessTools.Field(typeof(BaseDeconstructable),"recipe").GetValue(d)==TechType.BaseCorridorGlassI),"replacement glass corridor on "+role,30);
        yield return new WaitForSecondsRealtime(3);
        if(LocalHabitats().Length!=1 || original)throw new Exception("Stale replacement geometry");
        Signal(role+"-pass");
    }
    IEnumerator SchoolTrip(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"two players",120);
        yield return EquipDiveTank();
        var center=site+Vector3.up;
        ReturnToWater(center+Vector3.back*2);
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.ArcticPeeper,false);yield return asset;
        bool hostOnly=Environment.GetEnvironmentVariable("DIVELINK_QA_HOST_SCHOOL")=="1";
        if(hostOnly && role=="host"){
            var natural=FindObjectsOfType<Creature>().Where(c=>c && c.GetComponent<Pickupable>() && Vector3.Distance(c.transform.position,center)<30)
                .Select(c=>c.GetComponent<PrefabIdentifier>()).Where(uid=>uid && !string.IsNullOrEmpty(uid.Id)).Select(uid=>uid.Id).Distinct().ToArray();
            if(natural.Length==0)throw new Exception("No native fish loaded at observation site");
            File.WriteAllLines(Path.Combine(signals,"natural-school-ids"),natural);
        }
        var school=new Dictionary<string,Creature>();
        for(int i=0;i<(role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_HOST_SCHOOL")=="1"?0:20);i++){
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
        if(hostOnly && role=="guest"){
            var natural=File.ReadAllLines(Path.Combine(signals,"natural-school-ids"));
            int visible=natural.Count(raw=>matches.ContainsKey(raw) && matches[raw] && matches[raw].GetComponentsInChildren<Renderer>().Any(r=>r.enabled && !r.forceRenderingOff));
            File.WriteAllText(Path.Combine(signals,"guest-natural-observed"),visible+" / "+natural.Length);
            if(visible==0)throw new Exception("Guest never saw native host animals");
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
        var wildlife=AccessTools.TypeByName("BelowZeroDive.Wildlife");
        var wildlifeInstance=AccessTools.Field(wildlife,"Active").GetValue(null);
        var matches=(Dictionary<string,Creature>)AccessTools.Field(wildlife,"encounters").GetValue(wildlifeInstance);
        if(role=="guest"){
            Creature peer=null;
            yield return AwaitLoot(()=>matches.TryGetValue("353f1dbd-60ab-4d12-b555-65d553daef60",out peer) && peer && peer.isActiveAndEnabled &&
                peer.GetComponentsInChildren<Renderer>().Any(r=>r.enabled && !r.forceRenderingOff),"visible fish bound to host encounter",20);
            fish=peer.gameObject;
            Signal("guest-observed-host-fish");
        }
        yield return AwaitLoot(()=>Has("guest-observed-host-fish"),"both tracking the same swimming fish");
        float start=Time.realtimeSinceStartup;float lastAngle=0,reverse=0,longest=0,lastProgress=start+3,maxStep=0,travel=0;
        Vector3 previous=fish.transform.position;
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
