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
        public bool[] unpowered;
        internal static readonly FieldInfo Levels=AccessTools.Field(typeof(BaseFloodSim),"cellWaterLevel");
        internal static HabitatState Read(string key,Base habitat){
            var relay=habitat.GetComponent<PowerRelay>();var flood=habitat.GetComponent<BaseFloodSim>();
            var grid=flood?Levels.GetValue(flood) as float[]:null;
            return new HabitatState{id=key,power=relay?relay.GetPower():0,capacity=relay?relay.GetMaxPower():0,
                online=relay && relay.IsPowered(),status=relay?(int)relay.GetPowerStatus():0,
                unpowered=habitat.unpowered==null || habitat.unpowered.Length>4096?null:(bool[])habitat.unpowered.Clone(),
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
                if(relay){
                    bool wasOnline=relay.IsPowered();var previous=relay.GetPowerStatus();
                    relays[relay]=u;powered.SetValue(relay,u.online);powerStatus.SetValue(relay,(PowerSystem.Status)u.status);
                    if(previous!=(PowerSystem.Status)u.status)relay.powerStatusEvent.Trigger(relay);
                    if(wasOnline!=u.online)(u.online?relay.powerUpEvent:relay.powerDownEvent).Trigger(relay);
                }
                if(u.unpowered!=null && b.unpowered!=null && b.unpowered.Length==u.unpowered.Length){
                    for(int i=0;i<u.unpowered.Length;i++){
                        if(b.unpowered[i]!=u.unpowered[i] && CanSwitchCell(b,i)){
                            applyingCell=true;
                            try{b.SetPowered(b.GetCellPointFromIndex(i),!u.unpowered[i]);}
                            finally{applyingCell=false;}
                        }
                    }
                }
                var flood=b.GetComponent<BaseFloodSim>();if(flood && u.water.Length>0){
                    var grid=HabitatState.Levels.GetValue(flood) as float[];
                    if(grid!=null && grid.Length==u.water.Length){Array.Copy(u.water,grid,grid.Length);floods[flood]=u;}
                }
            }
        }
        bool applyingCell;
        static readonly FieldInfo cellLighting=AccessTools.Field(typeof(Base),"cellLighting");
        internal static bool CanSwitchCell(Base habitat,int index){
            var lights=(BaseCellLighting[])cellLighting.GetValue(habitat);
            return index>=0 && lights!=null && index<lights.Length && lights[index];
        }
        // A change elsewhere in the grid does not move this switch. Reject an
        // old index if the grid has been resized, offset or its room replaced.
        static bool SameLightingCell(Base habitat,FloorPlan snapshot,int index){
            var size=habitat.GetSize();
            return size==new Int3(snapshot.sx,snapshot.sy,snapshot.sz) &&
                habitat.anchor==new Int3(snapshot.ax,snapshot.ay,snapshot.az) &&
                habitat.cellOffset==new Int3(snapshot.ox,snapshot.oy,snapshot.oz) &&
                index>=0 && index<snapshot.cells.Length && habitat.cells!=null && index<habitat.cells.Length &&
                (int)habitat.cells[index]==snapshot.cells[index] && habitat.isGlass[index]==snapshot.glass[index];
        }
        internal bool SwitchCell(Base habitat,Int3 point,bool enabled){
            if(host || applyingCell || Applying || closed || World==null || habitat.isGhost)return true;
            string id=BaseKey(habitat),revision;
            if(!revisions.TryGetValue(id,out revision))return true;
            var plan=FloorPlan.Read(habitat,id);if(plan==null)return false;
            Queue(Raw(habitat),"cell:"+revision+":"+habitat.GetCellIndex(point)+":"+(enabled?"1":"0")+":"+Guid.NewGuid().ToString("N"),
                new StationView{world=World,bases=new[]{plan},boxes=new BoxView[0],items=new ItemView[0]});
            return false;
        }
        internal bool PowerReading(PowerRelay relay,bool maximum,ref float reading){
            HabitatState u;if(host||!relays.TryGetValue(relay,out u))return true;
            reading=maximum?u.capacity:u.power;return false;
        }
        internal bool LocalPower(PowerRelay r){return host||!relays.ContainsKey(r);}
        internal bool LocalFlood(BaseFloodSim f){return host||!floods.ContainsKey(f);}
    }
    [HarmonyPatch(typeof(Base),"SetPowered")]
    static class SharedCellSwitch {
        static bool Prefix(Base __instance,Int3 __0,bool __1){
            return Construction.Active==null || Construction.Active.SwitchCell(__instance,__0,__1);
        }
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
