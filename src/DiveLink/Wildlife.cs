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
        readonly DiveLink link;
        readonly HashSet<Creature> loaded=new HashSet<Creature>();
        readonly Dictionary<Creature,float> samples=new Dictionary<Creature,float>();
        readonly Dictionary<string,Creature> encounters=new Dictionary<string,Creature>(StringComparer.Ordinal);
        readonly Dictionary<Creature,string> hostIds=new Dictionary<Creature,string>();
        float nextCleanup;
        readonly List<Creature> nearby=new List<Creature>();
        float nextScan;
        int cursor;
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
            var creature=health.GetComponent<Creature>();if(!creature || Simulate(creature))return true;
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
        internal string Frame(){
            if(!host)return hits.Count==0?".":hits.Peek();
            string death=".";
            if(deaths.Count>0){deathCursor=(deathCursor+1)%deaths.Count;death=deaths.ElementAt(deathCursor);}
            return replied+"~"+Out()+"~"+death;
        }
        internal void Receive(string frame){
            if(host){ReceiveHit(frame);return;}
            var parts=frame.Split('~');if(parts.Length!=3)return;
            if(hits.Count>0 && hits.Peek().StartsWith(parts[0]+",",StringComparison.Ordinal))hits.Dequeue();
            In(parts[1]);ApplyDeath(parts[2]);
        }
        static readonly CultureInfo culture=CultureInfo.InvariantCulture;
        internal Wildlife(bool host,DiveLink link,MonoBehaviour runner){this.host=host;this.link=link;
            if(host)runner.StartCoroutine(LoadKnives());
            foreach(var c in UnityEngine.Object.FindObjectsOfType<Creature>())Observe(c,true);
        }
        internal void Observe(Creature c,bool enabled){
            if(enabled)loaded.Add(c);
            else{loaded.Remove(c);Forget(c);}
        }
        void Forget(Creature c){
            string id;
            if(hostIds.TryGetValue(c,out id)){hostIds.Remove(c);encounters.Remove(id);}
            samples.Remove(c);
        }
        static bool Free(Creature c){
            if(!c || !c.isActiveAndEnabled || c.GetComponentInParent<SubRoot>() || c.GetComponentInParent<SeaTruckSegment>() ||
                c.GetComponentInParent<WaterPark>() || c.GetComponentInParent<Player>())return false;
            var pickup=c.GetComponent<Pickupable>();
            return !pickup || (!pickup.attached && (!Inventory.main || !Inventory.main.container.Contains(pickup)));
        }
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
                    if(Free(exact)){Forget(exact);chosen=exact;}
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
            if(chosen){encounters[id]=chosen;hostIds[chosen]=id;}
            return chosen;
        }
        void Cleanup(){
            if(Time.realtimeSinceStartup<nextCleanup)return;
            nextCleanup=Time.realtimeSinceStartup+1;
            foreach(var c in hostIds.Keys.Where(c=>!c || !samples.ContainsKey(c) || Time.realtimeSinceStartup-samples[c]>6).ToArray())Forget(c);
        }
        internal bool Simulate(Creature c){
            float last;
            return host || !link.Visible || !samples.TryGetValue(c,out last) || Time.realtimeSinceStartup-last>2;
        }
        internal string Out(){
            if(!host||!link.Visible || SharedStation.Active.WorldId==null)return ".";
            Vector3 peer=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            if(Time.realtimeSinceStartup>=nextScan){
                nextScan=Time.realtimeSinceStartup+1;
                nearby.Clear();
                nearby.AddRange(loaded.Where(c=>c && (c.transform.position-peer).sqrMagnitude<6400 && Free(c))
                    .OrderBy(c=>(c.transform.position-peer).sqrMagnitude).Take(10));
            }
            if(nearby.Count==0)return ".";
            cursor=(cursor+1)%nearby.Count;var creature=nearby[cursor];if(!creature)return ".";
            var uid=creature.GetComponent<PrefabIdentifier>();var health=creature.GetComponent<LiveMixin>();
            Guid id;if(!uid || !health || !Guid.TryParse(uid.Id,out id) || health.health<=0)return ".";
            var t=creature.transform;var p=t.position;var q=t.rotation;
            return string.Join(",",new[]{SharedStation.Active.WorldId,id.ToString("D"),uid.ClassId,
                p.x.ToString("R",culture),p.y.ToString("R",culture),p.z.ToString("R",culture),
                q.x.ToString("R",culture),q.y.ToString("R",culture),q.z.ToString("R",culture),q.w.ToString("R",culture),health.health.ToString("R",culture)});
        }
        internal void In(string data){
            if(host)return;Cleanup();if(data==".")return;
            var f=data.Split(',');Guid id;
            if(f.Length!=11 || f[0]!=SharedStation.Active.WorldId || !Guid.TryParseExact(f[1],"D",out id))return;
            var v=new float[8];
            for(int i=0;i<v.Length;i++)if(!float.TryParse(f[i+3],NumberStyles.Float,culture,out v[i])||!(Math.Abs(v[i])<100000))return;
            var pos=new Vector3(v[0],v[1],v[2]);var rot=new Quaternion(v[3],v[4],v[5],v[6]);
            if((Player.main.transform.position-pos).sqrMagnitude>10000 || Math.Abs(Quaternion.Dot(rot,rot)-1)>.03f || v[7]<=0)return;
            var creature=Resolve(f[1],f[2],pos);if(!creature)return;
            var health=creature.GetComponent<LiveMixin>();if(!health || !health.IsAlive() || v[7]>health.maxHealth)return;
            creature.transform.SetPositionAndRotation(pos,rot);
            health.health=v[7];samples[creature]=Time.realtimeSinceStartup;
        }
    }
    [HarmonyPatch(typeof(LiveMixin),"Kill")]
    static class SharedCreatureDeath{
        static void Prefix(LiveMixin __instance,DamageType __0){if(Wildlife.Active!=null)Wildlife.Active.OnDeath(__instance,__0);}
    }
    [HarmonyPatch(typeof(LiveMixin),"TakeDamage")]
    static class SharedCreatureHit{
        static bool Prefix(LiveMixin __instance,float __0,DamageType __2,GameObject __3){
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
