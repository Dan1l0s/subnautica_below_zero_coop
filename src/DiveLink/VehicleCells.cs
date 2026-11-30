using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;

namespace BelowZeroDive {
    public sealed partial class Fleet {
        readonly Dictionary<EnergyMixin,string> vehicleSockets=new Dictionary<EnergyMixin,string>();
        readonly HashSet<string> loadingSockets=new HashSet<string>();
        static readonly System.Reflection.FieldInfo slotField=AccessTools.Field(typeof(EnergyMixin),"batterySlot");
        internal static StorageSlot Socket(EnergyMixin mix){return (StorageSlot)slotField.GetValue(mix);}
        internal EnergyMixin SocketAt(string target,Vector3 point){
            foreach(var pair in vehicleSockets)
                if(pair.Key && pair.Value==target && (pair.Key.transform.position-point).sqrMagnitude<100)return pair.Key;
            return null;
        }
        void SyncSockets(Craft craft,SharedStation station){
            if(!craft.c || IsModule(craft.tech))return;
            var sockets=craft.c.GetComponentsInChildren<EnergyMixin>(true)
                .Where(m=>m.allowBatteryReplacement && m.compatibleBatteries!=null && m.compatibleBatteries.Contains(TechType.PowerCell) &&
                    !m.GetComponentInParent<Pickupable>()).ToArray();
            for(int i=0;i<sockets.Length;i++){
                var mix=sockets[i];var socket=Socket(mix);if(socket==null)continue;
                string key="S"+CargoStore.Id("power socket|"+craft.id+"|"+i);
                bool first=!vehicleSockets.ContainsKey(mix);vehicleSockets[mix]=key;
                var old=socket.storedItem;
                var state=station.CellState(key,old,first);
                if(state!=null && old!=null && old.item.GetTechType().ToString()==ItemData.Type(state.kind)){
                    var uid=old.item.GetComponent<UniqueIdentifier>();
                    if(first || !host || uid.Id!=DeviceProjection(key.Substring(1)))old.item.GetComponent<Battery>().charge=ItemData.Amount(state.kind.Split('!')[1]);
                    uid.Id=DeviceProjection(key.Substring(1));continue;
                }
                if(old!=null){socket.RemoveItem();UnityEngine.Object.Destroy(old.item.gameObject);}
                if(state!=null && loadingSockets.Add(key))runner.StartCoroutine(SpawnSocket(mix,key,state));
            }
        }
        IEnumerator SpawnSocket(EnergyMixin mix,string key,ItemView state){
            try{
                TechType type;if(!Enum.TryParse(ItemData.Type(state.kind),out type))yield break;
                var load=CraftData.GetPrefabForTechTypeAsync(type,false);yield return load;
                if(closed || !mix || !load.GetResult() || Socket(mix).storedItem!=null || SharedStation.Active==null)yield break;
                var latest=SharedStation.Active.CellState(key,null,false);
                if(latest==null || latest.id!=state.id)yield break;
                var obj=CraftData.InstantiateFromPrefab(load.GetResult(),type,true);
                var p=obj.GetComponent<Pickupable>();p.Pickup(false);
                obj.GetComponent<UniqueIdentifier>().Id=DeviceProjection(key.Substring(1));
                obj.GetComponent<Battery>().charge=ItemData.Amount(latest.kind.Split('!')[1]);
                if(!Socket(mix).AddItem(new InventoryItem(p)))UnityEngine.Object.Destroy(obj);
            }finally{loadingSockets.Remove(key);}
        }
        internal void ReportDrain(EnergyMixin mix,float delta){
            if(!host && riding && !(riding is SeaTruckMotor) && delta<0 && vehicleSockets.ContainsKey(mix) && mix.transform.IsChildOf(riding.transform))usedCharge-=delta;
        }
        void ApplyGuestDrain(Craft craft,string counter){
            float total;
            if(!float.TryParse(counter,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out total) ||
                !(total>craft.usedCharge && total<10000000))return;
            float used=Mathf.Min(total-craft.usedCharge,200);craft.usedCharge=total;
            foreach(var mix in craft.c.GetComponentsInChildren<EnergyMixin>()){
                if(used<=0)break;
                if(vehicleSockets.ContainsKey(mix))used+=mix.ModifyCharge(-used);
            }
        }
        internal bool ChooseCell(EnergyMixin mix,InventoryItem item){
            string key;if(!vehicleSockets.TryGetValue(mix,out key))return true;
            if(SharedStation.Active!=null)SharedStation.Active.SelectCell(key,mix,item);
            return false;
        }
    }
    public sealed partial class SharedStation {
        internal ItemView CellState(string target,InventoryItem physical,bool first){
            string owner="V"+target.Substring(1),projection=Fleet.DeviceProjection(target.Substring(1));
            var value=SlotEntry(owner);
            if(store==null || physical==null)return value;
            var p=physical.item;var uid=p.GetComponent<UniqueIdentifier>();if(!uid)return value;
            string kind=EquipmentState.Capture(p);
            if(value==null && uid.Id!=projection && ItemData.Valid(kind)){
                if(store.Move(Identity(p),kind,"-",owner,0)){uid.Id=projection;scanAt=0;}
            }else if(!first && value!=null && uid.Id==projection && ItemData.Type(value.kind)==ItemData.Type(kind) &&
                Mathf.Abs(ItemData.Amount(value.kind.Split('!')[1])-p.GetComponent<Battery>().charge)>=1){
                if(store.Move(value.id,kind,owner,owner,value.version))scanAt=0;
            }
            return SlotEntry(owner);
        }
        internal void SelectCell(string target,EnergyMixin mix,InventoryItem next){
            if(!Ready() || view==null || command!="." || fault)return;
            var old=Fleet.Socket(mix).storedItem;if(old==next)return;
            var state=CellState(target,old,false);
            if(old!=null){
                if(next!=null){ErrorMessage.AddMessage("Сначала извлеките установленную энергоячейку.");return;}
                if(state!=null && Inventory.main.container.HasRoomFor(old.item))Request(target,state.id,state.version,"take");
            }else if(next!=null && state==null && Inventory.main.container.Contains(next.item) && mix.compatibleBatteries.Contains(next.item.GetTechType())){
                var id=Identity(next.item);var kind=EquipmentState.Capture(next.item);
                if(!ItemData.Valid(kind) || !ItemData.Battery(ItemData.Type(kind)))return;
                if(store==null){var offer=escrow.Reserve(id,view.world,target,kind);Clean(Inventory.main.container,false,"",0);SendOffer(offer,target);}
                else{Request(target,id,0,"offer:"+kind);Clean(Inventory.main.container,false,"",0);}
            }
        }
        bool CellCommand(string diver,string[] f,int version,Vector3 point){
            var mix=Fleet.Active==null?null:Fleet.Active.SocketAt(f[2],point);if(!mix)return false;
            var slot=Fleet.Socket(mix);var owner="V"+f[2].Substring(1);var state=CellState(f[2],slot.storedItem,false);
            bool ok=false;
            if(f[5]=="take" && state!=null && state.id==f[3] && state.version>=version && slot.storedItem!=null){
                var kind=EquipmentState.Capture(slot.storedItem.item);
                if(kind!=state.kind && store.Move(state.id,kind,owner,owner,state.version))state=SlotEntry(owner);
                ok=store.Move(state.id,state.kind,owner,"N"+diver,state.version);
            }else if(f[5].StartsWith("offer:",StringComparison.Ordinal)){
                var kind=f[5].Substring(6);TechType type;
                if(ItemData.Valid(kind) && ItemData.Battery(ItemData.Type(kind)) && Enum.TryParse(ItemData.Type(kind),out type))
                    ok=store.Find(f[3])!=null || store.Move(f[3],kind,"-",state==null && slot.storedItem==null && mix.compatibleBatteries.Contains(type)?owner:"N"+diver,0);
            }
            if(ok){response=f[0]+",ok";scanAt=0;}
            return true;
        }
    }
    [HarmonyPatch(typeof(EnergyMixin),"ModifyCharge")]
    static class MeterVehicleCell{
        static void Postfix(EnergyMixin __instance,float __result){if(Fleet.Active!=null)Fleet.Active.ReportDrain(__instance,__result);}
    }
    [HarmonyPatch(typeof(EnergyMixin),"Select")]
    static class SharedVehicleCellSelection{
        static bool Prefix(EnergyMixin __instance,InventoryItem __0){return Fleet.Active==null || Fleet.Active.ChooseCell(__instance,__0);}
    }
}
