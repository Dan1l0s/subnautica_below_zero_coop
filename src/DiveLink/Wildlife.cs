using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    // Independent slots assign different IDs to their native wildlife. Bind each free animal to at most one host encounter.
    internal sealed class Wildlife
    {
        internal static Wildlife Active;
        readonly bool host;
        readonly MonoBehaviour runner;
        bool closed;
        readonly HashSet<string> spawning=new HashSet<string>();
        readonly Dictionary<string,Creature> replicas=new Dictionary<string,Creature>();
        readonly Dictionary<Creature,float> unmatched=new Dictionary<Creature,float>();
        readonly Dictionary<Creature,Collider[]> hiddenColliders=new Dictionary<Creature,Collider[]>();
        readonly Dictionary<Creature,Renderer[]> hidden=new Dictionary<Creature,Renderer[]>();
        readonly DiveLink link;
        readonly HashSet<Creature> loaded=new HashSet<Creature>();
        readonly Dictionary<Creature,float> samples=new Dictionary<Creature,float>();
        readonly Dictionary<string,Creature> encounters=new Dictionary<string,Creature>(StringComparer.Ordinal);
        readonly Dictionary<Creature,string> hostIds=new Dictionary<Creature,string>();
        float nextCleanup;
        readonly List<Creature> nearby=new List<Creature>();
        float nextScan;
        int farCursor;
        readonly Dictionary<Creature,float> wounded=new Dictionary<Creature,float>();
        readonly Dictionary<Creature,float> leases=new Dictionary<Creature,float>();
        readonly Dictionary<Creature,float> piloted=new Dictionary<Creature,float>();
        int reportCursor;
        int urgentCursor;
        internal void OnDamaged(LiveMixin health,float previous){
            if(!host || !link.Visible || !health || health.health>=previous || !health.IsAlive())return;
            var creature=health.GetComponent<Creature>();if(!creature)return;
            wounded[creature]=Time.realtimeSinceStartup+12;
        }
        readonly Queue<string> hits=new Queue<string>();
        readonly Queue<string> deaths=new Queue<string>();
        readonly HashSet<string> deadIds=new HashSet<string>();
        int deathCursor;
        internal void OnDeath(LiveMixin health,DamageType cause){
            if(!host || !health.GetComponent<Creature>())return;
            var uid=health.GetComponent<PrefabIdentifier>();Guid id;
            if(!uid || !Guid.TryParseExact(uid.Id,"D",out id))return;
            string notice=uid.Id+","+uid.ClassId+","+((int)cause).ToString(culture);
            if(!deadIds.Add(notice))return;
            deaths.Enqueue(notice);
            if(deaths.Count>32)deadIds.Remove(deaths.Dequeue());
        }
        void ApplyDeath(string notice){
            if(notice==".")return;
            var fields=notice.Split(',');Guid id;int cause;Creature creature;
            if(fields.Length!=3 || !Guid.TryParseExact(fields[0],"D",out id) || !int.TryParse(fields[2],out cause) ||
                !Enum.IsDefined(typeof(DamageType),cause) || !encounters.TryGetValue(fields[0],out creature) || !creature)return;
            var prefab=creature.GetComponent<PrefabIdentifier>();if(!prefab || prefab.ClassId!=fields[1])return;
            var health=prefab.GetComponent<LiveMixin>();if(health && health.IsAlive())health.Kill((DamageType)cause);
        }
        string replied=".";
        readonly Dictionary<TechType,Knife> knives=new Dictionary<TechType,Knife>();
        System.Collections.IEnumerator LoadKnives(){
            foreach(var type in new[]{TechType.Knife,TechType.HeatBlade}){
                var asset=CraftData.GetPrefabForTechTypeAsync(type,false);yield return asset;
                if(asset.GetResult())knives[type]=asset.GetResult().GetComponent<Knife>();
            }
        }
        float lastHit=-10;
        internal bool LocalHit(LiveMixin health,float amount,DamageType kind,GameObject dealer){
            if(host || dealer!=Player.main.gameObject)return true;
            var creature=health.GetComponent<Creature>();if(!creature || !hostIds.ContainsKey(creature) || Simulate(creature) && !Granted(creature))return true;
            var knife=Inventory.main.GetHeldTool() as Knife;
            if(!knife || kind!=knife.damageType || Math.Abs(knife.damage-amount)>.01f)return true;
            string id;
            if(hostIds.TryGetValue(creature,out id) && hits.Count<8)hits.Enqueue(Guid.NewGuid().ToString("N")+","+id+","+((int)knife.pickupable.GetTechType()));
            return false;
        }
        void ReceiveHit(string request){
            var f=request.Split(',');Guid target;int tool;
            if(f.Length!=3 || !CargoStore.Identifier(f[0]) || f[0]==replied || !Guid.TryParseExact(f[1],"D",out target) ||
                !int.TryParse(f[2],out tool) || (tool!=(int)TechType.Knife && tool!=(int)TechType.HeatBlade))return;
            replied=f[0];
            UniqueIdentifier uid;
            if(Time.realtimeSinceStartup-lastHit<.25f || !UniqueIdentifier.TryGetIdentifier(f[1],out uid)||!uid)return;
            var c=uid.GetComponent<Creature>();var health=uid.GetComponent<LiveMixin>();
            var peer=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            if(!c||!health||!health.IsAlive() || (c.transform.position-peer).sqrMagnitude>64)return;
            Knife knife;if(!knives.TryGetValue((TechType)tool,out knife)||!knife)return;
            lastHit=Time.realtimeSinceStartup;
            health.TakeDamage(knife.damage,c.transform.position,knife.damageType,null);
        }
        internal readonly WormView Worm;
        internal string Frame(){
            if(!host)return (hits.Count==0?".":hits.Peek())+"~"+ReportPredator()+"~"+Worm.Send();
            string death=".";
            if(deaths.Count>0){deathCursor=(deathCursor+1)%deaths.Count;death=deaths.ElementAt(deathCursor);}
            return replied+"~.~"+death+"~"+Worm.Send();
        }
        internal void Receive(string frame){
            if(host){var message=frame.Split('~');ReceiveHit(message[0]);if(message.Length>=2)ReadPredator(message[1]);if(message.Length==3)Worm.Receive(message[2]);return;}
            var parts=frame.Split('~');if(parts.Length<3 || parts.Length>4)return;
            if(hits.Count>0 && hits.Peek().StartsWith(parts[0]+",",StringComparison.Ordinal))hits.Dequeue();
            In(parts[1]);ApplyDeath(parts[2]);if(parts.Length==4)Worm.Receive(parts[3]);
        }
        static readonly CultureInfo culture=CultureInfo.InvariantCulture;
        internal Wildlife(bool host,DiveLink link,MonoBehaviour runner){this.host=host;this.link=link;this.runner=runner;Worm=new WormView(link);
            if(host)link.WildlifeOut=Out;else link.WildlifeIn=In;
            if(host)runner.StartCoroutine(LoadKnives());
            foreach(var c in UnityEngine.Object.FindObjectsOfType<Creature>())Observe(c,true);
        }
        internal void Observe(Creature c,bool enabled){
            if(enabled)loaded.Add(c);
            else{Reveal(c);unmatched.Remove(c);loaded.Remove(c);wounded.Remove(c);leases.Remove(c);piloted.Remove(c);Forget(c);}
        }
        void Forget(Creature c){
            string id;
            if(hostIds.TryGetValue(c,out id)){hostIds.Remove(c);encounters.Remove(id);}
            ReleaseTrack(c);samples.Remove(c);leases.Remove(c);piloted.Remove(c);
        }
        static bool Free(Creature c){
            if(!c || !c.isActiveAndEnabled || c.GetComponentInParent<SubRoot>() || c.GetComponentInParent<SeaTruckSegment>() ||
                c.GetComponentInParent<WaterPark>() || c.GetComponentInParent<Player>())return false;
            var pickup=c.GetComponent<Pickupable>();
            return !pickup || (!pickup.attached && (!Inventory.main || !Inventory.main.container.Contains(pickup)));
        }
        internal string CatchKey(Pickupable p){
            if(!p || !ItemData.Fish(p.GetTechType().ToString()))return null;
            var c=p.GetComponent<Creature>();
            if(!Free(c))return null;
            var uid=c.GetComponent<PrefabIdentifier>();string id;
            if(host)id=uid?uid.Id:null;
            else if(!hostIds.TryGetValue(c,out id))return null;
            Guid guid;
            return Guid.TryParseExact(id,"D",out guid)?"Fish."+p.GetTechType()+":"+id:null;
        }
        internal Pickupable CatchTarget(string key){
            string id=key.Split(':')[1];Creature c;
            if(host){
                UniqueIdentifier uid;
                if(!UniqueIdentifier.TryGetIdentifier(id,out uid) || !uid)return null;
                c=uid.GetComponent<Creature>();
            }else if(!encounters.TryGetValue(id,out c))return null;
            if(!Free(c))return null;
            var p=c.GetComponent<Pickupable>();
            return p && CatchKey(p)==key?p:null;
        }
        void Reveal(Creature c){
            Renderer[] renderers;
            if(hidden.TryGetValue(c,out renderers)){
                foreach(var renderer in renderers)if(renderer)renderer.forceRenderingOff=false;
                hidden.Remove(c);
                Collider[] colliders;
                if(hiddenColliders.TryGetValue(c,out colliders)){
                    foreach(var collider in colliders)if(collider)collider.enabled=true;
                    hiddenColliders.Remove(c);
                }
            }
        }
        System.Collections.IEnumerator SpawnReplica(string id,string classId,Vector3 pos){
            try{
                var request=UWE.PrefabDatabase.GetPrefabAsync(classId);yield return request;
                GameObject prefab;
                if(closed || !link.Visible || !Player.main || (Player.main.transform.position-pos).sqrMagnitude>10000 ||
                    (Harvest.Active!=null && Harvest.Active.RetiredFish(id)) || encounters.ContainsKey(id) || !request.TryGetPrefab(out prefab) || !prefab || !prefab.GetComponent<Creature>())yield break;
                var staging=new GameObject("Dive Link wildlife staging");staging.SetActive(false);
                try{
                    var copy=UnityEngine.Object.Instantiate(prefab,pos,Quaternion.identity,staging.transform);
                    var entity=copy.GetComponent<LargeWorldEntity>();if(entity)UnityEngine.Object.DestroyImmediate(entity);
                    var uid=copy.GetComponent<PrefabIdentifier>();uid.Id=Guid.NewGuid().ToString("D");
                    var creature=copy.GetComponent<Creature>();
                    encounters[id]=creature;hostIds[creature]=id;replicas[id]=creature;
                    samples[creature]=Time.realtimeSinceStartup;
                    copy.SetActive(true);copy.transform.SetParent(null,true);
                }finally{UnityEngine.Object.Destroy(staging);}
            }finally{spawning.Remove(id);}
        }
        internal bool HiddenFish(Pickupable p){var c=p?p.GetComponent<Creature>():null;return c && hidden.ContainsKey(c);}
        Creature Resolve(string id,string classId,Vector3 pos){
            Creature existing;
            if(encounters.TryGetValue(id,out existing)){
                if(Free(existing))return existing;
                Forget(existing);
            }
            UniqueIdentifier uid;Creature chosen=null;
            if(UniqueIdentifier.TryGetIdentifier(id,out uid) && uid){
                var prefab=uid as PrefabIdentifier;
                if(prefab && prefab.ClassId==classId){
                    var exact=prefab.GetComponent<Creature>();
                    if(Free(exact) && !hostIds.ContainsKey(exact))chosen=exact;
                }
            }
            if(!chosen){
                float nearest=18f*18f;
                foreach(var c in loaded){
                    if(!c || hostIds.ContainsKey(c))continue;
                    float distance=(c.transform.position-pos).sqrMagnitude;
                    if(distance>=nearest)continue;
                    var prefab=c.GetComponent<PrefabIdentifier>();
                    if(!prefab || prefab.ClassId!=classId || !Free(c))continue;
                    var live=c.GetComponent<LiveMixin>();if(!live || !live.IsAlive())continue;
                    nearest=distance;chosen=c;
                }
            }
            if(!chosen && spawning.Add(id))runner.StartCoroutine(SpawnReplica(id,classId,pos));
            if(chosen){Reveal(chosen);unmatched.Remove(chosen);encounters[id]=chosen;hostIds[chosen]=id;}
            return chosen;
        }
        void Cleanup(){
            if(Time.realtimeSinceStartup<nextCleanup)return;
            float now=Time.realtimeSinceStartup;
            nextCleanup=now+1;
            foreach(var pair in replicas.ToArray()){
                float seen;
                if(pair.Value && samples.TryGetValue(pair.Value,out seen) && now-seen<5 && link.Visible)continue;
                if(pair.Value){Forget(pair.Value);UnityEngine.Object.Destroy(pair.Value.gameObject);}
                replicas.Remove(pair.Key);
            }
            var peer=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            foreach(var c in loaded){
                if(!c)continue;
                if(!link.Visible || !Player.main || hostIds.ContainsKey(c) || (peer-c.transform.position).sqrMagnitude>900 ||
                    (Player.main.transform.position-c.transform.position).sqrMagnitude>900 || !Free(c)){
                    Reveal(c);unmatched.Remove(c);continue;
                }
                if(hidden.ContainsKey(c) || !c.GetComponent<Pickupable>())continue;
                float since;
                if(!unmatched.TryGetValue(c,out since)){unmatched[c]=now;continue;}
                if(now-since<3)continue;
                var renderers=c.GetComponentsInChildren<Renderer>(true).Where(r=>!r.forceRenderingOff).ToArray();
                foreach(var renderer in renderers)renderer.forceRenderingOff=true;
                hidden[c]=renderers;
                var colliders=c.GetComponentsInChildren<Collider>(true).Where(col=>col.enabled).ToArray();
                foreach(var col in colliders)col.enabled=false;
                hiddenColliders[c]=colliders;
            }
            foreach(var c in hostIds.Keys.Where(c=>!c || !samples.ContainsKey(c) || Time.realtimeSinceStartup-samples[c]>6).ToArray())Forget(c);
        }
        bool Granted(Creature c){
            float until;return c && leases.TryGetValue(c,out until) && until>Time.realtimeSinceStartup;
        }
        internal bool Simulate(Creature c){
            if(!link.Visible)return true;
            float t;
            if(host)return !Granted(c) || !piloted.TryGetValue(c,out t) || t<Time.realtimeSinceStartup;
            return Granted(c) || !samples.TryGetValue(c,out t) || Time.realtimeSinceStartup-t>2;
        }
        internal void CheckBite(MeleeAttack attack){
            if(host || !link.Visible || !attack.canBitePlayer || !attack.mouth || !Granted(attack.creature))return;
            var player=Player.main;
            if(!player || !player.CanBeAttacked() || !attack.CanBite(player.gameObject))return;
            var jaw=attack.mouth.transform.position;
            if((jaw-player.transform.position).sqrMagnitude>16)return;
            foreach(var collider in player.GetComponentsInChildren<Collider>()){
                if(!collider.enabled || collider.isTrigger || attack.GetTarget(collider)!=player.gameObject)continue;
                if((collider.ClosestPoint(jaw)-jaw).sqrMagnitude>.04f)continue;
                attack.OnTouch(collider);return;
            }
        }
        string ReportPredator(){
            if(leases.Count==0 || !link.Visible)return ".";
            reportCursor=(reportCursor+1)%leases.Count;
            var creature=leases.ElementAt(reportCursor).Key;string id;
            if(!Granted(creature) || !hostIds.TryGetValue(creature,out id))return ".";
            return id+","+Pose(creature.transform);
        }
        static string Pose(Transform tr){
            var p=tr.position;var q=tr.rotation;
            return string.Format(culture,"{0:0.00},{1:0.00},{2:0.00},{3:0.000},{4:0.000},{5:0.000},{6:0.000}",p.x,p.y,p.z,q.x,q.y,q.z,q.w);
        }
        void ReadPredator(string report){
            if(report==".")return;
            var f=report.Split(',');Guid id;UniqueIdentifier uid;
            if(f.Length!=8 || !Guid.TryParseExact(f[0],"D",out id) || !UniqueIdentifier.TryGetIdentifier(f[0],out uid) || !uid)return;
            var c=uid.GetComponent<Creature>();if(!Granted(c))return;
            var n=new float[7];
            for(int i=0;i<n.Length;i++)if(!float.TryParse(f[i+1],NumberStyles.Float,culture,out n[i]) || !(Math.Abs(n[i])<100000))return;
            var point=new Vector3(n[0],n[1],n[2]);var q=new Quaternion(n[3],n[4],n[5],n[6]);
            var guest=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            if((point-guest).sqrMagnitude>2500 || (point-c.transform.position).sqrMagnitude>400 || Math.Abs(Quaternion.Dot(q,q)-1)>.03f)return;
            c.transform.SetPositionAndRotation(point,q);piloted[c]=Time.realtimeSinceStartup+1.5f;
        }
        struct AnimalPose {internal Vector3 point;internal Quaternion rotation;internal float time;}
        sealed class Track {
            internal readonly List<AnimalPose> poses=new List<AnimalPose>(8);
            internal float offset=float.PositiveInfinity,received;
            internal Rigidbody body;
            internal Locomotion motion;
            RigidbodyInterpolation interpolation;
            bool wasKinematic,wasEnabled,following;
            internal void TakeOver(Creature c){
                if(following)return;
                body=c.GetComponent<Rigidbody>();motion=c.GetComponent<Locomotion>();
                wasKinematic=body && body.isKinematic;wasEnabled=motion && motion.enabled;
                if(motion)motion.enabled=false;
                if(body){
                    interpolation=body.interpolation;body.interpolation=RigidbodyInterpolation.None;
                    body.isKinematic=true;
                }
                following=true;
            }
            internal void Release(){
                if(!following)return;
                if(body){body.isKinematic=wasKinematic;body.interpolation=interpolation;}
                if(motion)motion.enabled=wasEnabled;
                following=false;poses.Clear();offset=float.PositiveInfinity;
            }
        }
        readonly Dictionary<Creature,Track> tracks=new Dictionary<Creature,Track>();
        void ReleaseTrack(Creature c){
            Track track;if(tracks.TryGetValue(c,out track)){track.Release();tracks.Remove(c);}
        }
        internal void Clear(){
            closed=true;
            foreach(var c in hidden.Keys.ToArray())Reveal(c);
            foreach(var c in replicas.Values)if(c)UnityEngine.Object.Destroy(c.gameObject);
            replicas.Clear();
            foreach(var track in tracks.Values)track.Release();
            tracks.Clear();Worm.Clear();link.WildlifeIn=null;link.WildlifeOut=null;
        }
        internal void Animate(){
            Worm.Tick();
            if(host)return;
            Cleanup();
            float now=Time.realtimeSinceStartup;
            foreach(var pair in tracks){
                var c=pair.Key;var track=pair.Value;
                if(!link.Visible || !c || now-track.received>1.5f){track.Release();continue;}
                var poses=track.poses;if(poses.Count==0)continue;
                // Offset includes the fastest observed one-way delivery. Predict only a short distance
                // beyond the newest sample; the coast below bounds movement during a loss burst.
                float play=now-track.offset+.035f;
                while(poses.Count>2 && poses[1].time<=play)poses.RemoveAt(0);
                var a=poses[0];var b=poses.Count>1?poses[1]:a;
                float weight=Mathf.InverseLerp(a.time,b.time,play);
                var target=Vector3.Lerp(a.point,b.point,weight);
                if(play>b.time && b.time-a.time>.02f && b.time-a.time<1.5f){
                    var velocity=Vector3.ClampMagnitude((b.point-a.point)/(b.time-a.time),12);
                    // Use the host sample interval so late packet delivery cannot reverse the estimated velocity.
                    float coast=.30f*(1-Mathf.Exp(-(play-b.time)/.30f));
                    target+=velocity*coast;
                }
                var facing=Quaternion.Slerp(a.rotation,b.rotation,weight);
                float blend=1-Mathf.Exp(-55*Time.unscaledDeltaTime);
                var point=Vector3.Lerp(c.transform.position,target,blend);
                c.transform.SetPositionAndRotation(point,Quaternion.Slerp(c.transform.rotation,facing,blend));
            }
        }
        internal IEnumerable<string> Out(){
            if(!host || !link.Visible || SharedStation.Active==null || SharedStation.Active.WorldId==null)yield break;
            Vector3 peer=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            if(Time.realtimeSinceStartup>=nextScan){
                nextScan=Time.realtimeSinceStartup+1;
                foreach(var animal in wounded.Keys.Where(c=>!c || wounded[c]<Time.realtimeSinceStartup).ToArray())wounded.Remove(animal);
                nearby.Clear();
                nearby.AddRange(loaded.Where(c=>c && (c.transform.position-peer).sqrMagnitude<6400 && Free(c))
                    .OrderBy(c=>(c.transform.position-peer).sqrMagnitude));
            }
            if(wounded.Count>0){
                urgentCursor=(urgentCursor+1)%wounded.Count;
                var injured=wounded.ElementAt(urgentCursor).Key;
                if(injured && !nearby.Contains(injured) && (injured.transform.position-peer).sqrMagnitude<8100){
                    var record=AnimalRecord(injured,peer);if(record!=null)yield return record;
                }
            }
            // Keep the nearest school responsive while continuing to serve animals that
            // swim past it. Starving a previously bound animal re-enables its local AI.
            int close=Math.Min(32,nearby.Count);
            int far=nearby.Count-close, rotating=Math.Min(16,far);
            for(int i=0;i<close+rotating;i++){
                var animal=nearby[i<close?i:close+(farCursor+i-close)%far];
                if(!animal || !animal.isActiveAndEnabled)continue;
                var record=AnimalRecord(animal,peer);if(record!=null)yield return record;
            }
            farCursor=far==0?0:(farCursor+rotating)%far;
        }
        string AnimalRecord(Creature creature,Vector3 peer){
            var uid=creature.GetComponent<PrefabIdentifier>();var health=creature.GetComponent<LiveMixin>();
            Guid id;if(!uid || !health || !Guid.TryParse(uid.Id,out id) || health.health<=0)return null;
            var t=creature.transform;
            float guestDistance=Vector3.Distance(t.position,peer);
            bool delegateAI=guestDistance<30 && Player.main && Vector3.Distance(t.position,Player.main.transform.position)>guestDistance+8 &&
                creature.GetComponentInChildren<MeleeAttack>() && health.IsAlive();
            if(delegateAI)leases[creature]=Time.realtimeSinceStartup+2.5f;
            else leases.Remove(creature);
            return SharedStation.Active.WorldId+","+id.ToString("D")+","+uid.ClassId+","+Pose(t)+","+
                health.health.ToString("R",culture)+","+(delegateAI?"1":"0")+","+Time.realtimeSinceStartup.ToString("R",culture);
        }
        internal void In(string data){
            if(host)return;Cleanup();foreach(string record in data.Split('|'))ReadAnimal(record);
        }
        void ReadAnimal(string data){if(data==".")return;
            var f=data.Split(',');Guid id;
            if((f.Length<11 || f.Length>13) || f[0]!=SharedStation.Active.WorldId || !Guid.TryParseExact(f[1],"D",out id))return;
            var v=new float[8];
            for(int i=0;i<v.Length;i++)if(!float.TryParse(f[i+3],NumberStyles.Float,culture,out v[i])||!(Math.Abs(v[i])<100000))return;
            var pos=new Vector3(v[0],v[1],v[2]);var rot=new Quaternion(v[3],v[4],v[5],v[6]);
            if((Player.main.transform.position-pos).sqrMagnitude>10000 || Math.Abs(Quaternion.Dot(rot,rot)-1)>.03f || v[7]<=0)return;
            if(Harvest.Active!=null && Harvest.Active.RetiredFish(f[1]))return;
            var creature=Resolve(f[1],f[2],pos);if(!creature)return;
            var health=creature.GetComponent<LiveMixin>();if(!health || !health.IsAlive() || v[7]>health.maxHealth)return;
            bool localAI=f.Length>=12 && f[11]=="1" && (pos-Player.main.transform.position).sqrMagnitude<2500;
            if(localAI)ReleaseTrack(creature);
            else{
                Track track;float now=Time.realtimeSinceStartup;
                float sent=now;
                if(f.Length==13 && (!float.TryParse(f[12],NumberStyles.Float,culture,out sent) || !(sent>=0 && sent<1e9f)))return;
                if(!tracks.TryGetValue(creature,out track))tracks[creature]=track=new Track();
                track.TakeOver(creature);
                var poses=track.poses;
                if(poses.Count>0 && sent<=poses[poses.Count-1].time)return;
                if(poses.Count==8)poses.RemoveAt(0);
                poses.Add(new AnimalPose{point=pos,rotation=rot,time=sent});
                track.offset=Mathf.Min(track.offset,now-sent);track.received=now;
            }
            if(localAI)leases[creature]=Time.realtimeSinceStartup+2.5f;else leases.Remove(creature);
            health.health=v[7];samples[creature]=Time.realtimeSinceStartup;
        }
    }
    [HarmonyPatch(typeof(MeleeAttack),"ManagedUpdate")]
    static class GuestPredatorContact{
        static void Postfix(MeleeAttack __instance){if(Wildlife.Active!=null)Wildlife.Active.CheckBite(__instance);}
    }
    [HarmonyPatch(typeof(LiveMixin),"Kill")]
    static class SharedCreatureDeath{
        static void Prefix(LiveMixin __instance,DamageType __0){if(Wildlife.Active!=null)Wildlife.Active.OnDeath(__instance,__0);}
    }
    [HarmonyPatch(typeof(LiveMixin),"TakeDamage")]
    static class SharedCreatureHit{
        static void Postfix(LiveMixin __instance,float __state){if(Wildlife.Active!=null)Wildlife.Active.OnDamaged(__instance,__state);}
        static bool Prefix(LiveMixin __instance,float __0,DamageType __2,GameObject __3,out float __state){
            __state=__instance.health;
            return Wildlife.Active==null || !Player.main || Wildlife.Active.LocalHit(__instance,__0,__2,__3);
        }
    }
    [HarmonyPatch(typeof(Creature),"ScheduledUpdate")]
    static class SharedCreatureAI{static bool Prefix(Creature __instance){return Wildlife.Active==null||Wildlife.Active.Simulate(__instance);}}
    [HarmonyPatch(typeof(Creature),"OnEnable")]
    static class CreatureLoaded{static void Postfix(Creature __instance){if(Wildlife.Active!=null)Wildlife.Active.Observe(__instance,true);}}
    [HarmonyPatch(typeof(Creature),"OnDisable")]
    static class CreatureUnloaded{static void Prefix(Creature __instance){if(Wildlife.Active!=null)Wildlife.Active.Observe(__instance,false);}}
}
