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
    void Awake(){
        root=Paths.GameRootPath;signals=Environment.GetEnvironmentVariable("DIVELINK_QA_SIGNALS");role=Environment.GetEnvironmentVariable("DIVELINK_QA_ROLE");
        Directory.CreateDirectory(Path.Combine(root,"saves"));Directory.CreateDirectory(Path.Combine(root,"temp"));
        var h=new Harmony("local.divelink.qa.isolated");
        h.Patch(AccessTools.Constructor(typeof(UserStoragePC),new[]{typeof(string)}),prefix:new HarmonyMethod(typeof(PairQA),"PathPatch"));
        h.Patch(AccessTools.PropertyGetter(typeof(PlatformUtils),"temporaryCachePath"),prefix:new HarmonyMethod(typeof(PairQA),"Cache"));
    }
    void Signal(string tag){File.WriteAllText(Path.Combine(signals,tag),DateTime.UtcNow.ToString("O"));Logger.LogInfo(tag);}
    bool Has(string tag){return File.Exists(Path.Combine(signals,tag));}
    static readonly Vector3 site=new Vector3(45,-9,-75);
    IEnumerator Start(){
        while(!FindObjectOfType<uGUI_MainMenu>() || PlatformUtils.main==null)yield return null;
        UserStoragePC ready=null;
        while(ready==null){try{ready=PlatformUtils.main.GetUserStorage() as UserStoragePC;}catch(NullReferenceException){} yield return null;}
        var storage=PlatformUtils.main.GetUserStorage() as UserStoragePC;if(storage==null)throw new Exception("PC storage required");
        AccessTools.Field(typeof(UserStoragePC),"savePath").SetValue(storage,Path.Combine(root,"saves"));
        AccessTools.Method(typeof(uGUI_MainMenu),"StartNewGameAsync").Invoke(FindObjectOfType<uGUI_MainMenu>(),new object[]{GameModePresetId.Creative,null});
        while(!Player.main||!LargeWorld.main||LargeWorld.main.streamer==null||SaveLoadManager.main.isLoading||Player.main.GetPDA()==null)yield return null;
        yield return new WaitForSecondsRealtime(3);Player.main.SetPosition(site);
        while(Fleet.Active==null||Construction.Active==null||Construction.Active.World==null)yield return null;
        Signal(role+"-ready");
        if(role=="host")yield return Host();else yield return Guest();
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
        while(!Has("guest-driving"))yield return null;
        truck.StartPiloting();if(truck.IsPiloted())throw new Exception("second driver admitted");Signal("host-denied-second-seat");
        while(!Has("guest-left-seat"))yield return null;
        while(!FindObjectOfType<uGUI_MainMenu>() || PlatformUtils.main==null)yield return null;
        UserStoragePC ready=null;
        while(ready==null){try{ready=PlatformUtils.main.GetUserStorage() as UserStoragePC;}catch(NullReferenceException){} yield return null;}
        truck.StartPiloting();if(!truck.IsPiloted())throw new Exception("released seat remains locked");
        Signal("host-took-released-seat");Signal("host-pass");
    }
    IEnumerator Guest(){
        Base habitat=null;while(!habitat){habitat=FindObjectsOfType<Base>().FirstOrDefault(b=>!b.isGhost&&b.isPlaced&&(b.transform.position-site).sqrMagnitude<400);yield return null;}
        var hatch=habitat.GetComponentsInChildren<UseableDiveHatch>(true).FirstOrDefault();
        if(!hatch)throw new Exception("missing hatch interaction");
        Player.main.SetPosition(hatch.transform.position+hatch.transform.forward);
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
        var motor=FindObjectsOfType<SeaTruckMotor>().OrderBy(m=>(m.transform.position-site).sqrMagnitude).FirstOrDefault();
        if(!motor)throw new Exception("missing guest SeaTruck");
        Player.main.SetCurrentSub(null);Player.main.SetPosition(motor.transform.position+Vector3.up);
        yield return new WaitForSecondsRealtime(.5f);motor.StartPiloting();
        limit=Time.realtimeSinceStartup+5;while(!motor.IsPiloted()&&Time.realtimeSinceStartup<limit)yield return null;
        if(!motor.IsPiloted())throw new Exception("guest pilot denied");
        Signal("guest-driving");while(!Has("host-denied-second-seat"))yield return null;
        motor.ExitLockedMode();Signal("guest-left-seat");while(!Has("host-took-released-seat"))yield return null;
        Signal("guest-pass");
    }
}
