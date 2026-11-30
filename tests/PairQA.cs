using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using BelowZeroDive;

[BepInPlugin("local.divelink.pairtest","Dive Link two-client test","1.0")]
public partial class PairQA:BaseUnityPlugin
{
    static string root,signals,role;
    static void PathPatch(ref string __0){__0=Path.Combine(root,"saves");}
    static bool Cache(ref string __result){__result=Path.Combine(root,"temp");return false;}
    int windowWidth,windowHeight;
    float nextWindowCheck;
    readonly List<float> frameTimes=new List<float>();
    bool measureFrames;
    void Update(){
        CaptureDemo();
        if(measureFrames && frameTimes.Count<100000)frameTimes.Add(Time.unscaledDeltaTime*1000);
        if(windowWidth==0 || Time.realtimeSinceStartup<nextWindowCheck)return;
        nextWindowCheck=Time.realtimeSinceStartup+1;
        if(Screen.fullScreen || Screen.width>windowWidth+20 || Screen.height>windowHeight+40)
            Screen.SetResolution(windowWidth,windowHeight,FullScreenMode.Windowed);
    }
    LinkNoise noise;
    void OnDestroy(){if(noise!=null)noise.Dispose();}
    readonly bool manualPlay=Environment.GetEnvironmentVariable("DIVELINK_MANUAL_PLAY")=="1";
    void Awake(){
        int port;
        if(int.TryParse(Environment.GetEnvironmentVariable("DIVELINK_QA_PORT"),out port))AccessTools.Field(typeof(DiveLink),"port").SetValue(null,port);
        int.TryParse(Environment.GetEnvironmentVariable("DIVELINK_QA_WIDTH"),out windowWidth);
        int.TryParse(Environment.GetEnvironmentVariable("DIVELINK_QA_HEIGHT"),out windowHeight);
        if(windowWidth==0){Application.targetFrameRate=40;}
        Application.runInBackground=true;
        root=Paths.GameRootPath;signals=Environment.GetEnvironmentVariable("DIVELINK_QA_SIGNALS");role=Environment.GetEnvironmentVariable("DIVELINK_QA_ROLE");
        Application.logMessageReceived+=(message,stack,type)=>{
            if(type==LogType.Exception && stack.Contains("PairQA"))File.WriteAllText(Path.Combine(signals,role+"-failed"),message+"\n"+stack);
        };
        Directory.CreateDirectory(Path.Combine(root,"saves"));Directory.CreateDirectory(Path.Combine(root,"temp"));
        var h=new Harmony("local.divelink.qa.isolated");
        if(record)h.Patch(AccessTools.Method(typeof(Subtitles),"IsVisible"),prefix:new HarmonyMethod(typeof(PairQA),"HideRecordedSubtitles"));
        if(landing)WatchLanding(h);
        else h.Patch(AccessTools.Method(typeof(MainGameController),"ShouldPlayIntro"),postfix:new HarmonyMethod(typeof(PairQA),"SkipTestIntro"));
        if(role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_NOISE")=="1"){
            noise=new LinkNoise();
            h.Patch(AccessTools.Method(typeof(DiveLink),"Join"),postfix:new HarmonyMethod(typeof(LinkNoise),"Route"));
        }
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_EXPEDITION")=="1"){
            var thrust=new HarmonyMethod(typeof(PairQA),"Thrust");thrust.priority=Priority.First;
            h.Patch(AccessTools.Method(typeof(SeaTruckMotor),"FixedUpdate"),prefix:thrust);
        }
        // Batch-mode clients have no OS cursor lock. Feed focus only during the scripted helm input.
        if(windowWidth==0 || Environment.GetEnvironmentVariable("DIVELINK_QA_HANDLING")=="1")h.Patch(AccessTools.Method(typeof(AvatarInputHandler),"IsEnabled"),postfix:new HarmonyMethod(typeof(PairQA),"FocusedHelm"));
        if(!manualPlay)h.Patch(AccessTools.Method(typeof(GameInput),"GetLookDelta"),postfix:new HarmonyMethod(typeof(PairQA),"Steer"));
        h.Patch(AccessTools.Constructor(typeof(UserStoragePC),new[]{typeof(string)}),prefix:new HarmonyMethod(typeof(PairQA),"PathPatch"));
        h.Patch(AccessTools.PropertyGetter(typeof(PlatformUtils),"temporaryCachePath"),prefix:new HarmonyMethod(typeof(PairQA),"Cache"));
    }
    IEnumerator SaveNativeCheckpoint(Texture2D image){
        var manager=SaveLoadManager.main;
        while(manager.isSaving)yield return null;
        manager.NotifySaveInProgress(true);
        try{
            var temp=manager.SaveToTemporaryStorageAsync(image);yield return temp;
            if((int)temp.GetResult().error!=0)throw new IOException(temp.GetResult().errorMessage);
            var disk=manager.SaveToDeepStorageAsync();yield return disk;
            if((int)disk.GetResult().error!=0)throw new IOException(disk.GetResult().errorMessage);
        }finally{manager.NotifySaveInProgress(false);Destroy(image);}
    }
    void Signal(string tag){
        if(role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_CLEAN_GUEST")=="1" && Inventory.main && Inventory.main.container!=null){
            var group=Inventory.main.container.GetItems(TechType.Quartz);
            File.AppendAllText(Path.Combine(signals,"quartz-trace.txt"),tag+" "+DateTime.UtcNow.ToString("O")+" count="+Quartz()+" uids="+
                (group==null?"-":string.Join(",",group.Select(i=>i.item.GetComponent<UniqueIdentifier>().Id).ToArray()))+Environment.NewLine);
        }
        if(soakStage!=null && tag==role+"-pass")tag=role+"-done-"+soakStage;
        if(tag==role+"-ready"){measureFrames=true;frameTimes.Clear();}
        if((tag==role+"-pass" || tag==role+"-recovery-pass") && frameTimes.Count>1){
            var values=frameTimes.OrderBy(v=>v).ToArray();
            string stats=string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "frames={0} median_ms={1:F1} p95_ms={2:F1} p99_ms={3:F1}",
                values.Length,values[values.Length/2],values[(int)(values.Length*.95)],values[(int)(values.Length*.99)]);
            if(noise!=null)stats+=" "+noise.Stats();
            File.WriteAllText(Path.Combine(signals,tag+".timing"),stats);measureFrames=false;
        }
        File.WriteAllText(Path.Combine(signals,tag),DateTime.UtcNow.ToString("O"));Logger.LogInfo(tag);}
    bool Has(string tag){return File.Exists(Path.Combine(signals,tag));}
    static Vector3 site=new Vector3(45,-9,-75);
    static bool steering,filmSteer;
    static void FocusedHelm(ref bool __result){if(steering || handling)__result=true;}
    static void Steer(ref Vector2 __result){if(handling)__result=handlingLook;else if(steering)__result=new Vector2(filmSteer?1f:20f,0);}
    static Vector3 walkInput;
    static void Walk(PlayerMotor __instance,ref Vector3 ___movementInputDirection){
        if(walkInput!=Vector3.zero && __instance==Player.main.groundMotor && __instance.canControl &&
            Player.main.playerController.inputEnabled && !FPSInputModule.current.lockMovement)___movementInputDirection=walkInput;
    }
    static void Wheel(SeaTruckMotor motor){
        AccessTools.Method(typeof(SeaTruckMotor),"OnClickSteeringWheel").Invoke(motor,new object[]{null});
    }
    static void SkipTestIntro(ref bool __result){__result=false;}
    static void PressContinue(ref bool __result){__result=true;}
    IEnumerator Start(){
        FMOD.OUTPUTTYPE output;
        if(FMODUnity.RuntimeManager.CoreSystem.getOutput(out output)!=FMOD.RESULT.OK || output!=FMOD.OUTPUTTYPE.NOSOUND)
            throw new Exception("QA audio output must be NOSOUND");
        Logger.LogInfo("QA_AUDIO_NOSOUND");
        Signal(role+"-started");
        while(!FindObjectOfType<uGUI_MainMenu>() || PlatformUtils.main==null)yield return null;
        Signal(role+"-menu");
        UserStoragePC ready=null;
        while(ready==null){try{ready=PlatformUtils.main.GetUserStorage() as UserStoragePC;}catch(NullReferenceException){} yield return null;}
        Signal(role+"-storage");
        var storage=PlatformUtils.main.GetUserStorage() as UserStoragePC;if(storage==null)throw new Exception("PC storage required");
        AccessTools.Field(typeof(UserStoragePC),"savePath").SetValue(storage,Path.Combine(root,"saves"));
        string phase=Environment.GetEnvironmentVariable("DIVELINK_QA_RECOVERY");
        bool lanTest=Environment.GetEnvironmentVariable("DIVELINK_QA_LAN_MENU")=="1";
        if(lanTest){
            yield return AwaitLoot(()=>(bool)AccessTools.Method(typeof(DivePlugin),"MenuReady").Invoke(null,new object[]{uGUI_MainMenu.main}),"stock main menu available",80);
            var plugin=FindObjectOfType<DivePlugin>();if(!plugin)throw new Exception("Missing plugin");
            AccessTools.Field(typeof(DivePlugin),"launch").SetValue(plugin,null);
            var menuButton=uGUI_MainMenu.main.primaryOptions.GetComponentsInChildren<UnityEngine.UI.Button>().FirstOrDefault(b=>b.name=="DiveLinkMultiplayer");
            if(!menuButton){
                File.WriteAllLines(Path.Combine(signals,"main-menu-controls"),uGUI_MainMenu.main.primaryOptions.GetComponentsInChildren<Transform>(true)
                    .Select(t=>t.name+" parent="+t.parent.name+" components="+string.Join(",",t.GetComponents<Component>().Where(c=>c).Select(c=>c.GetType().Name).ToArray())).ToArray());
                yield return AwaitLoot(()=>menuButton=uGUI_MainMenu.main.primaryOptions.GetComponentsInChildren<UnityEngine.UI.Button>().FirstOrDefault(b=>b.name=="DiveLinkMultiplayer"),"native multiplayer button",5);
            }
            menuButton.onClick.Invoke();
            bool openLan=phase=="reload" || Environment.GetEnvironmentVariable("DIVELINK_QA_OPEN")=="1";
            if(role=="host"){
                AccessTools.Field(typeof(DivePlugin),"createOpen").SetValue(plugin,openLan);
                AccessTools.Method(typeof(DivePlugin),"PrepareHost").Invoke(plugin,null);
                File.WriteAllText(Path.Combine(signals,"lan-invite"),((string[])AccessTools.Field(typeof(DivePlugin),"launch").GetValue(plugin))[2]);
            }else{
                var browserField=AccessTools.Field(typeof(DivePlugin),"browser");string target=null,openInvite=null;
                yield return AwaitLoot(()=>{
                    var browser=browserField.GetValue(plugin);if(browser==null)return false;
                    var rows=(Array)AccessTools.Property(browser.GetType(),"Sessions").GetValue(browser,null);
                    if(rows.Length==0)return false;
                    var row=rows.GetValue(0);openInvite=(string)AccessTools.Field(row.GetType(),"OpenInvite").GetValue(row);target=AccessTools.Field(row.GetType(),"Address").GetValue(row).ToString();return true;
                },"LAN host discovered",30);
                if(phase!="reload"){ScreenCapture.CaptureScreenshot(Path.Combine(signals,"lan-menu.png"));yield return new WaitForSecondsRealtime(.5f);}
                AccessTools.Field(typeof(DivePlugin),"joinAddress").SetValue(plugin,phase=="reload"?"127.0.0.1":target);
                var codeField=AccessTools.Field(typeof(DivePlugin),"joinCode");
                var main=FindObjectOfType<uGUI_MainMenu>();
                var connect=AccessTools.Method(typeof(DivePlugin),"JoinFromMenu");
                if(openLan){
                    if(string.IsNullOrEmpty(openInvite))throw new Exception("open LAN session requested a code");
                    AccessTools.Field(typeof(DivePlugin),"joinAddress").SetValue(plugin,target);
                    yield return (IEnumerator)AccessTools.Method(typeof(DivePlugin),"JoinOpen").Invoke(plugin,new object[]{main,openInvite});
                    Signal("guest-open-lan-"+(phase??"new"));
                }else{
                    if(openInvite!=null)throw new Exception("private LAN session advertised its invitation");
                codeField.SetValue(plugin,"0000000000000000");
                yield return (IEnumerator)connect.Invoke(plugin,new object[]{main});
                if(Player.main || AccessTools.Field(typeof(DivePlugin),"launch").GetValue(plugin)!=null)throw new Exception("wrong invitation accepted");
                Signal("guest-denied-wrong-code");
                codeField.SetValue(plugin,File.ReadAllText(Path.Combine(signals,"lan-invite")));
                yield return (IEnumerator)connect.Invoke(plugin,new object[]{main});
                }
                if(AccessTools.Field(typeof(DivePlugin),"launch").GetValue(plugin)==null)throw new Exception("LAN join: "+AccessTools.Field(typeof(DivePlugin),"lanMessage").GetValue(plugin));
            }
        }
        if(lanTest && role=="guest"){}
        else if(phase=="crash" && role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_CLEAN_GUEST")=="1"){
            // The launcher has selected the recovered slot. Let the production plugin load it.
        }else if(!string.IsNullOrEmpty(phase) && phase!="new" && !(role=="guest" && Environment.GetEnvironmentVariable("DIVELINK_QA_CABIN_TRIP")=="1" && phase=="saved-build")){
            yield return SaveLoadManager.main.LoadSlotsAsync();
            if(SaveLoadManager.main.GetActiveSlotNames().Length!=1)throw new Exception("Expected one saved world");
            AccessTools.Method(typeof(uGUI_MainMenu),"LoadMostRecentSavedGame").Invoke(FindObjectOfType<uGUI_MainMenu>(),null);
        }else AccessTools.Method(typeof(uGUI_MainMenu),"StartNewGameAsync").Invoke(FindObjectOfType<uGUI_MainMenu>(),new object[]{(soak || Environment.GetEnvironmentVariable("DIVELINK_QA_COAST")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_CACHES")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_GATE")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_FROZEN")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_SPIRES")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_TOWER")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_BAY")=="1" || landing || Environment.GetEnvironmentVariable("DIVELINK_QA_CABIN_TRIP")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_FRUIT")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_GROUND")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_BED")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_RESPAWN")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_VEHICLES")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_ARCHITECT")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_RESEARCH")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_SANCTUARY")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_PREDATOR")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_EXPEDITION")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_BASE")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_MARG")=="1" || Environment.GetEnvironmentVariable("DIVELINK_QA_DAMAGED_TRAIN")=="1")?GameModePresetId.Survival:GameModePresetId.Creative,null});
        while(!Player.main||!LargeWorld.main||LargeWorld.main.streamer==null||SaveLoadManager.main.isLoading||Player.main.GetPDA()==null)yield return null;
        var intro=new Harmony("local.divelink.qa.continue");
        var key=AccessTools.Method(typeof(GameInput),"AnyKeyDown");
        intro.Patch(key,postfix:new HarmonyMethod(typeof(PairQA),"PressContinue"));
        try{
            do{yield return null;}while(WaitScreen.IsWaiting || Time.timeScale==0);
            yield return new WaitForSecondsRealtime(2);
        }finally{intro.Unpatch(key,HarmonyPatchType.Postfix,intro.Id);}
        if(!landing && (string.IsNullOrEmpty(phase)||phase=="new")){
            Player.main.SetPosition(site);
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
        }
        Signal(role+"-world");
        while(Fleet.Active==null||Construction.Active==null||Construction.Active.World==null)yield return null;
        Signal(role+"-ready");
        if(lanTest){
            var session=(DiveLink)AccessTools.Field(typeof(Fleet),"link").GetValue(Fleet.Active);
            if(role=="host" && phase=="reload")Signal("host-lan-restored-world");
            yield return AwaitLoot(()=>session.Visible,"host and guest connected from menu",75);
            if(role=="host"){
                var plugin=FindObjectOfType<DivePlugin>();
                var toggle=AccessTools.Method(typeof(DivePlugin),"OpenSessionOptions");
                toggle.Invoke(plugin,null);
                UnityEngine.UI.Button copy=null;
                yield return AwaitLoot(()=>copy=IngameMenu.main.GetComponentsInChildren<UnityEngine.UI.Button>().FirstOrDefault(b=>{
                    var label=b.GetComponentInChildren<TMPro.TMP_Text>();
                    return label && label.text.Contains("Скопировать код");
                }),"native session tab copy button",8);
                copy.onClick.Invoke();
                if(!IngameMenu.main.selected || GUIUtility.systemCopyBuffer!=session.Code)throw new Exception("Copy invitation: menu selected="+IngameMenu.main.selected+" token matches="+(GUIUtility.systemCopyBuffer==session.Code)+" active button="+(copy && copy.isActiveAndEnabled));
                toggle.Invoke(plugin,null);
                yield return AwaitLoot(()=>!IngameMenu.main.selected,"closed native session tab");
                Signal("host-session-menu-copy");
            }
            if(role=="host")File.WriteAllText(Path.Combine(signals,"host-lan-mode"),GameModeManager.GetCurrentPresetId().ToString());
            yield return AwaitLoot(()=>Has("host-lan-mode"),"host game mode");
            if(GameModeManager.GetCurrentPresetId().ToString()!=File.ReadAllText(Path.Combine(signals,"host-lan-mode")))throw new Exception("different LAN guest mode");
            const string receipt="DiveLink.QA.LanGuestMarker";
            if(phase=="reload"){
                if(role=="guest" && (SaveLoadManager.main.GetCurrentSlot()!="slot0001" || !Story.StoryGoalManager.main.completedGoals.Contains(receipt)))throw new Exception("LAN join loaded different guest progress");
                Signal(role+"-verified-lan-reload");
                yield return AwaitLoot(()=>Has("guest-verified-lan-reload") && Has("host-verified-lan-reload"),"both players loaded the world");
                yield return (IEnumerator)AccessTools.Method(typeof(IngameMenu),"QuitToMainMenuAsync").Invoke(IngameMenu.main,null);
                UnityEngine.UI.Button again=null;
                yield return AwaitLoot(()=>uGUI_MainMenu.main && uGUI_MainMenu.main.primaryOptions &&
                    (again=uGUI_MainMenu.main.primaryOptions.GetComponentsInChildren<UnityEngine.UI.Button>().FirstOrDefault(b=>b.name=="DiveLinkMultiplayer")),"multiplayer after leaving world",90);
                again.onClick.Invoke();
                yield return AwaitLoot(()=>FindObjectsOfType<uGUI_OptionsPanel>().Any(p=>p.isActiveAndEnabled),"multiplayer options after leaving world");
                Signal(role+"-lan-restored");yield break;
            }
            if(role=="guest")Story.StoryGoalManager.main.completedGoals.Add(receipt);
            yield return SaveNativeCheckpoint(new Texture2D(2,2));
            if(role=="guest"){
                string saveInfo=Path.Combine(root,"saves",SaveLoadManager.main.GetCurrentSlot(),"gameinfo.json");
                long savedAt=File.GetLastWriteTimeUtc(saveInfo).Ticks;
                yield return AwaitLoot(()=>Directory.GetFiles(Path.Combine(signals,"host","BepInEx","config","DiveLink"),"*.save",SearchOption.AllDirectories).Any(f=>File.GetLastWriteTimeUtc(f).Ticks>=savedAt),"guest vault upload",100);
            }
            Signal(role+"-lan-saved");
            yield return AwaitLoot(()=>Has("guest-lan-saved") && Has("host-lan-saved"),"both saves ready",120);
            Signal(role+"-pass");Application.Quit();yield break;
        }
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_CROSSWORM")=="1"){yield return CrossWormZone();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_CHARGERS")=="1"){yield return SharedCharger(phase);yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_DAMAGED_TRAIN")=="1"){yield return DamagedTrain(phase);yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_MARG")=="1"){yield return MargueritTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_FITTINGS")=="1"){yield return CheckVehicleUpgrades();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_DRILL_SLOT")=="1"){
            if(phase=="reload")yield return ReloadDrill();else yield return OtherVehicles();yield break;
        }
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_CELL_LIGHT")=="1"){yield return CheckCellPair();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_MODULE_USE")=="1"){yield return UseTrainModules();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_NATIVE_BUILD")=="1"){yield return BuilderRoundTrip();yield break;}
        if(manualPlay){
            var link=(DiveLink)AccessTools.Field(typeof(Fleet),"link").GetValue(Fleet.Active);
            var side=role=="host"?-1f:1f;
            ReturnToWater(site+Vector3.right*side*2);
            while(!link.Visible || !GameObject.Find("Dive Link - напарник"))yield return null;
            MainCameraControl.main.LookAt(site-Vector3.right*side*2);
            Signal(role+"-pass");
            yield break;
        }
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_QUARTZ_DROP")=="1"){yield return QuartzDropTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_SCHOOL")=="1"){yield return SchoolTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_CABIN_TRIP")=="1"){yield return CabinTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_SHARED_LOOT")=="1"){yield return SharedLootTrip();yield break;}
        if(campaign){yield return CampaignTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_BAY")=="1"){yield return BayAudit();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_FURNITURE")=="1"){yield return FurnitureAudit();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_FLEET_BUILDS")=="1"){yield return GuestFleetBuilds();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_SAVED_BUILD")=="1"){yield return SavedGuestBuild();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_SPIRES")=="1"){yield return SpiresTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_TOWER")=="1"){yield return TowerTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_FROZEN")=="1"){yield return FrozenTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_PARTNER_FILM")=="1"){yield return PartnerFilm();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_GATE")=="1"){yield return GateTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_CACHES")=="1"){yield return CabinetCaches();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_HANDLING")=="1"){yield return HandlingTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_COAST")=="1"){
            while(!Has("host-ready")||!Has("guest-ready"))yield return null;
            yield return EquipDiveTank();
            foreach(bool baseline in new[]{true,false}){
                DayNightCycle.main.SetDayNightTime(.5f);
                ReturnToWater(new Vector3(45,-1,-75));
                yield return new WaitForSecondsRealtime(2);
                Signal(role+(baseline?"-coast-original":"-coast-start"));
                yield return Survey(Time.realtimeSinceStartup+34,baseline,true);
            }
            Signal(role+"-pass");yield break;
        }
        if(soak){yield return Soak();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_TRAIL")=="1"){yield return Trail();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_TRAVERSE")=="1"){yield return Traverse();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_PREDATOR")=="1"){yield return Predator();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_SANCTUARY")=="1"){yield return Sanctuary();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_OUTCROP")=="1"){yield return OutcropTest();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_RESEARCH")=="1"){yield return ResearchTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_ARCHITECT")=="1"){yield return ArchitectTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_RESPAWN")=="1"){yield return SurvivalRespawn();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_BED")=="1"){yield return BedTrip();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_GROUND")=="1"){if(string.IsNullOrEmpty(phase))yield return GroundItems();else yield return GroundRollback(phase);yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_FRUIT")=="1"){yield return FruitTrip();yield break;}
        if(landing){yield return Landing();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_JOURNEY")=="1"){yield return Journey();yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_BASE")=="1"){yield return BaseCrash(phase);yield break;}
        if(!string.IsNullOrEmpty(phase)){yield return Recovery(phase);yield break;}
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_VEHICLES")=="1"){
            yield return OtherVehicles();yield break;
        }
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_EXPEDITION")=="1"){yield return ExpeditionTest();yield break;}
        yield return SharedHarvest();
        if(role=="host")yield return Host();else yield return Guest();
    }
    static void BoardOther(Component vehicle){
        var suit=vehicle as Exosuit;
        if(suit)suit.EnterVehicle(Player.main,true,false);else ((Hoverbike)vehicle).EnterVehicle();
    }
    static bool PilotsOther(Component vehicle){
        var suit=vehicle as Exosuit;
        return suit?Player.main.GetVehicle()==suit:((Hoverbike)vehicle).GetPilotingCraft();
    }
    static void LeaveOther(Component vehicle){
        var bike=vehicle as Hoverbike;
        if(bike)bike.ExitVehicle();else Player.main.ExitLockedMode(false,true,null);
    }
    IEnumerator WeldSuit(Component craft){
        var hull=craft.GetComponent<LiveMixin>();
        if(!hull)throw new Exception("Exosuit has no hull");
        if(role=="host"){
            hull.TakeDamage(50,craft.transform.position,DamageType.Normal,null);
            if(hull.health>=hull.maxHealth)throw new Exception("Survival damage did not affect suit");
            File.WriteAllText(Path.Combine(signals,"initial-hull"),hull.health.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
            while(!Has("guest-welded"))yield return null;
        }else{
            while(!Has("initial-hull"))yield return null;
            float initial=float.Parse(File.ReadAllText(Path.Combine(signals,"initial-hull")),System.Globalization.CultureInfo.InvariantCulture);
            float end=Time.realtimeSinceStartup+10;
            while(Math.Abs(hull.health-initial)>.05f && Time.realtimeSinceStartup<end)yield return null;
            if(Math.Abs(hull.health-initial)>.05f)throw new Exception("Host hull damage did not arrive "+hull.health+" vs "+initial);
            var toolAsset=CraftData.GetPrefabForTechTypeAsync(TechType.Welder,false);yield return toolAsset;
            var welder=CraftData.InstantiateFromPrefab(toolAsset.GetResult(),TechType.Welder,true).GetComponent<Welder>();
            var pickup=welder.GetComponent<Pickupable>();pickup.Pickup(false);
            var item=Inventory.main.container.AddItem(pickup);
            Inventory.main.quickSlots.DeselectImmediate();
            if(Inventory.main.quickSlots.GetSlotBinding(0)!=TechType.Welder)Inventory.main.quickSlots.Bind(0,item);
            Inventory.main.quickSlots.SelectImmediate(0);
            var cell=welder.GetComponent<EnergyMixin>();
            if(cell.IsDepleted())yield return cell.SpawnDefaultAsync(1f,new TaskResult<bool>());
            Player.main.SetPosition(craft.transform.position+Vector3.right*2);
            MainCameraControl.main.LookAt(craft.transform.position);
            yield return new WaitForSecondsRealtime(1);
            var target=AccessTools.Field(typeof(Welder),"activeWeldTarget");
            var weld=AccessTools.Method(typeof(Welder),"Weld");
            for(int i=0;i<2;i++){target.SetValue(welder,hull);weld.Invoke(welder,null);}
            if(hull.health<=initial)throw new Exception("Welder did not repair damaged Exosuit");
            File.WriteAllText(Path.Combine(signals,"weld-amount"),hull.health.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
            Signal("guest-welded");
        }
        float expected=float.Parse(File.ReadAllText(Path.Combine(signals,"weld-amount")),System.Globalization.CultureInfo.InvariantCulture);
        float limit=Time.realtimeSinceStartup+12;
        while(Math.Abs(hull.health-expected)>.05f && Time.realtimeSinceStartup<limit)yield return null;
        if(Math.Abs(hull.health-expected)>.05f)throw new Exception("Exosuit repair differs "+role+" "+hull.health+" vs "+expected);
        Signal(role+"-repaired-hull");
        while(!Has("guest-repaired-hull")||!Has("host-repaired-hull"))yield return null;
    }
    IEnumerator CheckSharedDrillArm(Exosuit suit){
        var drill=TechType.ExosuitDrillArmModule;
        yield return AwaitLoot(()=>suit && suit.modules!=null,"equipment");
        var slots=new List<string>();suit.modules.GetSlots(EquipmentType.ExosuitArm,slots);
        string slot=slots.OrderBy(s=>s,StringComparer.Ordinal).First();
        Player.main.SetPosition(suit.transform.position+Vector3.right*2);
        Signal(role+"-at-suit");
        yield return AwaitLoot(()=>Has("guest-at-suit") && Has("host-at-suit"),"both divers beside suit",90);
        if(role=="guest"){
            var prefab=CraftData.GetPrefabForTechTypeAsync(drill,false);yield return prefab;
            var pickup=CraftData.InstantiateFromPrefab(prefab.GetResult(),drill,true).GetComponent<Pickupable>();
            if(!Inventory.main.Pickup(pickup,false))throw new Exception("drill pickup");
            var item=Inventory.main.container.GetItems(drill).Single();
            if(!Inventory.AddOrSwap(item,suit.modules,slot))throw new Exception("guest install rejected");
        }
        yield return AwaitLoot(()=>suit.modules.GetTechTypeInSlot(slot)==drill,"mounted drill on "+role,50);
        Signal(role+"-installed");
        yield return AwaitLoot(()=>Has("guest-installed") && Has("host-installed"),"both equipped");
        if(role=="guest"){
            Player.main.SetPosition(suit.transform.position+Vector3.right*2);
            if(!Inventory.AddOrSwap(suit.modules.GetItemInSlot(slot),Inventory.main.container))throw new Exception("guest removal rejected");
        }
        yield return AwaitLoot(()=>suit.modules.GetTechTypeInSlot(slot)==TechType.None && Inventory.main.container.GetCount(drill)==(role=="guest"?1:0),"guest removed drill",50);
        Signal(role+"-saw-empty-slot");
        yield return AwaitLoot(()=>Has("guest-saw-empty-slot") && Has("host-saw-empty-slot"),"both saw guest removal");
        if(role=="guest"){
            Player.main.SetPosition(suit.transform.position+Vector3.right*2);
            if(!Inventory.AddOrSwap(Inventory.main.container.GetItems(drill).Single(),suit.modules,slot))throw new Exception("guest refit rejected");
        }
        yield return AwaitLoot(()=>suit.modules.GetTechTypeInSlot(slot)==drill,"refitted drill",50);
        Signal(role+"-refitted");
        yield return AwaitLoot(()=>Has("host-refitted") && Has("guest-refitted"),"both observed refit",60);
        bool remoteDrill=Environment.GetEnvironmentVariable("DIVELINK_QA_GUEST_DRILL")=="1";
        bool pilot=remoteDrill==(role=="guest");
        string oreFile=Path.Combine(signals,"ore-start");
        if(role=="host"){
            Vector3 anchor=suit.transform.position+suit.transform.forward*3;
            File.WriteAllLines(oreFile,new[]{anchor.x.ToString("R"),anchor.y.ToString("R"),anchor.z.ToString("R")});
            File.WriteAllText(Path.Combine(signals,"ore-hold"),CargoStore.Id(suit.storageContainer.storageRoot.Id));
        }
        yield return AwaitLoot(()=>File.Exists(oreFile),"deposit location");
        var coords=File.ReadAllLines(oreFile).Select(float.Parse).ToArray();
        var oreAsset=CraftData.GetPrefabForTechTypeAsync(TechType.DrillableTitanium,false);yield return oreAsset;
        var ore=Instantiate(oreAsset.GetResult(),new Vector3(coords[0],coords[1],coords[2]),Quaternion.identity).GetComponent<Drillable>();
        yield return null;
        bool lastFragment=Environment.GetEnvironmentVariable("DIVELINK_QA_LAST_FRAGMENT")=="1";
        if(lastFragment){
            var finalPiece=new float[ore.health.Length];finalPiece[0]=1;
            AccessTools.Method(typeof(Harvest),"ApplyHealth").Invoke(null,new object[]{ore,finalPiece});
        }
        Signal(role+"-ore-loaded");
        yield return AwaitLoot(()=>Has("host-ore-loaded") && Has("guest-ore-loaded"),"both native deposits");
        if(pilot){
            Player.main.SetPosition(suit.transform.position+Vector3.right);
            foreach(var socket in suit.GetComponentsInChildren<EnergyMixin>(true))
                if(!socket.GetBatteryGameObject())yield return socket.SetBatteryAsync(TechType.PowerCell,1,new TaskResult<InventoryItem>());
            BoardOther(suit);
            yield return AwaitLoot(()=>suit.GetPilotingMode() && suit.GetComponentInChildren<ExosuitDrillArm>(),"pilot and drill");
            var arm=suit.GetComponentInChildren<ExosuitDrillArm>();
            var cam=MainCamera.camera.transform;
            float initial=ore.health.Sum(),cooldown=0;
            ((IExosuitArm)arm).OnUseDown(out cooldown);
            yield return AwaitLoot(()=>Has("peer-saw-drill-spin"),"remote drill animation",12);
            float until=Time.realtimeSinceStartup+(remoteDrill?60:12);
            while((lastFragment?ore.health.Any(v=>v>0):ore.health.All(v=>v>0)) && Time.realtimeSinceStartup<until){
                var piece=ore.GetComponentsInChildren<Collider>().First(c=>c.enabled && !c.isTrigger);
                ore.transform.position+=cam.position+cam.forward*3-piece.bounds.center;
                Physics.SyncTransforms();
                AccessTools.Method(typeof(ExosuitDrillArm),"OnHit").Invoke(arm,null);
                yield return null;
            }
            ((IExosuitArm)arm).OnUseUp(out cooldown);
            if(lastFragment && ore.health.Any(v=>v>0))throw new Exception("last fragment did not break");
            Signal(role+"-piloted-drill");
            if(ore.health.Sum()>=initial)throw new Exception("ore took no drill damage pilot="+suit.CanPilot()+" active="+suit.GetPilotingMode()+" health="+initial+" camera="+cam.position+" ore="+ore.transform.position);
            yield return new WaitForSecondsRealtime(1.5f);
            File.WriteAllText(Path.Combine(signals,"ore-damage"),initial+" -> "+ore.health.Sum());
            File.WriteAllText(Path.Combine(signals,"ore-state"),string.Join(",",ore.health.Select(v=>v.ToString()).ToArray()));
        }
        if(!pilot){
            yield return AwaitLoot(()=>suit.GetComponentsInChildren<ExosuitDrillArm>().Any(a=>a.animator && a.animator.GetBool("use_tool")),"observer drill spin",75);
            Signal("peer-saw-drill-spin");
        }
        yield return AwaitLoot(()=>Has("ore-state") && ore.health.Any(v=>v==0) && File.ReadAllText(Path.Combine(signals,"ore-state"))==string.Join(",",ore.health.Select(v=>v.ToString()).ToArray()),"same broken mesh on "+role,45);
        var meshes=(MeshRenderer[])AccessTools.Field(typeof(Drillable),"renderers").GetValue(ore);
        if(meshes.Where((m,i)=>ore.health[i]==0).Any(m=>m.gameObject.activeSelf))throw new Exception("broken ore still visible");
        string hold=File.ReadAllText(Path.Combine(signals,"ore-hold"));
        yield return AwaitLoot(()=>View().items.Any(i=>i.owner=="B"+hold && ItemData.Type(i.kind)=="Titanium"),"titanium in shared suit hold",50);
        Signal(role+"-ore-loot");
        yield return AwaitLoot(()=>Has("host-ore-loot") && Has("guest-ore-loot"),"both see loot");
        if(pilot)LeaveOther(suit);
        int bagBefore=Inventory.main.container.GetCount(TechType.Titanium);
        if(role=="host")File.WriteAllText(Path.Combine(signals,"ore-transfer"),View().items.First(i=>i.owner=="B"+hold && ItemData.Type(i.kind)=="Titanium").id);
        yield return AwaitLoot(()=>Has("ore-transfer"),"one ore id");
        string mined=File.ReadAllText(Path.Combine(signals,"ore-transfer"));
        if(role=="guest"){
            ReturnToWater(suit.storageContainer.transform.position+Vector3.right);
            yield return new WaitForSecondsRealtime(1);
            var item=View().items.Single(i=>i.id==mined);
            AccessTools.Method(typeof(SharedStation),"Request").Invoke(SharedStation.Active,new object[]{hold,mined,item.version,"take"});
        }
        yield return AwaitLoot(()=>View().items.Any(i=>i.id==mined && i.owner.StartsWith("N")) && Inventory.main.container.GetCount(TechType.Titanium)==bagBefore+(role=="guest"?1:0),"single mined titanium transferred on "+role,45);
        Signal(role+"-verified-ore-transfer");
        if(role=="host"){
            Player.main.SetPosition(suit.transform.position+Vector3.right*2);
            if(!Inventory.AddOrSwap(suit.modules.GetItemInSlot(slot),Inventory.main.container))throw new Exception("host removal rejected");
        }
        yield return AwaitLoot(()=>suit.modules.GetTechTypeInSlot(slot)==TechType.None && Inventory.main.container.GetCount(drill)==(role=="host"?1:0),"removed drill on "+role,50);
        if(role=="host")File.WriteAllText(Path.Combine(signals,"removed-drill-id"),Inventory.main.container.GetItems(drill).Single().item.GetComponent<UniqueIdentifier>().Id);
        Signal(role+"-transferred-drill");
        yield return AwaitLoot(()=>Has("host-transferred-drill") && Has("guest-transferred-drill"),"both observed final inventory",60);
        if(role=="host"){
            var socket=suit.GetComponentsInChildren<EnergyMixin>(true).First(m=>m.compatibleBatteries.Contains(TechType.PowerCell));
            File.WriteAllLines(Path.Combine(signals,"saved-socket"),new[]{socket.GetBatteryGameObject().GetComponent<UniqueIdentifier>().Id,socket.charge.ToString("R",System.Globalization.CultureInfo.InvariantCulture)});
        }
        yield return SaveNativeCheckpoint(new Texture2D(2,2));
        Signal(role+"-pass");Application.Quit();
    }
    IEnumerator CheckVehicleUpgrades(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"both upgrade clients",90);
        var vehicles=new[]{TechType.Exosuit,TechType.SeaTruck,TechType.Hoverbike};
        var upgrades=new[]{TechType.ExosuitThermalReactorModule,TechType.SeaTruckUpgradeHorsePower,TechType.HoverbikeJumpModule};
        for(int i=0;i<vehicles.Length;i++){
            var type=vehicles[i];var upgrade=upgrades[i];string marker="upgrade-"+type;
            if(role=="host"){
                var prefab=CraftData.GetPrefabForTechTypeAsync(type,false);yield return prefab;
                var obj=Instantiate(prefab.GetResult(),site+Vector3.right*(3+i*8),Quaternion.identity);
                var rb=obj.GetComponentInChildren<Rigidbody>();if(rb)rb.isKinematic=true;
                LargeWorldEntity.Register(obj);
                File.WriteAllText(Path.Combine(signals,marker+"-id"),obj.GetComponent<PrefabIdentifier>().Id);
            }
            yield return AwaitLoot(()=>Has(marker+"-id"),"spawn "+type);
            string raw=File.ReadAllText(Path.Combine(signals,marker+"-id"));
            if(role=="guest")raw=new Guid(CargoStore.Id(View().world+"craft"+CargoStore.Id(raw))).ToString("D");
            UniqueIdentifier uid=null;
            yield return AwaitLoot(()=>UniqueIdentifier.TryGetIdentifier(raw,out uid) && uid,"shared "+type,60);
            Equipment eq=null;
            yield return AwaitLoot(()=>{
                if(type==TechType.Exosuit)eq=uid.GetComponentInChildren<Exosuit>().modules;
                if(type==TechType.SeaTruck)eq=uid.GetComponentInChildren<SeaTruckUpgrades>().modules;
                if(type==TechType.Hoverbike)eq=uid.GetComponentInChildren<Hoverbike>().modules;
                return eq!=null;
            },"upgrade slots");
            string slot=null;if(!eq.GetCompatibleSlot(TechData.GetEquipmentType(upgrade),out slot))throw new Exception("missing compatible slot");
            ReturnToWater(uid.transform.position+Vector3.right*2);yield return new WaitForSecondsRealtime(1);
            bool installer=(i==1)==(role=="host");
            if(installer){
                var asset=CraftData.GetPrefabForTechTypeAsync(upgrade,false);yield return asset;
                var pickup=CraftData.InstantiateFromPrefab(asset.GetResult(),upgrade,true).GetComponent<Pickupable>();
                if(!Inventory.main.Pickup(pickup,false) || !Inventory.AddOrSwap(Inventory.main.container.GetItems(upgrade).Single(),eq,slot))throw new Exception("upgrade install rejected: "+type);
            }
            yield return AwaitLoot(()=>eq.GetTechTypeInSlot(slot)==upgrade,"installed "+upgrade,50);
            Signal(role+"-"+marker+"-installed");
            yield return AwaitLoot(()=>Has("host-"+marker+"-installed") && Has("guest-"+marker+"-installed"),"both saw "+upgrade);
            ReturnToWater(uid.transform.position+Vector3.right*2);yield return new WaitForSecondsRealtime(1);
            if(!installer && !Inventory.AddOrSwap(eq.GetItemInSlot(slot),Inventory.main.container))throw new Exception("upgrade removal rejected: "+type);
            yield return AwaitLoot(()=>eq.GetTechTypeInSlot(slot)==TechType.None && Inventory.main.container.GetCount(upgrade)==(installer?0:1),"single "+upgrade,50);
            Signal(role+"-"+marker+"-removed");
            yield return AwaitLoot(()=>Has("host-"+marker+"-removed") && Has("guest-"+marker+"-removed"),"both completed "+type);
            if(type==TechType.Hoverbike)yield return RaceVehicleSlot(eq,slot,uid.transform);
        }
        Signal(role+"-pass");
    }
    IEnumerator RaceVehicleSlot(Equipment equipment,string slot,Transform vehicle){
        var tech=TechType.HoverbikeIceWormReductionModule;
        var asset=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return asset;
        var pickup=CraftData.InstantiateFromPrefab(asset.GetResult(),tech,true).GetComponent<Pickupable>();
        if(!Inventory.main.Pickup(pickup,false))throw new Exception("race pickup");
        ReturnToWater(vehicle.position+Vector3.right*2);
        Signal(role+"-race-ready");
        yield return AwaitLoot(()=>Has("guest-race-ready") && Has("host-race-ready"),"both have a separate module");
        Inventory.AddOrSwap(Inventory.main.container.GetItems(tech).Single(),equipment,slot);
        yield return AwaitLoot(()=>equipment.GetTechTypeInSlot(slot)==tech,"one mounted module");
        // Give a losing guest offer time to return through normal inventory delivery.
        float stable=Time.realtimeSinceStartup+6;while(Time.realtimeSinceStartup<stable)yield return null;
        File.WriteAllText(Path.Combine(signals,role+"-race-bag"),Inventory.main.container.GetCount(tech).ToString());
        yield return AwaitLoot(()=>Has("guest-race-bag") && Has("host-race-bag"),"both counted race results");
        if(int.Parse(File.ReadAllText(Path.Combine(signals,"guest-race-bag")))+int.Parse(File.ReadAllText(Path.Combine(signals,"host-race-bag")))!=1)throw new Exception("competing deposits lost or duplicated a module");
        ReturnToWater(vehicle.position+Vector3.right*2);
        Inventory.AddOrSwap(equipment.GetItemInSlot(slot),Inventory.main.container);
        yield return AwaitLoot(()=>equipment.GetTechTypeInSlot(slot)==TechType.None,"race slot emptied",45);
        stable=Time.realtimeSinceStartup+6;while(Time.realtimeSinceStartup<stable)yield return null;
        File.WriteAllText(Path.Combine(signals,role+"-race-final"),Inventory.main.container.GetCount(tech).ToString());
        yield return AwaitLoot(()=>Has("guest-race-final") && Has("host-race-final"),"both counted withdrawals");
        if(int.Parse(File.ReadAllText(Path.Combine(signals,"host-race-final")))+int.Parse(File.ReadAllText(Path.Combine(signals,"guest-race-final")))!=2)throw new Exception("competing withdrawals changed total module count");
    }
    IEnumerator ReloadDrill(){
        var drill=TechType.ExosuitDrillArmModule;
        yield return AwaitLoot(()=>FindObjectsOfType<Exosuit>().Any(s=>s && s.modules!=null) && View()!=null,"saved suit",75);
        var suit=FindObjectsOfType<Exosuit>().First(s=>s && s.modules!=null);
        Signal(role+"-drill-world");
        yield return AwaitLoot(()=>Has("guest-drill-world") && Has("host-drill-world"),"both rejoined worlds",90);
        var saved=File.ReadAllLines(Path.Combine(signals,"saved-socket"));
        float expectedCharge=float.Parse(saved[1],System.Globalization.CultureInfo.InvariantCulture);
        yield return AwaitLoot(()=>suit.GetComponentsInChildren<EnergyMixin>(true).Count(m=>m.GetBatteryGameObject() &&
            m.GetBatteryGameObject().GetComponent<UniqueIdentifier>().Id==saved[0] && Mathf.Abs(m.charge-expectedCharge)<1)==1 &&
            Inventory.main.container.GetCount(TechType.PowerCell)==0,"one original cell and matching charge after rejoin");
        var slots=new List<string>();suit.modules.GetSlots(EquipmentType.ExosuitArm,slots);
        float until=Time.realtimeSinceStartup+8;
        while(Time.realtimeSinceStartup<until){
            if(slots.Any(s=>suit.modules.GetTechTypeInSlot(s)==drill) || Inventory.main.container.GetCount(drill)!=(role=="host"?1:0))throw new Exception("drill duplicated or missing after restart");
            yield return null;
        }
        if(role=="host" && Inventory.main.container.GetItems(drill).Single().item.GetComponent<UniqueIdentifier>().Id!=File.ReadAllText(Path.Combine(signals,"removed-drill-id")))throw new Exception("drill identity changed on reload");
        var coords=File.ReadAllLines(Path.Combine(signals,"ore-start")).Select(float.Parse).ToArray();
        var deposit=CraftData.GetPrefabForTechTypeAsync(TechType.DrillableTitanium,false);yield return deposit;
        var ore=Instantiate(deposit.GetResult(),new Vector3(coords[0],coords[1],coords[2]),Quaternion.identity).GetComponent<Drillable>();
        string expected=File.ReadAllText(Path.Combine(signals,"ore-state"));
        yield return AwaitLoot(()=>ore.health!=null && string.Join(",",ore.health.Select(n=>n.ToString()).ToArray())==expected,"deposit survives reload",40);
        var item=View().items.Single(i=>i.id==File.ReadAllText(Path.Combine(signals,"ore-transfer")));
        if(!item.owner.StartsWith("N"))throw new Exception("mined titanium returned to suit on reload");
        if(role=="guest"){
            string native=SharedStation.NativeId(View().world,item);
            if(!Inventory.main.container.GetItems(TechType.Titanium).Any(i=>i.item.GetComponent<UniqueIdentifier>().Id==native))throw new Exception("mined item missing on reload");
        }
        Signal(role+"-drill-reloaded");
    }
    IEnumerator VehicleCellTrip(Component craft){
        var mix=craft.GetComponentsInChildren<EnergyMixin>(true).First(m=>m.compatibleBatteries.Contains(TechType.PowerCell));
        var select=AccessTools.Method(typeof(EnergyMixin),"Select");
        if(role=="host"){
            if(!mix.GetBatteryGameObject())yield return mix.SetBatteryAsync(TechType.PowerCell,.5f,new TaskResult<InventoryItem>());
            mix.GetBatteryGameObject().GetComponent<Battery>().charge=73;
        }
        yield return AwaitLoot(()=>mix.GetBatteryGameObject() && Mathf.Abs(mix.charge-73)<1,"shared installed 73-unit power cell",25);
        Player.main.SetPosition(mix.transform.position+Vector3.up);
        yield return new WaitForSecondsRealtime(.4f);
        if(role=="guest"){
            int before=Inventory.main.container.GetCount(TechType.PowerCell);
            select.Invoke(mix,new object[]{null});
            yield return AwaitLoot(()=>!mix.GetBatteryGameObject() && Inventory.main.container.GetCount(TechType.PowerCell)==before+1,"guest removed shared cell",25);
            Signal("guest-cell-out");while(!Has("host-cell-empty"))yield return null;
            var cell=Inventory.main.container.GetItems(TechType.PowerCell).First(i=>Mathf.Abs(i.item.GetComponent<Battery>().charge-73)<1);
            Player.main.SetPosition(mix.transform.position+Vector3.up);
            select.Invoke(mix,new object[]{cell});
            yield return AwaitLoot(()=>mix.GetBatteryGameObject() && Inventory.main.container.GetCount(TechType.PowerCell)==before,"guest installed shared cell",25);
        }else{
            while(!Has("guest-cell-out"))yield return null;
            yield return AwaitLoot(()=>!mix.GetBatteryGameObject(),"host sees empty socket");
            Signal("host-cell-empty");
        }
        yield return AwaitLoot(()=>mix.GetBatteryGameObject() && Mathf.Abs(mix.charge-73)<1,"restored charge on both clients",25);
        Signal(role+"-cell-swap");
        yield return AwaitLoot(()=>Has("guest-cell-swap") && Has("host-cell-swap"),"both confirmed restored socket");
        if(role=="host")mix.ModifyCharge(-5);
        yield return AwaitLoot(()=>Mathf.Abs(mix.charge-68)<1,"shared five-unit vehicle drain",15);
        Signal(role+"-cell-drain");
    }
    IEnumerator OtherVehicles(){
        yield return EquipDiveTank();
        foreach(var tech in new[]{TechType.Exosuit,TechType.Hoverbike}){
            string tag=tech.ToString();
            Component craft=null;
            if(role=="host"){
                var asset=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return asset;
                var obj=Instantiate(asset.GetResult(),site+Vector3.right*8,Quaternion.identity);
                LargeWorldEntity.Register(obj);
                craft=tech==TechType.Exosuit?(Component)obj.GetComponentInChildren<Exosuit>():obj.GetComponentInChildren<Hoverbike>();
                File.WriteAllText(Path.Combine(signals,"vehicle-id-"+tag),craft.GetComponentInParent<PrefabIdentifier>().Id);
                Signal(tag+"-spawned");
            }else{
                while(!Has(tag+"-spawned") || View()==null)yield return null;
                string raw=File.ReadAllText(Path.Combine(signals,"vehicle-id-"+tag));
                string mirror=new Guid(CargoStore.Id(View().world+"craft"+CargoStore.Id(raw))).ToString("D");
                UniqueIdentifier uid;
                while(!UniqueIdentifier.TryGetIdentifier(mirror,out uid) || !uid)yield return null;
                craft=tech==TechType.Exosuit?(Component)uid.GetComponentInChildren<Exosuit>():uid.GetComponentInChildren<Hoverbike>();
            }
            if(tech==TechType.Exosuit && Environment.GetEnvironmentVariable("DIVELINK_QA_DRILL_SLOT")=="1"){
                yield return VehicleCellTrip(craft);yield return CheckSharedDrillArm((Exosuit)craft);yield break;
            }
            if(tech==TechType.Exosuit){yield return VehicleCellTrip(craft);yield return WeldSuit(craft);}
            Player.main.ExitCurrentInterior();
            // Empty Snowfoxes rise rapidly underwater. Approach the current seat, as the normal hand interaction requires.
            float approach=Time.realtimeSinceStartup+.75f;
            while(Time.realtimeSinceStartup<approach){Player.main.SetPosition(craft.transform.position+Vector3.right);yield return null;}
            if(role=="guest"){
                Logger.LogInfo("Board request "+tag+" player="+Player.main.transform.position+" craft="+craft.transform.position+
                    " fleetWaiting="+AccessTools.Field(typeof(Fleet),"waiting").GetValue(Fleet.Active)+" riding="+AccessTools.Field(typeof(Fleet),"riding").GetValue(Fleet.Active));
                BoardOther(craft);float end=Time.realtimeSinceStartup+5;
                while(!PilotsOther(craft)&&Time.realtimeSinceStartup<end)yield return null;
                if(!PilotsOther(craft)){
                    throw new Exception("Board denied for "+tag+" guest="+Player.main.transform.position+" vehicle="+craft.transform.position+
                        " host="+File.ReadAllText(Path.Combine(signals,"park-"+tag))+" pending="+AccessTools.Field(typeof(Fleet),"asked").GetValue(Fleet.Active));
                }
                Check(PilotsOther(craft),tag+"-pilot");
                if(tech==TechType.Exosuit){
                    var movingSuit=(Exosuit)craft;
                    float movingUntil=Time.realtimeSinceStartup+8;
                    while(!Has("host-suit-walk") && Time.realtimeSinceStartup<movingUntil){
                        // Drive the native walking animator with repeatable ground contact and forward motion.
                        AccessTools.Field(typeof(Vehicle),"timeOnGround").SetValue(movingSuit,Time.time);
                        movingSuit.GetComponent<Rigidbody>().velocity=movingSuit.transform.forward*2;
                        yield return new WaitForFixedUpdate();
                    }
                    if(!Has("host-suit-walk"))throw new Exception("Observer did not see moving Prawn animator");
                    var hull=craft.GetComponent<LiveMixin>();float hp=hull.health;
                    hull.TakeDamage(8,craft.transform.position,DamageType.Collide,null);
                    float until=Time.realtimeSinceStartup+10;
                    while(hull.health>=hp && Time.realtimeSinceStartup<until)yield return null;
                    if(hull.health>=hp)throw new Exception("Remote pilot collision not applied");
                    File.WriteAllText(Path.Combine(signals,"guest-collision-hp.tmp"),hull.health.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
                    File.Move(Path.Combine(signals,"guest-collision-hp.tmp"),Path.Combine(signals,"guest-collision-hp"));
                }
                while(!Has("host-"+tag+"-excluded"))yield return null;
                LeaveOther(craft);yield return new WaitForSecondsRealtime(1);
                Check(!PilotsOther(craft),tag+"-released");
                while(!Has("host-"+tag+"-pilot"))yield return null;
            }else{
                while(!Has("guest-"+tag+"-pilot")){
                    File.WriteAllText(Path.Combine(signals,"park-"+tag),craft.transform.position.ToString("F1"));
                    yield return new WaitForSecondsRealtime(.3f);
                }
                if(tech==TechType.Exosuit){
                    var movingSuit=(Exosuit)craft;
                    yield return AwaitLoot(()=>!movingSuit.GetPilotingMode() && movingSuit.mainAnimator.GetFloat("move_speed_z")>.5f,"observer Prawn locomotion",12);
                    var legs=movingSuit.GetComponentsInChildren<SkinnedMeshRenderer>().SelectMany(mesh=>mesh.bones)
                        .Where(b=>b && System.Text.RegularExpressions.Regex.IsMatch(b.name,"leg|foot|ankle|thigh|shin|calf|knee",System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Distinct().ToArray();
                    if(legs.Length==0)throw new Exception("Prawn legs missing on observer: "+string.Join(",",movingSuit.GetComponentsInChildren<SkinnedMeshRenderer>().SelectMany(mesh=>mesh.bones).Where(b=>b).Select(b=>b.name).Distinct().Take(60).ToArray()));
                    Player.main.SetPosition(movingSuit.transform.position+movingSuit.transform.right*5);
                    var initial=legs.Select(b=>b.localRotation).ToArray();
                    float end=Time.realtimeSinceStartup+4,maxAngle=0;
                    while(Time.realtimeSinceStartup<end && maxAngle<4){
                        MainCameraControl.main.LookAt(movingSuit.transform.position);
                        for(int j=0;j<legs.Length;j++)maxAngle=Mathf.Max(maxAngle,Quaternion.Angle(initial[j],legs[j].localRotation));
                        yield return null;
                    }
                    if(maxAngle<4)throw new Exception("Remote suit leg bones stayed still: "+maxAngle+" ground="+movingSuit.mainAnimator.GetBool("onGround")+" driver="+movingSuit.mainAnimator.GetBool("player_in")+" speed="+movingSuit.mainAnimator.GetFloat("move_speed_z")+" animator="+movingSuit.mainAnimator.enabled+" clip="+string.Join(",",movingSuit.mainAnimator.GetCurrentAnimatorClipInfo(0).Select(c=>c.clip.name).ToArray())+" bones="+string.Join(",",legs.Select(b=>b.name).Take(12).ToArray()));
                    File.WriteAllText(Path.Combine(signals,"observer-leg-degrees"),maxAngle.ToString("F2"));
                    Signal("host-suit-walk");
                    while(!Has("guest-collision-hp"))yield return null;
                    var hp=float.Parse(File.ReadAllText(Path.Combine(signals,"guest-collision-hp")),System.Globalization.CultureInfo.InvariantCulture);
                    if(Math.Abs(craft.GetComponent<LiveMixin>().health-hp)>.05f)throw new Exception("Hull disagreement after guest collision");
                }
                BoardOther(craft);Check(!PilotsOther(craft),tag+"-excluded");
                while(!Has("guest-"+tag+"-released"))yield return null;
                yield return new WaitForSecondsRealtime(.5f);Player.main.SetPosition(craft.transform.position+Vector3.right);
                BoardOther(craft);Check(PilotsOther(craft),tag+"-pilot");
                LeaveOther(craft);yield return new WaitForSecondsRealtime(1);
            }
        }
        var suit=FindObjectOfType<Exosuit>().GetComponent<Dockable>();
        if(role=="host"){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.SeaTruckDockingModule,false);yield return asset;
            var obj=Instantiate(asset.GetResult(),site+Vector3.back*15,Quaternion.identity);
            LargeWorldEntity.Register(obj);yield return null;
            var bay=obj.GetComponentInChildren<SeaTruckDockingBay>(true);
            AccessTools.Method(typeof(SeaTruckDockingBay),"Dock").Invoke(bay,new object[]{suit});
            while(!Has("guest-dock-attached"))yield return null;
            while(suit.isDocked)yield return null;
            while(!Has("guest-dock-released"))yield return null;
        }else{
            while(!suit.isDocked || !suit.GetComponentInParent<SeaTruckSegment>())yield return null;
            var bay=suit.GetComponentInParent<SeaTruckSegment>().GetComponentInChildren<SeaTruckDockingBay>(true);
            Player.main.SetPosition(bay.dockingPosition.position+Vector3.right);
            yield return new WaitForSecondsRealtime(.8f);
            Signal("guest-dock-attached");
            ((IDockingBay)bay).EjectDocked();
            while(suit.isDocked)yield return null;
            Signal("guest-dock-released");
        }
        if(role=="host"){
            while(!Has("guest-dock-released"))yield return null;
            string raw=suit.GetComponentInParent<PrefabIdentifier>().Id;
            var point=suit.transform.position;
            var health=suit.GetComponent<LiveMixin>();
            health.TakeDamage(health.maxHealth*3,point,DamageType.Normal,null);
            float limit=Time.realtimeSinceStartup+10;
            while(suit && Time.realtimeSinceStartup<limit)yield return null;
            if(suit)throw new Exception("Destroyed Prawn survived on the host");
            while(!Has("guest-wreck-gone"))yield return null;
            var prefab=CraftData.GetPrefabForTechTypeAsync(TechType.Exosuit,false);yield return prefab;
            var stale=Instantiate(prefab.GetResult(),point,Quaternion.identity);
            stale.GetComponent<PrefabIdentifier>().Id=raw;LargeWorldEntity.Register(stale);
            limit=Time.realtimeSinceStartup+8;
            while(stale && Time.realtimeSinceStartup<limit)yield return null;
            if(stale)throw new Exception("Native rollback resurrected destroyed Prawn");
            Signal("host-wreck-persisted");
        }else{
            float limit=Time.realtimeSinceStartup+15;
            while(suit && Time.realtimeSinceStartup<limit)yield return null;
            if(suit)throw new Exception("Destroyed Prawn still exists on guest");
            Signal("guest-wreck-gone");
            while(!Has("host-wreck-persisted"))yield return null;
        }
        Signal(role+"-pass");
    }
    IEnumerator SharedHarvest(){
        var kinds=Array.ConvertAll(HarvestLedger.Minerals,name=>(TechType)Enum.Parse(typeof(TechType),name));
        var pickups=new List<Pickupable>();
        for(int i=0;i<kinds.Length;i++){
            var prefab=CraftData.GetPrefabForTechTypeAsync(kinds[i],false);yield return prefab;
            var go=Instantiate(prefab.GetResult(),site+new Vector3(i%5*.4f,1,1+i/5*.4f),Quaternion.identity);
            var rb=go.GetComponent<Rigidbody>();if(rb)rb.isKinematic=true;
            pickups.Add(go.GetComponent<Pickupable>());
        }
        Player.main.SetPosition(site);
        yield return new WaitForSecondsRealtime(2);
        Signal(role+"-minerals-ready");
        while(!Has("host-minerals-ready")||!Has("guest-minerals-ready"))yield return null;
        if(role=="guest"){
            for(int i=0;i<kinds.Length;i++){
                int before=Inventory.main.container.GetCount(kinds[i]);
                float limit=Time.realtimeSinceStartup+10;
                do{
                    if(soak){
                        Player.main.SetPosition(pickups[i].transform.position+Vector3.up);
                        yield return new WaitForSecondsRealtime(.35f);
                    }
                    if(pickups[i].gameObject.activeSelf)Inventory.main.Pickup(pickups[i],false);
                    yield return new WaitForSecondsRealtime(.6f);
                    if(!soak)break;
                }while(Inventory.main.container.GetCount(kinds[i])==before && Time.realtimeSinceStartup<limit);
                while(Inventory.main.container.GetCount(kinds[i])==before && Time.realtimeSinceStartup<limit)yield return null;
                if(Inventory.main.container.GetCount(kinds[i])!=before+1)throw new Exception("Shared pickup "+kinds[i]);
            }
            Signal("guest-harvested-all-minerals");
        }else{
            while(!Has("guest-harvested-all-minerals"))yield return null;
            foreach(var pickup in pickups){
                if(pickup.gameObject.activeSelf || Inventory.main.Pickup(pickup,false))throw new Exception("Duplicate world pickup "+pickup.name);
            }
            Signal("host-harvested-once");
        }
    }
    static StationView View(){
        var station=SharedStation.Active;
        return station==null?null:(StationView)AccessTools.Field(typeof(SharedStation),"view").GetValue(station);
    }
    static int Quartz(){return Inventory.main.container.GetCount(TechType.Quartz);}
    void Check(bool ok,string stage){if(!ok)throw new Exception(role+" failed "+stage);Signal(role+"-"+stage);}
    IEnumerator Drive(SeaTruckMotor motor,Vector3 direction){
        var startHeading=motor.transform.rotation;
        float end=Time.realtimeSinceStartup+6;
        steering=true;
        try{
            while(Quaternion.Angle(startHeading,motor.transform.rotation)<30 && Time.realtimeSinceStartup<end)yield return null;
        }finally{steering=false;}
        float angle=Quaternion.Angle(startHeading,motor.transform.rotation);
        if(angle<30)throw new Exception(role+" native steering failed, angle="+angle+" kinematic="+motor.useRigidbody.isKinematic+" power="+AccessTools.Method(typeof(SeaTruckMotor),"IsPowered").Invoke(motor,null)+" input="+AvatarInputHandler.main.IsEnabled()+" canTurn="+AccessTools.Method(typeof(SeaTruckMotor),"CanTurn").Invoke(motor,null)+" underAttack="+motor.truckSegment.underCreatureAttack+" y="+motor.transform.position.y);
        Signal(role+"-steered-by-input");
        motor.useRigidbody.angularVelocity=Vector3.zero;
        var origin=motor.transform.position;var initial=motor.transform.rotation;
        for(int i=1;i<=30;i++){
            if(!motor.IsPiloted())throw new Exception(role+" lost helm in transit");
            float a=i*Mathf.PI/15f;
            motor.transform.SetPositionAndRotation(origin+direction*(i*.2f),initial*Quaternion.Euler(38*Mathf.Sin(a),i*12f,i*12f));
            yield return new WaitForSeconds(.12f);
        }
        var finish=motor.transform.position;
        if(Vector3.Distance(origin,finish)<5.5f)throw new Exception("Driver course incomplete");
        File.WriteAllBytes(Path.Combine(signals,role+"-destination"),
            BitConverter.GetBytes(finish.x).Concat(BitConverter.GetBytes(finish.y)).Concat(BitConverter.GetBytes(finish.z)).ToArray());
        Signal(role+"-finished-course");
    }
    IEnumerator ObserveRide(SeaTruckMotor motor,SeaTruckSegment room,Vector3 offset,string driver){
        float limit=Time.realtimeSinceStartup+23;
        Vector3 start=motor.transform.position;
        float distance=0,error=0,tilt=0,arrival=float.PositiveInfinity,missSince=-1,maxMiss=0;

        do{
            Physics.SyncTransforms();
            var body=Player.main.GetComponent<CharacterController>();
            var area=OrientedBounds.ToWorldBounds(room.transform,room.interiorBounds);
            var hits=Physics.OverlapBox(area.position,area.extents,area.rotation,1<<body.gameObject.layer,QueryTriggerInteraction.Collide);
            var point=room.transform.InverseTransformPoint(Player.main.transform.position);
            bool center=OrientedBounds.Contains(room.interiorBounds,point);
            bool overlap=hits.Any(hit=>hit==body || hit.GetComponentInParent<Player>()==Player.main);
            if(overlap)missSince=-1;
            else if(missSince<0)missSince=Time.realtimeSinceStartup;
            else maxMiss=Mathf.Max(maxMiss,Time.realtimeSinceStartup-missSince);
            bool capsule=OrientedBounds.Contains(room.interiorBounds,room.transform.InverseTransformPoint(body.bounds.center));
            if(!center || !capsule || !body.enabled || maxMiss>.12f)
                throw new Exception(role+" outside "+room.name+" point="+point+" origin="+offset+" center="+room.interiorBounds.position+" extents="+room.interiorBounds.extents+" body="+body.enabled+" colliderLocal="+room.transform.InverseTransformPoint(body.bounds.center)+" worldBox="+room.transform.InverseTransformPoint(area.position)+" half="+area.extents+" worldContains="+OrientedBounds.Contains(area,Player.main.transform.position)+" hits="+hits.Length+" rotation="+motor.transform.eulerAngles);
            if((Player.main.currentInterior as SeaTruckSegment)!=motor.truckSegment || motor.IsPiloted())
                throw new Exception(role+" lost passenger state in transit");
            error=Mathf.Max(error,Vector3.Distance(offset,room.transform.InverseTransformPoint(Player.main.transform.position)));
            distance=Mathf.Max(distance,Vector3.Distance(start,motor.transform.position));
            tilt=Mathf.Max(tilt,Vector3.Angle(motor.transform.up,Vector3.up));
            if(Has(driver+"-finished-course")){
                var b=File.ReadAllBytes(Path.Combine(signals,driver+"-destination"));
                arrival=Vector3.Distance(motor.transform.position,new Vector3(BitConverter.ToSingle(b,0),BitConverter.ToSingle(b,4),BitConverter.ToSingle(b,8)));
            }
            yield return new WaitForFixedUpdate();
        }while((arrival>.4f) && Time.realtimeSinceStartup<limit);
        Logger.LogInfo("Passenger course "+driver+" travel="+distance+" longest physics-query gap="+maxMiss+" tilt="+tilt+" destination error="+arrival+" max relative displacement="+error);
        if(arrival>.4f || tilt<120f || error>1f || !Has(driver+"-finished-course"))throw new Exception(role+" passenger displacement on course: "+error+" travel="+distance);
    }
    static List<SeaTruckSegment> Train(SeaTruckMotor motor){
        var parts=new List<SeaTruckSegment>();motor.truckSegment.GetTruckChain(parts);return parts;
    }
    IEnumerator WalkCorridor(SeaTruckMotor motor,int last){
        var chain=Train(motor);
        if(chain.Count!=3 || !chain[1].GetComponentInChildren<StorageContainer>(true) ||
            !chain[2].GetComponentInChildren<Bed>(true))throw new Exception("Incomplete module chain");
        var player=Player.main;
        yield return new WaitForSeconds(1);
        var controller=player.GetComponent<CharacterController>();
        for(int i=1;i<=last;i++){
            var room=chain[i];var target=room.transform.TransformPoint(room.interiorBounds.position);
            float until=Time.realtimeSinceStartup+10;
            while(Time.realtimeSinceStartup<until){
                var step=Vector3.ProjectOnPlane(target-player.transform.position,Vector3.up);
                if(step.magnitude<.65f)break;
                controller.Move(Vector3.ClampMagnitude(step,2.5f*Time.deltaTime));yield return null;
            }
            if(!(bool)AccessTools.Method(typeof(SeaTruckSegment),"IsPlayerInBounds").Invoke(room,null))
                throw new Exception("Blocked corridor at module "+i+" passenger="+room.transform.InverseTransformPoint(player.transform.position)+" target="+room.interiorBounds.position);
            var end=room.transform.InverseTransformPoint(player.transform.position);
            Logger.LogInfo("Module "+i+" local="+end+" center="+room.interiorBounds.position+" extents="+room.interiorBounds.extents);
            if(!OrientedBounds.Contains(room.interiorBounds,end))throw new Exception("Corridor ended outside room");
            Signal(role+"-walked-module-"+i);
            if(i==1)yield return ModuleLocker(room);
        }
    }
    IEnumerator ModuleLocker(SeaTruckSegment room){
        if(role=="host"){
            var bins=room.GetComponentsInChildren<StorageContainer>(true);
            var ids=bins.Where(bin=>bin.storageRoot).Select(bin=>CargoStore.Id(bin.storageRoot.Id)).ToArray();
            while(!View().boxes.Any(box=>Array.IndexOf(ids,box.id)>=0))yield return null;
            var target=View().boxes.Where(box=>Array.IndexOf(ids,box.id)>=0).OrderBy(box=>Vector3.Distance(box.pos,Player.main.transform.position)).First();
            var quartz=Inventory.main.container.GetItems(TechType.Quartz).First().item;
            AccessTools.Method(typeof(SharedStation),"OfferNative").Invoke(SharedStation.Active,new object[]{quartz,target.id});
            while(!View().items.Any(item=>item.owner=="B"+target.id&&item.kind=="Quartz"))yield return null;
            File.WriteAllText(Path.Combine(signals,"module-box"),target.id);
            Signal("host-filled-module");
        }else{
            var box=File.ReadAllText(Path.Combine(signals,"module-box"));
            while(!View().items.Any(entry=>entry.owner=="B"+box&&entry.kind=="Quartz"))yield return null;
            var liveDoor=Fleet.Active.BoxPosition(box,Vector3.positiveInfinity);
            if(!room.GetComponentsInChildren<StorageContainer>(true).Any(bin=>Vector3.Distance(bin.transform.position,liveDoor)<.05f))
                throw new Exception("Module locker position does not follow its prefab");
            var item=View().items.Single(entry=>entry.owner=="B"+box&&entry.kind=="Quartz");
            int before=Quartz();
            yield return new WaitForSecondsRealtime(.5f);
            AccessTools.Method(typeof(SharedStation),"Request").Invoke(SharedStation.Active,new object[]{box,item.id,item.version,"take"});
            while(Quartz()==before)yield return null;
            Check(Quartz()==before+1,"took-module-quartz");
        }
    }
    SeaTruckMotor commissionedCab;
    IEnumerator CreateTrain(Action<SeaTruckMotor> done,TechType[] moduleTypes=null){
        var req=CraftData.GetPrefabForTechTypeAsync(TechType.SeaTruck,false);yield return req;
        var truck=commissionedCab;
        if(truck)truck.transform.SetPositionAndRotation(site+Vector3.back*12,Quaternion.identity);
        else truck=Instantiate(req.GetResult(),site+Vector3.back*12,Quaternion.identity).GetComponentInChildren<SeaTruckMotor>();
        if(!truck)throw new Exception("missing motor");LargeWorldEntity.Register(truck.gameObject);
        foreach(var socket in truck.GetComponentsInChildren<EnergyMixin>(true)){
            if(!socket.GetBatteryGameObject())yield return socket.SetBatteryAsync(TechType.PowerCell,1,new TaskResult<InventoryItem>());
        }
        var previous=truck.truckSegment;
        foreach(var type in moduleTypes??new[]{TechType.SeaTruckStorageModule,TechType.SeaTruckSleeperModule}){
            var part=CraftData.GetPrefabForTechTypeAsync(type,false);yield return part;
            var module=Instantiate(part.GetResult(),previous.transform.position-previous.transform.forward*6,previous.transform.rotation).GetComponent<SeaTruckSegment>();
            LargeWorldEntity.Register(module.gameObject);module.frontConnection.SetConnectedTo(previous.rearConnection);
            previous=module;
        }
        done(truck);
    }
    IEnumerator UseTrainModules(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"both worlds",75);
        ReturnToWater(site);
        if(role=="host")yield return CreateTrain(cab=>{},new[]{TechType.SeaTruckAquariumModule,TechType.SeaTruckTeleportationModule});
        yield return AwaitLoot(()=>FindObjectOfType<SeaTruckAquarium>() && FindObjectOfType<SeaTruckTeleporter>(),"module pair",45);
        var tank=FindObjectOfType<SeaTruckAquarium>();var tele=FindObjectOfType<SeaTruckTeleporter>();
        yield return AwaitLoot(()=>tele.isPowered && tele.isConstructed,"native tether target online",45);
        var tankKey=Path.Combine(signals,"tank-id");
        if(role=="host")File.WriteAllText(tankKey,CargoStore.Id(tank.storageContainer.storageRoot.Id));
        yield return AwaitLoot(()=>File.Exists(tankKey),"tank identity");
        var box=File.ReadAllText(tankKey);
        yield return AwaitLoot(()=>View()!=null && View().boxes.Any(b=>b.id==box),"aquarium in station snapshot");
        if(role=="host"){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.ArcticPeeper,false);yield return asset;
            var fish=Instantiate(asset.GetResult(),tank.transform.position,Quaternion.identity).GetComponent<Pickupable>();
            string fishId=CargoStore.Id("harvest|Fish.ArcticPeeper:"+fish.GetComponent<PrefabIdentifier>().Id);
            File.WriteAllText(Path.Combine(signals,"tank-fish"),fishId);
            AccessTools.Method(typeof(SeaTruckAquarium),"Collect").Invoke(tank,new object[]{fish});
        }
        yield return AwaitLoot(()=>Has("tank-fish") && View().items.Count(i=>i.id==File.ReadAllText(Path.Combine(signals,"tank-fish")) && i.owner=="B"+box && i.kind.StartsWith("ArcticPeeper"))==1,"shared fish in aquarium",35);
        if(role=="guest"){
            var asset=CraftData.GetPrefabForTechTypeAsync(TechType.TeleportationTool,false);yield return asset;
            var tool=Instantiate(asset.GetResult()).GetComponent<TeleportationTool>();
            ReturnToWater(tele.transform.position+Vector3.forward*20);
            AccessTools.Method(typeof(TeleportationTool),"MovePlayer").Invoke(tool,null);
            if((Player.main.currentInterior as SeaTruckSegment)!=(SeaTruckSegment)AccessTools.Method(typeof(SeaTruckSegment),"GetFirstSegment").Invoke(tele.truckSegment,null) || Vector3.Distance(Player.main.transform.position,tele.playerSpawnPos.position)>2)throw new Exception("Tether missed module");
            Signal("guest-landed-in-teleporter");
        }
        yield return AwaitLoot(()=>Has("guest-landed-in-teleporter"),"guest arrival");
        Signal(role+"-pass");
    }
    IEnumerator CreateHabitat(Action<Base> created){
        yield return Base.InitializeAsync();yield return BaseGhost.InitializeAsync();
        var go=Instantiate(BaseGhost.GetBasePrefab(),site+Vector3.right*4,Quaternion.identity);
        Base b=go.GetComponent<Base>();b.SetSize(new Int3(3,3,3));var cell=new Int3(1,1,1);
        b.SetCorridor(cell,Base.NorthMask|Base.SouthMask,false);
        b.SetFaceType(new Base.Face(cell,Base.Direction.North),Base.FaceType.Hatch);
        b.isPlaced=true;AccessTools.Method(typeof(Base),"StorePreviousFaces").Invoke(b,null);b.RebuildGeometry();
        LargeWorldEntity.Register(go);created(b);
    }
    IEnumerator Host(){
        Base b=null;yield return CreateHabitat(v=>b=v);
        SeaTruckMotor truck=null;yield return CreateTrain(t=>truck=t);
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
        yield return WalkCorridor(truck,1);
        var storeRoom=Train(truck)[1];Vector3 local=storeRoom.transform.InverseTransformPoint(Player.main.transform.position);
        Signal("move-now");
        yield return ObserveRide(truck,storeRoom,local,"guest");
        Check((Player.main.currentInterior as SeaTruckSegment)==truck.truckSegment && Vector3.Distance(local,storeRoom.transform.InverseTransformPoint(Player.main.transform.position))<2,"rode-with-guest");
        Wheel(truck);if(truck.IsPiloted())throw new Exception("second driver admitted");Signal("host-denied-second-seat");
        while(!Has("guest-left-seat"))yield return null;
        yield return new WaitForSecondsRealtime(4);
        Wheel(truck);if(!truck.IsPiloted())throw new Exception("released seat remains locked");
        Signal("host-took-released-seat");
        while(!Has("guest-on-board"))yield return null;
        yield return Drive(truck,Vector3.forward);
        while(!Has("guest-rode-with-host"))yield return null;
        while(!Has("guest-swims-after-fall"))yield return null;
        var tail=Train(truck)[2];var cargo=Train(truck)[1];
        tail.frontConnection.Disconnect();
        tail.transform.position-=truck.transform.forward*3;
        while(!Has("guest-saw-detach"))yield return null;
        tail.frontConnection.SetConnectedTo(cargo.rearConnection);
        while(!Has("guest-saw-reattach"))yield return null;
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
        while(Train(motor).Count!=3)yield return null;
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
        while(Train(motor).Count!=3)yield return null;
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
        yield return WalkCorridor(motor,2);
        var sleeper=Train(motor)[2];offset=sleeper.transform.InverseTransformPoint(Player.main.transform.position);
        Signal("guest-on-board");
        yield return ObserveRide(motor,sleeper,offset,"host");
        Signal("guest-rode-with-host");
        Player.main.SetPosition(motor.transform.position+Vector3.right*20+Vector3.down*5);
        yield return new WaitForSeconds(2);
        Check(Player.main.currentInterior==null && Player.main.IsUnderwaterForSwimming() &&
            !Player.main.groundMotor.isActiveAndEnabled,"swims-after-fall");
        while(Train(motor).Count!=2)yield return null;
        Check(!sleeper.frontConnection.occupied,"saw-detach");
        while(Train(motor).Count!=3)yield return null;
        Check(Train(motor)[2]==sleeper,"saw-reattach");
        Player.main.SetPosition(motor.transform.position+Vector3.up);
        motor.truckSegment.EnterHatch(Player.main);
        var above=motor.transform.position+Vector3.right*20;above.y=Ocean.GetOceanLevel()+24;
        Player.main.SetPosition(above);
        yield return new WaitForSeconds(1);
        Check(Player.main.currentInterior==null && Player.main.transform.position.y>Ocean.GetOceanLevel() &&
            !Player.main.IsUnderwaterForSwimming(),"air-after-fall");
        Signal("guest-pass");
    }
}
