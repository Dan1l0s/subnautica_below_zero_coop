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
    public sealed class Fleet : IDisposable
    {
        public static Fleet Active;
        readonly bool host;readonly DiveLink link;readonly MonoBehaviour runner;
        sealed class Craft{public string id;public Component c;public TechType tech;public readonly Helm helm=new Helm(); public bool freeze,oldKinematic,spawned;}
        readonly Dictionary<string,Craft> list=new Dictionary<string,Craft>();
        readonly HashSet<string> spawning=new HashSet<string>();
        readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        readonly SnapshotStream catalog=new SnapshotStream();
        string hostPilot="";
        string remoteAck=",0",asked="",nonce="",answer=".",world;
        byte[] catalogBytes={45};
        Component waiting,riding;Action enter;float nextScan,deadline,lastGrant;bool approved,closed,entered;
        double Now {get{return clock.Elapsed.TotalSeconds;}}
        public Fleet(bool isHost,DiveLink l,MonoBehaviour r){host=isHost;link=l;runner=r;}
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
            return obj.GetComponentInChildren<Hoverbike>(true);
        }
        void Register(Component c,TechType tech){
            var uid=c.GetComponentInParent<PrefabIdentifier>();if(!uid||string.IsNullOrEmpty(uid.Id))return;
            string key=CargoStore.Id(uid.Id);Craft existing;
            if(!list.TryGetValue(key,out existing)||existing.c!=c)list[key]=new Craft{id=key,c=c,tech=tech};
        }
        void Scan(){
            foreach(var c in UnityEngine.Object.FindObjectsOfType<SeaTruckMotor>())Register(c,TechType.SeaTruck);
            foreach(var c in UnityEngine.Object.FindObjectsOfType<Hoverbike>())Register(c,TechType.Hoverbike);
            foreach(var c in UnityEngine.Object.FindObjectsOfType<Exosuit>())Register(c,TechType.Exosuit);
            foreach(var k in list.Where(pair=>!pair.Value.c).Select(pair=>pair.Key).ToArray())list.Remove(k);
            catalogBytes=System.Text.Encoding.ASCII.GetBytes("-"+string.Join(";",list.Values.Select(v=>v.id+","+v.tech+","+Pose(v.c.transform)).ToArray()));
        }
        public void Update(string currentWorld){
            if(string.IsNullOrEmpty(currentWorld))return;world=currentWorld;
            if(host){
                foreach(var v in list.Values)if(v.helm.Driver!="" && (!link.Visible||v.helm.Driver!=link.PeerProfile||Now>=v.helm.Until)){v.helm.Clear();Freeze(v,false);}
                if(Time.realtimeSinceStartup>=nextScan){nextScan=Time.realtimeSinceStartup+1;Scan();}
            }else{
                if(waiting && (Time.realtimeSinceStartup>deadline||!link.Visible))Reset(false);
                if(riding && (!link.Visible||Time.realtimeSinceStartup-lastGrant>1.4f))Reset(true);
                if(riding && Occupied(riding))entered=true;
                if(riding && !Occupied(riding) && (entered||Time.realtimeSinceStartup>deadline))Reset(false);
            }
        }
        void Reset(bool eject){
            var old=riding;waiting=null;riding=null;asked="";nonce="";enter=null;entered=false;
            if(old && eject && Occupied(old)){
                var bike=old as Hoverbike;var truck=old as SeaTruckMotor;
                if(bike)bike.ExitVehicle();else if(truck)AccessTools.Method(typeof(SeaTruckMotor),"StopPiloting").Invoke(truck,new object[]{false,true,false,true,false,null});else if(Player.main)Player.main.ExitLockedMode(false,true,null);
            }
            foreach(var v in list.Values)if(v.c==old&&!host)Freeze(v,true);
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
                if(closed||world!=session||task.GetResult()==null)yield break;
                string uid=new Guid(CargoStore.Id(session+"craft"+id)).ToString("D");
                UniqueIdentifier old;GameObject obj;
                if(UniqueIdentifier.TryGetIdentifier(uid,out old)&&old)obj=old.gameObject;
                else{obj=UnityEngine.Object.Instantiate(task.GetResult(),p,q);var ident=obj.GetComponent<UniqueIdentifier>();if(!ident){UnityEngine.Object.Destroy(obj);yield break;}ident.Id=uid;}
                var c=Get(obj,tech);if(!c)yield break;
                list[id]=new Craft{id=id,c=c,tech=tech,spawned=true};Freeze(list[id],true);
            }finally{spawning.Remove(id);}
        }
        public bool SharedCab(SeaTruckSegment segment){
            return link.Visible && segment && segment.isMainCab && list.Values.Any(v=>v.c==segment.motor);
        }
        static void MoveCraft(Craft craft,Vector3 position,Quaternion rotation){
            var frame=craft.c.transform;
            var diver=Player.main;
            var segment=diver?diver.currentInterior as SeaTruckSegment:null;
            bool passenger=segment && segment.motor==craft.c && !Occupied(craft.c);
            var offset=passenger?frame.InverseTransformPoint(diver.transform.position):Vector3.zero;
            var facing=passenger?Quaternion.Inverse(frame.rotation)*diver.transform.rotation:Quaternion.identity;
            frame.SetPositionAndRotation(position,rotation);
            if(!passenger)return;
            if(!diver.transform.IsChildOf(frame))
                diver.SetPosition(frame.TransformPoint(offset),rotation*facing);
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
            foreach(var row in text.Substring(1).Split(';')){
                var f=row.Split(',');Vector3 p;Quaternion q;TechType tech;
                if(f.Length!=3||!CargoStore.Identifier(f[0])||!Enum.TryParse(f[1],out tech)||(tech!=TechType.SeaTruck&&tech!=TechType.Hoverbike&&tech!=TechType.Exosuit)||!ReadPose(f[2],out p,out q))continue;
                Craft v;if(list.TryGetValue(f[0],out v)&&v.c){if(v.c!=riding && v.id!=hostPilot)MoveCraft(v,p,q);}
                else if(spawning.Add(f[0]))runner.StartCoroutine(Spawn(f[0],tech,p,q,world));
            }
        }
        public string Out(){
            if(world==null)return ".";
            if(host){
                var pilot=list.Values.FirstOrDefault(v=>v.c is SeaTruckMotor && v.c && Occupied(v.c));
                string motion=pilot==null?".":pilot.id+","+Pose(pilot.c.transform);
                return catalog.Serve(remoteAck,()=>catalogBytes)+"~"+answer+"~"+motion;
            }
            return catalog.Request+"~"+asked+"~"+nonce+"~"+(riding?Pose(riding.transform):".");
        }
        public void In(string data){
            if(world==null||data==".")return;var f=data.Split('~');
            if(host && f.Length==4){
                remoteAck=f[0];answer=".";Craft v;
                if(f[1]=="" && f[2]==""){
                    foreach(var craft in list.Values)if(craft.helm.Driver==link.PeerProfile){craft.helm.Clear();Freeze(craft,false);}
                    return;
                }
                if(!CargoStore.Identifier(f[2])||!list.TryGetValue(f[1],out v)||!v.c)return;
                var player=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
                bool renew=v.helm.Owns(link.PeerProfile,f[2],Now);
                if((!renew&&(player-v.c.transform.position).sqrMagnitude>100)||Docked(v.c)||!v.helm.Claim(link.PeerProfile,f[2],Now,Occupied(v.c))){answer=f[2]+",no";return;}
                Freeze(v,true);answer=f[2]+",ok";
                if(renew && f[3]!="."){
                    Vector3 pos;Quaternion rot;if(ReadPose(f[3],out pos,out rot)&&(player-pos).sqrMagnitude<225&&(pos-v.c.transform.position).sqrMagnitude<900)MoveCraft(v,pos,rot);
                }
            }else if(!host && (f.Length==2||f.Length==3)){
                hostPilot="";
                if(f.Length==3){
                    var motion=f[2].Split(',');Craft cab;Vector3 pos;Quaternion rot;
                    if(motion.Length==2 && list.TryGetValue(motion[0],out cab) && cab.c && cab.c!=riding && ReadPose(motion[1],out pos,out rot)){
                        hostPilot=cab.id;MoveCraft(cab,pos,rot);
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
        public void Dispose(){closed=true;Reset(true);foreach(var v in list.Values){Freeze(v,false);if(v.spawned && v.c)UnityEngine.Object.Destroy(v.c.gameObject);}list.Clear();}
    }
    [HarmonyPatch(typeof(SeaTruckSegment),"EnterHatch")]
    static class SharedCabHatch{
        static bool Prefix(SeaTruckSegment __instance,Player __0){
            if(Fleet.Active==null || !Fleet.Active.SharedCab(__instance) || !__instance.IsWalkable()
                || (__instance.rearConnection && __instance.rearConnection.occupied))return true;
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
    [HarmonyPatch(typeof(SeaTruckMotor),"StartPiloting")]static class TruckSeat{static bool Prefix(SeaTruckMotor __instance){return Fleet.Active==null||Fleet.Active.Board(__instance,()=>__instance.StartPiloting());}}
    [HarmonyPatch(typeof(Hoverbike),"EnterVehicle")]static class BikeSeat{static bool Prefix(Hoverbike __instance){return Fleet.Active==null||Fleet.Active.Board(__instance,()=>__instance.EnterVehicle());}}
    [HarmonyPatch(typeof(Exosuit),"EnterVehicle")]static class SuitSeat{static bool Prefix(Exosuit __instance,Player __0,bool __1,bool __2){return Fleet.Active==null||Fleet.Active.Board(__instance,()=>__instance.EnterVehicle(__0,__1,__2));}}
}
