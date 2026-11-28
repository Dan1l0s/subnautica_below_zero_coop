using System;
using UnityEngine;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;

namespace BelowZeroDive
{
    public sealed class HabitatState{
        public string id;
        public bool online;
        public int status;
        public float power,capacity;
        public float[] water;
        internal static readonly FieldInfo Levels=AccessTools.Field(typeof(BaseFloodSim),"cellWaterLevel");
        internal static HabitatState Read(string key,Base habitat){
            var relay=habitat.GetComponent<PowerRelay>();var flood=habitat.GetComponent<BaseFloodSim>();
            var grid=flood?Levels.GetValue(flood) as float[]:null;
            return new HabitatState{id=key,power=relay?relay.GetPower():0,capacity=relay?relay.GetMaxPower():0,
                online=relay && relay.IsPowered(),status=relay?(int)relay.GetPowerStatus():0,
                water=grid!=null && grid.Length<=4096?(float[])grid.Clone():new float[0]};
        }
    }
    public sealed partial class Construction{
        readonly Dictionary<PowerRelay,HabitatState> relays=new Dictionary<PowerRelay,HabitatState>();
        readonly Dictionary<BaseFloodSim,HabitatState> floods=new Dictionary<BaseFloodSim,HabitatState>();
        static readonly FieldInfo powered=AccessTools.Field(typeof(PowerRelay),"isPowered"),powerStatus=AccessTools.Field(typeof(PowerRelay),"powerStatus");
        internal void ApplyUtilities(){
            if(host||latest==null||latest.utilities==null)return;
            relays.Clear();floods.Clear();
            foreach(var u in latest.utilities){
                Base b;if(!habitats.TryGetValue(u.id,out b)||!b)continue;
                var relay=b.GetComponent<PowerRelay>();
                if(relay){relays[relay]=u;powered.SetValue(relay,u.online);powerStatus.SetValue(relay,(PowerSystem.Status)u.status);}
                var flood=b.GetComponent<BaseFloodSim>();if(flood && u.water.Length>0){
                    var grid=HabitatState.Levels.GetValue(flood) as float[];
                    if(grid!=null && grid.Length==u.water.Length){Array.Copy(u.water,grid,grid.Length);floods[flood]=u;}
                }
            }
        }
        internal bool PowerReading(PowerRelay relay,bool maximum,ref float reading){
            HabitatState u;if(host||!relays.TryGetValue(relay,out u))return true;
            reading=maximum?u.capacity:u.power;return false;
        }
        internal bool LocalPower(PowerRelay r){return host||!relays.ContainsKey(r);}
        internal bool LocalFlood(BaseFloodSim f){return host||!floods.ContainsKey(f);}
    }
    [HarmonyPatch(typeof(PowerRelay),"GetPower")]
    static class SharedPowerReading{static bool Prefix(PowerRelay __instance,ref float __result){return Construction.Active==null||Construction.Active.PowerReading(__instance,false,ref __result);}}
    [HarmonyPatch(typeof(PowerRelay),"GetMaxPower")]
    static class SharedCapacity{static bool Prefix(PowerRelay __instance,ref float __result){return Construction.Active==null||Construction.Active.PowerReading(__instance,true,ref __result);}}
    [HarmonyPatch(typeof(PowerRelay),"UpdatePowerState")]
    static class MirrorPowerState{static bool Prefix(PowerRelay __instance){return Construction.Active==null||Construction.Active.LocalPower(__instance);}}
    [HarmonyPatch(typeof(BaseFloodSim),"Step")]
    static class FloodStep{static bool Prefix(BaseFloodSim __instance){return Construction.Active==null||Construction.Active.LocalFlood(__instance);}}
    [HarmonyPatch(typeof(BaseFloodSim),"AddLeaks")]
    static class FloodIngress{static bool Prefix(BaseFloodSim __instance){return Construction.Active==null||Construction.Active.LocalFlood(__instance);}}
    [HarmonyPatch(typeof(BaseFloodSim),"ApplyDraining")]
    static class FloodDrain{static bool Prefix(BaseFloodSim __instance){return Construction.Active==null||Construction.Active.LocalFlood(__instance);}}
}
