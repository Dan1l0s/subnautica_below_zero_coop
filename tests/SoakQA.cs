using System;
using System.Collections;
using System.IO;
using System.Linq;
using HarmonyLib;
using BelowZeroDive;
using UnityEngine;

public partial class PairQA {
    readonly bool soak=Environment.GetEnvironmentVariable("DIVELINK_QA_SOAK")=="1";
    string soakStage;
    IEnumerator Stage(string name,IEnumerator action){
        soakStage=name;
        Signal(role+"-begin-"+name);
        yield return action;
        Signal(role+"-end-"+name);
        while(!Has("host-end-"+name)||!Has("guest-end-"+name))yield return null;
    }
    void ReturnToWater(Vector3 point){
        var motor=FindObjectsOfType<SeaTruckMotor>().FirstOrDefault(m=>m.IsPiloted());
        if(motor)AccessTools.Method(typeof(SeaTruckMotor),"StopPiloting").Invoke(motor,new object[]{false,false,false,false,false,null});
        Player.main.ExitCurrentInterior();
        Player.main.SetCurrentSub(null);
        Player.main.SetPosition(point);
        AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
    }
    IEnumerator FurnitureAudit(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        Base habitat=null;
        if(role=="guest"){
            yield return CreateHabitat(b=>habitat=b);
            Construction.Active.Finished(habitat);
        }
        while(!habitat){
            habitat=FindObjectsOfType<Base>().FirstOrDefault(b=>!b.isGhost && b.isPlaced && (b.transform.position-site).sqrMagnitude<400);
            yield return null;
        }
        var names=new[]{"SmallLocker","BatteryCharger","PowerCellCharger","Recyclotron","Fabricator","Aquarium","PlanterBox"};
        var center=habitat.GridToWorld(new Int3(1,1,1));
        foreach(string builder in new[]{"guest","host"}){
            var before=names.Select(n=>habitat.GetComponentsInChildren<Constructable>(true).Count(c=>c.constructed && c.techType.ToString()==n)).ToArray();
            Signal(role+"-layout-before-"+builder);
            while(!Has("host-layout-before-"+builder)||!Has("guest-layout-before-"+builder))yield return null;
            if(role==builder){
                for(int i=0;i<names.Length;i++){
                    var type=(TechType)Enum.Parse(typeof(TechType),names[i]);
                    var asset=CraftData.GetPrefabForTechTypeAsync(type,false);yield return asset;
                    if(!asset.GetResult())throw new Exception("Missing fixture "+type);
                    var go=Instantiate(asset.GetResult(),habitat.GetComponent<SubRoot>().modulesRoot,false);
                    go.transform.position=center+Vector3.right*(i%4)+Vector3.forward*(i/4+(builder=="host"?3:0));
                    var c=go.GetComponent<Constructable>();Logger.LogInfo("Placing "+type+" via "+c.GetType().Name);c._constructed=false;c.constructedAmount=1;c.SetIsInside(true);c.SetState(true,true);
                }
                Signal(builder+"-furnished");
            }
            while(!Has(builder+"-furnished"))yield return null;
            yield return new WaitForSecondsRealtime(15);
            var objects=habitat.GetComponentsInChildren<Constructable>(true).Where(c=>c.constructed).ToArray();
            var delta=names.Select((n,i)=>objects.Count(c=>c.techType.ToString()==n)-before[i]).ToArray();
            var counts=names.Select((n,i)=>n+"="+delta[i]).ToArray();
            File.WriteAllLines(Path.Combine(signals,role+"-built-by-"+builder+".txt"),counts);
            if(delta.Any(count=>count!=1))throw new Exception("Furniture replication mismatch "+string.Join(",",counts));
            Signal(role+"-layout-after-"+builder);
            while(!Has("host-layout-after-"+builder)||!Has("guest-layout-after-"+builder))yield return null;
        }
        Signal(role+"-pass");
    }
    IEnumerator BayAudit(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        yield return EquipDiveTank();
        foreach(string builder in soak?new[]{"guest"}:new[]{"host","guest"}){
            var pos=new Vector3(builder=="host"?45:95,0,-75);
            Player.main.SetPosition(pos+Vector3.left*5);
            if(role==builder){
                var existing=FindObjectsOfType<SeaTruckMotor>().Select(m=>m.GetInstanceID()).ToArray();
                var asset=CraftData.GetPrefabForTechTypeAsync(TechType.Constructor,false);yield return asset;
                var bay=Instantiate(asset.GetResult(),pos,Quaternion.identity);
                var constructor=bay.GetComponent<Constructor>();AccessTools.Method(typeof(Constructor),"Deploy").Invoke(constructor,new object[]{true});
                yield return new WaitForSecondsRealtime(4);
                var controls=bay.GetComponentInChildren<ConstructorInput>(true);
                foreach(var cost in TechData.GetIngredients(TechType.SeaTruck)){
                    var prefab=CraftData.GetPrefabForTechTypeAsync(cost.techType,false);yield return prefab;
                    for(int i=0;i<cost.amount;i++){
                        var item=CraftData.InstantiateFromPrefab(prefab.GetResult(),cost.techType,true).GetComponent<Pickupable>();
                        item.Pickup(false);Inventory.main.container.AddItem(item);
                    }
                }
                var spawn=constructor.GetItemSpawnPoint(TechType.SeaTruck);
                var check=AccessTools.Method(typeof(ConstructorInput),"CheckSpace");
                bool clear=false;
                for(int i=0;i<40;i++){
                    bay.transform.SetPositionAndRotation(pos+Vector3.right*(i/8)*4,Quaternion.Euler(0,45*(i%8),0));
                    yield return new WaitForFixedUpdate();
                    if((bool)check.Invoke(controls,new object[]{TechType.SeaTruck,spawn.position})){clear=true;break;}
                }
                if(!clear)throw new Exception("No clear water below bay at "+spawn.position);
                var costs=TechData.GetIngredients(TechType.SeaTruck);
                var before=costs.Select(c=>Inventory.main.container.GetCount(c.techType)).ToArray();
                Logger.LogInfo("Bay spawn "+spawn.position+" materials "+string.Join(",",costs.Select((c,i)=>c.techType+"="+before[i]+"/"+c.amount).ToArray()));
                MainCameraControl.main.LookAt(spawn.position);
                AccessTools.Method(typeof(ConstructorInput),"Craft").Invoke(controls,new object[]{TechType.SeaTruck,10f});
                yield return new WaitForSecondsRealtime(28);
                if(costs.Where((c,i)=>Inventory.main.container.GetCount(c.techType)!=before[i]-c.amount).Any())
                    throw new Exception("Bay did not debit exact ingredients on "+role);
                var cabin=FindObjectsOfType<SeaTruckMotor>().SingleOrDefault(c=>Array.IndexOf(existing,c.GetInstanceID())<0);
                if(!cabin)throw new Exception("New cabin missing on builder "+role);
                File.WriteAllText(Path.Combine(signals,builder+"-cabin-site"),JsonUtility.ToJson(cabin.transform.position));
                Signal(builder+"-crafted-cabin");
            }
            while(!Has(builder+"-crafted-cabin"))yield return null;
            yield return new WaitForSecondsRealtime(8);
            var produced=JsonUtility.FromJson<Vector3>(File.ReadAllText(Path.Combine(signals,builder+"-cabin-site")));
            int seen=FindObjectsOfType<SeaTruckMotor>().Count(c=>Vector3.Distance(c.transform.position,produced)<15);
            File.WriteAllText(Path.Combine(signals,role+"-observed-"+builder+"-cabins"),seen.ToString());
            if(seen!=1)throw new Exception(role+" saw "+seen+" cabins built by "+builder);
            if(soak)commissionedCab=FindObjectsOfType<SeaTruckMotor>().Single(c=>Vector3.Distance(c.transform.position,produced)<15);
            Signal(role+"-audited-"+builder);
            while(!Has("host-audited-"+builder)||!Has("guest-audited-"+builder))yield return null;
        }
        Signal(role+"-pass");
    }
    IEnumerator GuestFleetBuilds(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        int index=0;
        foreach(var tech in new[]{TechType.Exosuit,TechType.Hoverbike,TechType.SeaTruckStorageModule,
            TechType.SeaTruckSleeperModule,TechType.SeaTruckFabricatorModule,TechType.SeaTruckAquariumModule,
            TechType.SeaTruckDockingModule,TechType.SeaTruckTeleportationModule}){
            var pos=site+Vector3.right*(12*++index);Player.main.SetPosition(pos+Vector3.up*4);
            var marker="build-"+tech;
            if(role=="guest"){
                var task=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return task;
                var go=Instantiate(task.GetResult(),pos,Quaternion.identity);
                CrafterLogic.NotifyCraftEnd(go,tech);
                LargeWorldEntity.Register(go);
                File.WriteAllText(Path.Combine(signals,marker),go.GetComponent<PrefabIdentifier>().Id);
            }
            while(!Has(marker))yield return null;
            var raw=File.ReadAllText(Path.Combine(signals,marker));
            var fleet=(IDictionary)AccessTools.Field(typeof(Fleet),"list").GetValue(Fleet.Active);
            float end=Time.realtimeSinceStartup+36;
            while(!fleet.Contains(CargoStore.Id(raw)) && Time.realtimeSinceStartup<end)yield return null;
            UniqueIdentifier found;
            if(!fleet.Contains(CargoStore.Id(raw)) || !UniqueIdentifier.TryGetIdentifier(raw,out found) ||
                !found || CraftData.GetTechType(found.gameObject)!=tech)throw new Exception(role+" missing guest-built "+tech);
            Signal(role+"-verified-"+tech);
            while(!Has("guest-verified-"+tech)||!Has("host-verified-"+tech))yield return null;
        }
        Signal(role+"-pass");
    }
    IEnumerator SavedGuestBuild(){
        ReturnToWater(site);
        Signal(role+"-loaded-saved-slot");
        while(!Has("host-loaded-saved-slot") || !Has("guest-loaded-saved-slot"))yield return null;
        if(role=="guest"){
            var map=Directory.GetFiles(Path.Combine(root,"BepInEx","config","DiveLink"),"*.uid",SearchOption.AllDirectories);
            if(map.Length!=1)throw new Exception("Expected one commissioned vehicle in this slot");
            File.WriteAllText(Path.Combine(signals,"saved-cabin-uid"),File.ReadAllText(map[0]));
        }
        while(!Has("saved-cabin-uid"))yield return null;
        var raw=File.ReadAllText(Path.Combine(signals,"saved-cabin-uid"));
        var fleet=(IDictionary)AccessTools.Field(typeof(Fleet),"list").GetValue(Fleet.Active);
        float end=Time.realtimeSinceStartup+65;
        SeaTruckMotor[] cabins;
        do{
            cabins=FindObjectsOfType<SeaTruckMotor>().Where(m=>m.truckSegment && m.truckSegment.isMainCab).ToArray();
            if(cabins.Length==1 && cabins[0].GetComponentInParent<PrefabIdentifier>().Id==raw &&
                fleet.Contains(CargoStore.Id(raw)) && Train(cabins[0]).Count==3)break;
            yield return new WaitForSecondsRealtime(.3f);
        }while(Time.realtimeSinceStartup<end);
        var seen=FindObjectsOfType<SeaTruckMotor>().Select(m=>m.name+"@"+m.transform.position+" uid="+
            m.GetComponentInParent<PrefabIdentifier>().Id+" main="+m.truckSegment.isMainCab+
            " segments="+Train(m).Count).ToArray();
        File.WriteAllLines(Path.Combine(signals,role+"-saved-motors.txt"),seen);
        if(cabins.Length!=1 || cabins[0].GetComponentInParent<PrefabIdentifier>().Id!=raw ||
            !fleet.Contains(CargoStore.Id(raw)) || Train(cabins[0]).Count!=3)
            throw new Exception("Saved guest-built train "+raw+": "+string.Join(" / ",seen));
        if(!Story.StoryGoalManager.main.IsAlanOnboard())throw new Exception("Lost AL-AN on slot reload");
        while(View()==null)yield return null;
        var snapshot=View();
        var inventory=Inventory.main.container;
        var rows=inventory.GetItemTypes().SelectMany(t=>inventory.GetItems(t)).Select(i=>"bag "+i.item.GetComponent<UniqueIdentifier>().Id+" "+i.item.GetTechType())
            .Concat(snapshot.items.Where(i=>i.owner[0]!='C').Select(i=>"cargo "+i.id+" "+i.kind+" "+i.owner+" "+i.version))
            .Concat(snapshot.boxes.Select(b=>"container "+b.id)).OrderBy(v=>v,StringComparer.Ordinal);
        File.WriteAllLines(Path.Combine(signals,role+"-migration.txt"),rows.ToArray());
        Signal(role+"-saved-train-pass");
        Signal(role+"-pass");
    }
    IEnumerator SoloStory(){
        var story=Story.StoryGoalManager.main;
        if(role=="guest"){
            var goal=story.locationGoalTracker.goalData.goals.Where(g=>g!=null && g.goalType==Story.GoalType.Story &&
                g.minStayDuration<5 && g.delay<5 && (g.preconditionGoals==null || g.preconditionGoals.All(story.IsGoalComplete))
                && !story.IsGoalComplete(g.key) && Vector3.Distance(g.position,site)>120).OrderBy(g=>Vector3.Distance(site,g.position)).First();
            float until=Time.realtimeSinceStartup+35;
            while(!story.IsGoalComplete(goal.key) && Time.realtimeSinceStartup<until){
                Player.main.SetPosition(goal.position);yield return new WaitForSecondsRealtime(.25f);
            }
            if(!story.IsGoalComplete(goal.key))throw new Exception("Solo location failed "+goal.key);
            File.WriteAllText(Path.Combine(signals,"solo-location"),goal.key);
        }else{
            while(!Has("solo-location"))yield return null;
            var key=File.ReadAllText(Path.Combine(signals,"solo-location"));
            while(!story.IsGoalComplete(key))yield return null;
            if(Vector3.Distance(Player.main.transform.position,site)>35)throw new Exception("Host left home during guest story");
        }
    }
    IEnumerator Survey(float end,bool baseline=false,bool observe=false){
        var net=(DiveLink)AccessTools.Field(typeof(Fleet),"link").GetValue(Fleet.Active);
        var input=new Harmony("local.divelink.soak.swim");
        var move=AccessTools.Method(typeof(PlayerMotor),"Update");
        input.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
        var center=Player.main.transform.position;
        int lap=0;float travelled=0;bool surfacing=false;
        var startTime=Time.realtimeSinceStartup;
        StreamWriter trace=observe?File.CreateText(Path.Combine(signals,role+(baseline?"-original-camera.tsv":"-camera.tsv"))):null;
        Camera.CameraCallback sample=delegate(Camera cam){
            if(trace==null || cam!=Camera.main)return;
            var eye=cam.transform;RaycastHit hit;
            var obj=Physics.Raycast(eye.position,eye.forward,out hit,12,~0,QueryTriggerInteraction.Ignore)?hit.collider.name:"";
            trace.WriteLine(DateTime.UtcNow.Ticks+"\t"+eye.position.ToString("F3")+"\t"+eye.forward.ToString("F3")+"\t"+obj+"\t"+hit.distance.ToString("F2"));
        };
        if(trace!=null)Camera.onPreCull+=sample;
        try{
            swimming=true;var prev=center;
            while(Time.realtimeSinceStartup<end){
                var angle=(observe?Time.realtimeSinceStartup-startTime:Time.realtimeSinceStartup)*.08f+(role=="host"?0:2);
                var target=center+new Vector3(Mathf.Cos(angle)*18,0,Mathf.Sin(angle)*18);
                target.y=-1;
                var pos=Player.main.transform.position;
                float oxygen=Player.main.oxygenMgr.GetOxygenAvailable();
                if(oxygen<90)surfacing=true;
                if(oxygen<70){
                    // The headless swimmer cannot identify a hole underneath a continuous ice sheet.
                    // Stage the next surface stop, then let the game's breathing system fill the tank.
                    swimming=false;
                    var surface=pos;surface.y=Ocean.GetOceanLevel()+2.5f;
                    float limit=Time.realtimeSinceStartup+22;
                    while(Player.main.oxygenMgr.GetOxygenAvailable()<Player.main.oxygenMgr.GetOxygenCapacity()*.92f){
                        if(Time.realtimeSinceStartup>limit)throw new Exception("Failed to breathe at surface");
                        Player.main.SetPosition(surface);yield return new WaitForSecondsRealtime(.2f);
                    }
                    Signal(role+"-surface-stop-"+lap);
                    var resume=center;resume.y=-2;Player.main.SetPosition(resume);prev=resume;
                    swimming=true;surfacing=false;continue;
                }
                if(oxygen>Player.main.oxygenMgr.GetOxygenCapacity()*.92f)surfacing=false;
                if(surfacing)target=pos+new Vector3(0,1,15);
                swimInput=surfacing?new Vector3(0,1,.9f).normalized:new Vector3(0,Mathf.Clamp((-2-pos.y)*.4f,-.6f,.85f),1).normalized;
                float nextWaypoint=Time.realtimeSinceStartup+.5f;
                if(baseline)MainCameraControl.main.LookAt(target);
                while(Time.realtimeSinceStartup<nextWaypoint){
                    var eye=Camera.main.transform;
                    var toward=target-eye.position;
                    if(!baseline && toward.sqrMagnitude>1){
                        float step=65f*Mathf.Deg2Rad*Mathf.Min(Time.unscaledDeltaTime,.05f);
                        var forward=Vector3.RotateTowards(eye.forward,toward.normalized,step,0);
                        MainCameraControl.main.LookAt(Player.main.transform.position+forward*10);
                    }
                    yield return null;
                }
                var now=Player.main.transform.position;travelled+=Vector3.Distance(prev,now);prev=now;
                if(!net.Visible || !Player.main.IsAlive())throw new Exception("Lost player during survey");
                if(++lap%40==0)Logger.LogInfo("Survey metres="+travelled+" position="+now+" oxygen="+oxygen);
            }
            File.WriteAllText(Path.Combine(signals,role+"-"+soakStage+"-metres"),travelled.ToString("F1"));
        }finally{if(trace!=null){Camera.onPreCull-=sample;trace.Dispose();}swimInput=Vector3.forward;swimming=false;input.Unpatch(move,HarmonyPatchType.Postfix,input.Id);}
    }
    IEnumerator Soak(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var start=Time.realtimeSinceStartup;
        yield return Stage("landing",Landing());
        ReturnToWater(site);yield return Stage("field",Journey());
        ReturnToWater(site);yield return Stage("solo",SoloStory());
        ReturnToWater(site);yield return Stage("bay",BayAudit());
        ReturnToWater(site);yield return Stage("minerals",SharedHarvest());
        yield return Stage("construction",role=="host"?Host():Guest());
        site+=Vector3.right*54;
        ReturnToWater(site);yield return Stage("death",SurvivalRespawn());
        ReturnToWater(new Vector3(45,-1,-75));
        yield return Stage("coast",Survey(start+465));
        var surface=Player.main.transform.position;surface.y=Ocean.GetOceanLevel()+2;
        float until=Time.realtimeSinceStartup+20;
        while(Player.main.oxygenMgr.GetOxygenAvailable()<Player.main.oxygenMgr.GetOxygenCapacity()*.95f){
            if(Time.realtimeSinceStartup>until)throw new Exception("Unable to replenish oxygen before dive");
            Player.main.SetPosition(surface);yield return new WaitForSecondsRealtime(.2f);
        }
        yield return Stage("scene",Sanctuary());
        Player.main.SetPrecursorOutOfWater(false);
        ReturnToWater(new Vector3(45,-1,-75));yield return Stage("patrol",Survey(start+665));
        var shot=new Texture2D(2,2);
        yield return SaveNativeCheckpoint(shot);
        var story=Story.StoryGoalManager.main;
        if(!Player.main.IsAlive() || !story.IsAlanOnboard())throw new Exception("Final player or story state lost");
        soakStage=null;Signal(role+"-pass");
    }
}
