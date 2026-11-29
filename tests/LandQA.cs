using System;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA {
    readonly bool campaign=Environment.GetEnvironmentVariable("DIVELINK_QA_CAMPAIGN")=="1";
    IEnumerator CampaignTrip(){
        yield return Stage("landing",Landing());
        ReturnToWater(site);yield return Stage("sanctuary",Sanctuary());
        Player.main.SetPrecursorOutOfWater(false);
        yield return Stage("delta",TowerTrip());
        yield return Stage("antidote",FrozenTrip());
        yield return Stage("caches",CabinetCaches());
        yield return Stage("fabrication",ArchitectTrip());
        Player.main.SetPrecursorOutOfWater(false);
        yield return Stage("finale",GateTrip());
        soakStage=null;Signal(role+"-pass");
    }
    static int wormHitCount;
    static float wormDamage;
    static void BeforeWormContact(out float __state){__state=Player.main?Player.main.liveMixin.health:0;}
    static void AfterWormContact(float __state){
        if(Player.main && Player.main.liveMixin.health<__state){
            wormHitCount++;wormDamage+=__state-Player.main.liveMixin.health;
        }
    }
    IEnumerator ContactWorm(IceWormPhantomManager manager){
        var h=new Harmony("local.divelink.qa.wormcontact");
        var method=AccessTools.Method(typeof(IceWormDamageTrigger),"OnTriggerEnter");
        h.Patch(method,prefix:new HarmonyMethod(typeof(PairQA),"BeforeWormContact"),postfix:new HarmonyMethod(typeof(PairQA),"AfterWormContact"));
        try{
            manager.EnterHuntMode();
            var point=Player.main.transform.position;
            manager.SetWormDamageToAttack();
            manager.IceWormAttackLocationOneShot(point);
            float until=Time.realtimeSinceStartup+15;
            while(wormHitCount==0 && Time.realtimeSinceStartup<until){
                var volume=manager.CinematicWorm.GetComponentsInChildren<IceWormDamageTrigger>()
                    .Where(t=>t.enabled && (bool)AccessTools.Field(typeof(IceWormDamageTrigger),"allowDamage").GetValue(t))
                    .Select(t=>t.GetComponent<Collider>()).FirstOrDefault(c=>c && c.enabled);
                if(volume)Player.main.SetPosition(volume.bounds.center);
                yield return new WaitForFixedUpdate();
            }
            File.WriteAllText(Path.Combine(signals,"worm-contact.txt"),"nativeHits="+wormHitCount+" healthLost="+wormDamage+" hunt="+manager.IsInHuntMode());
            if(wormHitCount==0)throw new Exception("No physical damage contact in staged hunt");
        }finally{h.Unpatch(method,HarmonyPatchType.All,h.Id);}
    }
    IEnumerator CabinetCaches(){
        while(!Has("host-ready")||!Has("guest-ready"))yield return null;
        var story=Story.StoryGoalManager.main;
        if(!campaign && role=="host")story.OnGoalComplete(story.alanDownloadedGoal);
        while(!story.IsAlanOnboard())yield return null;
        yield return EquipDiveTank();
        var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Scanner,false);yield return asset;
        var tool=CraftData.InstantiateFromPrefab(asset.GetResult(),TechType.Scanner,true).GetComponent<ScannerTool>();
        var pickup=tool.GetComponent<Pickupable>();pickup.Pickup(false);
        var item=Inventory.main.container.AddItem(pickup);
        Inventory.main.quickSlots.DeselectImmediate();if(Inventory.main.quickSlots.GetSlotBinding(0)!=TechType.Scanner)Inventory.main.quickSlots.Bind(0,item);Inventory.main.quickSlots.SelectImmediate(0);
        if(tool.GetComponent<EnergyMixin>().IsDepleted())yield return tool.GetComponent<EnergyMixin>().SpawnDefaultAsync(1,new TaskResult<bool>());
        var destinations=new[]{new Vector3(541,-619,-1099),new Vector3(-1006,20,717),new Vector3(456,-825,-806)};
        var fragments=new[]{TechType.PrecursorNPCSkeletonFragment,TechType.PrecursorNPCTissueFragment,TechType.PrecursorNPCOrgansFragment};
        var recipes=new[]{TechType.PrecursorNPCSkeleton,TechType.PrecursorNPCTissue,TechType.PrecursorNPCOrgans};
        for(int i=0;i<3;i++){
            var marker="cache-"+i;
            if(role==(i==1?"host":"guest")){
                ReturnToWater(destinations[i]);Player.main.oxygenMgr.AddOxygen(200);
                GameObject target=null;float limit=Time.realtimeSinceStartup+50;
                while(!target && Time.realtimeSinceStartup<limit){
                    var tag=FindObjectsOfType<TechTag>().FirstOrDefault(t=>t.type==fragments[i]);
                    if(tag)target=tag.gameObject;
                    if(!target)yield return new WaitForSecondsRealtime(.4f);
                }
                if(!target)throw new Exception("Cache fragment did not stream: "+fragments[i]);
                Player.main.SetPosition(target.transform.position+Vector3.back*1.5f);
                MainCameraControl.main.LookAt(target.transform.position);
                if(Inventory.main.GetHeldTool()!=tool)Inventory.main.quickSlots.SelectImmediate(0);
                yield return new WaitForSecondsRealtime(1);
                if(Inventory.main.GetHeldTool()!=tool)throw new Exception("Cache scanner not equipped");
                PDAScanner.Result result=default(PDAScanner.Result);
                var collider=target.GetComponentsInChildren<Collider>().FirstOrDefault(c=>c.enabled && !c.isTrigger);
                var aim=collider?collider.bounds.center:target.transform.position;
                limit=Time.realtimeSinceStartup+45;
                while(!KnownTech.Contains(recipes[i]) && Time.realtimeSinceStartup<limit){
                    if(!target)break;
                    if((MainCamera.camera.transform.position-aim).sqrMagnitude>4)Player.main.SetPosition(aim+Vector3.back*1.2f);
                    MainCameraControl.main.LookAt(aim);
                    if(PDAScanner.scanTarget.gameObject!=target)PDAScanner.scanTarget.Initialize(target);
                    result=(PDAScanner.Result)AccessTools.Method(typeof(ScannerTool),"Scan").Invoke(tool,null);
                    yield return null;
                }
                if(!KnownTech.Contains(recipes[i]))throw new Exception("Cache "+recipes[i]+" result="+result+" target="+PDAScanner.scanTarget.techType+" charge="+tool.GetComponent<EnergyMixin>().charge+" progress="+PDAScanner.scanTarget.progress+" drawn="+tool.isDrawn+" HP="+Player.main.liveMixin.health);
                Signal(marker);
            }else{
                ReturnToWater(new Vector3(site.x,0,site.z));
                while(!Has(marker))yield return null;
            }
            float until=Time.realtimeSinceStartup+20;
            while(!KnownTech.Contains(recipes[i]) && Time.realtimeSinceStartup<until)yield return null;
            if(!KnownTech.Contains(recipes[i]))throw new Exception("Partner did not receive "+recipes[i]);
            Signal(role+"-"+marker);
            while(!Has("host-"+marker)||!Has("guest-"+marker))yield return null;
        }
        Signal(role+"-pass");
    }
    IEnumerator GateTrip(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var story=Story.StoryGoalManager.main;
        if(!campaign && role=="host")story.OnGoalComplete(story.alanTransferedGoal);
        while(!story.IsGoalComplete(story.alanTransferedGoal))yield return null;
        var commands=FindObjectOfType<GotoConsoleCommand>();
        var data=(TeleportCommandData)AccessTools.Field(typeof(GotoConsoleCommand),"data").GetValue(commands);
        var names=data.locations.Where(l=>l.name!=null).ToArray();
        File.WriteAllLines(Path.Combine(signals,role+"-gate-destinations"),names.Select(l=>l.name+" "+l.position).ToArray());
        var places=names.Where(l=>System.Text.RegularExpressions.Regex.IsMatch(l.name,"phasegate|endgame|outpostzero|outpost zero|gatebase",System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Select(l=>l.position)
            .Concat(new[]{new Vector3(-70,12,700),new Vector3(-89,20,785)}).Distinct();
        PrecursorTeleporter gate=null;
        foreach(var pos in places){
            Player.main.SetPosition(pos);
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
            float end=Time.realtimeSinceStartup+12;
            while(!gate && Time.realtimeSinceStartup<end){
                gate=Resources.FindObjectsOfTypeAll<PrecursorTeleporter>().FirstOrDefault(v=>v && v.gameObject.scene.IsValid() &&
                    (string)AccessTools.Field(typeof(PrecursorTeleporter),"teleporterIdentifier").GetValue(v)=="endGameTeleporter");
                if(!gate)yield return new WaitForSecondsRealtime(.3f);
            }
            if(gate)break;
        }
        if(!gate)throw new Exception("Endgame departure portal did not stream");
        Player.main.SetPosition(gate.transform.position+Vector3.up);
        Signal(role+"-gate-staged");
        while(!Has("host-gate-staged")||!Has("guest-gate-staged"))yield return null;
        var door=gate.GetComponentInChildren<PrecursorTeleporterCollider>(true);
        if(!door || !door.gameObject.activeInHierarchy)throw new Exception("Endgame portal collider unavailable at "+gate.transform.position);
        var id=(string)AccessTools.Field(typeof(PrecursorTeleporter),"teleporterIdentifier").GetValue(gate);
        var initial=TeleporterManager.GetTeleporterActive(id);
        File.WriteAllText(Path.Combine(signals,role+"-portal-state"),gate.transform.position+" previously-active="+initial+" always-on="+AccessTools.Field(typeof(PrecursorTeleporter),"alwaysOn").GetValue(gate));
        if(!initial)TeleporterManager.ActivateTeleporter(id);
        Player.main.SetPosition(door.transform.position);MainCameraControl.main.LookAt(gate.transform.position);
        AccessTools.Method(typeof(PrecursorTeleporter),"BeginTeleportPlayer").Invoke(gate,new object[]{Player.main.gameObject});
        float until=Time.realtimeSinceStartup+75;
        while(!story.IsGoalComplete("OnEndGameBegin") && Time.realtimeSinceStartup<until)yield return null;
        if(!story.IsGoalComplete("OnEndGameBegin"))throw new Exception("Native portal did not start endgame: active="+TeleporterManager.GetTeleporterActive(id)+" scene="+AccessTools.Field(typeof(PrecursorTeleporter),"loadSceneOnTeleport").GetValue(gate)+" position="+Player.main.transform.position);
        until=Time.realtimeSinceStartup+60;
        while(!UnityEngine.SceneManagement.SceneManager.GetSceneByName("gatebase_endgame").isLoaded && Time.realtimeSinceStartup<until)yield return null;
        var scenes=Enumerable.Range(0,UnityEngine.SceneManagement.SceneManager.sceneCount).Select(i=>UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).name).ToArray();
        File.WriteAllLines(Path.Combine(signals,role+"-gate-scenes"),scenes);
        if(!scenes.Any(v=>v.IndexOf("endgame",StringComparison.OrdinalIgnoreCase)>=0))throw new Exception("Portal did not load finale scene");
        Signal(role+"-gate-arrived");
        while(!Has("host-gate-arrived")||!Has("guest-gate-arrived"))yield return null;
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_CREDITS")=="1"){
            var scene=Enumerable.Range(0,UnityEngine.SceneManagement.SceneManager.sceneCount).Select(i=>UnityEngine.SceneManagement.SceneManager.GetSceneAt(i)).First(v=>v.name.IndexOf("gatebase_endgame",StringComparison.OrdinalIgnoreCase)>=0);
            var tried=new System.Collections.Generic.Dictionary<int,float>();
            var played=new System.Collections.Generic.HashSet<int>();
            var watched=new System.Collections.Generic.HashSet<int>();
            int shipStage=0;
            float deadline=Time.realtimeSinceStartup+800;
            var journal=Path.Combine(signals,role+"-finale-actions.txt");
            while(!story.IsGoalComplete("ShowGameCredits") && Time.realtimeSinceStartup<deadline){
                if(!Player.main.cinematicModeActive && PlayerCinematicController.cinematicModeCount==0 && !WaitScreen.IsWaiting){
                    var all=Resources.FindObjectsOfTypeAll<CinematicModeTriggerBase>().Where(v=>v && v.gameObject.scene==scene).ToArray();
                    foreach(var trigger in all){
                        if(!watched.Add(trigger.GetInstanceID()) || trigger.onCinematicStart==null)continue;
                        var captured=trigger;
                        captured.onCinematicStart.AddListener(e=>{
                            played.Add(captured.GetInstanceID());
                            if(captured.name=="EnterShipTrigger")shipStage=1;
                            if(captured.name=="TakeOffTrigger")shipStage=2;
                            File.AppendAllText(journal,"started "+captured.name+Environment.NewLine);
                        });
                    }
                    var usable=all.Where(v=>!played.Contains(v.GetInstanceID()) && (shipStage==0 || (shipStage==1 && v.name=="TakeOffTrigger")) && v.isActiveAndEnabled && v.isValidHandTarget &&
                        (!tried.ContainsKey(v.GetInstanceID()) || Time.realtimeSinceStartup-tried[v.GetInstanceID()]>22)).OrderBy(v=>tried.ContainsKey(v.GetInstanceID())?tried[v.GetInstanceID()]:-999f).ThenBy(v=>Vector3.Distance(v.transform.position,Player.main.transform.position)).FirstOrDefault();
                    if(usable){
                        tried[usable.GetInstanceID()]=Time.realtimeSinceStartup;
                        var pos=usable.transform.position;
                        Player.main.SetPosition(pos+usable.transform.forward*1.5f+Vector3.up*.5f);
                        MainCameraControl.main.LookAt(pos);
                        File.AppendAllText(journal,usable.name+" "+usable.storyGoal+" "+pos+Environment.NewLine);
                        if(usable.triggerType==CinematicModeTriggerBase.TriggerType.Volume){
                            var volume=usable.GetComponent<Collider>();
                            Player.main.SetPosition(volume?volume.bounds.center:pos);
                            yield return new WaitForFixedUpdate();
                        }else usable.OnHandClick(Player.main.GetComponent<GUIHand>());
                    }
                    if(all.Length>0 && !Has(role+"-finale-controls"))
                        File.WriteAllLines(Path.Combine(signals,role+"-finale-controls"),all.Select(v=>v.name+" active="+v.isActiveAndEnabled+" hand="+v.isValidHandTarget+" goal="+v.storyGoal+" pos="+v.transform.position).ToArray());
                }
                yield return new WaitForSecondsRealtime(.65f);
            }
            if(!story.IsGoalComplete("ShowGameCredits"))throw new Exception("Native finale did not reach credits. Ship stage="+shipStage+" final completed goals: "+string.Join(",",story.completedGoals.Where(k=>k.IndexOf("endgame",StringComparison.OrdinalIgnoreCase)>=0).ToArray()));
            Signal(role+"-native-credits");
            while(!Has("host-native-credits")||!Has("guest-native-credits"))yield return null;
        }
        Signal(role+"-pass");
    }
    IEnumerator MargueritTrip(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"both clients",100);
        var story=Story.StoryGoalManager.main;
        Func<string,bool> read=key=>story.IsGoalComplete(key) || PDAEncyclopedia.ContainsEntry(key) || PDALog.Contains(key);
        bool reverse=Environment.GetEnvironmentVariable("DIVELINK_QA_MARG_REVERSE")=="1";
        foreach(string place in reverse?new[]{"margGreenhouse","margbase"}:new[]{"margbase","margGreenhouse"}){
            var data=(TeleportCommandData)AccessTools.Field(typeof(GotoConsoleCommand),"data").GetValue(FindObjectOfType<GotoConsoleCommand>());
            var point=data.locations.First(l=>l.name==place).position;
            bool visitor=role==(place=="margbase"?"guest":"host");
            string path=Path.Combine(signals,place+"-story-key");
            ReturnToWater(visitor?point:site);
            if(visitor){
                StoryHandTarget target=null;
                yield return AwaitLoot(()=>{
                    target=FindObjectsOfType<StoryHandTarget>().Where(t=>t.isActiveAndEnabled && t.goal!=null &&
                        !string.IsNullOrEmpty(t.goal.key) && !read(t.goal.key) && (t.transform.position-point).sqrMagnitude<75*75)
                        .OrderBy(t=>(t.transform.position-point).sqrMagnitude).FirstOrDefault();
                    return target!=null;
                },"native story target in "+place,60);
                string goal=target.goal.key;File.WriteAllText(Path.Combine(signals,place+"-pickup"),goal+" "+target.goal.goalType);
                Player.main.SetPosition(target.transform.position+Vector3.up);
                target.OnHandClick(Player.main.GetComponent<GUIHand>());
                yield return AwaitLoot(()=>read(goal),"local story pickup "+goal,20);
                File.WriteAllText(path+".tmp",goal);File.Move(path+".tmp",path);
            }
            yield return AwaitLoot(()=>File.Exists(path),"visitor picked up PDA "+place,90);
            string key=File.ReadAllText(path);
            yield return AwaitLoot(()=>read(key),"shared PDA "+key,40);
            if(!visitor){
                ReturnToWater(point);
                yield return new WaitForSecondsRealtime(8);
                if(!read(key))throw new Exception("Lost PDA goal on entering "+place);
            }
            Signal(role+"-read-"+place);
            yield return AwaitLoot(()=>Has("host-read-"+place) && Has("guest-read-"+place),"both confirmed "+key);
        }
        Signal(role+"-pass");
    }
    IEnumerator FrozenTrip(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var story=Story.StoryGoalManager.main;
        if(role=="host"){
            ReturnToWater(new Vector3(site.x,0,site.z));
            while(!Has("frozen-heal-key"))yield return null;
            var shared=File.ReadAllText(Path.Combine(signals,"frozen-heal-key"));
            float wait=Time.realtimeSinceStartup+30;
            while(!story.IsGoalComplete(shared) && Time.realtimeSinceStartup<wait)yield return null;
            if(!story.IsGoalComplete(shared))throw new Exception("Remote frozen leviathan treatment missing: "+shared);
        }
        var cave=new Vector3(-1619,29,-763);
        ReturnToWater(cave);
        FrozenCreatureController leviathan=null;
        float limit=Time.realtimeSinceStartup+65;
        while(!leviathan && Time.realtimeSinceStartup<limit){
            leviathan=FindObjectOfType<FrozenCreatureController>();
            if(!leviathan){
                if(Vector3.Distance(Player.main.transform.position,cave)>4)Player.main.SetPosition(cave);
                yield return new WaitForSecondsRealtime(.3f);
            }
        }
        if(!leviathan)throw new Exception("Frozen leviathan not streamed at "+cave+" player="+Player.main.transform.position+" hp="+Player.main.liveMixin.health+" loading="+SaveLoadManager.main.isLoading);
        var key=(string)AccessTools.Field(typeof(FrozenCreatureController),"healingStoryGoal").GetValue(leviathan);
        var pustule=(GameObject)AccessTools.Field(typeof(FrozenCreatureController),"pustuleCollision").GetValue(leviathan);
        if(role=="guest"){
            var nearby=FindObjectsOfType<MonoBehaviour>().Where(v=>v && Vector3.Distance(v.transform.position,leviathan.transform.position)<100 &&
                (v is IHandTarget || v is CinematicModeTriggerBase || v.GetType().Name.Contains("Timeline"))).Select(v=>v.name+" "+v.GetType().Name).Distinct();
            File.WriteAllLines(Path.Combine(signals,"frozen-controls.txt"),nearby.ToArray());
            if(story.IsGoalComplete(key)||!pustule.activeSelf)throw new Exception("Frozen baseline was already healed");
            var extractor=FindObjectOfType<MobileExtractorMachine>();
            limit=Time.realtimeSinceStartup+30;
            while(!extractor && Time.realtimeSinceStartup<limit){extractor=FindObjectOfType<MobileExtractorMachine>();yield return null;}
            if(!extractor)throw new Exception("Native extractor controls missing");
            var medicine=(TechType)AccessTools.Field(typeof(MobileExtractorMachine),"sampleTechType").GetValue(extractor);
            var sample=(Story.StoryGoal)AccessTools.Field(typeof(MobileExtractorMachine),"sampleInsertedStoryGoal").GetValue(extractor);
            var asset=CraftData.GetPrefabForTechTypeAsync(medicine,false);yield return asset;
            var item=CraftData.InstantiateFromPrefab(asset.GetResult(),medicine,true).GetComponent<Pickupable>();
            item.Pickup(false);Inventory.main.container.AddItem(item);
            int before=Inventory.main.GetPickupCount(medicine);
            AccessTools.Method(typeof(MobileExtractorMachine),"OnClickCanister").Invoke(extractor,new object[]{default(HandTargetEventData)});
            limit=Time.realtimeSinceStartup+25;
            while((!sample.IsComplete() || Inventory.main.GetPickupCount(medicine)!=before-1) && Time.realtimeSinceStartup<limit)yield return null;
            File.WriteAllText(Path.Combine(signals,"frozen-sample"),sample.key);
            if(!sample.IsComplete() || Inventory.main.GetPickupCount(medicine)!=before-1)throw new Exception("Extractor did not debit antidote");
            var at=extractor.sampleHandTarget.transform.position;
            Player.main.SetPosition(at+Vector3.up+Vector3.back*2);MainCameraControl.main.LookAt(at);
            var director=(UnityEngine.Playables.PlayableDirector)AccessTools.Field(typeof(MobileExtractorMachine),"director").GetValue(extractor);
            File.WriteAllText(Path.Combine(signals,"extractor-initial"),at+" playable="+director.duration+" position="+extractor.inPosition+" active="+director.isActiveAndEnabled);
            extractor.BeginInjection();
            limit=Time.realtimeSinceStartup+80;
            while(!story.IsGoalComplete(key) && Time.realtimeSinceStartup<limit)yield return null;
            if(!story.IsGoalComplete(key) || pustule.activeSelf)throw new Exception("Frozen treatment: goal="+story.IsGoalComplete(key)+" pustule="+pustule.activeSelf+" injector="+extractor.inPosition+"/"+extractor.busy+" timeline="+director.time+"/"+director.duration+" state="+director.state+" hp="+Player.main.liveMixin.health);
            File.WriteAllText(Path.Combine(signals,"frozen-heal-key"),key);
        }else{
            yield return new WaitForSecondsRealtime(1);
            var loaded=FindObjectOfType<MobileExtractorMachine>();
            if(!loaded || !loaded.hasSample || !loaded.inPosition)throw new Exception("Host extractor lost injected canister");
            if(pustule.activeSelf)throw new Exception("Host streamed infected leviathan after treatment");
        }
        Signal(role+"-frozen-verified");
        while(!Has("host-frozen-verified")||!Has("guest-frozen-verified"))yield return null;
        Signal(role+"-pass");
    }
    IEnumerator TowerTrip(){
        bool late=Environment.GetEnvironmentVariable("DIVELINK_QA_LATE_TOWER")=="1";
        bool operates=late?role=="host":role=="guest";
        if(!late)while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var story=Story.StoryGoalManager.main;
        if(operates){
            var target=new Vector3(-224,45,-756);
            Player.main.SetPosition(target);
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
            RadioTowerController tower=null;
            float limit=Time.realtimeSinceStartup+55;
            while(!tower && Time.realtimeSinceStartup<limit){
                tower=FindObjectOfType<RadioTowerController>();
                if(!tower)yield return new WaitForSecondsRealtime(.25f);
            }
            if(!tower)throw new Exception("Delta tower did not load at "+target);
            Player.main.SetPosition(tower.transform.position+Vector3.up);
            var tech=(TechType)AccessTools.Field(typeof(RadioTowerController),"requiredTechType").GetValue(tower);
            var goal=(Story.StoryGoal)AccessTools.Field(typeof(RadioTowerController),"itemInsertedStoryGoal").GetValue(tower);
            var asset=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return asset;
            var item=CraftData.InstantiateFromPrefab(asset.GetResult(),tech,true).GetComponent<Pickupable>();
            item.Pickup(false);if(Inventory.main.container.AddItem(item)==null)throw new Exception("No room for tower module");
            File.WriteAllText(Path.Combine(signals,"tower-mode-key"),(string)AccessTools.Field(typeof(RadioTowerController),"enterTestModeStoryGoal").GetValue(tower));
            var before=Inventory.main.GetPickupCount(tech);
            File.WriteAllText(Path.Combine(signals,"tower-input.txt"),tech+" "+goal.key+" type="+goal.goalType+" before="+before+" already="+goal.IsComplete()+" at="+tower.transform.position);
            tower.OnHandClick(default(HandTargetEventData));
            limit=Time.realtimeSinceStartup+15;
            while(!goal.IsComplete() && Time.realtimeSinceStartup<limit)yield return null;
            if(!goal.IsComplete() || Inventory.main.GetPickupCount(tech)!=before-1)throw new Exception("Delta tower: "+goal.key+" complete="+goal.IsComplete()+" before="+before+" after="+Inventory.main.GetPickupCount(tech));
            var screen=FindObjectOfType<uGUI_RadioTower>();
            if(!screen)throw new Exception("Delta tower panel not loaded");
            var status=(UnityEngine.UI.Button)AccessTools.Field(typeof(uGUI_RadioTower),"buttonStatus").GetValue(screen);
            var activate=(UnityEngine.UI.Button)AccessTools.Field(typeof(uGUI_RadioTower),"buttonOverride").GetValue(screen);
            var hacked=(string)AccessTools.Field(typeof(uGUI_RadioTower),"goalHacked").GetValue(screen);
            File.WriteAllText(Path.Combine(signals,"tower-console.txt"),hacked+" status="+AccessTools.Field(typeof(uGUI_RadioTower),"goalStatus").GetValue(screen));
            limit=Time.realtimeSinceStartup+30;
            while(!activate.gameObject.activeInHierarchy || !activate.interactable){
                if(Time.realtimeSinceStartup>limit)throw new Exception("Tower override button stayed unavailable");
                if(status.gameObject.activeInHierarchy && status.interactable)status.onClick.Invoke();
                yield return new WaitForSecondsRealtime(.5f);
            }
            activate.onClick.Invoke();
            limit=Time.realtimeSinceStartup+35;
            while(!story.IsGoalComplete(hacked) && Time.realtimeSinceStartup<limit)yield return null;
            if(!story.IsGoalComplete(hacked))throw new Exception("Tower override did not activate: "+hacked);
            File.WriteAllText(Path.Combine(signals,"tower-key"),goal.key);
        }
        while(!Has("tower-key"))yield return null;
        string key=File.ReadAllText(Path.Combine(signals,"tower-key"));
        float end=Time.realtimeSinceStartup+30;
        while(!story.IsGoalComplete(key) && Time.realtimeSinceStartup<end)yield return null;
        if(!story.IsGoalComplete(key))throw new Exception("Remote tower insertion missing: "+key);
        var mode=File.ReadAllText(Path.Combine(signals,"tower-mode-key"));
        while(!story.IsGoalComplete(mode) && Time.realtimeSinceStartup<end)yield return null;
        if(!story.IsGoalComplete(mode))throw new Exception("Remote tower test mode missing");
        if(!operates){
            Player.main.SetPosition(new Vector3(-207,49,-727));
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
            RadioTowerController loaded=null;
            end=Time.realtimeSinceStartup+50;
            while(!loaded && Time.realtimeSinceStartup<end){loaded=FindObjectOfType<RadioTowerController>();yield return null;}
            if(!loaded)throw new Exception("Observer did not stream tower");
            yield return new WaitForSecondsRealtime(.5f);
            var fitted=(GameObject)AccessTools.Field(typeof(RadioTowerController),"insertedItem").GetValue(loaded);
            if(!fitted.activeSelf)throw new Exception("Observer arrived at empty override port");
        }
        Signal(role+"-tower-verified");
        while(!Has("host-tower-verified") || !Has("guest-tower-verified"))yield return null;
        Signal(role+"-pass");
    }
    readonly bool wormPair=Environment.GetEnvironmentVariable("DIVELINK_QA_WORM_PAIR")=="1";
    IEnumerator CrossWormZone(){
        yield return AwaitLoot(()=>Has("host-ready") && Has("guest-ready"),"worm runners ready",110);
        var siteAt=new Vector3(-1095.6f,51,567);
        ReturnToWater(siteAt);
        IceWormJumpScareTrigger trigger=null;
        yield return AwaitLoot(()=>{
            trigger=FindObjectsOfType<IceWormJumpScareTrigger>().FirstOrDefault(t=>t.name=="IceWormJumpScareTrigger (40)");
            return trigger && trigger.GetComponent<Collider>() && IceWormPhantomManager.main;
        },"same Arctic Spires encounter",60);
        var bounds=trigger.GetComponent<Collider>().bounds;
        float side=role=="host"?-1:1;
        var start=bounds.center+Vector3.right*side*(Mathf.Min(bounds.extents.x,22)+5);
        RaycastHit floor;
        yield return AwaitLoot(()=>Physics.Raycast(start+Vector3.up*70,Vector3.down,out floor,140,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore),"terrain in Spires",45);
        Physics.Raycast(start+Vector3.up*70,Vector3.down,out floor,140,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore);
        Player.main.SetPosition(floor.point+Vector3.up*1.5f);
        var motor=AccessTools.Method(typeof(PlayerMotor),"Update");
        var hooks=new Harmony("local.divelink.qa.crossworm");
        var contact=AccessTools.Method(typeof(IceWormDamageTrigger),"OnTriggerEnter");
        hooks.Patch(contact,prefix:new HarmonyMethod(typeof(PairQA),"BeforeWormContact"),postfix:new HarmonyMethod(typeof(PairQA),"AfterWormContact"));
        hooks.Patch(motor,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
        Signal(role+"-at-worm-edge");
        yield return AwaitLoot(()=>Has("host-at-worm-edge") && Has("guest-at-worm-edge"),"runners on opposite sides",90);
        int starts=0,passes=0;float closest=float.MaxValue;bool active=false;
        float destinationSide=-side;
        var samples=new System.Collections.Generic.List<string>();
        var startPosition=Player.main.transform.position;
        try{
            float until=Time.realtimeSinceStartup+145;
            while(Time.realtimeSinceStartup<until && Player.main.IsAlive()){
                var position=Player.main.transform.position;
                var goal=bounds.center+Vector3.right*destinationSide*(bounds.extents.x+4);
                var direction=new Vector3(goal.x-position.x,0,goal.z-position.z);
                if(direction.magnitude<2){passes++;destinationSide=-destinationSide;}
                closest=Mathf.Min(closest,Vector2.Distance(new Vector2(position.x,position.z),new Vector2(bounds.center.x,bounds.center.z)));
                if(direction.sqrMagnitude>1)MainCameraControl.main.LookAt(position+direction+Vector3.up);
                swimming=true;swimInput=Vector3.forward;
                var playing=IceWormPhantomManager.main.IsPlayingAnimation;
                if(!active && playing){starts++;samples.Add("begin "+DateTime.UtcNow.Ticks);}
                if(active && !playing)samples.Add("end "+DateTime.UtcNow.Ticks);
                active=playing;
                yield return null;
            }
        }finally{swimming=false;swimInput=Vector3.forward;hooks.Unpatch(motor,HarmonyPatchType.Postfix,hooks.Id);hooks.Unpatch(contact,HarmonyPatchType.All,hooks.Id);}
        float travelled=(Player.main.transform.position-startPosition).magnitude;
        File.WriteAllText(Path.Combine(signals,role+"-worm-crossing.txt"),"nativeStarts="+starts+" damage="+wormDamage+" closest="+closest+" travelled="+travelled+" passes="+passes+"\n"+string.Join("\n",samples.ToArray()));
        if(travelled<2 && passes==0)throw new Exception("Runner did not advance "+role);
        Signal(role+"-pass");
    }
    IEnumerator SpiresTrip(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var net=(DiveLink)AccessTools.Field(typeof(Fleet),"link").GetValue(Fleet.Active);
        string attacker=Environment.GetEnvironmentVariable("DIVELINK_QA_WORM_HOST")=="1"?"host":"guest";
        if(role==attacker){
            IceWormTrigger encounter=null;
            foreach(var x in new[]{-1100,-900,-1300,-1450}){
                foreach(var z in new[]{600,400,800,200}){
                    var sample=new Vector3(x,72,z);
                    Player.main.SetPosition(sample);
                    AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
                    yield return new WaitForSecondsRealtime(3);
                    encounter=FindObjectsOfType<IceWormJumpScareTrigger>().Where(t=>t.isActiveAndEnabled)
                        .OrderBy(t=>Vector3.Distance(sample,t.transform.position)).FirstOrDefault();
                    if(encounter)break;
                }
                if(encounter)break;
            }
            if(!encounter)throw new Exception("No streamed ice worm encounter");
            var zone=encounter.GetComponent<Collider>();
            var point=zone?zone.bounds.center:encounter.transform.position;
            Player.main.SetPosition(point+Vector3.up*3);
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
            yield return new WaitForSecondsRealtime(3);
            RaycastHit floor;
            if(!Physics.Raycast(point+Vector3.up*50,Vector3.down,out floor,130,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))
                throw new Exception("Arctic Spires terrain not loaded at "+point);
            Player.main.SetPosition(floor.point+Vector3.up*1.4f);
            yield return new WaitForSecondsRealtime(1);
            if(Player.main.IsUnderwaterForSwimming())throw new Exception("Spires route started underwater");
            var worm=FindObjectOfType<IceWormPhantomManager>();
            if(!worm)throw new Exception("No native worm manager");
            var h=new Harmony("local.divelink.spires.walk");
            var move=AccessTools.Method(typeof(PlayerMotor),"Update");
            h.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
            try{yield return SwimLeg("spires-foot");}finally{swimming=false;h.Unpatch(move,HarmonyPatchType.Postfix,h.Id);}
            Signal("guest-on-spires");
            bool animation=worm.IsPlayingAnimation;
            float beforeHit=Player.main.liveMixin.health;
            if(wormPair){
                File.WriteAllText(Path.Combine(signals,"worm-location"),JsonUtility.ToJson(Player.main.transform.position));
                while(!Has("host-watching-worm"))yield return null;
            }
            var trigger=(IceWormJumpScareTrigger)encounter;
            AccessTools.Method(typeof(IceWormJumpScareTrigger),"InvokeJumpScareEvent").Invoke(trigger,null);
            float until=Time.realtimeSinceStartup+25;
            while(Time.realtimeSinceStartup<until){
                if(worm.IsPlayingAnimation && !Has("worm-render.txt")){
                    var model=worm.CinematicWorm;
                    var skins=model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    File.WriteAllLines(Path.Combine(signals,"worm-render.txt"),new[]{"root="+model.transform.position+" native="+worm.WormPosition}.Concat(skins.Select(s=>s.name+" active="+s.gameObject.activeInHierarchy+" enabled="+s.enabled+" bones="+s.bones.Length+" at="+s.bounds.center)).ToArray());
                }
                animation|=worm.IsPlayingAnimation;
                yield return null;
            }
            if(Environment.GetEnvironmentVariable("DIVELINK_QA_WORM_HIT")=="1")yield return ContactWorm(worm);
            File.WriteAllText(Path.Combine(signals,"spires-worm.txt"),"trigger="+encounter.name+" position="+Player.main.transform.position+" animation="+animation+" hunting="+worm.IsInHuntMode()+" HP="+beforeHit+"/"+Player.main.liveMixin.health);
            if(!animation)throw new Exception("Native worm did not enter animated encounter");
        }else{
            if(wormPair)ReturnToWater(new Vector3(site.x,0,site.z));
            else{
                yield return EquipDiveTank();
                ReturnToWater(new Vector3(1020,-160,-850));
                yield return new WaitForSecondsRealtime(4);
                var h=new Harmony("local.divelink.spires.easternswim");
                var move=AccessTools.Method(typeof(PlayerMotor),"Update");
                h.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
                try{yield return SwimLeg("eastern-water");}finally{swimming=false;h.Unpatch(move,HarmonyPatchType.Postfix,h.Id);}
                if(!Player.main.IsUnderwaterForSwimming())throw new Exception("Eastern swim left water");
            }
            while(!Has("guest-on-spires"))yield return null;
        }
        if(wormPair && role!=attacker){
            while(!Has("worm-location"))yield return null;
            var at=JsonUtility.FromJson<Vector3>(File.ReadAllText(Path.Combine(signals,"worm-location")));
            var spot=at+Vector3.right*30;
            Player.main.SetPosition(spot);
            AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
            yield return new WaitForSecondsRealtime(6);
            var manager=FindObjectOfType<IceWormPhantomManager>();
            if(!manager)throw new Exception("Witness worm manager missing");
            var remoteModel=manager.CinematicWorm;
            File.WriteAllLines(Path.Combine(signals,"worm-witness-rig.txt"),remoteModel?remoteModel.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(s=>s.name+" "+s.bones.Length+" at="+s.bounds.center).ToArray():new[]{"no model"});
            var witness=new Harmony("local.divelink.qa.wormwitness");
            var contact=AccessTools.Method(typeof(IceWormDamageTrigger),"OnTriggerEnter");
            witness.Patch(contact,prefix:new HarmonyMethod(typeof(PairQA),"BeforeWormContact"),postfix:new HarmonyMethod(typeof(PairQA),"AfterWormContact"));
            Signal("host-watching-worm");
            bool seen=false;
            float minRange=float.PositiveInfinity;
            var baked=new Mesh();Vector3[] previous=null;int samples=0;float deformation=0,next=0;
            while(!Has("spires-worm.txt")){
                var observer=GameObject.Find("Dive Link - Ice Worm");
                if(observer && observer.GetComponentsInChildren<SkinnedMeshRenderer>().Any(r=>r.enabled)){
                    seen=true;
                    minRange=Mathf.Min(minRange,Vector3.Distance(at,observer.transform.position));
                    if(Time.realtimeSinceStartup>=next){
                        next=Time.realtimeSinceStartup+.25f;
                        var mesh=observer.GetComponentsInChildren<SkinnedMeshRenderer>().First(r=>r.enabled);
                        mesh.BakeMesh(baked);var points=baked.vertices;
                        if(previous!=null && points.Length==previous.Length){
                            for(int k=0;k<points.Length;k+=53)deformation=Mathf.Max(deformation,Vector3.Distance(previous[k],points[k]));
                        }
                        previous=points;samples++;
                    }
                }
                yield return null;
            }
            witness.Unpatch(contact,HarmonyPatchType.All,witness.Id);
            if(wormHitCount!=0)throw new Exception("Witness took damage from a remote worm");
            File.WriteAllText(Path.Combine(signals,"worm-observer.txt"),role+" nativeDamage="+wormDamage);
            Destroy(baked);File.WriteAllText(Path.Combine(signals,"witness-worm.txt"),"animated="+seen+" closest="+minRange+" observer="+Player.main.transform.position+" samples="+samples+" mesh motion="+deformation);
            if(!seen || minRange>45 || samples<2 || deformation<.01f)throw new Exception("Nearby witness missed guest worm");
        }
        while(!Has("spires-worm.txt"))yield return null;
        var remote=net.Remote;
        float gap=Vector3.Distance(Player.main.transform.position,new Vector3(remote.X,remote.Y,remote.Z));
        if(!net.Visible || (wormPair?gap>100:gap<800))throw new Exception("Unexpected Spires separation: "+gap);
        File.WriteAllText(Path.Combine(signals,role+"-spires-distance"),gap.ToString());
        Signal(role+"-pass");
    }
}
