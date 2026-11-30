using System;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA {
    readonly bool record=Environment.GetEnvironmentVariable("DIVELINK_QA_RECORD")=="1";
    float nextShot;
    string frameDir;
    static bool HideRecordedSubtitles(ref bool __result){__result=false;return false;}
    void CaptureDemo(){
        if(!record || !measureFrames || Time.realtimeSinceStartup<nextShot || !Camera.main)return;
        if(frameDir==null){frameDir=Path.Combine(signals,role+"-frames");Directory.CreateDirectory(frameDir);}
        nextShot=Time.realtimeSinceStartup+.08f;
        ScreenCapture.CaptureScreenshot(Path.Combine(frameDir,DateTime.UtcNow.Ticks+".png"));
    }
    readonly bool landing=Environment.GetEnvironmentVariable("DIVELINK_QA_LANDING")=="1";
    static PairQA landingTest;
    void WatchLanding(Harmony h){
        landingTest=this;
        h.Patch(AccessTools.Method(typeof(MainGameController),"ShouldPlayIntro"),postfix:new HarmonyMethod(typeof(PairQA),"PressContinue"));
        foreach(var stage in new[]{"Play","OnExitHangar","OnPodSkid","OnCinematicEnded"})
            h.Patch(AccessTools.Method(typeof(ExpansionIntroManagerV2),stage),
                prefix:new HarmonyMethod(typeof(PairQA),"LandingEvent"));
    }
    static void LandingEvent(System.Reflection.MethodBase __originalMethod){
        landingTest.measureFrames=true;
        landingTest.Signal(role+"-intro-"+__originalMethod.Name);
    }
    IEnumerator Landing(){
        var screen=uGUI.main.intro;
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        if(!Has(role+"-intro-Play") && !screen.showing){
            var manager=Player.main.GetGameData(SaveLoadManager.main.storyVersion).introManagerPrefab;
            Logger.LogInfo("Playing intro prefab "+manager.GetType().Name);
            screen.Play(Instantiate(manager),()=>Signal(role+"-intro-callback"));
        }
        var confirm=new Harmony("local.divelink.landing.continue");
        var button=AccessTools.Method(typeof(GameInput),"AnyKeyDown");
        confirm.Patch(button,postfix:new HarmonyMethod(typeof(PairQA),"PressContinue"));
        try{
            float limit=Time.realtimeSinceStartup+70;
            while(!Has(role+"-intro-Play") && Time.realtimeSinceStartup<limit)yield return null;
            if(!Has(role+"-intro-Play"))throw new Exception("Intro did not start; screen="+screen.showing);
        }finally{confirm.Unpatch(button,HarmonyPatchType.Postfix,confirm.Id);}
        while(!Has(role+"-intro-OnCinematicEnded") || Player.main.cinematicModeActive || screen.showing)yield return null;
        if(!Has(role+"-intro-OnPodSkid"))throw new Exception("Intro skipped the crash landing");
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        yield return new WaitForSecondsRealtime(3);
        var pos=Player.main.transform.position;
        Logger.LogInfo("Landing at "+pos+" underwater="+Player.main.IsUnderwaterForSwimming());
        if(Player.main.IsUnderwaterForSwimming())throw new Exception("Landing ended underwater");
        var h=new Harmony("local.divelink.walk."+role);
        var m=AccessTools.Method(typeof(PlayerMotor),"Update");
        h.Patch(m,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
        try{yield return SwimLeg("landing");}finally{swimming=false;h.Unpatch(m,HarmonyPatchType.Postfix,h.Id);}
        if(Player.main.IsUnderwaterForSwimming())throw new Exception("Land route entered water");
        Signal(role+"-walked-on-land");Signal(role+"-pass");
    }
    static bool trailThrottle;
    static void BikeInput(){if(trailThrottle)MoveDirection.SetValue(null,Vector3.forward);}
    static void HasFocus(ref bool __result){if(trailThrottle)__result=true;}
    IEnumerator Trail(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var origin=new Vector3(-305,19,263);
        Player.main.SetPosition(origin+Vector3.up);
        AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
        yield return new WaitForSecondsRealtime(6);
        Hoverbike bike=null;
        if(role=="host"){
            var prefab=CraftData.GetPrefabForTechTypeAsync(TechType.Hoverbike,false);yield return prefab;
            var go=Instantiate(prefab.GetResult(),Player.main.transform.position+Vector3.forward*3+Vector3.up,Quaternion.identity);
            LargeWorldEntity.Register(go);bike=go.GetComponentInChildren<Hoverbike>();
            File.WriteAllText(Path.Combine(signals,"trail-bike"),bike.GetComponentInParent<PrefabIdentifier>().Id);
        }else{
            while(!Has("trail-bike") || View()==null)yield return null;
            string raw=File.ReadAllText(Path.Combine(signals,"trail-bike"));
            string id=new Guid(CargoStore.Id(View().world+"craft"+CargoStore.Id(raw))).ToString("D");
            UniqueIdentifier uid;
            while(!UniqueIdentifier.TryGetIdentifier(id,out uid)||!uid)yield return null;
            bike=uid.GetComponentInChildren<Hoverbike>();
        }
        yield return new WaitForSecondsRealtime(2);
        var start=bike.transform.position;
        if(role=="host"){
            while(!Has("guest-trail-watching"))yield return null;
            Player.main.SetPosition(start+Vector3.right);
            yield return new WaitForSecondsRealtime(.5f);
            var power=bike.GetComponentInChildren<EnergyMixin>();
            if(power.IsDepleted())yield return power.SpawnDefaultAsync(1f,new TaskResult<bool>());
            Logger.LogInfo("Snowfox charge="+power.charge);
            bike.EnterVehicle();
            if(!bike.GetPilotingCraft())throw new Exception("Snowfox boarding failed");
            var h=new Harmony("local.divelink.trail");
            var move=AccessTools.Method(typeof(Hoverbike),"PhysicsMove");
            var focus=AccessTools.Method(typeof(AvatarInputHandler),"IsEnabled");
            h.Patch(move,prefix:new HarmonyMethod(typeof(PairQA),"BikeInput"));
            h.Patch(focus,postfix:new HarmonyMethod(typeof(PairQA),"HasFocus"));
            try{trailThrottle=true;yield return new WaitForSecondsRealtime(4);}
            finally{trailThrottle=false;h.Unpatch(move,HarmonyPatchType.Prefix,h.Id);h.Unpatch(focus,HarmonyPatchType.Postfix,h.Id);}
            var delta=bike.transform.position-start;
            if(new Vector2(delta.x,delta.z).magnitude<2 || bike.transform.position.y<0)throw new Exception("Snowfox trail failed "+delta+" charge="+power.charge+" pilot="+bike.GetPilotingCraft()+" input="+AccessTools.Field(typeof(Hoverbike),"moveDirection").GetValue(bike)+" kinematic="+bike.GetComponent<Rigidbody>().isKinematic);
            Logger.LogInfo("Snowfox moved "+delta);Signal("host-trail-driven");
            while(!Has("guest-trail-observed"))yield return null;
            bike.ExitVehicle();
        }else{
            MainCameraControl.main.LookAt(start);Signal("guest-trail-watching");
            while(!Has("host-trail-driven")){MainCameraControl.main.LookAt(bike.transform.position);yield return null;}
            yield return new WaitForSecondsRealtime(1);
            var delta=bike.transform.position-start;
            if(new Vector2(delta.x,delta.z).magnitude<2 || bike.transform.position.y<0)throw new Exception("Snowfox replication failed "+delta);
            Logger.LogInfo("Snowfox replica moved "+delta);Signal("guest-trail-observed");
        }
        Signal(role+"-pass");
    }
    static bool swimming;
    static Vector3 swimInput=Vector3.forward;
    static void Swim(PlayerMotor __instance,ref Vector3 ___movementInputDirection){
        if(swimming && __instance.GetComponentInParent<Player>()==Player.main)___movementInputDirection=swimInput;
    }
    IEnumerator EquipDiveTank(){
        if(Inventory.main.equipment.GetTechTypeInSlot("Tank")==TechType.HighCapacityTank)yield break;
        var tank=CraftData.GetPrefabForTechTypeAsync(TechType.HighCapacityTank,false);yield return tank;
        var tankItem=CraftData.InstantiateFromPrefab(tank.GetResult(),TechType.HighCapacityTank,true).GetComponent<Pickupable>();
        tankItem.Pickup(false);
        if(!Inventory.main.equipment.AddItem("Tank",new InventoryItem(tankItem),true))throw new Exception("Unable to equip dive tank");
        Player.main.oxygenMgr.AddOxygen(Player.main.oxygenMgr.GetOxygenCapacity());
    }
    bool storyFilm { get {return record && Environment.GetEnvironmentVariable("DIVELINK_QA_SANCTUARY")=="1";} }
    IEnumerator StartPartnerView(){
        yield return AwaitLoot(()=>GameObject.Find("Dive Link - напарник")!=null,"partner mesh");
        portraitPeer=GameObject.Find("Dive Link - напарник").transform;
        portraitTorso=portraitPeer.GetComponentsInChildren<SkinnedMeshRenderer>().First(r=>r.name=="female_base_body_geo");
        aimAtPartner=true;Camera.onPreCull+=FramePartner;
        yield return new WaitForSecondsRealtime(2);
    }
    IEnumerator FilmHarvest(){
        DayNightCycle.main.SetDayNightTime(.5f);
        var midpoint=new Vector3(43,-8,-75);
        ReturnToWater(midpoint+Vector3.right*(role=="host"?-1.7f:1.7f));
        yield return StartPartnerView();
        foreach(var kind in new[]{TechType.Quartz,TechType.Copper}){
            var asset=CraftData.GetPrefabForTechTypeAsync(kind,false);yield return asset;
            var sample=Instantiate(asset.GetResult(),midpoint+Vector3.down*.25f+Vector3.forward*(kind==TechType.Quartz?.3f:-.3f),Quaternion.identity).GetComponent<Pickupable>();
            var body=sample.GetComponent<Rigidbody>();if(body)body.isKinematic=true;
            Signal(role+"-sees-"+kind);
            yield return AwaitLoot(()=>Has("host-sees-"+kind) && Has("guest-sees-"+kind),"shared sample");
            yield return new WaitForSecondsRealtime(3);
            string picker=kind==TechType.Quartz?"host":"guest";
            if(role==picker){
                int count=Inventory.main.container.GetCount(kind);
                sample.OnHandClick(Player.main.GetComponent<GUIHand>());
                yield return AwaitLoot(()=>Inventory.main.container.GetCount(kind)==count+1,"filmed pickup "+kind);
            }
            yield return AwaitLoot(()=>!sample || !sample.gameObject.activeSelf,"sample gone "+kind);
            Signal(role+"-collected-"+kind);
            yield return AwaitLoot(()=>Has("host-collected-"+kind) && Has("guest-collected-"+kind),"both observed collection");
            yield return new WaitForSecondsRealtime(2);
        }
        aimAtPartner=false;Camera.onPreCull-=FramePartner;
    }
    IEnumerator Sanctuary(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var story=Story.StoryGoalManager.main;
        yield return EquipDiveTank();
        if(storyFilm)yield return FilmHarvest();
        var chamber=story.locationGoalTracker.goalData.goals.First(g=>g.key=="OnEnterSanctuaryCubeRoom").position;
        Player.main.SetPosition(chamber);
        AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
        PlayerCinematicController cube=null;float loadLimit=Time.realtimeSinceStartup+90;
        var arrival=new Vector3(-666.7f,-191f,-338.6f);
        Logger.LogInfo("Approaching cube room goal="+chamber+" arrival="+arrival);
        while(!cube && Time.realtimeSinceStartup<loadLimit){
            Player.main.SetPosition(arrival);
            cube=Resources.FindObjectsOfTypeAll<PlayerCinematicController>().FirstOrDefault(c=>c.gameObject.scene.IsValid() && c.name=="sanctuary_cube_cin" && Vector3.Distance(c.transform.position,chamber)<100);
            if(!cube)yield return new WaitForSecondsRealtime(.3f);
        }
        if(!cube)throw new Exception("Sanctuary chamber did not stream");
        var sanctuary=cube.transform.parent;
        var native=sanctuary.GetComponentsInChildren<TriggerTimelineOnGoal>(true).First(c=>c.goal=="StartApproachingCube" && c.director);
        var terminal=sanctuary.GetComponentsInChildren<CinematicModeTriggerBase>(true).First(t=>t.name=="sanctuary_cube_trigger");
        Player.main.SetPosition(terminal.transform.position+Vector3.forward*(role=="host"?1:4));
        MainCameraControl.main.LookAt(terminal.transform.position);
        Signal(role+"-at-cube");
        while(!Has("host-at-cube")||!Has("guest-at-cube"))yield return null;
        yield return new WaitForSecondsRealtime(2);
        if(role=="host"){
            story.OnGoalComplete(native.goal);
            story.OnGoalComplete("Log_Cine_MeetAl_P3_MainChamber");
        }
        Logger.LogInfo("Cube initially active="+terminal.gameObject.activeInHierarchy+" prereq="+terminal.storyGoal+" director="+native.director.time+"/"+native.director.duration);
        float limit=Time.realtimeSinceStartup+20;
        while(terminal && (!terminal.isActiveAndEnabled || !terminal.isValidHandTarget) && Time.realtimeSinceStartup<limit){
            Player.main.SetPosition(terminal.transform.position+Vector3.forward*(role=="host"?1:4));yield return null;
        }
        if(!terminal || !native || !native.director)throw new Exception("Cube cell unloaded at "+Player.main.transform.position+" player health="+Player.main.liveMixin.health);
        Logger.LogInfo("Cube interaction active="+terminal.isActiveAndEnabled+" valid="+terminal.isValidHandTarget+" goal="+terminal.storyGoal+" type="+terminal.triggerType+" director="+native.director.time+"/"+native.director.duration);
        if(!terminal.isActiveAndEnabled || !terminal.isValidHandTarget)throw new Exception("Sanctuary cube control locked");
        Signal(role+"-cube-interactive");
        while(!Has("host-cube-interactive")||!Has("guest-cube-interactive"))yield return null;
        Logger.LogInfo("Cube oxygen="+Player.main.oxygenMgr.GetOxygenAvailable()+" hp="+Player.main.liveMixin.health);
        if(storyFilm){
            var point=terminal.transform.position+Vector3.forward*1.1f+Vector3.right*(role=="host"?-1.1f:1.1f);
            Player.main.SetPosition(point);
            yield return StartPartnerView();
            Signal(role+"-film-terminal");
            yield return AwaitLoot(()=>Has("host-film-terminal") && Has("guest-film-terminal"),"both at control");
        }
        if(role=="host"){
            terminal.OnHandClick(Player.main.GetComponent<GUIHand>());
            Signal("first-cube-vote");
        }
        while(!Has("first-cube-vote"))yield return null;
        yield return new WaitForSecondsRealtime(storyFilm?7f:1.5f);
        if(Player.main.cinematicModeActive)throw new Exception("Cube started after only one vote");
        Signal(role+"-waiting-for-second");
        while(!Has("host-waiting-for-second") || !Has("guest-waiting-for-second"))yield return null;
        if(storyFilm){aimAtPartner=false;Camera.onPreCull-=FramePartner;}
        if(role=="guest")terminal.OnHandClick(Player.main.GetComponent<GUIHand>());
        limit=Time.realtimeSinceStartup+15;
        while(!Player.main.cinematicModeActive && Time.realtimeSinceStartup<limit)yield return null;
        if(!Player.main.cinematicModeActive)throw new Exception("No Sanctuary download cinematic on "+role);
        Signal(role+"-sanctuary-playing");
        limit=Time.realtimeSinceStartup+150;
        while((Player.main.cinematicModeActive || !story.IsAlanOnboard()) && Time.realtimeSinceStartup<limit)yield return null;
        if(Player.main.cinematicModeActive || !story.IsAlanOnboard())throw new Exception("Sanctuary download or control recovery failed");
        if(!Player.main.liveMixin.IsAlive() || !Player.main.playerController.inputEnabled ||
            Vector3.Distance(Player.main.transform.position,chamber)>90)
            throw new Exception("Player died, left the sanctuary, or input stayed locked after download: "+Player.main.transform.position);
        File.WriteAllText(Path.Combine(signals,role+"-after-scene.txt"),Player.main.transform.position+" HP="+Player.main.liveMixin.health+" O2="+Player.main.oxygenMgr.GetOxygenAvailable());
        Signal(role+"-alan-onboard");
        Signal(role+"-pass");
    }
    static Creature trackedShark;
    static float biteBefore,biteAfter;
    static void BeforeBite(MeleeAttack __instance,Collider __0,out float __state){
        __state=-1;
        if(Player.main && __instance.creature && __instance.creature==trackedShark &&
            __instance.GetTarget(__0)==Player.main.gameObject)__state=Player.main.liveMixin.health;
    }
    static void AfterBite(float __state){
        if(__state>0 && Player.main.liveMixin.health<__state){biteBefore=__state;biteAfter=Player.main.liveMixin.health;}
    }
    IEnumerator Predator(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        Player.main.ExitCurrentInterior();Player.main.SetCurrentSub(null);
        var point=site+Vector3.down*19;
        Player.main.SetPosition(point+(role=="host"?Vector3.left*35:Vector3.zero));
        yield return new WaitForSecondsRealtime(2);
        float grace=Time.realtimeSinceStartup+18;
        while(!Player.main.CanBeAttacked() && Time.realtimeSinceStartup<grace)yield return null;
        if(!Player.main.CanBeAttacked())throw new Exception("Guest protection: inside="+Player.main.IsInsideWalkable()+" noAggression="+GameModeManager.HasNoCreatureAggression()+" justSpawned="+Player.main.justSpawned);
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.BruteShark,false);yield return asset;
        if(role=="host")File.WriteAllText(Path.Combine(signals,"predator-id"),Guid.NewGuid().ToString("D"));
        while(!Has("predator-id"))yield return null;
        string sharkId=File.ReadAllText(Path.Combine(signals,"predator-id"));
        var biteHook=new Harmony("local.divelink.qa.bite");
        biteHook.Patch(AccessTools.Method(typeof(MeleeAttack),"OnTouch"),prefix:new HarmonyMethod(typeof(PairQA),"BeforeBite"),postfix:new HarmonyMethod(typeof(PairQA),"AfterBite"));
        var wildlife=typeof(Fleet).Assembly.GetType("BelowZeroDive.Wildlife");
        var active=AccessTools.Field(wildlife,"Active").GetValue(null);
        GameObject go;
        if(role=="host"){
            go=Instantiate(asset.GetResult(),point+Vector3.forward*7,Quaternion.LookRotation(Vector3.back));
            go.GetComponent<PrefabIdentifier>().Id=sharkId;
            trackedShark=go.GetComponent<Creature>();
        }else{
            var encounters=(System.Collections.Generic.Dictionary<string,Creature>)AccessTools.Field(wildlife,"encounters").GetValue(active);
            yield return AwaitLoot(()=>encounters.TryGetValue(sharkId,out trackedShark) && trackedShark,"guest replica of host predator",30);
            go=trackedShark.gameObject;
        }
        var creature=trackedShark;
        var granted=AccessTools.Method(wildlife,"Granted");
        var simulate=AccessTools.Method(wildlife,"Simulate");
        float end=Time.realtimeSinceStartup+25;
        while(!(bool)granted.Invoke(active,new object[]{creature}) && Time.realtimeSinceStartup<end)yield return null;
        if(!(bool)granted.Invoke(active,new object[]{creature}))throw new Exception("Predator authority missing "+role+" at "+go.transform.position);
        if(role=="guest"){
            if(!(bool)simulate.Invoke(active,new object[]{creature}))throw new Exception("Guest predator AI disabled");
            while(!Has("host-accepted-predator"))yield return null;
            float initial=Player.main.liveMixin.health;
            var attack=go.GetComponentInChildren<AttackLastTarget>();
            if(!attack)throw new Exception("Shark attack behaviour absent");
                        bool started=attack.ForceAttackTarget(Player.main.gameObject);
            Logger.LogInfo("Shark pursuit="+started+" canAttackPlayer="+Player.main.CanBeAttacked()+" distance="+Vector3.Distance(go.transform.position,Player.main.transform.position));
            end=Time.realtimeSinceStartup+30;
            var bite=go.GetComponentInChildren<MeleeAttack>();
            Logger.LogInfo("Shark jaw="+(bite.mouth?bite.mouth.name:"null")+" canBite="+bite.canBitePlayer+" player colliders="+string.Join(",",Player.main.GetComponents<Collider>().Select(c=>c.GetType().Name+"="+c.enabled).ToArray()));
            float closestJaw=float.MaxValue;
            float closest=float.MaxValue;float retry=Time.realtimeSinceStartup+2;
            while(biteBefore==0 && Time.realtimeSinceStartup<end){
                if(!started && Time.realtimeSinceStartup>=retry){started=attack.ForceAttackTarget(Player.main.gameObject);retry=Time.realtimeSinceStartup+2;}
                if(bite.mouth)closestJaw=Mathf.Min(closestJaw,Vector3.Distance(bite.mouth.transform.position,Player.main.transform.position));
                closest=Mathf.Min(closest,Vector3.Distance(go.transform.position,Player.main.transform.position));yield return null;
            }
            if(biteBefore==0)throw new Exception("No bite on guest within 30 s, initial="+initial+" min jaw="+closestJaw+" canBite="+bite.CanBite(Player.main.gameObject)+" min distance="+closest+" simulation="+simulate.Invoke(active,new object[]{creature})+" guest="+Player.main.transform.position+" shark="+go.transform.position);
            File.WriteAllText(Path.Combine(signals,"guest-bite-hp"),biteBefore+" -> "+biteAfter);
            Signal("guest-bitten");
        }else{
            end=Time.realtimeSinceStartup+15;
            while((bool)simulate.Invoke(active,new object[]{creature}) && Time.realtimeSinceStartup<end)yield return null;
            if((bool)simulate.Invoke(active,new object[]{creature}))throw new Exception("Host failed to hand predator to guest");
            Signal("host-accepted-predator");
            while(!Has("guest-bitten"))yield return null;
        }
        Signal(role+"-pass");
    }
    IEnumerator GalenaPickup(){
        var resource=CraftData.GetPrefabForTechTypeAsync(TechType.BreakableLead,false);yield return resource;
        var point=site+Vector3.right*3;
        var ore=Instantiate(resource.GetResult(),point,Quaternion.identity).GetComponentInChildren<BreakableResource>();
        Player.main.SetPosition(point+Vector3.up);
        var key=(string)AccessTools.Method(typeof(Harvest),"RockKey").Invoke(null,new object[]{ore});
        if(key==null)throw new Exception("Galena prefab not supported");
        int before=Inventory.main.container.GetCount(TechType.Lead);
        Signal(role+"-galena");
        while(!Has("host-galena") || !Has("guest-galena"))yield return null;
        if(role=="guest"){
            // Force the native roll to produce lead in this fixture.
            ore.defaultPrefabTechType=TechType.Lead;ore.prefabList.Clear();
            ore.BreakIntoResources();
        }
        string uid=new Guid(CargoStore.Id("outcrop|"+key)).ToString("D");
        UniqueIdentifier drop=null;
        yield return AwaitLoot(()=>UniqueIdentifier.TryGetIdentifier(uid,out drop) && drop,"shared galena product");
        yield return new WaitForSecondsRealtime(1);
        if(role=="guest"){
            Player.main.SetPosition(drop.transform.position+Vector3.up);
            float clicked=Time.realtimeSinceStartup;
            drop.GetComponent<Pickupable>().OnHandClick(Player.main.GetComponent<GUIHand>());
            yield return AwaitLoot(()=>Inventory.main.container.GetCount(TechType.Lead)==before+1,"rolling lead in guest backpack");
            File.WriteAllText(Path.Combine(signals,"galena-pickup-seconds"),(Time.realtimeSinceStartup-clicked).ToString("F3"));
            Signal("guest-has-lead");
        }else{
            while(!Has("guest-has-lead"))yield return null;
            yield return AwaitLoot(()=>!drop || !drop.gameObject.activeInHierarchy,"host removed claimed lead");
            if(Inventory.main.container.GetCount(TechType.Lead)!=before)throw new Exception("Duplicate galena grant");
        }
    }
    IEnumerator OutcropTest(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        yield return GalenaPickup();
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.LimestoneChunk,false);yield return asset;
        var pt=site+Vector3.forward*1.5f;
        var obj=Instantiate(asset.GetResult(),pt,Quaternion.identity);
        Player.main.SetPosition(pt+(role=="guest"?Vector3.forward:Vector3.back)*1.2f);MainCameraControl.main.LookAt(pt);
        var ore=obj.GetComponentInChildren<BreakableResource>();
        string key=(string)AccessTools.Method(typeof(Harvest),"RockKey").Invoke(null,new object[]{ore});
        if(key==null)throw new Exception("Missing outcrop: "+CraftData.GetTechType(ore.gameObject)+" chances="+ore.numChances+" default="+ore.defaultPrefabTechType+" table="+string.Join(",",ore.prefabList.Select(r=>r.prefabTechType.ToString()).ToArray()));
        var saved=Inventory.main.container.GetCount(TechType.Titanium)+Inventory.main.container.GetCount(TechType.Copper);
        Signal(role+"-rock-ready");
        while(!Has("host-rock-ready") || !Has("guest-rock-ready"))yield return null;
        for(int i=0;i<12 && obj.activeInHierarchy;i++){
            MainCameraControl.main.LookAt(pt);
            ore.OnHandClick(Player.main.GetComponent<GUIHand>());yield return new WaitForSecondsRealtime(.6f);
        }
        var uid=new Guid(CargoStore.Id("outcrop|"+key)).ToString("D");
        UniqueIdentifier drop=null;float limit=Time.realtimeSinceStartup+10;
        while(!UniqueIdentifier.TryGetIdentifier(uid,out drop) && Time.realtimeSinceStartup<limit)yield return null;
        if(!drop || obj.activeSelf)throw new Exception("Shared limestone failed "+role+" source="+obj.activeSelf);
        var pickup=drop.GetComponent<Pickupable>();
        if(!pickup || (pickup.GetTechType()!=TechType.Copper && pickup.GetTechType()!=TechType.Titanium))throw new Exception("Wrong limestone product");
        var spawn=drop.transform.position;
        var rb=drop.GetComponent<Rigidbody>();if(!rb)throw new Exception("Outcrop has no dynamic body");
        float start=Time.realtimeSinceStartup;float travelled=0;
        while(Time.realtimeSinceStartup-start<1.1f){travelled=Mathf.Max(travelled,Vector3.Distance(spawn,drop.transform.position));yield return null;}
        if(travelled<.08f)throw new Exception("Stone stayed fixed in open water: "+travelled+" kinematic="+rb.isKinematic);
        File.WriteAllText(Path.Combine(signals,role+"-stone-travel"),travelled.ToString(System.Globalization.CultureInfo.InvariantCulture));
        yield return new WaitForSecondsRealtime(4);
        Signal(role+"-shared-drop");
        while(!Has("host-shared-drop")||!Has("guest-shared-drop"))yield return null;
        var file=Path.Combine(signals,"host-ground-position");
        if(role=="host")File.WriteAllText(file,JsonUtility.ToJson(new BoxView{pos=drop.transform.position}));
        while(!File.Exists(file))yield return null;
        if(role=="guest"){
            var hostPoint=JsonUtility.FromJson<BoxView>(File.ReadAllText(file)).pos;
            float gap=Vector3.Distance(hostPoint,drop.transform.position);
            File.WriteAllText(Path.Combine(signals,"stone-position-gap"),gap.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if(gap>.45f)throw new Exception("Stone simulation differs between peers by "+gap+" metres");
            Signal("guest-stone-aligned");
        }
        while(!Has("guest-stone-aligned"))yield return null;
        Player.main.SetPosition(drop.transform.position+Vector3.up);
        pickup.OnHandClick(Player.main.GetComponent<GUIHand>());
        yield return new WaitForSecondsRealtime(5);
        var delta=Inventory.main.container.GetCount(TechType.Titanium)+Inventory.main.container.GetCount(TechType.Copper)-saved;
        File.WriteAllText(Path.Combine(signals,role+"-rock-yield"),delta.ToString());
        while(!Has("host-rock-yield")||!Has("guest-rock-yield"))yield return null;
        if(int.Parse(File.ReadAllText(Path.Combine(signals,"host-rock-yield")))+int.Parse(File.ReadAllText(Path.Combine(signals,"guest-rock-yield")))!=1)
            throw new Exception("Wrong shared outcrop yield");
        var stale=Instantiate(asset.GetResult(),pt,Quaternion.identity);
        yield return new WaitForSecondsRealtime(2.5f);
        if(stale.activeSelf || drop && drop.gameObject.activeSelf)throw new Exception("Consumed outcrop or mineral reappeared");
        var rockKey=AccessTools.Method(typeof(Harvest),"RockKey");
        if(role=="guest"){
            var natural=FindObjectsOfType<BreakableResource>().Where(r=>r && r.gameObject.activeInHierarchy &&
                Vector3.Distance(site,r.transform.position)<65 && rockKey.Invoke(null,new object[]{r})!=null)
                .OrderBy(r=>Vector3.Distance(site,r.transform.position)).FirstOrDefault();
            if(!natural)throw new Exception("No native outcrop near spawn");
            string naturalKey=(string)rockKey.Invoke(null,new object[]{natural});
            File.WriteAllText(Path.Combine(signals,"native-rock.tmp"),naturalKey);File.Move(Path.Combine(signals,"native-rock.tmp"),Path.Combine(signals,"native-rock"));
            Player.main.SetPosition(natural.transform.position+Vector3.up);
            MainCameraControl.main.LookAt(natural.transform.position);
            yield return new WaitForSecondsRealtime(1);
            for(int i=0;i<9 && natural && natural.gameObject.activeSelf;i++){
                MainCameraControl.main.LookAt(natural.transform.position);
                natural.OnHandClick(Player.main.GetComponent<GUIHand>());yield return new WaitForSecondsRealtime(.65f);
                if(i==6 && natural && natural.gameObject.activeSelf)natural.HitResource();
            }
        }
        while(!Has("native-rock"))yield return null;
        var nativeId=new Guid(CargoStore.Id("outcrop|"+File.ReadAllText(Path.Combine(signals,"native-rock")))).ToString("D");
        limit=Time.realtimeSinceStartup+12;
        UniqueIdentifier actual=null;
        while(!UniqueIdentifier.TryGetIdentifier(nativeId,out actual) && Time.realtimeSinceStartup<limit)yield return null;
        if(!actual)throw new Exception("Natural outcrop drop missing on "+role);
        if(role=="guest"){
            var mineral=actual.GetComponent<Pickupable>();var kind=mineral.GetTechType();
            var layer=Physics.DefaultRaycastLayers;bool reachable=false;
            foreach(var axis in new[]{Vector3.up,Vector3.right,Vector3.left,Vector3.forward,Vector3.back}){
                var eye=actual.transform.position+axis*1.3f;
                if(Physics.CheckSphere(eye,.22f,layer,QueryTriggerInteraction.Ignore))continue;
                RaycastHit hit;
                if(Physics.Raycast(eye,-axis,out hit,1.3f,layer,QueryTriggerInteraction.Ignore) &&
                    hit.collider.GetComponentInParent<Pickupable>()!=mineral && hit.distance<1.13f)continue;
                Player.main.SetPosition(eye);MainCameraControl.main.LookAt(actual.transform.position);
                reachable=true;break;
            }
            if(!reachable)throw new Exception("No unobstructed approach to natural rock product");
            int before=Inventory.main.container.GetCount(kind);
            yield return new WaitForSecondsRealtime(.25f);
            float clicked=Time.realtimeSinceStartup;
            mineral.OnHandClick(Player.main.GetComponent<GUIHand>());
            yield return AwaitLoot(()=>Inventory.main.container.GetCount(kind)==before+1,"natural rock pickup");
            File.WriteAllText(Path.Combine(signals,"guest-pickup-seconds"),(Time.realtimeSinceStartup-clicked).ToString("F3"));
        }
        Signal(role+"-natural-outcrop");
        while(!Has("host-natural-outcrop")||!Has("guest-natural-outcrop"))yield return null;
        Signal(role+"-pass");
    }
    IEnumerator Traverse(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var link=(DiveLink)AccessTools.Field(typeof(Fleet),"link").GetValue(Fleet.Active);
        while(!link.Visible)yield return null;
        var origin=Player.main.transform.position;
        var direction=role=="host"?Vector3.back:new Vector3(1,0,.35f).normalized;
        var input=new Harmony("local.divelink.traverse");
        var move=AccessTools.Method(typeof(PlayerMotor),"Update");
        input.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
        try{
            swimming=true;
            float limit=Time.realtimeSinceStartup+260;
            while(Vector3.Dot(Player.main.transform.position-origin,direction)<(role=="host"?780:310)){
                var p=Player.main.transform.position;
                if(Time.realtimeSinceStartup>limit)throw new Exception("Swim route stalled at "+p+" from "+origin);
                var desired=direction;
                float best=-1;
                foreach(float angle in new[]{0f,35f,-35f,60f,-60f,82f,-82f}){
                    var candidate=Quaternion.Euler(0,angle,0)*direction;
                    candidate.y=Mathf.Clamp((-17-p.y)*.09f,-.6f,.6f);
                    RaycastHit hit;
                    float clearance=Physics.SphereCast(p,.55f,candidate,out hit,12,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore)?hit.distance:12;
                    float score=clearance-.012f*Mathf.Abs(angle);
                    if(score>best){desired=candidate;best=score;}
                }
                if(best<2)desired.y+=.95f;
                MainCameraControl.main.LookAt(p+desired*15);
                yield return new WaitForSecondsRealtime(.18f);
            }
            swimming=false;
            Signal(role+"-arrived");
            while(!Has("host-arrived")||!Has("guest-arrived"))yield return null;
            yield return new WaitForSecondsRealtime(1);
            var r=link.Remote;float separation=Vector3.Distance(Player.main.transform.position,new Vector3(r.X,r.Y,r.Z));
            if(!link.Visible || separation<800)throw new Exception("Long-distance session lost: "+separation);
            File.WriteAllText(Path.Combine(signals,role+"-route.txt"),"start="+origin+" end="+Player.main.transform.position+" separation="+separation);
            Signal(role+"-pass");
        }finally{swimming=false;input.Unpatch(move,HarmonyPatchType.Postfix,input.Id);}
    }
    IEnumerator SwimLeg(string stage){
        var start=Player.main.transform.position;
        swimming=true;yield return new WaitForSecondsRealtime(3);swimming=false;
        float distance=Vector3.Distance(start,Player.main.transform.position);
        if(distance<1)throw new Exception("Player motor failed "+stage+" distance="+distance+" enabled="+Player.main.playerController.inputEnabled+" lock="+FPSInputModule.current.lockMovement+" mode="+Player.main.GetMode());
        Logger.LogInfo(stage+" distance="+distance);
    }
    IEnumerator Journey(){
        var input=new Harmony("local.divelink.journey."+role);
        var move=AccessTools.Method(typeof(PlayerMotor),"Update");
        input.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
        try{
            while(!Has("guest-ready") || !Has("host-ready"))yield return null;
            DayNightCycle.main.SetDayNightTime(.45f);
            Player.main.SetPosition(site+(role=="host"?Vector3.back:Vector3.forward)*4+(role=="host"?Vector3.right:Vector3.left)*2);
            MainCameraControl.main.LookAt(site+Vector3.right*(role=="host"?2:-2));
            yield return new WaitForSecondsRealtime(1);
            foreach(var skin in Player.main.playerAnimator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                Logger.LogInfo("Mesh "+skin.name+" active="+skin.gameObject.activeInHierarchy+" enabled="+skin.enabled);
            yield return SwimLeg("together");Signal(role+"-swam");
            while(!Has("guest-swam")||!Has("host-swam"))yield return null;
            // Move only the travel start points; the subsequent legs use the native controller.
            var point=role=="host"?new Vector3(-900,-35,-500):new Vector3(20,-35,-75);
            Player.main.SetPosition(point);
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
            yield return new WaitForSecondsRealtime(5);
            yield return SwimLeg("apart");
            var link=(DiveLink)AccessTools.Field(typeof(Fleet),"link").GetValue(Fleet.Active);
            var remote=link.Remote;
            if(!link.Visible || Vector3.Distance(Player.main.transform.position,new Vector3(remote.X,remote.Y,remote.Z))<850)
                throw new Exception("Separated players lost their session or position");
            Signal(role+"-distant");
            if(role=="guest"){
                Pickupable mineral=null;float end=Time.realtimeSinceStartup+25;
                while(!mineral && Time.realtimeSinceStartup<end){
                    mineral=FindObjectsOfType<Pickupable>().Where(p=>p && p.gameObject.activeInHierarchy &&
                        Array.IndexOf(HarvestLedger.Minerals,p.GetTechType().ToString())>=0 && !p.attached && !p.GetComponentInParent<SubRoot>())
                        .OrderBy(p=>(Player.main.transform.position-p.transform.position).sqrMagnitude).FirstOrDefault();yield return null;
                }
                if(!mineral)throw new Exception("No native loose mineral in streamed region. Loaded: "+string.Join(",",FindObjectsOfType<Pickupable>().Select(p=>p.GetTechType().ToString()).Distinct().Take(50).ToArray()));
                Player.main.SetPosition(mineral.transform.position+Vector3.up);
                yield return new WaitForSecondsRealtime(1);
                TechType kind=mineral.GetTechType();int before=Inventory.main.container.GetCount(kind);
                mineral.OnHandClick(Player.main.GetComponent<GUIHand>());
                end=Time.realtimeSinceStartup+8;
                while(Inventory.main.container.GetCount(kind)==before && Time.realtimeSinceStartup<end)yield return null;
                if(Inventory.main.container.GetCount(kind)!=before+1)throw new Exception("Distant native mineral pickup failed");
                Signal("guest-native-mineral");
            }
            while(!Has("guest-native-mineral"))yield return null;
            Player.main.SetPosition(site);
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
            yield return new WaitForSecondsRealtime(5);remote=link.Remote;
            if(!link.Visible || Vector3.Distance(site,new Vector3(remote.X,remote.Y,remote.Z))>20)throw new Exception("Reunion failed");
            yield return SwimLeg("reunited");Signal(role+"-pass");
        }finally{swimming=false;input.Unpatch(move,HarmonyPatchType.Postfix,input.Id);}
    }
}
