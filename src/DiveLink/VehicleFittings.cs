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
        static string[] ArmSlots(Equipment eq){
            var slots=new List<string>();eq.GetSlots(EquipmentType.ExosuitArm,slots);
            return slots.OrderBy(slot=>slot,StringComparer.Ordinal).ToArray();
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
        static string ArmRow(Craft craft){
            var suit=craft.c as Exosuit;if(!suit || suit.modules==null)return "";
            return "/"+string.Join(":",ArmSlots(suit.modules).Select(slot=>((int)suit.modules.GetTechTypeInSlot(slot)).ToString()).ToArray());
        }
        readonly Dictionary<Equipment,string> desiredArms=new Dictionary<Equipment,string>();
        readonly HashSet<Equipment> fitting=new HashSet<Equipment>();
        Equipment applyingArm;
        internal bool LockedArm(Equipment eq,string slot){
            return !host && eq!=applyingArm && desiredArms.ContainsKey(eq) && Equipment.GetSlotType(slot)==EquipmentType.ExosuitArm;
        }
        void ReceiveArms(Craft craft,string specification){
            var suit=craft.c as Exosuit;if(!suit || suit.modules==null)return;
            var eq=suit.modules;desiredArms[eq]=specification;
            if(fitting.Contains(eq) || ArmRow(craft)=="/"+specification)return;
            fitting.Add(eq);runner.StartCoroutine(FitArms(suit,eq,specification));
        }
        IEnumerator FitArms(Exosuit suit,Equipment eq,string specification){
            try{
                var slots=ArmSlots(eq);var types=specification.Split(':');if(types.Length!=slots.Length)yield break;
                for(int i=0;i<slots.Length;i++){
                    string slot=slots[i];int value;if(!int.TryParse(types[i],out value))yield break;
                    var tech=(TechType)value;if(eq.GetTechTypeInSlot(slot)==tech)continue;
                    GameObject prefab=null;
                    if(tech!=TechType.None){
                        if(TechData.GetEquipmentType(tech)!=EquipmentType.ExosuitArm)yield break;
                        var asset=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return asset;
                        prefab=asset.GetResult();if(!prefab)yield break;
                    }
                    if(closed || !suit || desiredArms[eq]!=specification)yield break;
                    applyingArm=eq;
                    try{
                        var old=eq.RemoveItem(slot,false,false);if(old!=null)UnityEngine.Object.Destroy(old.item.gameObject);
                        if(prefab){
                            var obj=CraftData.InstantiateFromPrefab(prefab,tech,true);
                            var pickup=obj.GetComponent<Pickupable>();pickup.Pickup(false);
                            if(!eq.AddItem(slot,new InventoryItem(pickup),false))UnityEngine.Object.Destroy(obj);
                        }
                    }finally{applyingArm=null;}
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
    static class GuardCopiedArmInstall{
        static bool Prefix(Equipment __instance,string __0){return Fleet.Active==null || !Fleet.Active.LockedArm(__instance,__0);}
    }
    [HarmonyPatch(typeof(Equipment),"RemoveItem",new[]{typeof(string),typeof(bool),typeof(bool)})]
    static class GuardCopiedArmRemoval{
        static bool Prefix(Equipment __instance,string __0){return Fleet.Active==null || !Fleet.Active.LockedArm(__instance,__0);}
    }
}
