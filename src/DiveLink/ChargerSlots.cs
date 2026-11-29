using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class SharedStation {
        internal void RecordCharge(CargoItem item,Pickupable native,bool exact){
            if(store==null || native==null || item==null || ItemData.Type(item.Kind)!=native.GetTechType().ToString())return;
            string next=EquipmentState.Capture(native);
            if(next==item.Kind || !ItemData.Valid(next))return;
            var parts=item.Kind.Split('!');var cell=native.GetComponent<Battery>();
            if(parts.Length!=2 || !cell || (!exact && cell.charge<cell.capacity && cell.charge-ItemData.Amount(parts[1])<1))return;
            if(store.Move(item.Id,next,item.Owner,item.Owner,item.Version))scanAt=0;
        }
        internal ItemView ChargeEntry(string key,InventoryItem native){
            var owner=Box(key);
            if(store!=null && native!=null){
                var uid=native.item.GetComponent<UniqueIdentifier>();var entry=store.Items.FirstOrDefault(i=>i.Owner==owner);
                if(uid && entry==null){
                    var id=Identity(native.item);var kind=EquipmentState.Capture(native.item);
                    if(uid.Id!=Fleet.DeviceProjection(key) && id!=null && store.Find(id)==null && ItemData.Valid(kind) && store.Move(id,kind,"-",owner,0)){
                        uid.Id=Fleet.DeviceProjection(key);scanAt=0;
                    }
                }else if(uid && uid.Id==Fleet.DeviceProjection(key))RecordCharge(entry,native.item,false);
            }
            return SlotEntry(owner);
        }
    }
    public sealed partial class Fleet {
        readonly Dictionary<Equipment,Charger> chargers=new Dictionary<Equipment,Charger>();
        readonly HashSet<string> loadingCells=new HashSet<string>();
        readonly HashSet<Charger> devices=new HashSet<Charger>();
        bool indexedDevices;
        internal void TrackCharger(Charger device){devices.Add(device);}
        float nextDevices;
        static readonly System.Reflection.FieldInfo chargerEquipment=AccessTools.Field(typeof(Charger),"equipment");
        internal static bool ChargerSlot(EquipmentType type){return type==EquipmentType.BatteryCharger || type==EquipmentType.PowerCellCharger;}
        static string DeviceKey(Charger device,string slot){return CargoStore.Id("charger|"+device.GetComponentInParent<Constructable>().GetComponent<UniqueIdentifier>().Id+"|"+slot);}
        internal static string DeviceProjection(string key){return new Guid(key).ToString("D");}
        internal bool MirrorCharger(Charger device){return !host && chargers.ContainsValue(device);}
        void RefreshDevices(){
            if(Time.realtimeSinceStartup<nextDevices)return;
            nextDevices=Time.realtimeSinceStartup+1;
            chargers.Clear();
            if(!indexedDevices){devices.UnionWith(UnityEngine.Object.FindObjectsOfType<Charger>());indexedDevices=true;}
            devices.RemoveWhere(d=>!d);
            foreach(var device in devices){
                if(!device.isActiveAndEnabled)continue;
                var construct=device.GetComponentInParent<Constructable>();
                if(!construct || !construct.constructed || !construct.GetComponent<UniqueIdentifier>())continue;
                var eq=(Equipment)chargerEquipment.GetValue(device);if(eq==null)continue;
                chargers[eq]=device;
                foreach(var slot in device.slotDefinitions){
                    string key=DeviceKey(device,slot.id);var native=eq.GetItemInSlot(slot.id);
                    var desired=SharedStation.Active.ChargeEntry(key,native);
                    if(native!=null && desired!=null && native.item.GetTechType().ToString()==ItemData.Type(desired.kind)){
                        var cell=native.item.GetComponent<Battery>();var uid=native.item.GetComponent<UniqueIdentifier>();
                        var state=desired.kind.Split('!');
                        if(cell && state.Length==2){
                            float level=ItemData.Amount(state[1]);
                            if(!host || uid.Id!=DeviceProjection(key) || cell.charge<level)cell.charge=level;
                            uid.Id=DeviceProjection(key);
                        }
                        continue;
                    }
                    if(native!=null){
                        applyingFitting=eq;
                        try{var old=eq.RemoveItem(slot.id,false,false);if(old!=null)UnityEngine.Object.Destroy(old.item.gameObject);}
                        finally{applyingFitting=null;}
                    }
                    if(desired!=null && loadingCells.Add(key))runner.StartCoroutine(LoadCell(eq,device,slot.id,key,desired));
                }
            }
        }
        IEnumerator LoadCell(Equipment eq,Charger device,string slot,string key,ItemView desired){
            try{
                TechType type;if(!Enum.TryParse(ItemData.Type(desired.kind),out type))yield break;
                var load=CraftData.GetPrefabForTechTypeAsync(type,false);yield return load;
                if(closed || !device || !load.GetResult() || eq.GetItemInSlot(slot)!=null || SharedStation.Active==null)yield break;
                var current=SharedStation.Active.ChargeEntry(key,null);
                if(current==null || current.id!=desired.id)yield break;
                var obj=CraftData.InstantiateFromPrefab(load.GetResult(),type,true);
                var pickup=obj.GetComponent<Pickupable>();var cell=obj.GetComponent<Battery>();var fields=current.kind.Split('!');
                if(!cell || fields.Length!=2){UnityEngine.Object.Destroy(obj);yield break;}
                cell.charge=ItemData.Amount(fields[1]);pickup.GetComponent<UniqueIdentifier>().Id=DeviceProjection(key);
                pickup.Pickup(false);applyingFitting=eq;
                try{if(!eq.AddItem(slot,new InventoryItem(pickup),false))UnityEngine.Object.Destroy(obj);}
                finally{applyingFitting=null;}
            }finally{loadingCells.Remove(key);}
        }
    }
    [HarmonyPatch(typeof(Charger),"Start")]
    static class RegisterCharger {
        static void Postfix(Charger __instance){if(Fleet.Active!=null)Fleet.Active.TrackCharger(__instance);}
    }
    [HarmonyPatch(typeof(Charger),"Update")]
    static class GuestChargerPower {
        static readonly Action<Charger> visuals=(Action<Charger>)Delegate.CreateDelegate(typeof(Action<Charger>),AccessTools.Method(typeof(Charger),"UpdateVisuals",Type.EmptyTypes));
        static readonly Action<Charger,bool> powered=(Action<Charger,bool>)Delegate.CreateDelegate(typeof(Action<Charger,bool>),AccessTools.Method(typeof(Charger),"ToggleUIPowered"));
        static bool Prefix(Charger __instance,Sequence ___sequence,PowerConsumer ___powerConsumer){
            if(Fleet.Active==null || !Fleet.Active.MirrorCharger(__instance))return true;
            ___sequence.Update();
            visuals(__instance);
            powered(__instance,___powerConsumer && ___powerConsumer.IsPowered());
            return false;
        }
    }
}
