using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using Story;

namespace BelowZeroDive
{
    public sealed partial class SharedStation
    {
        MonoBehaviour driver;
        Coroutine delivering;
        string slotName,bindingWorld;
        bool boundHere;
        internal static bool AddToBackpack(Pickupable p,ItemsContainer bag,System.Collections.Generic.HashSet<string> receipts,string receipt){
            if(receipts.Contains(receipt)||!bag.HasRoomFor(p))return false;
            p.Pickup(false);
            if(bag.AddItem(p)==null)return false;
            receipts.Add(receipt);return true;
        }
        public static string NativeId(string world,ItemView item){
            return new Guid(CargoStore.Id("native|"+world+"|"+item.id+"|"+item.version)).ToString("D");
        }
        void BindDelivery(string world){
            if(bindingWorld==world)return;
            string dir=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink","delivery-slots",player);
            Directory.CreateDirectory(dir);string f=Path.Combine(dir,world+".id");
            if(!File.Exists(f))CargoStore.Publish(f,slotName);
            boundHere=File.ReadAllText(f)==slotName;bindingWorld=world;
        }
        internal bool AquariumHasRoom(string id){
            BoxView box;return store!=null && nearby.TryGetValue(id,out box) && Count(Box(id))<box.capacity;
        }
        internal bool AwardHarvest(string key,string recipient){
            if(store==null || !HarvestLedger.ValidRecipient(recipient))return false;
            string id=CargoStore.Id("harvest|"+key);
            if(store.Find(id)!=null)return true;
            var token=key.Split(':')[0];
            string kind=token.StartsWith("Fish.",StringComparison.Ordinal)?token.Substring(5)+"!Fresh":HarvestLedger.MineralName(token);
            bool ok=store.Move(id,kind,"-",recipient.Length==33?recipient:"N"+recipient,0);
            if(ok)scanAt=0;
            return ok;
        }
        // Reuse the object under the crosshair after the durable host claim. The snapshot
        // delivery uses the same identity and receipt if the client disconnects beforehand.
        internal bool TakeClaimedMineral(string key,Pickupable item){
            if(!item || !Ready() || view==null || BagPending || !Inventory.main.container.HasRoomFor(item))return false;
            BindDelivery(view.world);
            if(!boundHere)return false;
            var grant=new ItemView{id=CargoStore.Id("harvest|"+key),version=1};
            var raw=NativeId(view.world,grant);
            var receipts=StoryGoalManager.main.completedGoals;
            var receipt="DiveLink.Received."+raw;
            UniqueIdentifier other;
            var identity=item.GetComponent<UniqueIdentifier>();
            if(!identity || receipts.Contains(receipt) || UniqueIdentifier.TryGetIdentifier(raw,out other))return false;
            // A world-streamed pickup must leave its cell before going into the backpack.
            var entity=item.GetComponent<LargeWorldEntity>();
            if(entity && LargeWorldStreamer.main && LargeWorldStreamer.main.cellManager!=null)
                LargeWorldStreamer.main.cellManager.UnregisterEntity(entity);
            item.transform.SetParent(Inventory.main.container.tr,false);
            identity.Id=raw;
            return AddToBackpack(item,Inventory.main.container,receipts,receipt);
        }
        bool Ready(){
            return SaveLoadManager.main!=null&&!SaveLoadManager.main.isLoading&&!SaveLoadManager.main.isSaving &&
                Inventory.main!=null&&Inventory.main.container!=null&&StoryGoalManager.main!=null&&StoryGoalManager.main.completedGoals!=null;
        }
        void Deliver(){
            if(view==null||delivering!=null||!Ready())return;
            var holdings=view.items.Where(i=>i.owner=="N"+player);
            var receipts=StoryGoalManager.main.completedGoals;
            foreach(var item in holdings){
                string raw=NativeId(view.world,item);
                string receipt="DiveLink.Received."+raw;
                if(receipts.Contains(receipt))continue;
                BindDelivery(view.world);
                if(!boundHere){status="Для выдачи вещей загрузите прежнее сохранение этого мира.";return;}
                UniqueIdentifier already;
                string id=CargoStore.Id(raw);
                if(UniqueIdentifier.TryGetIdentifier(raw,out already) || escrow.Offers.ContainsKey(id) || view.items.Any(i=>i.id==id)){
                    receipts.Add(receipt);continue;
                }
                TechType tech;
                if(!Enum.TryParse(ItemData.Type(item.kind),out tech)||!Inventory.main.container.HasRoomFor(tech)){status="Выдача ожидает места в рюкзаке.";continue;}
                delivering=driver.StartCoroutine(Materialize(item,view.world,tech,receipt));return;
            }
        }
        IEnumerator RestoreFully(IEnumerator operation,Action complete){
            var stack=new System.Collections.Generic.Stack<IEnumerator>();
            stack.Push(operation);
            try{
                while(stack.Count>0){
                    var step=stack.Peek();
                    object value=null;bool more;
                    try{more=step.MoveNext();if(more)value=step.Current;}
                    catch(Exception error){status="Не удалось восстановить предмет. Выдача сохранена.";UnityEngine.Debug.LogException(error);yield break;}
                    if(!more){stack.Pop();var finished=step as IDisposable;if(finished!=null)finished.Dispose();continue;}
                    var child=value as IEnumerator;
                    if(child!=null)stack.Push(child);else yield return value;
                }
                complete();
            }finally{while(stack.Count>0){var remaining=stack.Pop() as IDisposable;if(remaining!=null)remaining.Dispose();}}
        }
        IEnumerator Materialize(ItemView item,string world,TechType tech,string receipt){
            // First yield keeps the coroutine handle valid even with a cached prefab.
            yield return null;
            try{
                var task=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return task;
                if(!Ready()||view==null||view.world!=world||StoryGoalManager.main.completedGoals.Contains(receipt)||!Inventory.main.container.HasRoomFor(tech))yield break;
                var prefab=task.GetResult();if(prefab==null)yield break;
                // A root-level active mineral registers itself with the world streamer on its first frame.
                // The streamer can then destroy the backpack item while unloading or saving the original cell.
                var go=Utils.SpawnFromPrefab(prefab,Inventory.main.container.tr);if(go==null)yield break;
                go.SetActive(false);
                bool added=false;
                try{
                    var p=go.GetComponent<Pickupable>();var ident=go.GetComponent<UniqueIdentifier>();
                    if(p==null||ident==null)yield break;
                    p.isPickupable=false;
                    bool restored=false;
                    yield return RestoreFully(EquipmentState.Restore(go,item.kind),()=>restored=true);
                    if(!restored)yield break;
                    if(!Ready()||view==null||view.world!=world||StoryGoalManager.main.completedGoals.Contains(receipt)||!Inventory.main.container.HasRoomFor(tech))yield break;
                    ident.Id=NativeId(world,item);p.isPickupable=true;
                    added=AddToBackpack(p,Inventory.main.container,StoryGoalManager.main.completedGoals,receipt);
                    if(added){scanAt=0;status="";}
                }finally{if(!added)UnityEngine.Object.Destroy(go);}
            }finally{delivering=null;}
        }
    }
}
