using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class Fleet {
        static string SlotKey(string craft,string slot){return CargoStore.Id("vehicle-slot|"+craft+"|"+slot);}
        static string ProjectionId(string craft,string slot){return new Guid(SlotKey(craft,slot)).ToString("D");}
        internal static bool IsFittingType(EquipmentType type){return Array.IndexOf(fittingTypes,type)>=0 || ChargerSlot(type);}
        internal string FittingTarget(Equipment equipment,string slot){
            if(equipment==null || string.IsNullOrEmpty(slot))return null;
            if(ChargerSlot(Equipment.GetSlotType(slot))){
                Charger device;
                return chargers.TryGetValue(equipment,out device) && device?"S"+DeviceKey(device,slot):null;
            }
            if(Array.IndexOf(fittingTypes,Equipment.GetSlotType(slot))<0)return null;
            foreach(var craft in list.Values){
                if(craft.c && Loadout(craft.c)==equipment)return "S"+SlotKey(craft.id,slot);
            }
            return null;
        }
        internal bool FindFitting(string target,Vector3 point,out Equipment equipment,out string slot){
            foreach(var craft in list.Values){
                if(!craft.c || (craft.c.transform.position-point).sqrMagnitude>64)continue;
                var eq=Loadout(craft.c);if(eq==null)continue;
                foreach(var name in Slots(eq))if("S"+SlotKey(craft.id,name)==target){equipment=eq;slot=name;return true;}
            }
            foreach(var pair in chargers){
                var device=pair.Value;if(!device || (device.transform.position-point).sqrMagnitude>64)continue;
                foreach(var entry in device.slotDefinitions)if("S"+DeviceKey(device,entry.id)==target){equipment=pair.Key;slot=entry.id;return true;}
            }
            equipment=null;slot=null;return false;
        }
        float nextFittings;
        void RefreshFittings(){
            var station=SharedStation.Active;if(station==null || !station.HasFittingState)return;
            RefreshDevices();
            foreach(var dead in desiredFittings.Keys.Where(eq=>!eq.owner).ToArray())desiredFittings.Remove(dead);
            foreach(var craft in list.Values){
                SyncSockets(craft,station);
                var eq=Loadout(craft.c);if(eq!=null)SyncFittings(craft,eq);
            }
        }
        void SyncFittings(Craft craft,Equipment equipment){
            var slots=Slots(equipment);
            var types=new string[slots.Length];
            for(int i=0;i<slots.Length;i++){
                var slot=slots[i];
                string key=SlotKey(craft.id,slot);
                var native=equipment.GetItemInSlot(slot);
                types[i]=((int)SharedStation.Active.FittingState(key,native,ProjectionId(craft.id,slot))).ToString();
            }
            ReceiveFittings(craft,string.Join(":",types));
        }
    }

    public sealed partial class SharedStation {
        internal bool HasFittingState {get{return !fault && (store!=null || view!=null);}}
        ItemView SlotEntry(string owner){
            if(store==null)return view.items.FirstOrDefault(i=>i.owner==owner);
            var item=store.Items.FirstOrDefault(i=>i.Owner==owner);
            return item==null?null:new ItemView{id=item.Id,kind=item.Kind,owner=item.Owner,version=item.Version};
        }
        internal TechType FittingState(string key,InventoryItem native,string projection){
            if(store==null){var mirror=SlotEntry(Box(key));return mirror==null?TechType.None:(TechType)Enum.Parse(typeof(TechType),ItemData.Type(mirror.kind));}
            string owner=Box(key);
            var entry=store.Items.FirstOrDefault(i=>i.Owner==owner);
            if(native!=null){
                var uid=native.item.GetComponent<UniqueIdentifier>();
                if(uid && uid.Id!=projection){
                    // Older worlds kept the physical arm in the game's equipment save.
                    string id=Identity(native.item);
                    if(entry==null && id!=null && store.Find(id)==null){
                        var state=EquipmentState.Capture(native.item);
                        if(!ItemData.Valid(state) || !store.Move(id,state,"-",owner,0))return native.item.GetTechType();
                        entry=store.Find(id);scanAt=0;
                    }
                    if(entry!=null && ItemData.Type(entry.Kind)==native.item.GetTechType().ToString())uid.Id=projection;
                }
            }
            return entry==null?TechType.None:(TechType)Enum.Parse(typeof(TechType),ItemData.Type(entry.Kind));
        }
        static bool FittingNotice(string message){ErrorMessage.AddMessage(message);Debug.Log("Dive Link: "+message);return false;}
        internal bool TransferFitting(string target,InventoryItem item,bool install){
            if(item==null || !item.item || view==null || fault || command!="." || !Ready() || (store==null && !link.Visible))return false;
            string owner=Box(target.Substring(1));
            var current=SlotEntry(owner);
            Equipment eq;string slot;
            if(Fleet.Active==null || !Fleet.Active.FindFitting(target,Player.main.transform.position,out eq,out slot))return FittingNotice("Подойдите к панели оснащения транспорта.");
            if(!install){
                if(!((IItemsContainer)eq).AllowedToRemove(item.item,true))return FittingNotice("Транспорт блокирует снятие модуля.");
                if(current==null)return FittingNotice("Состояние слота обновляется.");
                if(!Inventory.main.container.HasRoomFor(item.item.GetTechType()))return FittingNotice("В рюкзаке нет места для модуля.");
                Request(target,current.id,current.version,"take");return store==null || response.EndsWith(",ok");
            }
            if(current!=null || eq.GetItemInSlot(slot)!=null)return FittingNotice("Сначала снимите установленный модуль.");
            if(!Inventory.main.container.Contains(item.item) || Imported(item.item))return false;
            string id=Identity(item.item),kind=EquipmentState.Capture(item.item);
            if(id==null || !ItemData.Valid(kind) || !eq.AllowedToAdd(slot,item.item,true))return false;
            if(store==null){
                var offer=escrow.Reserve(id,view.world,target,kind);
                Clean(Inventory.main.container,false,"",0);SendOffer(offer,target);
            }else{
                Request(target,id,0,"offer:"+kind);
                Clean(Inventory.main.container,false,"",0);
                return response.EndsWith(",ok");
            }
            return true;
        }
        bool FittingCommand(string diver,string[] f,int version,Vector3 point){
            if(!GuestEscrow.Fitting(f[2]))return false;
            string owner=Box(f[2].Substring(1));
            if(CellCommand(diver,f,version,point))return true;
            Equipment eq=null;string slot=null;
            bool reachable=Fleet.Active!=null && Fleet.Active.FindFitting(f[2],point,out eq,out slot);
            if(f[5].StartsWith("offer:",StringComparison.Ordinal)){
                string kind=f[5].Substring(6);TechType tech;
                if(!ItemData.Valid(kind) || !Enum.TryParse(ItemData.Type(kind),out tech) || !Fleet.IsFittingType(TechData.GetEquipmentType(tech)))return true;
                bool compatible=reachable && Equipment.IsCompatible(TechData.GetEquipmentType(tech),Equipment.GetSlotType(slot));
                // A raced or unavailable slot returns the reserved item to its sender.
                string destination=compatible && eq.GetItemInSlot(slot)==null && Count(owner)==0?owner:"N"+diver;
                if(store.Find(f[3])!=null || store.Move(f[3],kind,"-",destination,0)){response=f[0]+",ok";scanAt=0;}
            }else if(reachable && f[5]=="take"){
                var current=store.Find(f[3]);
                var installed=eq.GetItemInSlot(slot);
                if(installed==null || !((IItemsContainer)eq).AllowedToRemove(installed.item,true))return true;
                if(current!=null && current.Owner==owner && Fleet.ChargerSlot(Equipment.GetSlotType(slot)) && version<=current.Version){
                    RecordCharge(current,installed.item,true);current=store.Find(f[3]);version=current.Version;
                }
                if(current!=null && store.Move(current.Id,current.Kind,owner,"N"+diver,version)){response=f[0]+",ok";scanAt=0;}
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(Inventory),"AddOrSwap",new[]{typeof(InventoryItem),typeof(Equipment),typeof(string)})]
    static class InstallVehicleFitting {
        static bool Prefix(InventoryItem __0,Equipment __1,string __2,ref bool __result){
            string target=Fleet.Active==null?null:Fleet.Active.FittingTarget(__1,__2);
            if(target==null || SharedStation.Active==null)return true;
            __result=SharedStation.Active.TransferFitting(target,__0,true);return false;
        }
    }
    [HarmonyPatch(typeof(Inventory),"AddOrSwap",new[]{typeof(InventoryItem),typeof(IItemsContainer),typeof(InventoryItem)})]
    static class RemoveVehicleFitting {
        static bool Prefix(InventoryItem __0,IItemsContainer __1,InventoryItem __2,ref bool __result){
            var equipment=__0==null?null:__0.container as Equipment;string slot=null;
            if(equipment==null || Fleet.Active==null || !equipment.GetItemSlot(__0,ref slot))return true;
            string target=Fleet.Active.FittingTarget(equipment,slot);
            if(target==null || SharedStation.Active==null)return true;
            __result=(__2==null?__1:__2.container)==Inventory.main.container && SharedStation.Active.TransferFitting(target,__0,false);return false;
        }
    }
}
