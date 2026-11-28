using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class SharedStation
    {
        readonly Dictionary<string,LooseCargo> loose=new Dictionary<string,LooseCargo>();
        readonly HashSet<string> loadingLoose=new HashSet<string>();
        bool disposed;
        static readonly System.Reflection.MethodInfo canDrop=AccessTools.Method(typeof(Inventory),"CanDropItemHere");
        static string DropAt(Vector3 p){
            var b=new byte[16];
            Buffer.BlockCopy(new[]{Mathf.RoundToInt(p.x*10),Mathf.RoundToInt(p.y*10),Mathf.RoundToInt(p.z*10),0},0,b,0,16);
            return "D"+new Guid(b).ToString("N");
        }
        static Vector3 DropPosition(string owner){
            var b=new Guid(owner.Substring(1)).ToByteArray();
            return new Vector3(BitConverter.ToInt32(b,0),BitConverter.ToInt32(b,4),BitConverter.ToInt32(b,8))*.1f;
        }
        internal bool Drop(Pickupable item,bool notify,bool center,ref bool result){
            if(view==null || !item || !Player.main || !Inventory.main.container.Contains(item))return true;
            string type=item.GetTechType().ToString();
            if(!CargoStore.Plain(type) && !ItemData.Battery(type) && !ItemData.Tank(type) && !ItemData.Tool(type))return true;
            if(!(bool)canDrop.Invoke(Inventory.main,new object[]{item,notify}) || fault)return false;
            string id=Identity(item);
            if(id==null || Imported(item))return false;
            var state=EquipmentState.Capture(item);if(!ItemData.Valid(state))return true;
            var camera=MainCameraControl.main.transform;
            var p=center?Player.main.playerController.GetPlayerCenterPosition():
                Inventory.RayCast(camera.position,camera.forward,10f,.75f,1.5f);
            var owner=DropAt(center?p:SafeDrop(camera.position,p));
            try{
                if(store!=null){
                    if(!store.Move(id,state,"-",owner,0))return false;
                }else{
                    var offer=escrow.Reserve(id,view.world,owner,state);
                    if(command=="." && link.Visible)SendOffer(offer,owner);
                }
                Clean(Inventory.main.container,false,"",0);
                scanAt=0;result=true;
            }catch(Exception e){Fail(e);}
            return false;
        }
        bool GroundCommand(string diver,string[] f,int version,Vector3 pos){
            string location=f[2];if(!CargoStore.DropOwner(location))return false;
            var point=DropPosition(location);if(point.sqrMagnitude>100000000)return true;
            var item=store.Find(f[3]);
            if(item!=null && CargoStore.DropOwner(item.Owner))point=DropPosition(item.Owner);
            LooseCargo visible;
            if(loose.TryGetValue(f[3],out visible) && visible)point=visible.transform.position;
            bool ok=false;
            if(f[5].StartsWith("offer:",StringComparison.Ordinal)){
                string kind=f[5].Substring(6);
                ok=item!=null || store.Move(f[3],kind,"-",location,0);
            }else if(f[5]=="take" && item!=null && (point-pos).sqrMagnitude<=36){
                ok=(item.Owner=="N"+diver && item.Version==version+1) || (CargoStore.DropOwner(item.Owner) && store.Move(item.Id,item.Kind,item.Owner,"N"+diver,item.Version));
            }
            if(ok){response=f[0]+",ok";scanAt=0;}
            return true;
        }
        internal void PickLoose(LooseCargo cargo){
            if(view==null || !Player.main.IsAlive() || !cargo || !cargo.gameObject.activeInHierarchy ||
                !Inventory.main.container.HasRoomFor(cargo.kind) || command!="." || (!link.Visible && store==null))return;
            Request(cargo.state.owner,cargo.state.id,cargo.state.version,"take");
        }
        internal static Vector3 SafeDrop(Vector3 origin,Vector3 desired){
            var direction=desired-origin;RaycastHit hit;
            if(direction.sqrMagnitude>.001f && Physics.SphereCast(origin,.22f,direction.normalized,out hit,direction.magnitude,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))
                return origin+direction.normalized*Mathf.Max(0,hit.distance-.08f);
            return desired;
        }
        int fallingCursor;
        struct PendingPose { internal string[] fields;internal int seq;internal float received; }
        readonly Dictionary<string,PendingPose> pendingPose=new Dictionary<string,PendingPose>();
        IEnumerable<string> GroundFrame(){
            if(store==null || !link.Visible || loose.Count==0)yield break;
            var all=loose.Values.Where(c=>c && (c.transform.position-Point(link.Remote)).sqrMagnitude<10000).ToArray();
            int count=Math.Min(8,all.Length);
            for(int i=0;i<count;i++){
                var c=all[(fallingCursor+i)%all.Length];
                yield return c.MotionFrame();
            }
            if(all.Length>0)fallingCursor=(fallingCursor+count)%all.Length;
        }
        void ReadGround(string frame,int seq){
            if(store!=null)return;
            foreach(var record in frame.Split('|')){
                var f=record.Split(',');LooseCargo c;
                if(f.Length!=12 || !CargoStore.Identifier(f[0]))continue;
                if(loose.TryGetValue(f[0],out c) && c){c.ReadMotion(f,seq,false);continue;}
                PendingPose previous;
                if(pendingPose.TryGetValue(f[0],out previous) && previous.seq>=seq)continue;
                if(pendingPose.Count>=128){
                    float cutoff=Time.realtimeSinceStartup-1f;
                    foreach(var key in pendingPose.Where(pair=>pair.Value.received<cutoff).Select(pair=>pair.Key).ToArray())pendingPose.Remove(key);
                    if(pendingPose.Count>=128)continue;
                }
                pendingPose[f[0]]=new PendingPose{fields=f,seq=seq,received=Time.realtimeSinceStartup};
            }
        }
        void UpdateLoose(){
            if(view==null || !Player.main)return;
            var near=new HashSet<string>();
            foreach(var entry in view.items){
                if(!CargoStore.DropOwner(entry.owner))continue;
                var p=DropPosition(entry.owner);
                LooseCargo existing;
                if(loose.TryGetValue(entry.id,out existing) && existing){
                    existing.state=entry;
                    if(store!=null){
                        var settled=DropAt(existing.transform.position);
                        if(settled!=entry.owner && (existing.Body.IsSleeping() || (existing.transform.position-p).sqrMagnitude>16))
                            store.Move(entry.id,entry.kind,entry.owner,settled,entry.version);
                    }
                    p=existing.transform.position;
                }
                if((p-Player.main.transform.position).sqrMagnitude>6400)continue;
                near.Add(entry.id);
                if(!loose.ContainsKey(entry.id) && loadingLoose.Add(entry.id))driver.StartCoroutine(ShowLoose(entry,p));
            }
            foreach(string id in loose.Keys.Where(k=>!near.Contains(k)).ToArray()){
                if(loose[id])UnityEngine.Object.Destroy(loose[id].gameObject);loose.Remove(id);
            }
        }
        IEnumerator ShowLoose(ItemView entry,Vector3 point){
            try{
                TechType tech;if(!Enum.TryParse(ItemData.Type(entry.kind),out tech))yield break;
                var task=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return task;
                if(disposed || view==null || !view.items.Any(e=>e.id==entry.id && e.owner==entry.owner) || !task.GetResult())yield break;
                var prefab=task.GetResult();var root=new GameObject("Dive Link "+tech);
                // WorldForces registers in OnEnable only when its rigidbody has been assigned.
                root.SetActive(false);
                root.layer=prefab.layer;
                root.transform.position=point;
                var cargo=root.AddComponent<LooseCargo>();cargo.state=entry;cargo.kind=tech;
                cargo.CreateModel(prefab);
                cargo.CreatePhysics(prefab);
                var pickup=prefab.GetComponent<Pickupable>();
                if(store!=null && pickup && pickup.randomizeRotationWhenDropped)root.transform.rotation=UnityEngine.Random.rotation;
                PendingPose pose;
                if(pendingPose.TryGetValue(entry.id,out pose)){
                    pendingPose.Remove(entry.id);
                    if(Time.realtimeSinceStartup-pose.received<.5f)cargo.ReadMotion(pose.fields,pose.seq,true);
                }
                root.SetActive(true);
                loose.Add(entry.id,cargo);
            }finally{loadingLoose.Remove(entry.id);}
        }
        void ClearLoose(){
            disposed=true;link.GroundIn=null;link.GroundOut=null;pendingPose.Clear();
            foreach(var cargo in loose.Values)if(cargo)UnityEngine.Object.Destroy(cargo.gameObject);
            loose.Clear();
        }
    }
    public sealed class LooseCargo:HandTarget,IHandTarget
    {
        internal Rigidbody Body;
        float received;
        Vector3 target,velocity;
        Quaternion facing;
        WorldForces forces;
        float sent,minOffset=float.PositiveInfinity;
        bool following;
        internal string MotionFrame(){
            var p=Body.position;var v=Body.velocity;var q=Body.rotation;
            return string.Format(CultureInfo.InvariantCulture,"{0},{1:F3},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F4},{8:F4},{9:F4},{10:F4},{11:R}",
                state.id,p.x,p.y,p.z,v.x,v.y,v.z,q.x,q.y,q.z,q.w,Time.realtimeSinceStartup);
        }
        int sequence=-1;
        internal void ReadMotion(string[] fields,int seq,bool beforeDisplay){
            if(seq<=sequence)return;
            var values=new float[10];
            for(int i=0;i<values.Length;i++){
                if(!float.TryParse(fields[i+1],NumberStyles.Float,CultureInfo.InvariantCulture,out values[i]) || !(Math.Abs(values[i])<100000))return;
            }
            float sampleTime;
            if(!float.TryParse(fields[11],NumberStyles.Float,CultureInfo.InvariantCulture,out sampleTime) || !(sampleTime>=0 && sampleTime<1e9f))return;
            target=new Vector3(values[0],values[1],values[2]);velocity=Vector3.ClampMagnitude(new Vector3(values[3],values[4],values[5]),25);
            facing=new Quaternion(values[6],values[7],values[8],values[9]);
            if(Math.Abs(Quaternion.Dot(facing,facing)-1)>.01f)return;
            sequence=seq;
            if(beforeDisplay){transform.SetPositionAndRotation(target,facing);Body.position=target;Body.rotation=facing;}
            if(!following){
                Body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;
                if(forces)forces.enabled=false;
                Body.isKinematic=true;Body.interpolation=RigidbodyInterpolation.None;following=true;
                minOffset=float.PositiveInfinity;
            }
            received=Time.realtimeSinceStartup;sent=sampleTime;
            minOffset=Mathf.Min(minOffset,received-sent);
        }
        void LateUpdate(){
            if(!following || !Body)return;
            float age=Time.realtimeSinceStartup-received;
            if(age>2){
                Body.isKinematic=false;Body.interpolation=RigidbodyInterpolation.Interpolate;
                if(forces)forces.enabled=true;
                Body.velocity=velocity;following=false;return;
            }
            float step=Mathf.Min(Time.unscaledDeltaTime,.1f);
            float elapsed=Mathf.Clamp(Time.realtimeSinceStartup-minOffset-sent+.025f,0,.35f);
            var aim=target+velocity*elapsed;
            float blend=1-Mathf.Exp(-16*step);
            var advance=elapsed<.35f?velocity*step:Vector3.zero;
            var predicted=transform.position+advance;
            var correction=Vector3.ClampMagnitude((aim-predicted)*blend,2f*step);
            transform.SetPositionAndRotation(predicted+correction,Quaternion.Slerp(transform.rotation,facing,blend));
        }
        internal void CreatePhysics(GameObject prefab){
            var native=prefab.GetComponent<Rigidbody>();
            Body=gameObject.AddComponent<Rigidbody>();
            if(native){
                Body.mass=native.mass;Body.drag=native.drag;Body.angularDrag=native.angularDrag;
                Body.useGravity=native.useGravity;Body.constraints=native.constraints;
            }
            Body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
            Body.interpolation=RigidbodyInterpolation.Interpolate;
            int shapes=0;
            foreach(var source in prefab.GetComponentsInChildren<Collider>(true)){
                if(source.isTrigger || !source.enabled || source.attachedRigidbody!=native)continue;
                var part=new GameObject(source.name);part.transform.SetParent(transform,false);
                part.layer=source.gameObject.layer;
                part.transform.localPosition=Quaternion.Inverse(prefab.transform.rotation)*(source.transform.position-prefab.transform.position);
                part.transform.localRotation=Quaternion.Inverse(prefab.transform.rotation)*source.transform.rotation;
                part.transform.localScale=source.transform.lossyScale;
                Collider copy;
                if(source is BoxCollider){
                    var a=(BoxCollider)source;var b=part.AddComponent<BoxCollider>();b.size=a.size;b.center=a.center;copy=b;
                }else if(source is SphereCollider){
                    var a=(SphereCollider)source;var b=part.AddComponent<SphereCollider>();b.radius=a.radius;b.center=a.center;copy=b;
                }else if(source is CapsuleCollider){
                    var a=(CapsuleCollider)source;var b=part.AddComponent<CapsuleCollider>();
                    b.direction=a.direction;b.radius=a.radius;b.height=a.height;b.center=a.center;copy=b;
                }else if(source is MeshCollider && ((MeshCollider)source).convex){
                    var b=part.AddComponent<MeshCollider>();b.convex=true;b.sharedMesh=((MeshCollider)source).sharedMesh;copy=b;
                }else{Destroy(part);continue;}
                copy.sharedMaterial=source.sharedMaterial;shapes++;
            }
            if(shapes==0)gameObject.AddComponent<SphereCollider>().radius=.19f;
            var original=prefab.GetComponent<WorldForces>();
            if(original){
                forces=gameObject.AddComponent<WorldForces>();
                forces.useRigidbody=Body;forces.handleGravity=original.handleGravity;
                forces.aboveWaterGravity=original.aboveWaterGravity;forces.underwaterGravity=original.underwaterGravity;
                forces.handleDrag=original.handleDrag;forces.aboveWaterDrag=original.aboveWaterDrag;forces.underwaterDrag=original.underwaterDrag;
                forces.handleWind=original.handleWind;forces.windScalar=original.windScalar;
                forces.moveWithPlatform=original.moveWithPlatform;
            }
        }
        internal ItemView state;
        internal TechType kind;
        readonly List<Mesh> baked=new List<Mesh>();
        void AddMesh(GameObject prefab,Renderer source,Mesh mesh){
            var part=new GameObject(source.name);part.transform.SetParent(transform,false);
            part.transform.localPosition=Quaternion.Inverse(prefab.transform.rotation)*(source.transform.position-prefab.transform.position);
            part.transform.localRotation=Quaternion.Inverse(prefab.transform.rotation)*source.transform.rotation;
            part.transform.localScale=source.transform.lossyScale;
            part.AddComponent<MeshFilter>().sharedMesh=mesh;
            part.AddComponent<MeshRenderer>().sharedMaterials=source.sharedMaterials;
        }
        internal void CreateModel(GameObject prefab){
            var lowerDetails=new HashSet<Renderer>();
            foreach(var group in prefab.GetComponentsInChildren<LODGroup>(true)){
                var lod=group.GetLODs();
                for(int i=1;i<lod.Length;i++)foreach(var renderer in lod[i].renderers)lowerDetails.Add(renderer);
                if(lod.Length!=0)foreach(var renderer in lod[0].renderers)lowerDetails.Remove(renderer);
            }
            foreach(var source in prefab.GetComponentsInChildren<MeshFilter>(true)){
                var render=source.GetComponent<MeshRenderer>();
                if(render && render.enabled && source.sharedMesh && !lowerDetails.Contains(render))AddMesh(prefab,render,source.sharedMesh);
            }
            if(transform.childCount!=0)return;
            foreach(var skin in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)){
                if(!skin || !skin.sharedMesh || lowerDetails.Contains(skin))continue;
                var mesh=new Mesh();skin.BakeMesh(mesh);baked.Add(mesh);AddMesh(prefab,skin,mesh);
            }
        }
        void OnDestroy(){foreach(var mesh in baked)if(mesh)Destroy(mesh);}
        public void OnHandHover(GUIHand hand){
            HandReticle.main.SetTextRaw(HandReticle.TextType.Hand,Language.main.Get(kind)+" (E)");
            HandReticle.main.SetIcon(HandReticle.IconType.Hand,1);
            if(Input.GetKeyDown(KeyCode.E))OnHandClick(hand);
        }
        public void OnHandClick(GUIHand hand){if(SharedStation.Active!=null)SharedStation.Active.PickLoose(this);}
    }
    public sealed class SharedDropMotion:MonoBehaviour {
        Rigidbody body;
        Vector3 target;
        float last;
        internal static void Follow(Rigidbody body,Vector3 point){
            if(!body)return;
            var motion=body.GetComponent<SharedDropMotion>();
            if(!motion){motion=body.gameObject.AddComponent<SharedDropMotion>();motion.body=body;}
            motion.target=point;motion.last=Time.realtimeSinceStartup;
            body.isKinematic=true;
        }
        void FixedUpdate(){
            if(Time.realtimeSinceStartup-last>2){
                if(body)body.isKinematic=false;
                Destroy(this);return;
            }
            if(body)body.MovePosition(Vector3.Lerp(body.position,target,1-Mathf.Exp(-24*Time.fixedDeltaTime)));
        }
    }
    [HarmonyPatch(typeof(Inventory),"InternalDropItem")]
    static class SharedInventoryDrop
    {
        static bool Prefix(Pickupable __0,bool __1,bool __2,ref bool __result){
            return SharedStation.Active==null || SharedStation.Active.Drop(__0,__1,__2,ref __result);
        }
    }
}
