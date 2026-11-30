using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class SharedStation {
        GameObject iconRoot;
        ItemsContainer pdaStorage;
        readonly Dictionary<string,InventoryItem> icons=new Dictionary<string,InventoryItem>();
        float nextIcons;
        bool editingIcons;
        string lastStorageTarget;

        void Open(string target){OpenStorageGrid(target,null);}
        void OpenStorageGrid(string target,ItemsContainer original){
            if(panel || consumedFrame==Time.frameCount || !Player.main)return;
            var pda=Player.main.GetPDA();
            if(pda.isInUse)return;
            var box=view.boxes.FirstOrDefault(b=>b.id==target);
            if(original==null && box!=null){
                StorageContainer bin;
                if(local.TryGetValue(target,out bin) && bin)original=bin.container;
            }
            int width=original!=null?original.sizeX:6;
            int height=original!=null?original.sizeY:box==null?8:Math.Max(1,(box.capacity+width-1)/width);
            iconRoot=new GameObject("Dive Link PDA items");
            iconRoot.SetActive(false);
            pdaStorage=new ItemsContainer(width,height,iconRoot.transform,target==link.PeerProfile?"Рюкзак напарника":"Общее хранилище",null);
            pdaStorage.isAllowedToRemove=(item,verbose)=>editingIcons;
            lastStorageTarget=focus=target;panel=true;nextIcons=0;consumedFrame=Time.frameCount;
            try{
                RefreshStorage();
                Inventory.main.SetUsedStorage(pdaStorage,false);
                if(!pda.Open(PDATab.Inventory,null,OnStorageClosed))EndStorage();
            }catch{EndStorage();throw;}
        }

        void OnStorageClosed(PDA pda){EndStorage();}
        void EndStorage(){
            if(!panel)return;
            panel=false;focus=null;look=null;consumedFrame=Time.frameCount;
            if(Inventory.main && Inventory.main.IsUsingStorage(pdaStorage))Inventory.main.ClearUsedStorage();
            StopDraggingStorageItem(null);
            icons.Clear();pdaStorage=null;
            if(iconRoot)UnityEngine.Object.Destroy(iconRoot);iconRoot=null;
        }
        void Close(){
            if(!panel)return;
            if(Player.main && Player.main.GetPDA().isInUse)Player.main.GetPDA().Close();
            EndStorage();
        }
        void StopDraggingStorageItem(InventoryItem removed){
            if(!ItemDragManager.isDragging)return;
            var dragged=ItemDragManager.draggedItem;
            if(dragged!=null && dragged.container==pdaStorage && (removed==null || dragged==removed))ItemDragManager.DragStop();
        }
        void RefreshStorage(){
            if(view==null || Time.unscaledTime<nextIcons)return;
            nextIcons=Time.unscaledTime+.2f;
            bool friend=focus==link.PeerProfile;
            string owner=friend?Bag(focus):Box(focus);
            var wantedIcons=view.items.Where(i=>i.owner==owner).ToDictionary(i=>i.id,i=>i.kind);
            if(friend)foreach(var pair in remoteNative)
                if(!view.items.Any(i=>i.id==pair.Key))wantedIcons[pair.Key]=pair.Value;
            editingIcons=true;
            try{
                foreach(var id in icons.Keys.Where(k=>!wantedIcons.ContainsKey(k)).ToArray()){
                    StopDraggingStorageItem(icons[id]);
                    var item=icons[id].item;
                    pdaStorage.RemoveItem(item,true);UnityEngine.Object.Destroy(item.gameObject);icons.Remove(id);
                }
                foreach(var pair in wantedIcons){
                    TechType type;
                    if(icons.ContainsKey(pair.Key) || !Enum.TryParse(ItemData.Type(pair.Value),out type) || type==TechType.None)continue;
                    var go=new GameObject(type.ToString());go.SetActive(false);go.transform.SetParent(iconRoot.transform,false);
                    var icon=go.AddComponent<Pickupable>();icon.SetTechTypeOverride(type,false);
                    if(!pdaStorage.HasRoomFor(type)){
                        var size=TechData.GetItemSize(type);
                        pdaStorage.Resize(Math.Max(pdaStorage.sizeX,size.x),pdaStorage.sizeY+Math.Max(1,size.y));
                    }
                    var item=pdaStorage.AddItem(icon);
                    if(item!=null)icons.Add(pair.Key,item);else UnityEngine.Object.Destroy(go);
                }
            }finally{editingIcons=false;}
        }

        internal bool IsStorageIcon(InventoryItem item){return panel && item!=null && item.container==pdaStorage;}

        internal bool TransferPdaItem(InventoryItem item,IItemsContainer destination,ref bool result){
            if(!panel || item==null || (item.container!=pdaStorage && destination!=pdaStorage))return true;
            result=false;
            if(fault || view==null || command!="." || !Player.main || !Player.main.IsAlive())return false;
            bool friend=focus==link.PeerProfile;
            if(friend?!Together:!view.boxes.Any(b=>b.id==focus && Range(BoxPosition(b))<=25))return false;
            if(item.container==Inventory.main.container && destination==pdaStorage){
                if(!pdaStorage.HasRoomFor(item.item.GetTechType()))return false;
                OfferNative(item.item,focus);result=true;
            }else if(item.container==pdaStorage && destination==Inventory.main.container && Inventory.main.container.HasRoomFor(item.item.GetTechType())){
                var id=icons.FirstOrDefault(p=>p.Value==item).Key;
                if(id==null)return false;
                var stored=view.items.FirstOrDefault(i=>i.id==id && i.owner==(friend?Bag(focus):Box(focus)));
                if(stored!=null)Request(focus,id,stored.version,"take");
                else if(friend && remoteNative.ContainsKey(id))Request(focus,id,0,"native");
                else return false;
                result=true;
            }
            return false;
        }
    }

    // Native drag asks permission to remove the item before it even displays
    // the cursor. Allow the gesture while keeping the icon in its read-only grid.
    [HarmonyPatch(typeof(InventoryItem),"CanDrag")]
    static class SharedPdaDrag {
        static bool Prefix(InventoryItem __instance,ref bool __result){
            if(SharedStation.Active==null || !SharedStation.Active.IsStorageIcon(__instance))return true;
            __result=true;return false;
        }
    }
    [HarmonyPatch(typeof(QuickSlots),"Bind")]
    static class SharedPdaQuickslot {
        static bool Prefix(InventoryItem __1){return SharedStation.Active==null || !SharedStation.Active.IsStorageIcon(__1);}
    }
    [HarmonyPatch(typeof(Inventory),"AddOrSwap",new[]{typeof(InventoryItem),typeof(Equipment),typeof(string)})]
    static class SharedPdaEquipment {
        static bool Prefix(InventoryItem __0){return SharedStation.Active==null || !SharedStation.Active.IsStorageIcon(__0);}
    }
    [HarmonyPatch(typeof(Inventory),"GetAllItemActions")]
    static class SharedPdaIconActions {
        static bool Prefix(InventoryItem __0,ref ItemAction __result){
            if(SharedStation.Active==null || !SharedStation.Active.IsStorageIcon(__0))return true;
            __result=Inventory.main.container.HasRoomFor(__0.item.GetTechType())?ItemAction.Switch:ItemAction.None;
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory),"AddOrSwap",new[]{typeof(InventoryItem),typeof(IItemsContainer),typeof(InventoryItem)})]
    static class SharedPdaTransfer {
        static bool Prefix(InventoryItem __0,IItemsContainer __1,InventoryItem __2,ref bool __result){
            return SharedStation.Active==null || SharedStation.Active.TransferPdaItem(__0,__1??(__2==null?null:__2.container),ref __result);
        }
    }
}
