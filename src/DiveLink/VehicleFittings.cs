using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class Fleet {
        readonly Dictionary<PowerRelay,string> cabRelays=new Dictionary<PowerRelay,string>();
        internal bool RelayPower(PowerRelay relay,ref bool result){
            string key;
            return host || !cabRelays.TryGetValue(relay,out key) || !remotePower.TryGetValue(key,out result);
        }
        static string CabLightSetting(Component craft){
            var lights=craft is SeaTruckMotor?craft.GetComponentInChildren<SeaTruckLights>(true):null;
            return lights?(lights.lightsActive?"1":"0"):".";
        }
        static void SetCabLights(Component craft,string setting){
            if(setting!="0" && setting!="1")return;
            var lights=craft.GetComponentInChildren<SeaTruckLights>(true);
            if(lights)lights.lightsActive=setting=="1";
        }
        static Equipment Loadout(Component vehicle){
            var suit=vehicle as Exosuit;if(suit)return suit.modules;
            var truck=vehicle as SeaTruckMotor;if(truck && truck.upgrades)return truck.upgrades.modules;
            var bike=vehicle as Hoverbike;return bike?bike.modules:null;
        }
        static readonly EquipmentType[] fittingTypes={EquipmentType.ExosuitArm,EquipmentType.ExosuitModule,EquipmentType.SeaTruckModule,EquipmentType.HoverbikeModule,EquipmentType.VehicleModule};
        static string[] Slots(Equipment equipment){
            var slots=new List<string>();
            var group=new List<string>();
            foreach(var type in fittingTypes){equipment.GetSlots(type,group);slots.AddRange(group);}
            return slots.Distinct().OrderBy(slot=>slot,StringComparer.Ordinal).ToArray();
        }
        readonly Dictionary<SeaTruckTeleporter,bool> teleportBuilt=new Dictionary<SeaTruckTeleporter,bool>();
        internal bool TeleportBuilt(SeaTruckTeleporter tele,ref bool result){
            return host || !teleportBuilt.TryGetValue(tele,out result);
        }
        static string ModulePower(Craft craft){
            if(craft.tech==TechType.SeaTruckTeleportationModule){
                var tele=craft.c.GetComponentInChildren<SeaTruckTeleporter>(true);
                if(tele)return "/"+(tele.isPowered?"1":"0")+"/"+(tele.isConstructed?"1":"0");
            }
            if(craft.tech==TechType.SeaTruckAquariumModule){
                var tank=craft.c.GetComponentInChildren<SeaTruckAquarium>(true);
                if(tank && tank.relay)return "/"+(tank.relay.IsPowered()?"1":"0");
            }
            return "";
        }
        void ReadModulePower(Craft craft,string[] values){
            if(values.Length<3 || (values[2]!="1" && values[2]!="0"))return;
            PowerRelay relay=null;
            if(craft.tech==TechType.SeaTruckAquariumModule){
                var tank=craft.c.GetComponentInChildren<SeaTruckAquarium>(true);if(tank)relay=tank.relay;
            }else if(craft.tech==TechType.SeaTruckTeleportationModule && values.Length==4){
                var tele=craft.c.GetComponentInChildren<SeaTruckTeleporter>(true);
                if(tele){relay=tele.relay;teleportBuilt[tele]=values[3]=="1";}
            }
            if(relay){cabRelays[relay]=craft.id;remotePower[craft.id]=values[2]=="1";}
        }
        static string FittingsRow(Craft craft){
            var eq=Loadout(craft.c);if(eq==null)return "";
            return "/"+string.Join(":",Slots(eq).Select(slot=>((int)eq.GetTechTypeInSlot(slot)).ToString()).ToArray());
        }
        readonly Dictionary<Equipment,string> desiredFittings=new Dictionary<Equipment,string>();
        readonly HashSet<Equipment> fitting=new HashSet<Equipment>();
        Equipment applyingFitting;
        internal bool LockedFitting(Equipment eq,string slot){
            return eq!=applyingFitting && ((desiredFittings.ContainsKey(eq) && Array.IndexOf(fittingTypes,Equipment.GetSlotType(slot))>=0) || (chargers.ContainsKey(eq) && ChargerSlot(Equipment.GetSlotType(slot))));
        }
        void ReceiveFittings(Craft craft,string specification){
            var eq=Loadout(craft.c);if(eq==null)return;
            desiredFittings[eq]=specification;
            if(fitting.Contains(eq) || FittingsRow(craft)=="/"+specification)return;
            fitting.Add(eq);runner.StartCoroutine(ApplyFittings(craft,eq,specification));
        }
        IEnumerator ApplyFittings(Craft craft,Equipment eq,string specification){
            try{
                var slots=Slots(eq);var types=specification.Split(':');if(types.Length!=slots.Length)yield break;
                for(int i=0;i<slots.Length;i++){
                    string slot=slots[i];int value;if(!int.TryParse(types[i],out value))yield break;
                    var tech=(TechType)value;if(eq.GetTechTypeInSlot(slot)==tech)continue;
                    GameObject prefab=null;
                    if(tech!=TechType.None){
                        if(!Equipment.IsCompatible(TechData.GetEquipmentType(tech),Equipment.GetSlotType(slot)))yield break;
                        var asset=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return asset;
                        prefab=asset.GetResult();if(!prefab)yield break;
                    }
                    if(closed || !craft.c || desiredFittings[eq]!=specification)yield break;
                    applyingFitting=eq;
                    try{
                        var old=eq.RemoveItem(slot,false,false);if(old!=null)UnityEngine.Object.Destroy(old.item.gameObject);
                        if(prefab){
                            var obj=CraftData.InstantiateFromPrefab(prefab,tech,true);
                            var pickup=obj.GetComponent<Pickupable>();if(host)pickup.GetComponent<UniqueIdentifier>().Id=ProjectionId(craft.id,slot);
                            pickup.Pickup(false);
                            if(!eq.AddItem(slot,new InventoryItem(pickup),false))UnityEngine.Object.Destroy(obj);
                        }
                    }finally{applyingFitting=null;}
                }
            }finally{fitting.Remove(eq);}
        }
    }
    [HarmonyPatch(typeof(SeaTruckAquarium),"Collect")]
    static class SharedAquariumCatch{
        static bool Prefix(SeaTruckAquarium __instance,Pickupable __0){return Harvest.Active==null || Harvest.Active.AquariumCollect(__instance,__0);}
    }
    [HarmonyPatch(typeof(SeaTruckTeleporter),"get_isConstructed")]
    static class SharedTeleporterReady{
        static bool Prefix(SeaTruckTeleporter __instance,ref bool __result){return Fleet.Active==null || Fleet.Active.TeleportBuilt(__instance,ref __result);}
    }
    [HarmonyPatch(typeof(PowerRelay),"IsPowered")]
    static class SharedCabLightingPower{
        static bool Prefix(PowerRelay __instance,ref bool __result){return Fleet.Active==null || Fleet.Active.RelayPower(__instance,ref __result);}
    }
    [HarmonyPatch(typeof(Equipment),"AddItem",new[]{typeof(string),typeof(InventoryItem),typeof(bool)})]
    static class GuardFittingInstall{
        static bool Prefix(Equipment __instance,string __0){return Fleet.Active==null || !Fleet.Active.LockedFitting(__instance,__0);}
    }
    [HarmonyPatch(typeof(Equipment),"RemoveItem",new[]{typeof(string),typeof(bool),typeof(bool)})]
    static class GuardFittingRemoval{
        static bool Prefix(Equipment __instance,string __0){return Fleet.Active==null || !Fleet.Active.LockedFitting(__instance,__0);}
    }
}
