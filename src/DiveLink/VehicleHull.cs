using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class Fleet
    {
        readonly Dictionary<string,float> hulls=new Dictionary<string,float>();
        readonly Queue<string> hullChanges=new Queue<string>();
        string hullRequest {get{return hullChanges.Count==0?".":hullChanges.Peek();}}
        string hullAck=".";
        static LiveMixin Hull(Component c){return c?c.GetComponent<LiveMixin>():null;}
        static string HullRow(Craft craft){
            var hull=Hull(craft.c);
            return hull && hull.health>0?"/"+F(hull.health):"/";
        }
        void ReadHull(string id,string field){
            float hp;
            if(float.TryParse(field,NumberStyles.Float,CultureInfo.InvariantCulture,out hp) && hp>0 && hp<=100000)hulls[id]=hp;
        }
        void ApplyHull(Craft craft){
            var hull=Hull(craft.c);if(!hull)return;
            hullIds[hull]=craft.id;
            float hp;
            if(!hulls.TryGetValue(craft.id,out hp) || hullChanges.Any(w=>w.Split(',')[1]==craft.id))return;
            if(hull.health>0 && hp<=hull.maxHealth)hull.health=hp;
        }
        internal bool AllowVehicleDamage(LiveMixin hull,float damage,DamageType cause){
            string id;
            if(host || !hullIds.TryGetValue(hull,out id))return true;
            Craft craft;
            if(cause==DamageType.Collide && link.Visible && damage>0 && damage<=hull.maxHealth*2 &&
                list.TryGetValue(id,out craft) && riding && riding==craft.c && hull.health>0){
                hullChanges.Enqueue(Guid.NewGuid().ToString("N")+","+id+","+F(hull.health)+","+F(Math.Max(0,hull.health-damage)));
            }
            return false;
        }
        internal void GuestWeld(LiveMixin hull,float previous){
            if(host || !link.Visible || !hull || hull.health<=previous)return;
            var craft=list.Values.FirstOrDefault(v=>v.c && Hull(v.c)==hull);
            if(craft==null)return;
            hullChanges.Enqueue(Guid.NewGuid().ToString("N")+","+craft.id+","+F(previous)+","+F(hull.health));
        }
        void ConfirmHullChange(string answer){
            var fields=answer.Split(',');
            if(fields.Length!=2 || !hullRequest.StartsWith(fields[0]+",",StringComparison.Ordinal))return;
            var id=hullChanges.Dequeue().Split(',')[1];
            ReadHull(id,fields[1]);
            Craft craft;if(list.TryGetValue(id,out craft) && craft.c)ApplyHull(craft);
        }
        void AcceptHullChange(string message){
            var f=message.Split(',');
            if(f.Length!=4 || !CargoStore.Identifier(f[0]) || hullAck.StartsWith(f[0]+",",StringComparison.Ordinal))return;
            Craft craft;float before,after;
            if(!list.TryGetValue(f[1],out craft) || !craft.c){hullAck=f[0]+",.";return;}
            if(
                !float.TryParse(f[2],NumberStyles.Float,CultureInfo.InvariantCulture,out before) ||
                !float.TryParse(f[3],NumberStyles.Float,CultureInfo.InvariantCulture,out after))return;

            var hull=Hull(craft.c);
            hullAck=f[0]+","+(hull?F(hull.health):".");
            var position=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            if(!hull || hull.health<=0 || (position-craft.c.transform.position).sqrMagnitude>144 ||
                !(before>0 && before<=hull.maxHealth && after>=0 && after<=hull.maxHealth))return;
            if(after<before && craft.helm.Driver==link.PeerProfile && craft.helm.Until>Now){
                hull.TakeDamage(before-after,craft.c.transform.position,DamageType.Collide,null);
            }else if(after>before && after-before<=100 && Math.Abs(hull.health-before)<.05f){
                hull.AddHealth(after-before);
            }
            hullAck=f[0]+","+(hull?F(hull.health):"0");
        }
    }
    [HarmonyPatch(typeof(LiveMixin),"TakeDamage")]
    static class ReplicaVehicleDamage
    {
        static bool Prefix(LiveMixin __instance,float __0,DamageType __2){
            return Fleet.Active==null || Fleet.Active.AllowVehicleDamage(__instance,__0,__2);
        }
    }
    [HarmonyPatch(typeof(Welder),"Weld")]
    static class VehicleWelder
    {
        static void Prefix(LiveMixin ___activeWeldTarget,out float __state){__state=___activeWeldTarget?___activeWeldTarget.health:0;}
        static void Postfix(LiveMixin ___activeWeldTarget,float __state){
            if(Fleet.Active!=null && __state>0)Fleet.Active.GuestWeld(___activeWeldTarget,__state);
        }
    }
}
