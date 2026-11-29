using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;
namespace BelowZeroDive
{
    public sealed partial class SharedStation : IDisposable
    {
        public static SharedStation Active;
        readonly DiveLink link;
        readonly CargoStore store;
        readonly GuestEscrow escrow;
        GuestEscrow.Offer sending;
        readonly SnapshotStream largeCommand=new SnapshotStream();
        string commandAck=",0",lastLarge="";byte[] commandBytes={46};
        readonly SnapshotStream stream=new SnapshotStream();
        readonly StationMirrors mirrors;
        readonly string player;
        readonly HashSet<string> remoteImported=new HashSet<string>();
        readonly Dictionary<string,BoxView> savedBoxes=new Dictionary<string,BoxView>();
        readonly Dictionary<string,StorageContainer> local=new Dictionary<string,StorageContainer>();
        readonly Dictionary<string,BoxView> nearby=new Dictionary<string,BoxView>();
        StationView view;
        byte[] packed;
        string peer="",ack=",0",command=".",response=".",status="";
        bool panel,fault,cleaning;
        public bool Quarantined(Pickupable p){return !cleaning && Imported(p);}
        Vector2 scroll;float scanAt;
        public SharedStation(DiveLink link,bool host,string slot,MonoBehaviour runner){
            if(host)link.GroundOut=GroundFrame;else link.GroundIn=ReadGround;
            this.link=link;driver=runner;slotName=slot;
            string root=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink");Directory.CreateDirectory(root);
            string profile=Path.Combine(root,"diver.id");
            if(!File.Exists(profile)){
                string temp=profile+Guid.NewGuid().ToString("N");
                File.WriteAllText(temp,Guid.NewGuid().ToString("N"));try{File.Move(temp,profile);}finally{if(File.Exists(temp))File.Delete(temp);}
            }
            player=File.ReadAllText(profile);ConfigureFriends(root);
            if(!host)FindBag(root,SaveLoadManager.main.GetCurrentSlot());
            if(!CargoStore.Identifier(player)||string.IsNullOrEmpty(slot)||slot!=Path.GetFileName(slot))throw new IOException("Некорректный профиль или слот.");
            escrow=new GuestEscrow(Path.Combine(root,slot,"offers-v1"));
            mirrors=new StationMirrors(runner);
            if(host){
                store=new CargoStore(Path.Combine(root,slot,"cargo-v1"));
                try{foreach(var e in store.ReadBoxes()){
                    var snapshot=StationView.Unpack(Convert.FromBase64String(e.Value));var box=snapshot.boxes.Single();
                    if(snapshot.world!=store.World||box.id!=e.Key)throw new InvalidDataException("Шкаф другого мира.");
                    savedBoxes.Add(e.Key,box);
                }}catch{store.Dispose();throw;}
            }
        }
        static string Identity(Component c){
            var id=c.GetComponent<UniqueIdentifier>();return id==null||string.IsNullOrEmpty(id.Id)?null:CargoStore.Id(id.Id);
        }
        static bool IsLocker(Constructable c){return c!=null&&c.constructed&&(c.techType==TechType.Locker||c.techType==TechType.SmallLocker);}
        Vector3 BoxPosition(BoxView box){
            StorageContainer bin;
            if(local.TryGetValue(box.id,out bin) && bin && bin.GetComponentInParent<SeaTruckSegment>())return bin.transform.position;
            return Fleet.Active==null?box.pos:Fleet.Active.BoxPosition(box.id,box.pos);
        }
        static float Range(Vector3 pos){return Player.main==null?float.MaxValue:(Player.main.transform.position-pos).sqrMagnitude;}
        static string Bag(string id){return "P"+id;}
        static string Box(string id){return "B"+id;}
        public string WorldId {get{return store!=null?store.World:(view==null?null:view.world);}}
        float nextLoose;
        public void Update(){
            if(BagPending){try{BeginResume();}catch(Exception e){Fail(e);}return;}
            Interaction();
            if(fault || Inventory.main==null)return;
            try{
                float now=Time.realtimeSinceStartup;
                if(now>=nextLoose){nextLoose=now+.12f;UpdateLoose();}
                if(now<scanAt)return;
                scanAt=now+2f;
                Deliver();PublishBackpack();CaptureBag();
                if(store!=null)Scan();
                else {
                    Clean(Inventory.main.container,false,"",0);
                    if(view!=null && link.Visible && command=="."){
                        var offer=escrow.Offers.Values.FirstOrDefault(o=>!o.Done && o.World==view.world && (GuestEscrow.Fitting(o.Box)||CargoStore.DropOwner(o.Box)||(Together&&o.Box==link.PeerProfile)||view.boxes.Any(b=>b.id==o.Box && Range(BoxPosition(b))<=25)));
                        if(offer!=null)SendOffer(offer,offer.Box);
                    }
                }
            }catch(Exception e){Fail(e);}
        }
        void Fail(Exception e){fault=true;status="Склад приостановлен: "+e.Message;Debug.LogError("Dive Link storage: "+e);}
        public bool Imported(Pickupable p){if(p==null)return false;string id=Identity(p);return id!=null && (escrow.Offers.ContainsKey(id)||(store!=null&&store.Find(id)!=null)||remoteImported.Contains(id));}
        void Clean(ItemsContainer container,bool import,string box,int capacity){
            if(container==null)return;
            foreach(var type in container.GetItemTypes().ToArray()){

                var entries=container.GetItems(type);
                if(entries==null)continue;
                foreach(var item in entries.ToArray()){
                    var p=item.item;string id=p==null?null:Identity(p);if(id==null)continue;
                    if(!Imported(p)){
                        if(!import||Count(Box(box))>=capacity)continue;
                        string state=EquipmentState.Capture(p);if(!ItemData.Valid(state)||!store.Move(id,state,"-",Box(box),0))continue;
                    }
                    // The committed object is recovered from host storage even if
                    // Unity restores an older backpack or locker on the next load.
                    cleaning=true;
                    try{if(container.RemoveItem(p,true))UnityEngine.Object.Destroy(p.gameObject);}
                    finally{cleaning=false;}
                }
            }
        }
        int Count(string owner){return store.Items.Count(i=>i.Owner==owner);}
        static bool IsSuitHold(StorageContainer bin){var suit=bin.GetComponentInParent<Exosuit>();return suit && suit.storageContainer==bin;}
        void Scan(){
            if(Inventory.main!=null)Clean(Inventory.main.container,false,"",0);
            nearby.Clear();local.Clear();
            var shared=new List<BoxView>();
            foreach(var s in UnityEngine.Object.FindObjectsOfType<StorageContainer>()){
                if(s.container==null)continue;
                var c=s.GetComponentInParent<Constructable>();
                bool locker=IsLocker(c);
                if(!locker && ((s.containerType!=ItemsContainerType.Default && !IsSuitHold(s))||s.GetComponent<Recyclotron>()!=null||s.GetComponentInParent<Pickupable>()!=null)){Clean(s.container,false,"",0);continue;}
                var anchor=locker?c.transform:s.transform;
                var ident=anchor.GetComponentInParent<UniqueIdentifier>();
                if(ident==null||string.IsNullOrEmpty(ident.Id))continue;
                string id=locker?Identity(c):(s.storageRoot==null?null:Identity(s.storageRoot));
                if(id==null)continue;
                var box=new BoxView{id=id,pos=anchor.position,rot=anchor.rotation,tech=locker?(int)c.techType:0,capacity=Math.Max(1,s.width*s.height)};
                if(locker){
                    var parent=c.GetComponentInParent<Base>();
                    if(parent){box.raw=c.GetComponent<UniqueIdentifier>().Id;box.parent=Identity(parent);box.fabricator=CanUseFabricator(parent,s);}
                    if(Construction.Active!=null && Construction.Active.IsRemoved(id))continue;
                }
                nearby[id]=box;local[id]=s;bool enabled=true;
                if(!savedBoxes.ContainsKey(id)){
                    var descriptor=new StationView{world=store.World,boxes=new[]{box},items=new ItemView[0],bases=new FloorPlan[0]};
                    store.Share(id,Convert.ToBase64String(descriptor.Pack()));savedBoxes[id]=box;
                }
                Clean(s.container,enabled,id,box.capacity);
                if(enabled)shared.Add(box);
            }
            foreach(var c in UnityEngine.Object.FindObjectsOfType<Constructable>()){
                if(!c.constructed || c is ConstructableBase || IsLocker(c) || !Construction.Furniture(c.techType))continue;
                var parent=c.GetComponentInParent<Base>();var uid=c.GetComponent<UniqueIdentifier>();
                if(!parent || !uid || !CargoStore.Identifier(Identity(parent)) || !CargoStore.Identifier(Identity(c)))continue;
                shared.Add(new BoxView{id=Identity(c),raw=uid.Id,parent=Identity(parent),pos=c.transform.position,
                    rot=c.transform.rotation,tech=(int)c.techType,capacity=0});
            }
            var recovery=savedBoxes.Values.Where(b=>!nearby.ContainsKey(b.id)&&Count(Box(b.id))>0).ToArray();
            foreach(var b in recovery){nearby[b.id]=b;shared.Add(b);}
            mirrors.Update(new StationView{boxes=recovery,bases=new FloorPlan[0]});
            var plans=new List<FloorPlan>();var utilities=new List<HabitatState>();
            foreach(Base b in UnityEngine.Object.FindObjectsOfType<Base>()){
                if(b.isGhost)continue;
                string id=Identity(b);if(id==null)continue;

                RestorePowerCharges(b,id);
                var p=FloorPlan.Read(b,id);if(p!=null){plans.Add(p);utilities.Add(HabitatState.Read(id,b));}
            }
            view=new StationView{world=store.World,utilities=utilities.ToArray(),removed=Construction.Active==null?null:Construction.Active.RemovedIds(),boxes=shared.OrderBy(b=>b.id).ToArray(),bases=plans.OrderBy(b=>b.id).ToArray(),
                items=store.Items.OrderBy(i=>i.Id).Select(i=>new ItemView{id=i.Id,kind=i.Kind,version=i.Version,owner=i.Owner}).ToArray()};
            packed=view.Pack();
        }
        public string Outgoing(){
            if(fault)return ".";
            if(store==null){
                string body=command.Length>320?command:".";
                if(lastLarge!=body){lastLarge=body;commandBytes=System.Text.Encoding.ASCII.GetBytes(body);}
                return player+"~"+stream.Request+"~"+(body=="."?command:".")+"~"+largeCommand.Serve(commandAck,()=>commandBytes);
            }
            if(packed==null)return ".";
            try{return stream.Serve(ack,()=>packed)+"~"+response+"~"+largeCommand.Request;}catch(Exception e){Fail(e);return ".";}
        }
        public void Incoming(string data){
            if(fault)return;
            string[] f=data.Split('~');
            try{
                if(store!=null){
                    if(f.Length!=4||f[0]!=link.PeerProfile)return;
                    peer=f[0];ack=f[1];largeCommand.Receive(f[3],b=>{string msg=System.Text.Encoding.ASCII.GetString(b);if(msg!=".")Process(peer,msg,Point(link.Remote));});
                    if(f[2]!=".")Process(peer,f[2],new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z));
                }else if(f.Length==3){
                    commandAck=f[2];
                    stream.Receive(f[0],bytes=>{StationView next;
                        try{next=StationView.Unpack(bytes);}catch(InvalidDataException e){Debug.LogWarning("Dive Link skipped invalid station snapshot: "+e.Message);return;}
                        catch(EndOfStreamException e){Debug.LogWarning("Dive Link skipped incomplete station snapshot: "+e.Message);return;}
                        if(view!=null&&next.world!=view.world)command=".";view=next;remoteImported.Clear();foreach(var entry in view.items)remoteImported.Add(entry.id);if(Construction.Active!=null){Construction.Active.ReceivePlans(view);mirrors.Update(new StationView{world=view.world,boxes=view.boxes,bases=new FloorPlan[0]});}else mirrors.Update(view);});
                    if(command!="."&&f[1].StartsWith(command.Split(',')[0]+",",StringComparison.Ordinal)){
                        bool crafting=command.IndexOf(",craft:",StringComparison.Ordinal)>=0;
                        status=crafting?(f[1].EndsWith(",ok")?"Изготовлено. Результат в шкафу.":"Проверьте питание изготовителя и материалы в шкафу."):f[1].EndsWith(",ok")?"Перенос записан.":"Предмет уже перемещён или шкаф недоступен.";
                        if(sending!=null && f[1].EndsWith(",ok"))escrow.Confirm(sending);
                        sending=null;command=".";
                    }
                }
            }catch(Exception e){Fail(e);}
        }
        void Process(string diver,string msg,Vector3 pos){
            string[] f=msg.Split(',');int v;
            if(f.Length!=6||!CargoStore.Identifier(f[0])||f[1]!=store.World||!int.TryParse(f[4],out v))return;
            if(response.StartsWith(f[0]+",",StringComparison.Ordinal))return;
            response=f[0]+",no";
            if(FittingCommand(diver,f,v,pos) || GroundCommand(diver,f,v,pos) || FriendCommand(diver,f,v))return;
            if(f[5]=="dismantle" && Construction.Active!=null && view!=null){
                var furniture=view.boxes.FirstOrDefault(b=>b.id==f[2] && b.capacity==0 && !string.IsNullOrEmpty(b.raw));
                UniqueIdentifier uid;
                if(furniture!=null && (furniture.pos-pos).sqrMagnitude<=25 && UniqueIdentifier.TryGetIdentifier(furniture.raw,out uid) && uid &&
                    Construction.Active.Dismantle(uid.GetComponent<Constructable>(),diver)){response=f[0]+",ok";scanAt=0;return;}
            }
            BoxView box;
            if(!nearby.TryGetValue(f[2],out box)||!store.Shared(box.id)||(pos-BoxPosition(box)).sqrMagnitude>25)return;
            if(Construction.Active!=null && Construction.Active.IsRemoved(box.id))return;
            if(f[5].StartsWith("craft:",StringComparison.Ordinal)){
                if(CraftFromLocker(box,f[3],f[5].Substring(6))){response=f[0]+",ok";scanAt=0;}
                return;
            }
            if(f[5]=="dismantle"){
                StorageContainer bin;
                if(local.TryGetValue(box.id,out bin) && bin && Count(Box(box.id))==0 && Construction.Active!=null &&
                    Construction.Active.Dismantle(bin.GetComponentInParent<Constructable>(),diver)){response=f[0]+",ok";scanAt=0;}
                return;
            }
            CargoItem i=store.Find(f[3]);
            if(f[5].StartsWith("offer:",StringComparison.Ordinal)){
                string kind=f[5].Substring(6);
                if(!CargoStore.Identifier(f[3])||!CargoStore.Mineral(kind))return;
                if(i!=null || (local.ContainsKey(box.id) && Count(Box(box.id))<box.capacity && store.Move(f[3],kind,"-",Box(box.id),0))){response=f[0]+",ok";scanAt=0;}
                return;
            }
            if(i==null)return;
            string origin=Box(box.id),dest="N"+diver;
            if(f[5]=="put"){string tmp=origin;origin=Bag(diver);dest=tmp;}
            else if(f[5]!="take")return;
            if(i.Version==v+1 && i.Owner==dest){response=f[0]+",ok";return;}
            if(f[5]=="put" && (!local.ContainsKey(box.id)||Count(dest)>=box.capacity))return;
            if(store.Move(i.Id,i.Kind,origin,dest,v)){response=f[0]+",ok";scanAt=0;}
        }
        void SendOffer(GuestEscrow.Offer o,string target){
            sending=o;
            command=string.Join(",",new[]{Guid.NewGuid().ToString("N"),o.World,target,o.Item,"0","offer:"+o.Kind});
            status="Вклад ожидает подтверждения хоста.";
        }
        void Move(BoxView box,ItemView i,string action){
            string req=string.Join(",",new[]{Guid.NewGuid().ToString("N"),view.world,box.id,i.id,i.version.ToString(),action});
            if(store==null){command=req;status="Ожидание хоста…";}
            else{Process(player,req,Player.main.transform.position);status=response.EndsWith(",ok")?"Перенос записан.":"Шкаф недоступен.";}
        }
        public bool PreventRemoval(Constructable c){
            if(!IsLocker(c))return false;
            if(store==null)return view!=null && view.items.Any(item=>item.owner==Box(Identity(c)));
            string id=Identity(c);return id!=null&&store.Shared(id)&&(fault||Count(Box(id))>0);
        }
        internal void Salvage(string raw,string recipient,string[] materials){
            for(int i=0;i<materials.Length;i++){
                string id=CargoStore.Id("salvage|"+raw+"|"+i);
                if(store.Find(id)==null && !store.Move(id,materials[i],"-","N"+recipient,0))throw new IOException("Не удалось записать возврат материала");
            }
            scanAt=0;
        }
        internal bool AskDismantle(Constructable c){
            string id=Identity(c);if(fault || view==null || !view.boxes.Any(b=>b.id==id))return true;
            if(command=="." && !PreventRemoval(c))Request(id,id,0,"dismantle");
            return true;
        }
        public void Dispose(){ClearLoose();if(delivering!=null)driver.StopCoroutine(delivering);Close();if(input!=null)UnityEngine.Object.Destroy(input.gameObject);if(mirrors!=null)mirrors.Dispose();if(store!=null)store.Dispose();}
    }
    [HarmonyPatch(typeof(ItemsContainer),"IItemsContainer.AllowedToRemove")]
    static class CargoQuarantine
    {
        static bool Prefix(Pickupable __0,ref bool __result){
            if(SharedStation.Active==null||!SharedStation.Active.Quarantined(__0))return true;
            __result=false;return false;
        }
    }
    [HarmonyPatch(typeof(Constructable),"CanDeconstruct")]
    static class CargoDeconstruction
    {
        static bool Prefix(Constructable __instance,ref string __0,ref bool __result){
            if(SharedStation.Active==null||!SharedStation.Active.PreventRemoval(__instance))return true;
            __0="Сначала освободите общий шкаф.";__result=false;return false;
        }
    }
}
