using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Story;

namespace BelowZeroDive
{
    public sealed partial class SharedStation
    {
        sealed class Held {
            internal string raw,kind,slot;
            internal Pickupable item;
        }
        readonly SnapshotStream bagStream=new SnapshotStream();
        byte[] bagReport={0};
        string bagFingerprint;
        string bagAck=",0",resumeFile,bagReceipt;
        bool resuming;
        internal bool BagPending {get{return resuming || resumeFile!=null;}}
        static Held HeldItem(Pickupable p,string slot){
            var uid=p.GetComponent<UniqueIdentifier>();
            string kind=EquipmentState.Capture(p);
            if(!uid || string.IsNullOrEmpty(uid.Id)||uid.Id.Length>128 || !ItemData.Valid(kind))throw new InvalidDataException("Предмет ещё не готов к сохранению.");
            return new Held{raw=uid.Id,kind=kind,slot=slot,item=p};
        }
        static IEnumerable<Held> HeldItems(){
            foreach(var t in Inventory.main.container.GetItemTypes())
                foreach(var i in Inventory.main.container.GetItems(t))yield return HeldItem(i.item,"");
            var equipped=(Dictionary<string,InventoryItem>)AccessTools.Field(typeof(Equipment),"equipment").GetValue(Inventory.main.equipment);
            foreach(var pair in equipped)if(pair.Value!=null && pair.Value.item)yield return HeldItem(pair.Value.item,pair.Key);
        }
        void CaptureBag(){
            if(store!=null||view==null||!Ready()||BagPending||!link.Visible||!Player.main.IsAlive())return;
            try{
                using(var buffer=new MemoryStream())using(var w=new BinaryWriter(buffer)){
                    var items=HeldItems().Where(i=>!Imported(i.item)).OrderBy(i=>i.raw,StringComparer.Ordinal).ToArray();
                    var receipts=StoryGoalManager.main.completedGoals.Where(v=>v.StartsWith("DiveLink.Received.",StringComparison.Ordinal)).OrderBy(v=>v,StringComparer.Ordinal).ToArray();
                    w.Write((byte)1);w.Write((long)0);w.Write(view.world);w.Write(player);w.Write(items.Length);
                    foreach(var i in items){w.Write(i.raw);w.Write(i.kind);w.Write(i.slot);}
                    w.Write(receipts.Length);foreach(var tag in receipts)w.Write(tag);
                    if(buffer.Length>1024*1024)throw new InvalidDataException("Рюкзак превышает размер оперативной копии.");
                    var next=buffer.ToArray();string key=CargoStore.Id(Convert.ToBase64String(next));
                    if(key!=bagFingerprint){BitConverter.GetBytes(DateTime.Now.Ticks).CopyTo(next,1);bagReport=next;bagFingerprint=key;}
                }
            }catch(Exception e){
                status=e.Message;
                if(bagFingerprint!="native-only"){
                    using(var buffer=new MemoryStream())using(var w=new BinaryWriter(buffer)){
                        w.Write((byte)2);w.Write(DateTime.Now.Ticks);w.Write(view.world);w.Write(player);bagReport=buffer.ToArray();
                    }
                    bagFingerprint="native-only";
                }
            }
        }
        static List<Held> DecodeBag(byte[] bytes,string world,string profile,out List<string> receipts){
            receipts=new List<string>();var items=new List<Held>();var ids=new HashSet<string>();var slots=new HashSet<string>();
            using(var s=new MemoryStream(bytes))using(var r=new BinaryReader(s)){
                int format=r.ReadByte();if((format!=1 && format!=2) || r.ReadInt64()<=0 || r.ReadString()!=world||r.ReadString()!=profile)throw new InvalidDataException("Чужая копия рюкзака.");
                if(format==2){if(s.Position!=s.Length)throw new InvalidDataException();return items;}
                int count=r.ReadInt32();if(count<0||count>256)throw new InvalidDataException();
                for(int n=0;n<count;n++){
                    var i=new Held{raw=r.ReadString(),kind=r.ReadString(),slot=r.ReadString()};
                    if(i.raw.Length<1||i.raw.Length>128||!ids.Add(i.raw)||!ItemData.Valid(i.kind)||i.slot.Length>48||i.slot.Length>0&&!slots.Add(i.slot))throw new InvalidDataException();
                    items.Add(i);
                }
                int total=r.ReadInt32();if(total<0||total>16000)throw new InvalidDataException();
                for(int n=0;n<total;n++){
                    var tag=r.ReadString();Guid id;
                    if(!tag.StartsWith("DiveLink.Received.",StringComparison.Ordinal)||!Guid.TryParseExact(tag.Substring(18),"D",out id))throw new InvalidDataException();
                    receipts.Add(tag);
                }
                if(s.Position!=s.Length)throw new InvalidDataException();
            }
            return items;
        }
        internal string ImmediateBag(){
            CaptureBag();return bagReport.Length<9?null:Convert.ToBase64String(bagReport);
        }
        string BagOut(){return bagStream.Request+"^"+bagStream.Serve(bagAck,()=>bagReport);}
        void BagIn(string request,string packet){
            bagAck=request;
            if(store==null)return;
            bagStream.Receive(packet,bytes=>{
                if(bytes.Length==1 && bytes[0]==0)return;
                List<string> receipts;DecodeBag(bytes,store.World,link.PeerProfile,out receipts);
                var path=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slotName,"guest-checkpoints",store.World,link.PeerProfile.ToLowerInvariant()+".bag");
                Fleet.ReplaceRecord(path,Convert.ToBase64String(bytes));
            });
        }
        void FindBag(string root,string nativeSlot){
            string f=Path.Combine(root,nativeSlot,"resume-bag");
            if(File.Exists(f))resumeFile=f;
        }
        void BeginResume(){
            if(resuming||resumeFile==null||view==null||!Ready()||!link.Visible)return;
            var bytes=Convert.FromBase64String(File.ReadAllText(resumeFile));
            var token=Path.Combine(Path.GetDirectoryName(resumeFile),"resume-token");
            bagReceipt="DiveLink.Backpack."+CargoStore.Id((File.Exists(token)?File.ReadAllText(token):"")+Convert.ToBase64String(bytes));
            if(StoryGoalManager.main.completedGoals.Contains(bagReceipt)){resumeFile=null;return;}
            List<string> receipts;var items=DecodeBag(bytes,view.world,player,out receipts);
            if(bytes[0]==2){resumeFile=null;return;}
            resuming=true;driver.StartCoroutine(RestoreFully(ResumeBag(items,receipts),()=>{}));
        }
        IEnumerator ResumeBag(List<Held> wanted,List<string> receipts){
            var prepared=new List<Held>();var old=new List<Held>();var added=new List<Held>();
            bool committed=false;
            try{
                var current=HeldItems().ToDictionary(i=>i.raw);
                // Newer transfers into a locker or a recipe supersede this snapshot.
                wanted.RemoveAll(i=>remoteImported.Contains(CargoStore.Id(i.raw)));
                foreach(var entry in wanted){
                    Held same;
                    if(current.TryGetValue(entry.raw,out same)&&same.slot==entry.slot&&same.kind==entry.kind){current.Remove(entry.raw);continue;}
                    TechType type;if(!Enum.TryParse(ItemData.Type(entry.kind),out type))throw new InvalidDataException();
                    var task=CraftData.GetPrefabForTechTypeAsync(type,false);yield return task;
                    if(!task.GetResult())throw new InvalidDataException("Предмет не загрузился.");
                    var go=Utils.SpawnFromPrefab(task.GetResult(),Inventory.main.container.tr);entry.item=go.GetComponent<Pickupable>();
                    prepared.Add(entry);go.SetActive(false);
                    bool restored=false;yield return RestoreFully(EquipmentState.Restore(go,entry.kind),()=>restored=true);
                    if(!restored)throw new InvalidDataException("Не удалось восстановить состояние предмета.");
                }
                if(!Ready()||!link.Visible)yield break;
                foreach(var entry in current.Values){
                    if(!Detach(entry))throw new IOException("Рюкзак изменился во время восстановления.");
                    old.Add(entry);
                }
                foreach(var entry in prepared){
                    var uid=entry.item.GetComponent<UniqueIdentifier>();
                    // Release the old native identity before registering its replacement.
                    var prior=old.FirstOrDefault(i=>i.raw==entry.raw);
                    if(prior!=null)prior.item.GetComponent<UniqueIdentifier>().Id=Guid.NewGuid().ToString();
                    uid.Id=entry.raw;
                    if(!Attach(entry))throw new IOException("Не хватило места для восстановления рюкзака.");
                    added.Add(entry);
                }
                var goals=StoryGoalManager.main.completedGoals;
                foreach(var receipt in receipts)goals.Add(receipt);
                goals.Add(bagReceipt);committed=true;resumeFile=null;scanAt=0;
            }finally{
                if(committed){foreach(var entry in old)UnityEngine.Object.Destroy(entry.item.gameObject);}
                else{
                    foreach(var entry in added)Detach(entry);
                    foreach(var entry in prepared)if(entry.item){entry.item.GetComponent<UniqueIdentifier>().Id=Guid.NewGuid().ToString();UnityEngine.Object.Destroy(entry.item.gameObject);}
                    foreach(var entry in old){entry.item.GetComponent<UniqueIdentifier>().Id=entry.raw;Attach(entry);}
                }
                resuming=false;
            }
        }
        static bool Attach(Held i){
            i.item.Pickup(false);
            return i.slot.Length==0?Inventory.main.container.AddItem(i.item)!=null:Inventory.main.equipment.AddItem(i.slot,new InventoryItem(i.item),true);
        }
        static bool Detach(Held i){
            return i.slot.Length==0?Inventory.main.container.RemoveItem(i.item,true):Inventory.main.equipment.RemoveItem(i.item);
        }
    }
}
