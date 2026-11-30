using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA {
    readonly bool tryChair=Environment.GetEnvironmentVariable("DIVELINK_QA_CHAIR")=="1";
    static bool handling;
    static Vector2 handlingLook;
    static float DirectionAngle(Vector3 a,Vector3 b){
        return Vector3.SignedAngle(Vector3.ProjectOnPlane(a,Vector3.up),Vector3.ProjectOnPlane(b,Vector3.up),Vector3.up);
    }
    sealed class RunAngles {
        internal float cameraFrame,cameraRate,relativeFrame,azimuth,positive,negative,eyeOutside,bodyOutside;
        internal int count,physicsFrames;
        internal string firstPose,worstPose;
        float worst;
        internal float totalYaw,nearOutside,renderEye;
        internal int renderCount, gripFrames;
        internal SeaTruckMotor driverCab;
        internal float maxGripError, maxGripStep;
        Vector3 lastLeft, lastRight;
        internal void SampleGrip(){
            if(!driverCab)return;
            var arms=Player.main.armsController;
            var left=Quaternion.Inverse(driverCab.leftHandTarget.rotation)*(arms.leftHand.position-driverCab.leftHandTarget.position);
            var right=Quaternion.Inverse(driverCab.rightHandTarget.rotation)*(arms.rightHand.position-driverCab.rightHandTarget.position);
            maxGripError=Mathf.Max(maxGripError,Mathf.Max(left.magnitude,right.magnitude));
            if(gripFrames++>0)maxGripStep=Mathf.Max(maxGripStep,Mathf.Max(Vector3.Distance(lastLeft,left),Vector3.Distance(lastRight,right)));
            lastLeft=left;lastRight=right;
        }
        Vector3 previousForward;
        Quaternion prevCamera,prevLocal;Vector3 initial;
        internal void Sample(SeaTruckMotor cab,List<SeaTruckSegment> rooms,bool driver){
            var player=Player.main;var eye=Camera.main.transform;var frame=cab.transform;
            var local=Quaternion.Inverse(frame.rotation)*eye.rotation;
            if(count==0)firstPose=" canTurn="+AccessTools.Method(typeof(SeaTruckMotor),"CanTurn").Invoke(cab,null)+" powered="+AccessTools.Method(typeof(SeaTruckMotor),"IsPowered").Invoke(cab,null)+" cabPos="+cab.transform.position+" busy="+cab.IsBusyAnimating()+" kin="+cab.GetComponent<Rigidbody>().isKinematic+" startEye="+frame.InverseTransformPoint(eye.position)+" startBody="+frame.InverseTransformPoint(player.transform.position)+" wheel="+frame.InverseTransformPoint(cab.pilotPosition.position)+" eyeForward="+frame.InverseTransformDirection(eye.forward)+" attachForward="+frame.InverseTransformDirection(cab.pilotPosition.forward)+" cabinForward="+frame.forward;
            if(count>0){
                var delta=Quaternion.Angle(prevCamera,eye.rotation);
                cameraFrame=Mathf.Max(cameraFrame,delta);
                cameraRate=Mathf.Max(cameraRate,delta/Mathf.Max(.001f,Time.unscaledDeltaTime));
                relativeFrame=Mathf.Max(relativeFrame,Quaternion.Angle(prevLocal,local));
                var yaw=DirectionAngle(initial,frame.forward);
                azimuth=Mathf.Max(azimuth,Mathf.Abs(yaw));positive=Mathf.Max(positive,yaw);negative=Mathf.Min(negative,yaw);
                totalYaw+=DirectionAngle(previousForward,frame.forward);
            }else initial=frame.forward;
            previousForward=frame.forward;
            count++;prevCamera=eye.rotation;prevLocal=local;
            var excursion=Outside(rooms,eye.position);
            if(driver && excursion>worst){
                worst=excursion;
                var rb=player.rigidBody;
                worstPose=" parent="+player.transform.parent+" mode="+player.GetMode()+" cine="+player.cinematicModeActive+" seated="+player.inSeatruckPilotingChair+" seatLocal="+cab.pilotPosition.InverseTransformPoint(player.transform.position)+" eyeLocal="+cab.pilotPosition.InverseTransformPoint(eye.position)+" rb="+(rb?rb.isKinematic.ToString():"none")+" interpolation="+(rb?rb.interpolation.ToString():"none");
            }
            BoundsSample(rooms);
            var near=Camera.main.nearClipPlane;float h=near*Mathf.Tan(.5f*Camera.main.fieldOfView*Mathf.Deg2Rad);var w=h*Camera.main.aspect;
            for(int x=-1;x<=1;x+=2)for(int y=-1;y<=1;y+=2)nearOutside=Mathf.Max(nearOutside,Outside(rooms,eye.TransformPoint(new Vector3(x*w,y*h,near))));
            bodyOutside=Mathf.Max(bodyOutside,Outside(rooms,player.transform.position));
            if(!driver && (player.currentInterior as SeaTruckSegment)!=cab.truckSegment)throw new Exception("Lost passenger interior");
            if(driver && !cab.IsPiloted())throw new Exception("Lost driver seat");
        }
        internal void BoundsSample(List<SeaTruckSegment> rooms){
            eyeOutside=Mathf.Max(eyeOutside,Outside(rooms,Camera.main.transform.position));
            bodyOutside=Mathf.Max(bodyOutside,Outside(rooms,Player.main.transform.position));
        }
        internal static float Outside(List<SeaTruckSegment> rooms,Vector3 world){
            float best=float.MaxValue;
            foreach(var room in rooms){
                var bounds=room.interiorBounds;var p=Quaternion.Inverse(bounds.rotation)*(room.transform.InverseTransformPoint(world)-bounds.position);
                var over=new Vector3(Mathf.Max(0,Mathf.Abs(p.x)-bounds.extents.x),Mathf.Max(0,Mathf.Abs(p.y)-bounds.extents.y),Mathf.Max(0,Mathf.Abs(p.z)-bounds.extents.z));
                best=Mathf.Min(best,over.magnitude);
            }
            return best;
        }
        public override string ToString(){return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "frames={0} yaw={1:F2} positive={2:F2} negative={3:F2} cameraFrame={4:F2} relativeFrame={5:F2} cameraRate={6:F1} eyeOutside={7:F3} bodyOutside={8:F3} netYaw={9:F2} physicsFrames={10} nearPlaneOutside={11:F3}",
            count,azimuth,positive,negative,cameraFrame,relativeFrame,cameraRate,eyeOutside,bodyOutside,totalYaw,physicsFrames,nearOutside)+" gripFrames="+gripFrames+" maxGripError="+maxGripError.ToString("F3")+" maxGripStep="+maxGripStep.ToString("F3")+" renderEye="+renderEye.ToString("F3")+" renderCount="+renderCount+firstPose+worstPose;}
    }
    RunAngles handlingMetrics;
    List<SeaTruckSegment> handlingRooms;
    void RecordCabView(Camera camera){
        if(handlingMetrics==null || !camera || camera!=Camera.main)return;
        handlingMetrics.renderCount++;handlingMetrics.SampleGrip();
        handlingMetrics.renderEye=Mathf.Max(handlingMetrics.renderEye,RunAngles.Outside(handlingRooms,camera.transform.position));
    }
    void FixedUpdate(){
        if(handlingMetrics==null || !Camera.main || !Player.main)return;
        handlingMetrics.physicsFrames++;handlingMetrics.BoundsSample(handlingRooms);
    }
    string SeatDiagnostics(Bench bench){
        var seat=bench.GetComponentInParent<CabinChair>();var fleet=Fleet.Active;
        return "enabled="+bench.enabled+" allowed="+AccessTools.Method(typeof(Bench),"GetCanBeUsedBy").Invoke(bench,new object[]{Player.main})+" water="+Player.main.IsUnderwater()+" room="+Player.main.currentInterior+" id="+AccessTools.Field(typeof(CabinChair),"roomId").GetValue(seat)+" token="+AccessTools.Field(typeof(Fleet),"chairToken").GetValue(fleet)+" ack="+AccessTools.Field(typeof(Fleet),"chairAck").GetValue(fleet)+" sent="+AccessTools.Field(typeof(Fleet),"sitRequested").GetValue(fleet)+" pos="+Player.main.transform.position+" seat="+seat.transform.position;
    }
    static bool testSeatKey;
    static void GuestPressedE(ref bool __result){if(testSeatKey){__result=true;testSeatKey=false;}}
    IEnumerator CabinTrip(){
        while(!Has("host-ready")||!Has("guest-ready"))yield return null;
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_SAVED_BUILD")=="1"){
            var file=Path.Combine(signals,"saved-sleeper");
            if(role=="host"){
                float limit=Time.realtimeSinceStartup+20;SeaTruckSegment sleeper=null;
                while(!sleeper && Time.realtimeSinceStartup<limit){
                    sleeper=FindObjectsOfType<SeaTruckSegment>().FirstOrDefault(seg=>seg.GetComponentInChildren<Bed>(true));
                    if(!sleeper)yield return new WaitForSecondsRealtime(.25f);
                }
                if(!sleeper)throw new Exception("Saved sleeper module not loaded");
                File.WriteAllText(file,JsonUtility.ToJson(new BoxView{pos=sleeper.transform.position}));
            }
            while(!File.Exists(file))yield return null;
            var pos=JsonUtility.FromJson<BoxView>(File.ReadAllText(file)).pos;
            if(role=="guest")ReturnToWater(pos+Vector3.right*4);
            float deadline=Time.realtimeSinceStartup+30;CabinChair seat=null;
            while(!seat && Time.realtimeSinceStartup<deadline){
                seat=FindObjectsOfType<CabinChair>().FirstOrDefault(c=>Vector3.Distance(c.transform.position,pos)<5 && c.GetComponentInChildren<Bench>());
                if(!seat)yield return new WaitForSecondsRealtime(.25f);
            }
            if(!seat)throw new Exception("Saved sleeper is missing its chair on "+role);
            Signal(role+"-saved-chair");while(!Has("guest-saved-chair") || !Has("host-saved-chair"))yield return null;
            if(role=="host"){
                var segment=seat.GetComponentInParent<SeaTruckSegment>();var me=Player.main;
                if(me.currentInterior==null)segment.Enter(me);
                me.SetPosition(segment.transform.TransformPoint(segment.interiorBounds.position));
                yield return new WaitForSecondsRealtime(.7f);
                var benchInSave=seat.GetComponentInChildren<Bench>();
                benchInSave.OnHandClick(me.GetComponent<GUIHand>());
                yield return new WaitForSecondsRealtime(.5f);
                if(me.GetMode()!=Player.Mode.Sitting)throw new Exception("Host seat in reloaded world did not accept host "+SeatDiagnostics(benchInSave));
                var press=new Harmony("local.divelink.qa.savedseatexit");
                var edge=AccessTools.Method(typeof(Fleet),"SeatKeyDown");
                press.Patch(edge,postfix:new HarmonyMethod(typeof(PairQA),"GuestPressedE"));
                try{testSeatKey=true;yield return new WaitForSecondsRealtime(1);}
                finally{testSeatKey=false;press.UnpatchSelf();}
                if(me.GetMode()!=Player.Mode.Normal || !me.playerController.inputEnabled || me.cinematicModeActive)throw new Exception("Host movement locked after reload and E");
                Signal("host-saved-chair-exit");
            }
            while(!Has("host-saved-chair-exit"))yield return null;
            Signal(role+"-pass");yield break;
        }
        yield return EquipDiveTank();
        SeaTruckMotor cab=null;if(role=="host")yield return CreateTrain(t=>cab=t);
        while(!cab){cab=FindObjectsOfType<SeaTruckMotor>().FirstOrDefault(m=>m.truckSegment && m.truckSegment.isMainCab);yield return null;}
        while(Train(cab).Count!=3)yield return null;
        yield return VehicleCellTrip(cab);
        var room=Train(cab)[2];
        Bench bench=null;while(!bench){bench=room.GetComponentInChildren<Bench>();yield return null;}
        Signal(role+"-seat-present");
        if(role=="host"){
            while(!Has("guest-ready-for-host-exit"))yield return null;
            var plugin=FindObjectOfType<DivePlugin>();AccessTools.Method(typeof(DivePlugin),"StopLink").Invoke(plugin,null);
            while(!Has("guest-released-offline"))yield return null;
            Signal("host-pass");yield break;
        }
        var player=Player.main;
        var harmony=new Harmony("local.divelink.qa.cabintrip");
        var key=AccessTools.Method(typeof(Fleet),"SeatKeyDown");var move=AccessTools.Method(typeof(PlayerMotor),"Update");
        harmony.Patch(key,postfix:new HarmonyMethod(typeof(PairQA),"GuestPressedE"));
        harmony.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Walk"));
        try{
            cab.truckSegment.EnterHatch(player);
            yield return new WaitForSecondsRealtime(1);
            player.SetPosition(room.transform.TransformPoint(room.interiorBounds.position));
            for(int visit=0;visit<2;visit++){
                yield return new WaitForSecondsRealtime(.8f);
                bench.OnHandClick(player.GetComponent<GUIHand>());
                float end=Time.realtimeSinceStartup+9;
                while(player.GetMode()!=Player.Mode.Sitting && Time.realtimeSinceStartup<end)yield return null;
                if(player.GetMode()!=Player.Mode.Sitting)throw new Exception("Guest could not sit "+SeatDiagnostics(bench));
                if(visit==0)testSeatKey=true;else Signal("guest-ready-for-host-exit");
                end=Time.realtimeSinceStartup+10;
                while(player.GetMode()!=Player.Mode.Normal && Time.realtimeSinceStartup<end)yield return null;
                yield return new WaitForSecondsRealtime(.5f);
                if(player.GetMode()!=Player.Mode.Normal || !player.playerController.inputEnabled || player.cinematicModeActive || FPSInputModule.current.lockMovement)
                    throw new Exception("Guest controls locked after seat exit "+visit);
                if(visit==1){Signal("guest-released-offline");break;}
                Signal("guest-left-with-E");
                float before=player.oxygenMgr.GetOxygenAvailable();
                yield return new WaitForSecondsRealtime(8);
                if(!player.CanBreathe() || player.oxygenMgr.GetOxygenAvailable()<before-.1f)throw new Exception("Guest lost cabin air");
                foreach(var waypoint in new[]{Train(cab)[1].transform.TransformPoint(Train(cab)[1].interiorBounds.position),cab.truckSegment.enterPosition.position}){
                    end=Time.realtimeSinceStartup+14;
                    while(Time.realtimeSinceStartup<end){
                        var delta=Vector3.ProjectOnPlane(waypoint-player.transform.position,room.transform.up);
                        if(delta.magnitude<.85f)break;
                        walkInput=delta.normalized;yield return null;
                    }
                    walkInput=Vector3.zero;
                    if(Vector3.ProjectOnPlane(waypoint-player.transform.position,room.transform.up).magnitude>1)throw new Exception("Guest walk blocked at "+player.transform.position+" goal="+waypoint+" interior="+player.currentInterior);
                }
                Signal("guest-walked-to-helm");
                Wheel(cab);end=Time.realtimeSinceStartup+12;
                while(!cab.IsPiloted() && Time.realtimeSinceStartup<end)yield return null;
                if(!cab.IsPiloted())throw new Exception("Guest failed to pilot");
                before=player.oxygenMgr.GetOxygenAvailable();
                yield return new WaitForSecondsRealtime(10);
                if(!player.CanBreathe() || player.oxygenMgr.GetOxygenAvailable()<before-.1f)throw new Exception("Guest lost pilot air");
                Signal("guest-helm-air");
                AccessTools.Method(typeof(SeaTruckMotor),"StopPiloting").Invoke(cab,new object[]{false,false,false,false,false,null});
                end=Time.realtimeSinceStartup+15;
                while((cab.IsPiloted() || cab.IsBusyAnimating() || player.GetMode()!=Player.Mode.Normal) && Time.realtimeSinceStartup<end)yield return null;
                if(cab.IsPiloted() || player.GetMode()!=Player.Mode.Normal)throw new Exception("Stuck at helm exit "+player.GetMode());
                var ocean=cab.transform.position+Vector3.right*9; ocean.y=Mathf.Min(ocean.y,-10);
                cab.truckSegment.Exit(ocean,true,false,null,player);
                yield return new WaitForSecondsRealtime(3);
                before=player.oxygenMgr.GetOxygenAvailable();yield return new WaitForSecondsRealtime(8);
                if(player.CanBreathe() || player.oxygenMgr.GetOxygenAvailable()>=before)throw new Exception("Guest oxygen remained frozen underwater, oxygen="+before+"/"+player.oxygenMgr.GetOxygenAvailable()+" breath="+player.CanBreathe()+" freeze="+AccessTools.Field(typeof(Player),"freezeStatsCount").GetValue(player)+" mode="+player.GetMode()+" interior="+player.currentInterior+" pos="+player.transform.position+" submerged="+player.IsUnderwater());
                Signal("guest-water-consumed-oxygen");
                cab.truckSegment.EnterHatch(player);yield return new WaitForSecondsRealtime(1);
                player.SetPosition(room.transform.TransformPoint(room.interiorBounds.position));
            }
        }finally{walkInput=Vector3.zero;testSeatKey=false;harmony.UnpatchSelf();}
        Signal("guest-pass");
    }
    IEnumerator HandlingTrip(){
        while(!Has("host-ready")||!Has("guest-ready"))yield return null;
        SeaTruckMotor cab=null;if(role=="host")yield return CreateTrain(t=>cab=t);
        while(!cab){cab=FindObjectsOfType<SeaTruckMotor>().FirstOrDefault(m=>m.truckSegment && m.truckSegment.isMainCab);yield return null;}
        while(Train(cab).Count!=3)yield return null;
        var rooms=Train(cab);
        File.WriteAllLines(Path.Combine(signals,role+"-factory-seats"),rooms.Select(r=>r.name+" benches="+r.GetComponentsInChildren<Bench>(true).Length+" space="+r.interiorBounds.position+" extents="+r.interiorBounds.extents).ToArray());
        Camera.onPreRender+=RecordCabView;
        var summary=new List<string>();var defects=new List<string>();handling=true;
        Bench tested=null;
        if(tryChair){
            float until=Time.realtimeSinceStartup+25;
            while(!tested && Time.realtimeSinceStartup<until){tested=rooms[2].GetComponentInChildren<Bench>();yield return null;}
            if(!tested || rooms[2].GetComponentsInChildren<Bench>(true).Length!=1)throw new Exception("Passenger chair missing or duplicated");
            var seat=tested.GetComponentInParent<CabinChair>();
            File.WriteAllText(Path.Combine(signals,role+"-chair-location"),"seat="+rooms[2].transform.InverseTransformPoint(seat.transform.position)+" target="+rooms[2].transform.InverseTransformPoint(tested.playerTarget.position)+" center="+rooms[2].interiorBounds.position+" half="+rooms[2].interiorBounds.extents);
        }
        try{
            if(tryChair){
                cab.truckSegment.EnterHatch(Player.main);
                yield return new WaitForSecondsRealtime(.6f);
                var room=rooms[2];
                Player.main.SetPosition(room.transform.TransformPoint(room.interiorBounds.position));
                yield return new WaitForSecondsRealtime(.5f);
                MainCameraControl.main.LookAt(tested.transform.position);
                Signal(role+"-chair-contender");
                while(!Has("host-chair-contender")||!Has("guest-chair-contender"))yield return null;
                tested.OnHandClick(Player.main.GetComponent<GUIHand>());
                yield return new WaitForSecondsRealtime(4);
                var person=AccessTools.Field(typeof(Bench),"currentPlayer");
                var mine=(Player)person.GetValue(tested)==Player.main;
                File.WriteAllText(Path.Combine(signals,role+"-chair-owner"),mine?"1":"0");
                while(!Has("host-chair-owner")||!Has("guest-chair-owner"))yield return null;
                int owners=int.Parse(File.ReadAllText(Path.Combine(signals,"host-chair-owner")))+int.Parse(File.ReadAllText(Path.Combine(signals,"guest-chair-owner")));
                if(owners!=1)throw new Exception("Passenger chair simultaneous owners: "+owners+" "+SeatDiagnostics(tested));
                if(mine)AccessTools.Method(typeof(Bench),"ExitSittingMode").Invoke(tested,new object[]{Player.main,false});
                yield return new WaitForSecondsRealtime(1.5f);
            }
            foreach(var driver in new[]{"host","guest"}){
                bool pilot=role==driver;
                if(Player.main.currentInterior as SeaTruckSegment!=cab.truckSegment){
                    Player.main.SetPosition(cab.transform.position+Vector3.up*2);cab.truckSegment.EnterHatch(Player.main);
                    yield return new WaitForSecondsRealtime(.8f);
                }
                if(pilot){
                    Player.main.SetPosition(cab.truckSegment.enterPosition.position);
                    yield return new WaitForSecondsRealtime(.8f);
                    Wheel(cab);float limit=Time.realtimeSinceStartup+9;
                    while(!cab.IsPiloted() && Time.realtimeSinceStartup<limit)yield return null;
                    if(!cab.IsPiloted())throw new Exception("Could not take helm "+driver+" player="+Player.main.transform.position+" cab="+cab.transform.position+" inside="+Player.main.IsInside()+" walkable="+cab.truckSegment.IsWalkable()+" mode="+Player.main.GetMode()+" busy="+cab.IsBusyAnimating()+" distance="+Vector3.Distance(cab.transform.position,Player.main.transform.position));
                }else{
                    var room=tryChair?rooms[2]:rooms[1];Player.main.SetPosition(room.transform.TransformPoint(room.interiorBounds.position));
                    if(tryChair){
                        yield return new WaitForSecondsRealtime(.5f);
                        MainCameraControl.main.LookAt(tested.transform.position);
                        tested.OnHandClick(Player.main.GetComponent<GUIHand>());
                        float until=Time.realtimeSinceStartup+6;
                        var occupant=AccessTools.Field(typeof(Bench),"currentPlayer");
                        while((Player)occupant.GetValue(tested)!=Player.main && Time.realtimeSinceStartup<until)yield return null;
                        if((Player)occupant.GetValue(tested)!=Player.main)throw new Exception("Passenger could not sit "+SeatDiagnostics(tested)+" mode="+Player.main.GetMode()+" side="+AccessTools.Method(typeof(Bench),"GetSide").Invoke(tested,new object[]{Player.main}));
                        Signal(role+"-sat-"+driver);
                    }
                    Physics.SyncTransforms();
                }
                yield return new WaitForSecondsRealtime(3);
                if(!Player.main.CanBreathe())throw new Exception(role+" has no cabin air, pilot="+pilot+" interior="+Player.main.currentInterior);
                float oxygen=Player.main.oxygenMgr.GetOxygenAvailable();
                yield return new WaitForSecondsRealtime(4);
                if(Player.main.oxygenMgr.GetOxygenAvailable()+.1f<oxygen)throw new Exception("Lost oxygen inside powered train "+role);
                Signal(role+"-breathing-"+driver);
                var lamps=cab.GetComponentInChildren<SeaTruckLights>(true);
                if(!lamps || !lamps.floodLight)throw new Exception("No native headlights");
                foreach(bool lightState in new[]{false,true}){
                    string marker=driver+"-headlights-"+lightState;
                    if(pilot)lamps.lightsActive=lightState;
                    yield return AwaitLoot(()=>lamps.lightsActive==lightState && lamps.floodLight.activeSelf==lightState,"actual headlights "+marker,18);
                    Signal(role+"-"+marker);
                    yield return AwaitLoot(()=>Has("host-"+marker) && Has("guest-"+marker),"both saw "+marker,30);
                }
                if(pilot)ScreenCapture.CaptureScreenshot(Path.Combine(signals,role+"-helm.png"));
                Signal(role+"-handling-ready-"+driver);
                while(!Has("host-handling-ready-"+driver)||!Has("guest-handling-ready-"+driver))yield return null;
                foreach(var phase in new[]{"right","left","flick"}){
                    var mark=driver+"-"+phase;
                    var metrics=new RunAngles{driverCab=pilot?cab:null};handlingMetrics=metrics;handlingRooms=rooms;
                    Signal(role+"-start-"+mark);float since=Time.realtimeSinceStartup;
                    int lastPulse=-1;
                    while(Time.realtimeSinceStartup-since<22){
                        float t=Time.realtimeSinceStartup-since;
                        var pulse=Mathf.FloorToInt(t/.17f);
                        var shake=pulse==lastPulse?Vector2.zero:new Vector2(pulse%2==0?720:-720,pulse%4<2?500:-500);lastPulse=pulse;
                        float sign=phase=="right"?1:-1;
                        float error=sign*178-metrics.totalYaw;
                        var rb=cab.GetComponent<Rigidbody>();
                        float yawRate=rb?Vector3.Dot(rb.angularVelocity,Vector3.up)*Mathf.Rad2Deg:0;
                        float command=Mathf.Clamp((5f*error-2.5f*yawRate)*Mathf.Min(Time.unscaledDeltaTime,.05f),-30,30);
                        handlingLook=phase=="flick"?shake:pilot?new Vector2(command,0):Vector2.zero;
                        metrics.Sample(cab,rooms,pilot);
                        if(pilot && ((phase=="flick" && t>=4) || (phase!="flick" && Mathf.Abs(error)<2 && Mathf.Abs(yawRate)<25)))break;
                        if(!pilot && Has(mark+"-input-end"))break;
                        yield return null;
                    }
                    handlingLook=Vector2.zero;if(pilot)Signal(mark+"-input-end");
                    float settle=Time.realtimeSinceStartup+1.5f;
                    while(Time.realtimeSinceStartup<settle){metrics.Sample(cab,rooms,pilot);yield return null;}
                    handlingMetrics=null;summary.Add(mark+" "+metrics);File.WriteAllLines(Path.Combine(signals,role+"-handling.txt"),summary.ToArray());
                    if(tryChair && !pilot && (Player)AccessTools.Field(typeof(Bench),"currentPlayer").GetValue(tested)!=Player.main)throw new Exception("Passenger lost chair "+mark);
                    if(pilot && metrics.renderCount>0 && (metrics.gripFrames!=metrics.renderCount ||
                        metrics.maxGripError>.015f || metrics.maxGripStep>.015f))
                        defects.Add("Driver lost steering grip: "+mark+" "+metrics);
                    if(phase!="flick" && (phase=="right"?metrics.totalYaw:-metrics.totalYaw)<165)defects.Add("Reversal too small: "+mark+" "+metrics);
                    if(phase=="flick" && metrics.cameraFrame<.5f)defects.Add("Camera input ignored: "+mark+" "+metrics);
                    if(metrics.eyeOutside>.15f || metrics.bodyOutside>.15f || metrics.nearOutside>.15f || metrics.renderEye>.15f || (record && metrics.renderCount==0))defects.Add("Camera or body crossed cabin bounds: "+mark+" "+metrics);
                    Signal(role+"-done-"+mark);
                    while(!Has("host-done-"+mark)||!Has("guest-done-"+mark))yield return null;
                }
                if(!pilot && tryChair){AccessTools.Method(typeof(Bench),"ExitSittingMode").Invoke(tested,new object[]{Player.main,false});yield return new WaitForSecondsRealtime(1);if(Player.main.GetMode()!=Player.Mode.Normal)throw new Exception("Passenger remained seated");}
                if(pilot){
                    AccessTools.Method(typeof(SeaTruckMotor),"StopPiloting").Invoke(cab,new object[]{false,false,false,false,false,null});
                    float released=Time.realtimeSinceStartup+12;
                    while((cab.IsPiloted() || cab.IsBusyAnimating() || Player.main.inSeatruckPilotingChair || Player.main.GetMode()!=Player.Mode.Normal) && Time.realtimeSinceStartup<released)yield return null;
                    if(cab.IsPiloted() || cab.IsBusyAnimating() || Player.main.inSeatruckPilotingChair || Player.main.GetMode()!=Player.Mode.Normal)
                        throw new Exception("Helm exit did not finish: mode="+Player.main.GetMode()+" busy="+cab.IsBusyAnimating()+" stillChair="+Player.main.inSeatruckPilotingChair);
                }
                Signal(role+"-handling-leave-"+driver);
                while(!Has("host-handling-leave-"+driver)||!Has("guest-handling-leave-"+driver))yield return null;
                yield return new WaitForSecondsRealtime(1);
            }
        }finally{Camera.onPreRender-=RecordCabView;handlingMetrics=null;handlingRooms=null;handling=false;handlingLook=Vector2.zero;}
        if(defects.Count>0)throw new Exception(string.Join("\n",defects.ToArray()));
        Signal(role+"-pass");
    }
}
