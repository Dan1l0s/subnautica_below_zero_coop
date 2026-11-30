using System;
using System.Globalization;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using HarmonyLib;
namespace BelowZeroDive
{
    // A new boarding attempt gets a new nonce. Motion from a previous driver
    // remains invalid even when the same person boards the same vehicle again.
    public sealed class Helm
    {
        public string Driver="",Nonce="";
        public double Until;
        public bool Claim(string diver,string nonce,double now,bool nativeOccupied){
            if(nativeOccupied)return false;
            if(now<Until && (Driver!=diver || Nonce!=nonce))return false;
            Driver=diver;Nonce=nonce;Until=now+3;return true;
        }
        public bool Owns(string diver,string nonce,double now){return Driver==diver && Nonce==nonce && now<Until;}
        public void Clear(){Driver="";Nonce="";Until=0;}
    }
    public sealed partial class Fleet : IDisposable
    {
        public static Fleet Active;
        readonly bool host;readonly DiveLink link;readonly MonoBehaviour runner;
        sealed class Craft{public string id;public Component c;public TechType tech;public readonly Helm helm=new Helm(); public bool freeze,oldKinematic,spawned; public StorageContainer[] bins;public float thrustSeconds,usedCharge;}
        readonly Dictionary<string,Craft> list=new Dictionary<string,Craft>();
        readonly HashSet<string> spawning=new HashSet<string>();
        readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        readonly SnapshotStream catalog=new SnapshotStream();
        string hostPilot="";
        string remoteAck=",0",asked="",nonce="",answer=".",world;
        byte[] catalogBytes={45};
        Component waiting,riding;Action enter;float nextScan,nextCouplingCheck,deadline,lastGrant;bool approved,closed,entered;
        float thrustSeconds,usedCharge;
        double Now {get{return clock.Elapsed.TotalSeconds;}}
        public Fleet(bool isHost,DiveLink l,MonoBehaviour r,string saveSlot){host=isHost;link=l;runner=r;slot=saveSlot;}
        static string F(float f){return f.ToString("R",CultureInfo.InvariantCulture);}
        static string Pose(Transform t){var p=t.position;var q=t.rotation;return string.Join(":",new[]{F(p.x),F(p.y),F(p.z),F(q.x),F(q.y),F(q.z),F(q.w)});}
        static bool ReadPose(string text,out Vector3 p,out Quaternion q){
            p=Vector3.zero;q=Quaternion.identity;var f=text.Split(':');if(f.Length!=7)return false;
            var v=new float[7];for(int i=0;i<7;i++)if(!float.TryParse(f[i],NumberStyles.Float,CultureInfo.InvariantCulture,out v[i])||!(Math.Abs(v[i])<(i<3?100000:1.01)))return false;
            float norm=v[3]*v[3]+v[4]*v[4]+v[5]*v[5]+v[6]*v[6];if(norm<.96f||norm>1.04f)return false;
            p=new Vector3(v[0],v[1],v[2]);q=new Quaternion(v[3],v[4],v[5],v[6]);return true;
        }
        static bool Occupied(Component c){var truck=c as SeaTruckMotor;if(truck)return truck.IsPiloted();var bike=c as Hoverbike;if(bike)return bike.GetPilotingCraft();return c is Exosuit && Player.main!=null && Player.main.GetVehicle()==c;}
        static bool Docked(Component c){var truck=c as SeaTruckMotor;if(truck)return truck.truckSegment && truck.truckSegment.isDocked;var bike=c as Hoverbike;if(bike)return (bool)AccessTools.Property(typeof(Hoverbike),"isDockedToPad").GetValue(bike,null);return ((Exosuit)c).docked;}
        static void Freeze(Craft v,bool freeze){
            if(!v.c||v.freeze==freeze)return;var rb=v.c.GetComponentInParent<Rigidbody>();if(!rb)return;
            if(freeze){v.oldKinematic=rb.isKinematic;rb.isKinematic=true;}else rb.isKinematic=v.oldKinematic;v.freeze=freeze;
        }
        static Component Get(GameObject obj,TechType type){
            if(type==TechType.SeaTruck)return obj.GetComponentInChildren<SeaTruckMotor>(true);
            if(type==TechType.Exosuit)return obj.GetComponentInChildren<Exosuit>(true);
            if(IsModule(type))return obj.GetComponentInChildren<SeaTruckSegment>(true);
            return obj.GetComponentInChildren<Hoverbike>(true);
        }
        void Register(Component c,TechType tech){
            var uid=c.GetComponentInParent<PrefabIdentifier>();if(!uid||string.IsNullOrEmpty(uid.Id))return;
            string key=CargoStore.Id(uid.Id);Craft existing;
            if(!list.TryGetValue(key,out existing)||existing.c!=c){
                var craft=new Craft{id=key,c=c,tech=tech};list[key]=craft;BindHull(craft);
            }else if(wrecks.Contains(key))DiscardWreck(key);
        }
        static bool IsModule(TechType tech){
            return tech==TechType.SeaTruckStorageModule || tech==TechType.SeaTruckSleeperModule ||
                tech==TechType.SeaTruckFabricatorModule || tech==TechType.SeaTruckAquariumModule ||
                tech==TechType.SeaTruckDockingModule || tech==TechType.SeaTruckTeleportationModule;
        }
        static string SegmentKey(SeaTruckSegment segment){
            var id=segment.GetComponent<PrefabIdentifier>();return id?CargoStore.Id(id.Id):"";
        }
        static readonly Func<SeaTruckMotor,bool> StockPower=(Func<SeaTruckMotor,bool>)Delegate.CreateDelegate(typeof(Func<SeaTruckMotor,bool>),AccessTools.Method(typeof(SeaTruckMotor),"IsPowered"));
        string Row(Craft craft){
            var trailer=craft.c as SeaTruckSegment;
            var row=craft.id+","+craft.tech+","+Pose(craft.c.transform);
            var cab=craft.c as SeaTruckMotor;
            if(cab){var lamps=cab.GetComponentInChildren<SeaTruckLights>(true);
                return row+","+(StockPower(cab)?"1":"0")+","+(lamps && lamps.lightsActive?"1":"0");}
            var suit=craft.c as Exosuit;
            if(suit && suit.storageContainer && suit.storageContainer.storageRoot)return row+","+CargoStore.Id(suit.storageContainer.storageRoot.Id);
            if(!trailer)return row;
            var front=trailer.frontConnection.GetConnection();
            if(craft.bins==null)craft.bins=trailer.GetComponentsInChildren<StorageContainer>(true);
            var ids=craft.bins.Select(bin=>bin && bin.storageRoot && !string.IsNullOrEmpty(bin.storageRoot.Id)?CargoStore.Id(bin.storageRoot.Id):"-");
            string dock="";
            if(craft.tech==TechType.SeaTruckDockingModule){
                var bay=trailer.GetComponentInChildren<SeaTruckDockingBay>(true);
                var target=bay?(Dockable)dockedObject.GetValue(bay):null;
                var uid=target?target.GetComponentInParent<PrefabIdentifier>():null;
                dock=","+(uid?CargoStore.Id(uid.Id):"-");
            }
            return row+","+(front?SegmentKey(front.truckSegment):"-")+","+string.Join(":",ids.ToArray())+dock;
        }
        void Scan(){
            OpenHulls();
            foreach(var expired in hullIds.Keys.Where(h=>!h).ToArray())hullIds.Remove(expired);
            foreach(var c in UnityEngine.Object.FindObjectsOfType<SeaTruckMotor>())if(c.truckSegment && c.truckSegment.isMainCab)Register(c,TechType.SeaTruck);
            foreach(var segment in UnityEngine.Object.FindObjectsOfType<SeaTruckSegment>()){
                var tech=CraftData.GetTechType(segment.gameObject);if(!segment.isMainCab && IsModule(tech))Register(segment,tech);
            }
            foreach(var c in UnityEngine.Object.FindObjectsOfType<Hoverbike>())Register(c,TechType.Hoverbike);
            foreach(var c in UnityEngine.Object.FindObjectsOfType<Exosuit>())Register(c,TechType.Exosuit);
            foreach(var k in list.Where(pair=>!pair.Value.c).Select(pair=>pair.Key).ToArray())list.Remove(k);
            RefreshFittings();
            catalogBytes=System.Text.Encoding.ASCII.GetBytes("-"+string.Join(";",list.Values.Select(v=>Row(v)+HullRow(v)+ModulePower(v)).Concat(wrecks.Select(id=>"!"+id)).ToArray()));
        }
        readonly Dictionary<string,string> couplings=new Dictionary<string,string>();
        readonly Dictionary<string,bool> remotePower=new Dictionary<string,bool>();
        public bool PowerFor(SeaTruckMotor motor,ref bool powered){
            if(host)return true;
            var cab=list.Values.FirstOrDefault(craft=>craft.c==motor);
            if(cab==null || !remotePower.TryGetValue(cab.id,out powered))return true;
            return false;
        }
        readonly Dictionary<string,Transform> cargoDoors=new Dictionary<string,Transform>();
        internal string CargoKey(StorageContainer bin){return cargoDoors.FirstOrDefault(p=>p.Value==bin.transform).Key;}
        public Vector3 BoxPosition(string id,Vector3 fallback){
            Transform door;return cargoDoors.TryGetValue(id,out door) && door?door.position:fallback;
        }
        readonly Dictionary<string,string[]> binIds=new Dictionary<string,string[]>();
        void BindBins(string id,Craft craft){
            string[] ids;
            if(!binIds.TryGetValue(id,out ids))return;
            if(craft.bins==null)craft.bins=craft.c is Exosuit?new[]{((Exosuit)craft.c).storageContainer}:craft.c.GetComponentsInChildren<StorageContainer>(true);
            if(craft.bins.Length!=ids.Length)return;
            for(int i=0;i<ids.Length;i++)if(CargoStore.Identifier(ids[i]) && craft.bins[i])cargoDoors[ids[i]]=craft.bins[i].transform;
        }
        readonly HashSet<string> catalogIds=new HashSet<string>();
        readonly HashSet<string> removedModules=new HashSet<string>();
        void RemoveModule(string id){
            Craft craft;if(!list.TryGetValue(id,out craft))return;
            var module=craft.c as SeaTruckSegment;
            if(module){
                if(module.rearConnection && module.rearConnection.occupied)module.rearConnection.Disconnect();
                if(module.frontConnection && module.frontConnection.occupied)module.frontConnection.Disconnect();
                if(craft.spawned)UnityEngine.Object.Destroy(module.gameObject);
            }
            string[] ids;if(binIds.TryGetValue(id,out ids)){foreach(var bin in ids)cargoDoors.Remove(bin);binIds.Remove(id);}
            list.Remove(id);
        }
        readonly Dictionary<string,string> dockedSuits=new Dictionary<string,string>();
        static readonly System.Reflection.FieldInfo dockedObject=AccessTools.Field(typeof(SeaTruckDockingBay),"dockedObject");
        static readonly Action<SeaTruckDockingBay,Dockable> AttachSuit=(Action<SeaTruckDockingBay,Dockable>)Delegate.CreateDelegate(
            typeof(Action<SeaTruckDockingBay,Dockable>),AccessTools.Method(typeof(SeaTruckDockingBay),"Dock"));
        bool applyingDock;
        string dockRequest=".",dockReply=".";
        internal bool DockInput(SeaTruckDockingBay bay,Dockable target,bool release){
            if(host || applyingDock)return true;
            var module=list.Values.FirstOrDefault(v=>v.c==bay.truckSegment);
            if(module==null)return true;
            var suit=target?target.GetComponentInChildren<Exosuit>():null;
            var vehicle=list.Values.FirstOrDefault(v=>v.c && v.c==suit);
            if(link.Visible && dockRequest=="." && vehicle!=null && (release || riding==suit))
                dockRequest=Guid.NewGuid().ToString("N")+","+module.id+","+vehicle.id+","+(release?"out":"in");
            return false;
        }
        internal bool EjectInput(SeaTruckDockingBay bay){return DockInput(bay,(Dockable)dockedObject.GetValue(bay),true);}
        void DockCommand(string packet){
            var f=packet.Split(',');Craft module,vehicle;
            if(f.Length!=4 || !CargoStore.Identifier(f[0]) || f[0]==dockReply)return;
            dockReply=f[0];
            if(!list.TryGetValue(f[1],out module)||module.tech!=TechType.SeaTruckDockingModule||!module.c||
                !list.TryGetValue(f[2],out vehicle)||vehicle.tech!=TechType.Exosuit||!vehicle.c)return;
            var bay=module.c.GetComponentInChildren<SeaTruckDockingBay>(true);var suit=vehicle.c.GetComponent<Dockable>();
            if(!bay||!suit)return;
            var pos=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            if((pos-bay.dockingPosition.position).sqrMagnitude>144)return;
            var previous=(Dockable)dockedObject.GetValue(bay);
            if(f[3]=="out" && previous==suit)((IDockingBay)bay).EjectDocked();
            if(f[3]=="in" && !previous && !suit.isDocked && vehicle.helm.Owns(link.PeerProfile,vehicle.helm.Nonce,Now) &&
                (suit.transform.position-bay.dockingPosition.position).sqrMagnitude<100){
                Freeze(vehicle,false);AttachSuit(bay,suit);vehicle.helm.Clear();
            }
        }
        void ApplyDocks(){
            foreach(var pair in dockedSuits){
                Craft module,suit;
                if(!list.TryGetValue(pair.Key,out module)||!module.c)continue;
                var bay=module.c.GetComponentInChildren<SeaTruckDockingBay>(true);
                if(!bay)continue;
                var previous=(Dockable)dockedObject.GetValue(bay);
                Dockable target=null;
                if(pair.Value!="-"){
                    if(!list.TryGetValue(pair.Value,out suit)||!suit.c||suit.tech!=TechType.Exosuit)continue;
                    target=suit.c.GetComponent<Dockable>();if(!target)continue;
                }
                if(target==previous)continue;
                applyingDock=true;
                try{
                    if(previous)((IDockingBay)bay).EjectDocked();
                    if(target && !target.isDocked)AttachSuit(bay,target);
                }finally{applyingDock=false;}
            }
        }
        void ConnectModules(){
            if(!LargeWorldStreamer.main || !LargeWorldStreamer.main.IsReady() || !LargeWorldStreamer.main.globalRoot || LargeWorldStreamer.main.cellManager==null || SaveLoadManager.main==null || SaveLoadManager.main.isLoading)return;
            foreach(var id in removedModules)RemoveModule(id);
            removedModules.Clear();
            ApplyDocks();
            foreach(var pair in couplings){
                Craft part,lead;
                if(!list.TryGetValue(pair.Key,out part))continue;
                var module=part.c as SeaTruckSegment;if(!module)continue;
                var front=module.frontConnection;
                if(pair.Value=="-"){if(front.GetConnection())front.Disconnect();continue;}
                if(!list.TryGetValue(pair.Value,out lead)||!lead.c)continue;
                var motor=lead.c as SeaTruckMotor;
                var previous=motor?motor.truckSegment:lead.c as SeaTruckSegment;
                if(!previous || previous==module || previous.transform.IsChildOf(module.transform))continue;
                var rear=previous.rearConnection;
                if(front.GetConnection()==rear)continue;
                if(front.GetConnection())front.Disconnect();
                if(rear.GetConnection())rear.Disconnect();
                front.SetConnectedTo(rear);
            }
        }
        readonly List<SeaTruckSegment> passengerRooms=new List<SeaTruckSegment>();
        float outsideSince=-1;
        static void LeaveTrain(SeaTruckSegment head,Player player){
            head.Exit(player.transform.position,false,false,null,player);
            if(player.currentInterior is SeaTruckSegment)player.ExitCurrentInterior();
            player.playerController.SetEnabled(true);
        }
        static bool Inside(SeaTruckSegment segment,Vector3 point){
            return OrientedBounds.Contains(segment.interiorBounds,segment.transform.InverseTransformPoint(point));
        }
        internal bool CabinAir(SeaTruckSegment segment,ref bool powered){
            if(host || !segment || !link.Visible)return true;
            var head=SeaTruckSegment.GetHead(segment);
            return !head || !head.motor || PowerFor(head.motor,ref powered);
        }
        internal bool PilotAir(Player player,ref bool powered){
            var motor=riding as SeaTruckMotor;
            return !motor || !player.inSeatruckPilotingChair || player.GetMode()!=Player.Mode.LockedPiloting ||
                CabinAir(motor.truckSegment,ref powered);
        }
        float nextInteriorCheck;
        internal void LeavingCabin(){nextInteriorCheck=Time.realtimeSinceStartup+2f;}
        void CheckWater(){
            var player=Player.main;
            var interior=player?player.currentInterior as SeaTruckSegment:null;
            if(!player || player.GetMode()!=Player.Mode.Normal || player.cinematicModeActive){outsideSince=-1;return;}
            if(!interior){
                outsideSince=-1;
                if(host || !link.Visible || player.currentInterior!=null || Time.realtimeSinceStartup<nextInteriorCheck)return;
                nextInteriorCheck=Time.realtimeSinceStartup+.25f;
                foreach(var craft in list.Values){
                    if(!craft.c || (craft.c.transform.position-player.transform.position).sqrMagnitude>100)continue;
                    var motor=craft.c as SeaTruckMotor;
                    var room=motor?motor.truckSegment:craft.c as SeaTruckSegment;
                    if(room && room.IsWalkable() && Inside(room,player.transform.position)){
                        var position=player.transform.position;var rotation=player.transform.rotation;
                        room.Enter(player);PlacePassenger(player,position,rotation);break;
                    }
                }
                return;
            }
            var head=SeaTruckSegment.GetHead(interior);
            var chain=passengerRooms;head.GetTruckChain(chain);
            Vector3 point=player.transform.position;
            foreach(var room in chain)if(room && Inside(room,point)){outsideSince=-1;return;}
            if(outsideSince<0){outsideSince=Time.realtimeSinceStartup;return;}
            if(Time.realtimeSinceStartup-outsideSince<.35f)return;
            if(braced!=null)ReleasePassenger();
            LeaveTrain(head,player);
            outsideSince=-1;
        }
        public void Update(string currentWorld){
            if(string.IsNullOrEmpty(currentWorld))return;world=currentWorld;
            AlignPilot();AdvanceCabMotion();
            if(host && !LargeWorldStreamer.main)return;
            if(!host && Time.realtimeSinceStartup>=nextFittings){nextFittings=Time.realtimeSinceStartup+.4f;RefreshFittings();}
            if(!host && Time.realtimeSinceStartup>=nextCouplingCheck){ConnectModules();nextCouplingCheck=Time.realtimeSinceStartup+.1f;}
            if(braced!=null && (!passenger || !braced.c || !link.Visible || !(passenger.currentInterior is SeaTruckSegment) ||
                passenger.GetMode()!=Player.Mode.Normal || passenger.cinematicModeActive || !RemotelyDriven(braced)))ReleasePassenger();
            ChairsTick();RecoverAndRecord();
            CheckWater();
            if(host){
                foreach(var v in list.Values)if(v.helm.Driver!="" && (!link.Visible||!link.RemoteAlive||v.helm.Driver!=link.PeerProfile||Now>=v.helm.Until)){v.helm.Clear();Freeze(v,false);}
                if(Time.realtimeSinceStartup>=nextScan){nextScan=Time.realtimeSinceStartup+1;Scan();}
            }else{
                if(waiting && (Time.realtimeSinceStartup>deadline||!link.Visible))Reset(false);
                if(riding && (!link.Visible||Time.realtimeSinceStartup-lastGrant>1.4f))Reset(true);
                if(riding && Occupied(riding))entered=true;
                if(riding && !Occupied(riding) && (entered||Time.realtimeSinceStartup>deadline))Reset(false);
            }
        }
        void Reset(bool eject){
            var old=riding;thrustSeconds=0;usedCharge=0;waiting=null;riding=null;asked="";nonce="";enter=null;entered=false;
            if(old && eject && Occupied(old)){
                var bike=old as Hoverbike;var truck=old as SeaTruckMotor;
                if(bike)bike.ExitVehicle();
                else if(truck){
                    AccessTools.Method(typeof(SeaTruckMotor),"StopPiloting").Invoke(truck,new object[]{false,true,false,true,false,null});
                    var room=truck.truckSegment;
                    if(!closed && room && room.IsWalkable() && Player.main){
                        var player=Player.main;
                        if((player.currentInterior as SeaTruckSegment)!=room){player.ExitCurrentInterior();room.Enter(player);}
                        player.playerController.SetEnabled(true);
                        PlacePassenger(player,room.enterPosition.position,room.enterPosition.rotation);
                        var cab=list.Values.FirstOrDefault(v=>v.c==truck);
                        if(cab!=null && recoveryPath!=null){
                            pendingSeat=Berth(cab.id,cab.id,room,player);
                            try{ReplaceRecord(System.IO.Path.Combine(recoveryPath,"berth"),pendingSeat);lastSeat=pendingSeat;}
                            catch(System.IO.IOException e){Debug.LogWarning("Dive Link berth: "+e.Message);}
                        }
                    }
                }else if(Player.main)Player.main.ExitLockedMode(false,true,null);
            }
            foreach(var v in list.Values)if(v.c==old&&!host)Freeze(v,true);
        }
        internal void MeterThrottle(SeaTruckMotor motor,GameObject pilotInput){
            if(host || riding!=motor || !motor.IsPiloted() || motor.IsBusyAnimating() ||
                motor.transform.position.y>=Ocean.GetOceanLevel() || !motor.useRigidbody || !AvatarInputHandler.main)return;
            bool powered=false;
            if(!remotePower.TryGetValue(asked,out powered) || !powered)return;
            if(!AvatarInputHandler.main.IsEnabled() && (!pilotInput || !pilotInput.activeInHierarchy))return;
            if(GameInput.GetMoveDirection()!=Vector3.zero)thrustSeconds+=Time.fixedDeltaTime;
        }
        public bool Board(Component c,Action run){
            if(approved)return true;
            var v=list.Values.FirstOrDefault(a=>a.c==c);
            if(host)return v==null||!v.helm.Owns(v.helm.Driver,v.helm.Nonce,Now);
            if(v==null || !link.Visible || waiting || riding)return false;
            waiting=c;asked=v.id;nonce=Guid.NewGuid().ToString("N");enter=run;deadline=Time.realtimeSinceStartup+2.5f;return false;
        }
        IEnumerator Spawn(string id,TechType tech,Vector3 p,Quaternion q,string session){
            try{
                var task=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return task;
                if(closed||world!=session||!catalogIds.Contains(id)||task.GetResult()==null)yield break;
                while(!closed && world==session && (WaitScreen.IsWaiting || !LargeWorldStreamer.main ||
                    !LargeWorldStreamer.main.IsReady() || !SaveLoadManager.main || SaveLoadManager.main.isLoading))yield return null;
                if(closed || world!=session || !catalogIds.Contains(id))yield break;
                string uid=ReplicaUid(id,session);
                UniqueIdentifier old;GameObject obj;
                if(UniqueIdentifier.TryGetIdentifier(uid,out old)&&old)obj=old.gameObject;
                else{obj=UnityEngine.Object.Instantiate(task.GetResult(),p,q);var ident=obj.GetComponent<UniqueIdentifier>();if(!ident){UnityEngine.Object.Destroy(obj);yield break;}ident.Id=uid;}
                var c=Get(obj,tech);if(!c)yield break;
                list[id]=new Craft{id=id,c=c,tech=tech,spawned=true};Freeze(list[id],true);ApplyHull(list[id]);BindBins(id,list[id]);
            }finally{spawning.Remove(id);}
        }
        public bool SharedCab(SeaTruckSegment segment){
            return link.Visible && segment && segment.isMainCab && list.Values.Any(v=>v.c==segment.motor);
        }
        bool RemotelyDriven(Craft craft){return host?craft.helm.Until>Now:hostPilot==craft.id;}
        Craft braced;
        Vector3 standingPoint;
        SeaTruckSegment standingRoom;
        float lastTurn;
        Player passenger;
        void ReleasePassenger(){
            braced=null;passenger=null;standingRoom=null;
        }
        public bool IsBraced(GroundMotor motor){return braced!=null && passenger && passenger.groundMotor==motor;}
        static void PlacePassenger(Player player,Vector3 position,Quaternion rotation){
            var body=player.rigidBody;
            if(body && body.isKinematic && body.transform==player.transform){
                body.position=position;body.rotation=rotation;
            }
            player.SetPosition(position,rotation);
            var controller=player.GetComponent<CharacterController>();
            if(controller && controller.enabled)controller.Move(Vector3.zero);
            Physics.SyncTransforms();
        }
        // Seated torso relative to the midpoint of the two steering grips on the main cab.
        static readonly Vector3 torsoFromGrips=new Vector3(0,.10f,-.32f);
        SeaTruckMotor pilotSeat;
        float pilotEndedAt=-1;
        Animator activeCabAnimator;
        AnimatorCullingMode oldCabCulling;
        void ReleaseCabAnimator(){
            if(activeCabAnimator)activeCabAnimator.cullingMode=oldCabCulling;
            activeCabAnimator=null;
        }
        Rigidbody mutedPilotBody;
        CharacterController mutedPilotController;
        void RestorePilotCollisions(){
            if(mutedPilotBody)mutedPilotBody.detectCollisions=true;
            if(mutedPilotController)mutedPilotController.enabled=true;
            mutedPilotBody=null;mutedPilotController=null;
        }
        internal void AttachPilot(SeaTruckMotor cab){
            if(cab && cab.truckSegment && cab.truckSegment.isMainCab){
                pilotSeat=cab;pilotEndedAt=-1;
                if(cab.animator && activeCabAnimator!=cab.animator){
                    ReleaseCabAnimator();activeCabAnimator=cab.animator;oldCabCulling=cab.animator.cullingMode;
                    cab.animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;
                }
                if(cab==riding)AccessTools.Method(typeof(SeaTruckSegment),"UpdateKinematicState").Invoke(cab.truckSegment,null);
            }
        }
        RootMotion.FinalIK.FullBodyBipedIK pilotIK;
        internal void AlignPilot(bool rendering=false){
            var player=Player.main;
            if(!player || (pilotSeat && !pilotSeat.IsPiloted()) || !player.inSeatruckPilotingChair || player.GetMode()!=Player.Mode.LockedPiloting){
                if(mutedPilotBody || mutedPilotController)RestorePilotCollisions();
                if(pilotSeat && !pilotSeat.IsPiloted() && activeCabAnimator){
                    var animation=pilotSeat.seatruckanimation;
                    if(animation && animation.currentAnimation==SeaTruckAnimation.Animation.EndPilot){
                        if(pilotEndedAt<0)pilotEndedAt=Time.realtimeSinceStartup;
                        if(Time.realtimeSinceStartup-pilotEndedAt>6 && player && player.IsAlive()){
                            var transition=(PlayerCinematicController)AccessTools.Method(typeof(SeaTruckAnimation),"GetController").Invoke(animation,new object[]{animation.currentAnimation});
                            if(transition && transition.cinematicModeActive)AccessTools.Method(typeof(PlayerCinematicController),"EndCinematicMode").Invoke(transition,new object[]{true});
                            if(animation.currentAnimation==SeaTruckAnimation.Animation.EndPilot)animation.OnPlayerCinematicModeEnd();
                            if(!player.cinematicModeActive && (player.currentInterior as SeaTruckSegment)==pilotSeat.truckSegment){
                                if(player.GetMode()==Player.Mode.LockedPiloting)player.ExitLockedMode(false,false,null);
                                if(player.GetMode()==Player.Mode.Normal){
                                    player.inSeatruckPilotingChair=false;
                                    MainCameraControl.main.cinematicMode=false;
                                    player.playerController.SetEnabled(true);
                                }
                            }
                        }
                    }else if(!pilotSeat.IsBusyAnimating())ReleaseCabAnimator();
                }
                return;
            }
            if(player.cinematicModeActive)return;
            if(!pilotSeat || !pilotSeat.IsPiloted()){
                pilotSeat=player.GetComponentInParent<SeaTruckMotor>();
                if(!pilotSeat){
                    foreach(var craft in list.Values){
                        var cab=craft.c as SeaTruckMotor;
                        if(cab && cab.IsPiloted()){pilotSeat=cab;break;}
                    }
                }
            }
            if(!pilotSeat || !pilotSeat.IsPiloted())return;
            var seat=pilotSeat.pilotPosition;
            if(player.transform.parent!=seat)player.transform.SetParent(seat,true);
            if(Inventory.main && Inventory.main.GetHeldTool())Inventory.main.quickSlots.DeselectImmediate();
            var body=player.rigidBody;
            if(body && body.isKinematic && body.detectCollisions){
                mutedPilotBody=body;body.detectCollisions=false;
            }
            var controller=player.GetComponent<CharacterController>();
            if(controller && controller.enabled){
                mutedPilotController=controller;controller.enabled=false;
            }
            var cabFrame=pilotSeat.transform;
            var gripCenter=(pilotSeat.leftHandTarget.position+pilotSeat.rightHandTarget.position)*.5f;
            var torso=gripCenter+cabFrame.TransformVector(torsoFromGrips);
            player.transform.SetPositionAndRotation(torso,cabFrame.rotation);
            // Physics and cab animation can move the grips after the native arm solve.
            // Resolve the same effectors against their final transforms for the rendered frame.
            if(rendering && !pilotSeat.truckSegment.underCreatureAttack){
                if(!pilotIK)pilotIK=player.GetComponentInChildren<RootMotion.FinalIK.FullBodyBipedIK>();
                if(pilotIK && pilotIK.isActiveAndEnabled && pilotIK.solver.initiated &&
                    pilotIK.solver.leftHandEffector.target==pilotSeat.leftHandTarget &&
                    pilotIK.solver.rightHandEffector.target==pilotSeat.rightHandTarget)pilotIK.solver.Update();
            }
        }
        public void FollowFloor(){
            AlignPilot();
            if(braced==null || !passenger || !standingRoom)return;
            var target=standingRoom.transform.TransformPoint(standingPoint);
            if(Vector3.Distance(passenger.transform.position,target)>1.5f){ReleasePassenger();return;}
            PlacePassenger(passenger,target,passenger.transform.rotation);
        }
        Craft movingCab;
        Vector3 motionStart,motionTarget;
        Quaternion turnStart,turnTarget;
        float motionAt,motionDuration;
        void ReceiveMotion(Craft craft,Vector3 position,Quaternion rotation){
            if(!(craft.c is SeaTruckMotor) && !(craft.c is Exosuit)){MoveCraft(craft,position,rotation);return;}
            float now=Time.realtimeSinceStartup;
            motionDuration=movingCab==craft?Mathf.Clamp(now-motionAt,.04f,.18f):.1f;
            motionAt=now;movingCab=craft;
            motionStart=craft.c.transform.position;turnStart=craft.c.transform.rotation;
            motionTarget=position;turnTarget=rotation;
        }
        void AdvanceCabMotion(){
            if(movingCab==null)return;
            if(!movingCab.c || !RemotelyDriven(movingCab) || Occupied(movingCab.c)){movingCab=null;return;}
            float t=Mathf.Clamp01((Time.realtimeSinceStartup-motionAt)/motionDuration);
            MoveCraft(movingCab,Vector3.Lerp(motionStart,motionTarget,t),Quaternion.Slerp(turnStart,turnTarget,t));
            if(t>=1)movingCab=null;
        }
        void MoveCraft(Craft craft,Vector3 position,Quaternion rotation){
            var frame=craft.c.transform;
            var diver=Player.main;
            var segment=diver?diver.currentInterior as SeaTruckSegment:null;
            bool passenger=segment && craft.c is SeaTruckMotor && SeaTruckSegment.GetHead(segment).motor==craft.c && !Occupied(craft.c);
            var offset=passenger?frame.InverseTransformPoint(diver.transform.position):Vector3.zero;
            var facing=passenger?Quaternion.Inverse(frame.rotation)*diver.transform.rotation:Quaternion.identity;
            if(braced==craft && (!passenger || !standingRoom || Vector3.Distance(diver.transform.position,standingRoom.transform.TransformPoint(standingPoint))>1.5f))ReleasePassenger();
            if(passenger){
                float tilt=Vector3.Angle(rotation*Vector3.up,Vector3.up);
                bool turning=Quaternion.Angle(frame.rotation,rotation)>.15f;
                if(turning)lastTurn=Time.realtimeSinceStartup;
                bool hold=tilt>20f || ((turning||Time.realtimeSinceStartup-lastTurn<.25f) && GameInput.GetMoveDirection().sqrMagnitude<.01f);
                if(braced==craft && !hold)ReleasePassenger();
                if(braced==null && RemotelyDriven(craft) && hold && diver.playerController.enabled && !diver.cinematicModeActive){
                    var rooms=passengerRooms;SeaTruckSegment.GetHead(segment).GetTruckChain(rooms);
                    foreach(var room in rooms){
                        if(!Inside(room,diver.transform.position))continue;
                        braced=craft;this.passenger=diver;standingRoom=room;standingPoint=room.transform.InverseTransformPoint(diver.transform.position);
                        break;
                    }
                }
                if(braced==craft)offset=frame.InverseTransformPoint(standingRoom.transform.TransformPoint(standingPoint));
            }
            var vehicleBody=craft.c.GetComponent<Rigidbody>();
            if(vehicleBody && vehicleBody.isKinematic){
                vehicleBody.position=position;vehicleBody.rotation=rotation;
            }
            frame.SetPositionAndRotation(position,rotation);
            if(!passenger)return;
            if(!diver.transform.IsChildOf(frame))
                PlacePassenger(diver,frame.TransformPoint(offset),rotation*facing);
            if(braced==craft)FollowFloor();
            Physics.SyncTransforms();
            var floor=diver.groundMotor.movingPlatform;
            if(floor.activePlatform && floor.activePlatform.IsChildOf(frame)){
                floor.lastMatrix=floor.activePlatform.localToWorldMatrix;
                floor.activeGlobalPoint=floor.activePlatform.TransformPoint(floor.activeLocalPoint);
                floor.activeGlobalRotation=floor.activePlatform.rotation*floor.activeLocalRotation;
                floor.platformVelocity=Vector3.zero;
            }
        }
        void ApplyCatalog(byte[] bytes){
            if(world==null)return;
            var text=System.Text.Encoding.ASCII.GetString(bytes);if(text.Length<1||text[0]!='-')return;
            catalogIds.Clear();
            foreach(var row in text.Substring(1).Split(';')){
                if(row.Length==33 && row[0]=='!' && CargoStore.Identifier(row.Substring(1))){string id=row.Substring(1);wrecks.Add(id);DiscardWreck(id);continue;}
                var values=row.Split('/');var f=values[0].Split(',');Vector3 p;Quaternion q;TechType tech;
                if((f.Length!=3&&f.Length!=4&&f.Length!=5&&f.Length!=6)||!CargoStore.Identifier(f[0])||!Enum.TryParse(f[1],out tech)||(tech!=TechType.SeaTruck&&tech!=TechType.Hoverbike&&tech!=TechType.Exosuit&&!IsModule(tech))||!ReadPose(f[2],out p,out q))continue;
                if(tech==TechType.SeaTruck && f.Length>=4)remotePower[f[0]]=f[3]=="1";
                if(IsModule(tech)){if((f.Length!=5 && !(f.Length==6 && tech==TechType.SeaTruckDockingModule)) || (f[3]!="-"&&!CargoStore.Identifier(f[3])))continue;couplings[f[0]]=f[3];binIds[f[0]]=f[4].Length==0?new string[0]:f[4].Split(':');}
                if(tech==TechType.SeaTruckDockingModule && f.Length==6 && (f[5]=="-"||CargoStore.Identifier(f[5])))dockedSuits[f[0]]=f[5];
                if(tech==TechType.Exosuit && f.Length==4 && CargoStore.Identifier(f[3]))binIds[f[0]]=new[]{f[3]};
                catalogIds.Add(f[0]);removedModules.Remove(f[0]);
                if(values.Length>=2)ReadHull(f[0],values[1]);
                Craft v;if(list.TryGetValue(f[0],out v)&&v.c){if(tech==TechType.SeaTruck && f.Length>=5){
                        var lamps=v.c.GetComponentInChildren<SeaTruckLights>(true);
                        if(lamps && lamps.powerRelay)cabRelays[lamps.powerRelay]=v.id;
                        if(v.c!=riding)SetCabLights(v.c,f[4]);
                    }
                    if(IsModule(tech))ReadModulePower(v,values);
                    ApplyHull(v);BindBins(f[0],v);if(v.c!=riding && v.id!=hostPilot && !(tech==TechType.Exosuit && v.c.GetComponent<Dockable>() && v.c.GetComponent<Dockable>().isDocked) && (!IsModule(tech)||f[3]=="-"))MoveCraft(v,p,q);}
                else if(spawning.Add(f[0]))runner.StartCoroutine(Spawn(f[0],tech,p,q,world));
            }
            foreach(var id in couplings.Keys.Where(key=>!catalogIds.Contains(key)).ToArray()){
                couplings.Remove(id);dockedSuits.Remove(id);removedModules.Add(id);
            }
        }
        public string Out(){
            if(world==null)return ".";
            if(host){
                if(nextScan==0)return ".";
                var pilot=list.Values.FirstOrDefault(v=>v.c && !IsModule(v.tech) && Occupied(v.c));
                string motion=pilot==null?".":pilot.id+","+Pose(pilot.c.transform)+SuitAnimation(pilot.c);
                return catalog.Serve(remoteAck,()=>catalogBytes)+"~"+answer+"~"+motion+"~"+dockReply+"~"+hullAck+"~"+chairAck;
            }
            return catalog.Request+"~"+asked+"~"+nonce+"~"+(riding?Pose(riding.transform)+SuitAnimation(riding):".")+"~"+F(thrustSeconds)+"~"+dockRequest+"~"+hullRequest+"~"+ChairRequest+"~"+CabLightSetting(riding)+"~"+F(usedCharge);
        }
        public void In(string data){
            if(world==null||data==".")return;var f=data.Split('~');
            if(host && f.Length>=4 && f.Length<=10){
                if(f.Length>=8)AcceptChair(f[7]);
                if(f.Length>=7)AcceptHullChange(f[6]);
                if(f.Length>=6)DockCommand(f[5]);
                remoteAck=f[0];answer=".";Craft v;
                if(!link.RemoteAlive)return;
                if(f[1]=="" && f[2]==""){
                    foreach(var craft in list.Values)if(craft.helm.Driver==link.PeerProfile){craft.helm.Clear();Freeze(craft,false);}
                    return;
                }
                if(!CargoStore.Identifier(f[2])||!list.TryGetValue(f[1],out v)||!v.c||IsModule(v.tech))return;
                var player=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
                bool renew=v.helm.Owns(link.PeerProfile,f[2],Now);
                if((!renew&&(player-v.c.transform.position).sqrMagnitude>100)||Docked(v.c)||!v.helm.Claim(link.PeerProfile,f[2],Now,Occupied(v.c))){answer=f[2]+",no";return;}
                if(!renew){v.thrustSeconds=0;v.usedCharge=0;}
                var motor=v.c as SeaTruckMotor;
                float seconds;
                if(motor && f.Length>=5 && float.TryParse(f[4],NumberStyles.Float,CultureInfo.InvariantCulture,out seconds) &&
                    seconds>=v.thrustSeconds && seconds<1e8f){
                    float elapsed=Math.Min(seconds-v.thrustSeconds,3);
                    v.thrustSeconds=seconds;
                    if(elapsed>0 && motor.relay){
                        float used;PowerSystem.ConsumeEnergy(motor.relay,.12f*motor.powerEfficiencyFactor*elapsed,out used);
                    }
                }
                Freeze(v,true);answer=f[2]+",ok";
                if(renew && f.Length>=10 && !motor)ApplyGuestDrain(v,f[9]);
                if(renew && motor && f.Length>=9)SetCabLights(motor,f[8]);
                if(renew && f[3]!="."){
                    Vector3 pos;Quaternion rot;var pose=f[3].Split('!');if(ReadPose(pose[0],out pos,out rot)&&(player-pos).sqrMagnitude<225&&(pos-v.c.transform.position).sqrMagnitude<900){ReceiveMotion(v,pos,rot);ReadSuitAnimation(v,pose);}
                }
            }else if(!host && f.Length>=2 && f.Length<=6){
                if(f.Length==6)ConfirmChair(f[5]);
                if(f.Length>=5)ConfirmHullChange(f[4]);
                if(f.Length>=4 && dockRequest.StartsWith(f[3]+",",StringComparison.Ordinal))dockRequest=".";
                hostPilot="";
                if(f.Length>=3){
                    var motion=f[2].Split(',');Craft cab;Vector3 pos;Quaternion rot;
                    var pose=motion.Length==2?motion[1].Split('!'):new string[0];
                    if(motion.Length==2 && list.TryGetValue(motion[0],out cab) && cab.c && cab.c!=riding && ReadPose(pose[0],out pos,out rot)){
                        hostPilot=cab.id;ReceiveMotion(cab,pos,rot);ReadSuitAnimation(cab,pose);
                    }
                }
                catalog.Receive(f[0],ApplyCatalog);
                if(nonce.Length==0||!f[1].StartsWith(nonce+",",StringComparison.Ordinal))return;
                if(!f[1].EndsWith(",ok")){Reset(true);return;}
                lastGrant=Time.realtimeSinceStartup;
                if(waiting&&enter!=null){
                    var v=list[asked];if(!v.c||!Player.main||(Player.main.transform.position-v.c.transform.position).sqrMagnitude>100){Reset(false);return;}
                    var action=enter;enter=null;riding=waiting;waiting=null;approved=true;Freeze(v,false);
                    try{action();}finally{approved=false;}
                }
            }
        }
        public void Dispose(){
            if(animatedSuit && animatedSuit.mainAnimator && !Occupied(animatedSuit))animatedSuit.mainAnimator.SetBool("player_in",false);
            closed=true;ReleaseCabAnimator();RestorePilotCollisions();ClearChairs();ReleasePassenger();Reset(true);
            var player=Player.main;
            var room=player?player.currentInterior as SeaTruckSegment:null;
            if(!host && room){
                var head=SeaTruckSegment.GetHead(room);
                if(head && list.Values.Any(v=>v.spawned && v.c==head.motor))LeaveTrain(head,player);
            }
            foreach(var v in list.Values){Freeze(v,false);if(v.spawned && v.c)UnityEngine.Object.Destroy(v.c.gameObject);}list.Clear();}
    }
    [HarmonyPatch(typeof(SeaTruckMotor),"FixedUpdate")]
    static class PilotEnergyTick{
        static void Prefix(SeaTruckMotor __instance,GameObject ___inputStackDummy){if(Fleet.Active!=null)Fleet.Active.MeterThrottle(__instance,___inputStackDummy);}
    }
    [HarmonyPatch(typeof(SeaTruckDockingBay),"Dock")]
    static class SharedDockInput{
        static bool Prefix(SeaTruckDockingBay __instance,Dockable __0){return Fleet.Active==null || Fleet.Active.DockInput(__instance,__0,false);}
    }
    [HarmonyPatch(typeof(SeaTruckDockingBay),"IDockingBay.EjectDocked")]
    static class SharedDockRelease{
        static bool Prefix(SeaTruckDockingBay __instance){return Fleet.Active==null || Fleet.Active.EjectInput(__instance);}
    }
    [HarmonyPatch(typeof(SeaTruckSegment),"Exit")]
    static class LeaveCabin {
        static void Prefix(){if(Fleet.Active!=null)Fleet.Active.LeavingCabin();}
    }
    [HarmonyPatch(typeof(SeaTruckSegment),"IInteriorSpace.CanBreathe")]
    static class SharedCabinAir{
        static bool Prefix(SeaTruckSegment __instance,ref bool __result){return Fleet.Active==null || Fleet.Active.CabinAir(__instance,ref __result);}
    }
    [HarmonyPatch(typeof(Player),"CanBreathe")]
    static class SharedPilotAir{
        static bool Prefix(Player __instance,ref bool __result){return Fleet.Active==null || Fleet.Active.PilotAir(__instance,ref __result);}
    }
    [HarmonyPatch(typeof(SeaTruckMotor),"IsPowered")]
    static class CabPower{
        static bool Prefix(SeaTruckMotor __instance,ref bool __result){return Fleet.Active==null || Fleet.Active.PowerFor(__instance,ref __result);}
    }
    [HarmonyPatch(typeof(GroundMotor),"UpdateMove")]
    static class PassengerGroundMovement{
        static bool Prefix(GroundMotor __instance,ref Vector3 __result){
            if(Fleet.Active==null || !Fleet.Active.IsBraced(__instance))return true;
            __result=Vector3.zero;return false;
        }
    }
    [HarmonyPatch(typeof(SeaTruckSegment),"EnterHatch")]
    static class SharedCabHatch{
        static bool Prefix(SeaTruckSegment __instance,Player __0){
            if(Fleet.Active==null || !Fleet.Active.SharedCab(__instance) || !__instance.IsWalkable())return true;
            __instance.Enter(__0);
            __0.SetPosition(__instance.enterPosition.position);
            // Standalone cab entry skips the pilot animation that normally restores locomotion.
            __0.playerController.SetEnabled(true);
            AccessTools.Method(typeof(PlayerController),"HandleControllerState").Invoke(__0.playerController,null);
            return false;
        }
    }
    [HarmonyPatch(typeof(SeaTruckMotor),"OnClickSteeringWheel")]
    static class SharedWheel{
        static readonly System.Reflection.MethodInfo click=AccessTools.Method(typeof(SeaTruckMotor),"OnClickSteeringWheel");
        static bool Prefix(SeaTruckMotor __instance,HandTargetEventData __0){
            if(Fleet.Active==null || !Fleet.Active.SharedCab(__instance.truckSegment) || !Player.main.IsInside())return true;
            return Fleet.Active.Board(__instance,()=>click.Invoke(__instance,new object[]{__0}));
        }
    }
    [HarmonyPatch(typeof(SeaTruckMotor),"StartPiloting")]static class TruckSeat{static void Postfix(SeaTruckMotor __instance){if(Fleet.Active!=null && __instance.IsPiloted())Fleet.Active.AttachPilot(__instance);}
        static bool Prefix(SeaTruckMotor __instance){return Fleet.Active==null||Fleet.Active.Board(__instance,()=>__instance.StartPiloting());}}
    [HarmonyPatch(typeof(Hoverbike),"EnterVehicle")]static class BikeSeat{static bool Prefix(Hoverbike __instance){return Fleet.Active==null||Fleet.Active.Board(__instance,()=>__instance.EnterVehicle());}}
    [HarmonyPatch(typeof(Exosuit),"EnterVehicle")]static class SuitSeat{static bool Prefix(Exosuit __instance,Player __0,bool __1,bool __2){return Fleet.Active==null||Fleet.Active.Board(__instance,()=>__instance.EnterVehicle(__0,__1,__2));}}
}
