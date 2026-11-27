using System;
using System.IO;
using System.Linq;
using System.Collections;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using BelowZeroDive;

[BepInPlugin("local.divelink.pairtest","Dive Link two-client test","1.0")]
public class PairQA:BaseUnityPlugin
{
    static string root,signals,role;
    static void PathPatch(ref string __0){__0=Path.Combine(root,"saves");}
    static bool Cache(ref string __result){__result=Path.Combine(root,"temp");return false;}
    int windowWidth,windowHeight;
    float nextWindowCheck;
    void Update(){
        if(windowWidth==0 || Time.realtimeSinceStartup<nextWindowCheck)return;
        nextWindowCheck=Time.realtimeSinceStartup+1;
        if(Screen.fullScreen || Screen.width>windowWidth+20 || Screen.height>windowHeight+40)
            Screen.SetResolution(windowWidth,windowHeight,FullScreenMode.Windowed);
    }
    void Awake(){
        int.TryParse(Environment.GetEnvironmentVariable("DIVELINK_QA_WIDTH"),out windowWidth);
        int.TryParse(Environment.GetEnvironmentVariable("DIVELINK_QA_HEIGHT"),out windowHeight);
        Application.runInBackground=true;
        root=Paths.GameRootPath;signals=Environment.GetEnvironmentVariable("DIVELINK_QA_SIGNALS");role=Environment.GetEnvironmentVariable("DIVELINK_QA_ROLE");
        Directory.CreateDirectory(Path.Combine(root,"saves"));Directory.CreateDirectory(Path.Combine(root,"temp"));
        var h=new Harmony("local.divelink.qa.isolated");
        h.Patch(AccessTools.Constructor(typeof(UserStoragePC),new[]{typeof(string)}),prefix:new HarmonyMethod(typeof(PairQA),"PathPatch"));
        h.Patch(AccessTools.PropertyGetter(typeof(PlatformUtils),"temporaryCachePath"),prefix:new HarmonyMethod(typeof(PairQA),"Cache"));
    }
    void Signal(string tag){File.WriteAllText(Path.Combine(signals,tag),DateTime.UtcNow.ToString("O"));Logger.LogInfo(tag);}
    bool Has(string tag){return File.Exists(Path.Combine(signals,tag));}
    static readonly Vector3 site=new Vector3(45,-9,-75);
    static Vector3 walkInput;
    static void Walk(PlayerMotor __instance,ref Vector3 ___movementInputDirection){
        if(walkInput!=Vector3.zero && __instance==Player.main.groundMotor && __instance.canControl &&
            Player.main.playerController.inputEnabled && !FPSInputModule.current.lockMovement)___movementInputDirection=walkInput;
    }
    static void Wheel(SeaTruckMotor motor){
        AccessTools.Method(typeof(SeaTruckMotor),"OnClickSteeringWheel").Invoke(motor,new object[]{null});
    }
    static void PressContinue(ref bool __result){__result=true;}
    IEnumerator Start(){
        Signal(role+"-started");
        while(!FindObjectOfType<uGUI_MainMenu>() || PlatformUtils.main==null)yield return null;
        Signal(role+"-menu");
        UserStoragePC ready=null;
        while(ready==null){try{ready=PlatformUtils.main.GetUserStorage() as UserStoragePC;}catch(NullReferenceException){} yield return null;}
        Signal(role+"-storage");
        var storage=PlatformUtils.main.GetUserStorage() as UserStoragePC;if(storage==null)throw new Exception("PC storage required");
        AccessTools.Field(typeof(UserStoragePC),"savePath").SetValue(storage,Path.Combine(root,"saves"));
        AccessTools.Method(typeof(uGUI_MainMenu),"StartNewGameAsync").Invoke(FindObjectOfType<uGUI_MainMenu>(),new object[]{GameModePresetId.Creative,null});
        while(!Player.main||!LargeWorld.main||LargeWorld.main.streamer==null||SaveLoadManager.main.isLoading||Player.main.GetPDA()==null)yield return null;
        var intro=new Harmony("local.divelink.qa.continue");
        var key=AccessTools.Method(typeof(GameInput),"AnyKeyDown");
        intro.Patch(key,postfix:new HarmonyMethod(typeof(PairQA),"PressContinue"));
        try{
            do{yield return null;}while(WaitScreen.IsWaiting || Time.timeScale==0);
            yield return new WaitForSecondsRealtime(2);
        }finally{intro.Unpatch(key,HarmonyPatchType.Postfix,intro.Id);}
        Player.main.SetPosition(site);
        Signal(role+"-world");
        while(Fleet.Active==null||Construction.Active==null||Construction.Active.World==null)yield return null;
        Signal(role+"-ready");
        if(role=="host")yield return Host();else yield return Guest();
    }
    static StationView View(){
        var station=SharedStation.Active;
        return station==null?null:(StationView)AccessTools.Field(typeof(SharedStation),"view").GetValue(station);
    }
    static int Quartz(){return Inventory.main.container.GetCount(TechType.Quartz);}
    void Check(bool ok,string stage){if(!ok)throw new Exception(role+" failed "+stage);Signal(role+"-"+stage);}
    IEnumerator Drive(SeaTruckMotor motor,Vector3 direction){
        var origin=motor.transform.position;
        for(int i=1;i<=30;i++){
            if(!motor.IsPiloted())throw new Exception(role+" lost helm in transit");
            motor.transform.position=origin+direction*(i*.2f);
            yield return new WaitForSeconds(.12f);
        }
        Signal(role+"-finished-course");
    }
    IEnumerator ObserveRide(SeaTruckMotor motor,Vector3 offset,string driver){
        float limit=Time.realtimeSinceStartup+15;
        Vector3 start=motor.transform.position;
        float distance=0,error=0;
        var bounds=AccessTools.Method(typeof(SeaTruckSegment),"IsPlayerInBounds");
        do{
            if(!(bool)bounds.Invoke(motor.truckSegment,null))throw new Exception(role+" physically outside cabin");
            if((Player.main.currentInterior as SeaTruckSegment)!=motor.truckSegment || motor.IsPiloted())
                throw new Exception(role+" lost passenger state in transit");
            error=Mathf.Max(error,Vector3.Distance(offset,motor.transform.InverseTransformPoint(Player.main.transform.position)));
            distance=Mathf.Max(distance,Vector3.Distance(start,motor.transform.position));
            yield return null;
        }while((!Has(driver+"-finished-course")||distance<5) && Time.realtimeSinceStartup<limit);
        Logger.LogInfo("Passenger course "+driver+" travel="+distance+" max relative displacement="+error);
        if(distance<5 || error>1f || !Has(driver+"-finished-course"))throw new Exception(role+" passenger displacement on course: "+error+" travel="+distance);
    }
    IEnumerator Host(){
        yield return Base.InitializeAsync();yield return BaseGhost.InitializeAsync();
        var go=Instantiate(BaseGhost.GetBasePrefab(),site+Vector3.right*4,Quaternion.identity);
        Base b=go.GetComponent<Base>();b.SetSize(new Int3(3,3,3));var cell=new Int3(1,1,1);
        b.SetCorridor(cell,Base.NorthMask|Base.SouthMask,false);
        b.SetFaceType(new Base.Face(cell,Base.Direction.North),Base.FaceType.Hatch);
        b.isPlaced=true;AccessTools.Method(typeof(Base),"StorePreviousFaces").Invoke(b,null);b.RebuildGeometry();
        LargeWorldEntity.Register(go);
        var req=CraftData.GetPrefabForTechTypeAsync(TechType.SeaTruck,false);yield return req;
        var truck=Instantiate(req.GetResult(),site+Vector3.back*12,Quaternion.identity).GetComponentInChildren<SeaTruckMotor>();
        if(!truck)throw new Exception("missing motor");LargeWorldEntity.Register(truck.gameObject);
        Signal("host-built");
        while(!Has("guest-locker")||!FindObjectsOfType<Constructable>().Any(c=>c.techType==TechType.SmallLocker&&c.constructed&&c.GetComponentInParent<Base>()==b))yield return null;
        Signal("host-received-locker");
        var locker=FindObjectsOfType<Constructable>().Single(c=>c.techType==TechType.SmallLocker&&c.constructed&&c.GetComponentInParent<Base>()==b);
        string box=CargoStore.Id(locker.GetComponent<UniqueIdentifier>().Id);
        Player.main.SetPosition(locker.transform.position+Vector3.right);
        while(View()==null||!View().items.Any(i=>i.owner=="B"+box&&i.kind=="Quartz"))yield return null;
        var item=View().items.Single(i=>i.owner=="B"+box&&i.kind=="Quartz");
        int baseline=Quartz();
        AccessTools.Method(typeof(SharedStation),"Request").Invoke(SharedStation.Active,new object[]{box,item.id,item.version,"take"});
        while(Quartz()==baseline)yield return null;
        Check(Quartz()==baseline+1,"withdrew-quartz");
        while(!Has("guest-reconnected-clean"))yield return null;
        AccessTools.Method(typeof(SharedStation),"Request").Invoke(SharedStation.Active,new object[]{box,item.id,item.version,"take"});
        yield return new WaitForSecondsRealtime(2);
        Check(Quartz()==baseline+1 && View().items.Count(i=>i.id==item.id)==1 && View().items.All(i=>i.owner!="B"+box),"one-quartz");
        while(!Has("guest-driving"))yield return null;
        Player.main.ExitCurrentInterior();Player.main.SetPosition(truck.transform.position+Vector3.up);
        truck.truckSegment.EnterHatch(Player.main);
        Check((Player.main.currentInterior as SeaTruckSegment)==truck.truckSegment && !truck.IsPiloted(),"passenger");
        yield return new WaitForSeconds(1.5f);
        Vector3 local=truck.transform.InverseTransformPoint(Player.main.transform.position);
        Signal("move-now");
        yield return ObserveRide(truck,local,"guest");
        Check((Player.main.currentInterior as SeaTruckSegment)==truck.truckSegment && Vector3.Distance(local,truck.transform.InverseTransformPoint(Player.main.transform.position))<2,"rode-with-guest");
        Wheel(truck);if(truck.IsPiloted())throw new Exception("second driver admitted");Signal("host-denied-second-seat");
        while(!Has("guest-left-seat"))yield return null;
        yield return new WaitForSecondsRealtime(4);
        Wheel(truck);if(!truck.IsPiloted())throw new Exception("released seat remains locked");
        Signal("host-took-released-seat");
        while(!Has("guest-on-board"))yield return null;
        yield return Drive(truck,Vector3.forward);
        while(!Has("guest-rode-with-host"))yield return null;
        Signal("host-pass");
    }
    IEnumerator Guest(){
        Base habitat=null;while(!habitat){habitat=FindObjectsOfType<Base>().FirstOrDefault(b=>!b.isGhost&&b.isPlaced&&(b.transform.position-site).sqrMagnitude<400);yield return null;}
        UseableDiveHatch hatch=null;
        while(!hatch){hatch=habitat.GetComponentsInChildren<UseableDiveHatch>().FirstOrDefault(h=>h.isActiveAndEnabled);yield return null;}
        if(!hatch)throw new Exception("missing hatch interaction");
        Player.main.ExitCurrentInterior();
        Player.main.SetPosition(hatch.outsideExit.transform.position);
        Signal("guest-at-hatch");
        Logger.LogInfo("hatch enabled="+hatch.isActiveAndEnabled+" inside="+Player.main.IsInsideWalkable()+" cinematics="+PlayerCinematicController.cinematicModeCount+" scale="+Time.timeScale);
        hatch.OnHandClick(Player.main.GetComponent<GUIHand>());
        float limit=Time.realtimeSinceStartup+12;
        while(Player.main.GetCurrentSub()!=habitat.GetComponent<SubRoot>()&&Time.realtimeSinceStartup<limit)yield return null;
        if(Player.main.GetCurrentSub()!=habitat.GetComponent<SubRoot>())throw new Exception("guest hatch entry failed");
        Signal("guest-entered-hatch");
        var task=CraftData.GetPrefabForTechTypeAsync(TechType.SmallLocker,false);yield return task;
        var cabinet=Instantiate(task.GetResult(),habitat.GetComponent<SubRoot>().modulesRoot,false);
        cabinet.transform.position=Player.main.transform.position+Vector3.right;
        var c=cabinet.GetComponent<Constructable>();c._constructed=false;c.constructedAmount=1;c.SetIsInside(true);c.SetState(true,true);
        Signal("guest-locker");while(!Has("host-received-locker"))yield return null;
        var box=CargoStore.Id(c.GetComponent<UniqueIdentifier>().Id);
        while(View()==null||!View().boxes.Any(v=>v.id==box))yield return null;
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return asset;
        var quartz=CraftData.InstantiateFromPrefab(asset.GetResult(),TechType.Quartz,true).GetComponent<Pickupable>();
        int baseline=Quartz();quartz.Pickup(false);Inventory.main.container.AddItem(quartz);
        AccessTools.Method(typeof(SharedStation),"OfferNative").Invoke(SharedStation.Active,new object[]{quartz,box});
        while(!Has("host-withdrew-quartz"))yield return null;
        var plugin=FindObjectOfType<DivePlugin>();
        AccessTools.Method(typeof(DivePlugin),"StopLink").Invoke(plugin,null);
        yield return new WaitForSecondsRealtime(1);
        AccessTools.Method(typeof(DivePlugin),"StartLink").Invoke(plugin,new object[]{false});
        while(View()==null || !View().boxes.Any(v=>v.id==box))yield return null;
        Check(Quartz()==baseline && View().items.All(i=>i.owner!="B"+box),"reconnected-clean");
        while(!Has("host-one-quartz") || !FindObjectOfType<SeaTruckMotor>())yield return null;
        var motor=FindObjectsOfType<SeaTruckMotor>().OrderBy(m=>(m.transform.position-site).sqrMagnitude).FirstOrDefault();
        if(!motor)throw new Exception("missing guest SeaTruck");
        Player.main.SetCurrentSub(null);Player.main.SetPosition(motor.transform.position+Vector3.up);
        motor.truckSegment.EnterHatch(Player.main);
        yield return new WaitForSecondsRealtime(.5f);Wheel(motor);
        limit=Time.realtimeSinceStartup+5;while(!motor.IsPiloted()&&Time.realtimeSinceStartup<limit)yield return null;
        if(!motor.IsPiloted())throw new Exception("guest pilot denied");
        Signal("guest-driving");while(!Has("move-now"))yield return null;
        yield return Drive(motor,Vector3.right);
        while(!Has("host-denied-second-seat"))yield return null;
        AccessTools.Method(typeof(SeaTruckMotor),"StopPiloting").Invoke(motor,new object[]{false,false,false,false,false,null});
        while(motor.IsPiloted())yield return null;
        Signal("guest-left-seat");while(!Has("host-took-released-seat"))yield return null;
        Player.main.ExitCurrentInterior();Player.main.SetPosition(motor.transform.position+Vector3.up);
        motor.truckSegment.EnterHatch(Player.main);
        Check((Player.main.currentInterior as SeaTruckSegment)==motor.truckSegment && !motor.IsPiloted(),"passenger");
        var frame=motor.transform;
        yield return new WaitForSecondsRealtime(1);
        var ctrl=Player.main.playerController;
        var ground=Player.main.groundMotor;
        for(int k=0;k<10;k++){
            Logger.LogInfo("walk state ctrl="+ctrl.enabled+" swim="+Player.main.IsUnderwaterForSwimming()+" motor="+Player.main.motorMode+" input="+ctrl.inputEnabled+" lock="+FPSInputModule.current.lockMovement+" ground="+ground.isActiveAndEnabled+" control="+ground.canControl+" cinematic="+Player.main.cinematicModeActive+" pda="+Player.main.GetPDA().isInUse+" loc="+frame.InverseTransformPoint(Player.main.transform.position));
            if(Player.main.GetPDA().isInUse)Player.main.GetPDA().Close();
            if(ctrl.inputEnabled && !FPSInputModule.current.lockMovement && ground.isActiveAndEnabled && ground.canControl)break;
            yield return new WaitForSecondsRealtime(1);
        }
        var before=frame.InverseTransformPoint(Player.main.transform.position);
        var input=new Harmony("local.divelink.qa.walk");var move=AccessTools.Method(typeof(PlayerMotor),"Update");
        input.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Walk"));
        var offset=before;
        try{
            foreach(var direction in new[]{Vector3.forward,Vector3.back,Vector3.right,Vector3.left}){
                walkInput=direction;yield return new WaitForSeconds(.45f);
                Logger.LogInfo("walking direction="+walkInput+" actual="+AccessTools.Field(typeof(PlayerMotor),"movementInputDirection").GetValue(ground)+" at="+frame.InverseTransformPoint(Player.main.transform.position));
                offset=frame.InverseTransformPoint(Player.main.transform.position);
                var step=offset-before;step.y=0;
                if(step.magnitude>.1f)break;
            }
        }finally{walkInput=Vector3.zero;input.Unpatch(move,HarmonyPatchType.Postfix,input.Id);}
        var stride=offset-before;stride.y=0;
        Logger.LogInfo("Passenger stride="+stride+" mode="+Player.main.GetMode()+" scale="+Time.timeScale);
        Check(stride.magnitude>.1f && (Player.main.currentInterior as SeaTruckSegment)==motor.truckSegment,"walked-in-cab");
        Signal("guest-on-board");
        yield return ObserveRide(motor,offset,"host");
        Signal("guest-rode-with-host");
        Signal("guest-pass");
    }
}
