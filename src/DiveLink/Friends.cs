using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;

namespace BelowZeroDive
{
    public sealed partial class SharedStation
    {
        readonly SnapshotStream inventoryStream=new SnapshotStream();
        readonly Dictionary<string,string> remoteNative=new Dictionary<string,string>();
        byte[] inventoryBytes={45};
        string inventoryAck=",0",wanted=".",focus,look;
        string banDir;
        readonly HashSet<string> banned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uGUI_InputGroup input;
        static Vector3 Point(Position p){return new Vector3(p.X,p.Y,p.Z);}
        bool Together {get{return link.Visible && link.LocalAlive && link.RemoteAlive && (Point(link.Local)-Point(link.Remote)).sqrMagnitude<=25;}}
        void ConfigureFriends(string root){
            link.Profile=player;
            banDir=Path.Combine(root,"blocked");Directory.CreateDirectory(banDir);
            foreach(var f in Directory.GetFiles(banDir,"*.id"))banned.Add(Path.GetFileNameWithoutExtension(f));
            link.Admitted=id=>!banned.Contains(id);
        }
        public void Moderation(){
            if(store==null)return;
            try{
                if(link.Visible){
                    if(GUILayout.Button("Кикнуть гостя"))RemoveGuest(false);
                    if(GUILayout.Button("Забанить гостя"))RemoveGuest(true);
                }
                foreach(string id in banned.ToArray()){
                    if(GUILayout.Button("Разбанить профиль "+id.Substring(0,8))){
                        File.Delete(Path.Combine(banDir,id+".id"));banned.Remove(id);
                    }
                }
            }catch(IOException e){status=e.Message;}
        }
        void RemoveGuest(bool ban){
            string id=link.PeerProfile;
            if(!CargoStore.Identifier(id))return;
            if(ban&& !banned.Contains(id)){CargoStore.Publish(Path.Combine(banDir,id+".id"),id);banned.Add(id);}
            link.Eject(ban);wanted=".";peer="";response=".";remoteNative.Clear();Close();
        }
        Dictionary<string,Pickupable> Backpack(){
            var map=new Dictionary<string,Pickupable>();
            if(Inventory.main==null||Inventory.main.container==null)return map;
            foreach(var t in Inventory.main.container.GetItemTypes()){

                var group=Inventory.main.container.GetItems(t);if(group==null)continue;
                foreach(var i in group){
                    var p=i.item;string id=p==null?null:Identity(p);
                    if(id!=null&&!Imported(p)&&p.GetTechType()!=TechType.None)map[id]=p;
                }
            }
            return map;
        }
        void PublishBackpack(){
            var fields=Backpack().OrderBy(p=>p.Key).Select(p=>p.Key+"="+NativeParcel.Preview(p.Value));
            inventoryBytes=Encoding.ASCII.GetBytes("-"+string.Join(",",fields.ToArray()));
        }
        public string FriendOut(){return inventoryStream.Request+"^"+inventoryStream.Serve(inventoryAck,()=>inventoryBytes)+"^"+wanted+"^"+(store==null && Fleet.Active!=null?Fleet.Active.Arrival():"-")+"^"+BagOut();}
        public void FriendIn(string data){
            var fields=data.Split('^');if(fields.Length!=6)return;
            try{BagIn(fields[4],fields[5]);}catch(IOException problem){status=problem.Message;}
            if(store!=null && link.RemoteAlive)((DivePlugin)driver).RecordArrival(link.PeerProfile,fields[3]);
            inventoryAck=fields[0];
            inventoryStream.Receive(fields[1],bytes=>{
                var text=Encoding.ASCII.GetString(bytes);
                if(text.Length==0||text[0]!='-')return;
                remoteNative.Clear();
                foreach(var entry in text.Substring(1).Split(',')){
                    var v=entry.Split('=');
                    if(v.Length==2&&CargoStore.Identifier(v[0])&&(CargoStore.Mineral(v[1])||v[1].EndsWith("!Preview",StringComparison.Ordinal)))remoteNative[v[0]]=v[1];
                }
            });
            if(store==null && Together && command=="." && view!=null && CargoStore.Identifier(fields[2])){
                Pickupable p;if(Backpack().TryGetValue(fields[2],out p))OfferNative(p,link.PeerProfile);
            }
        }
        void OfferNative(Pickupable p,string destination){
            if(p==null||Inventory.main==null||!Inventory.main.container.Contains(p)||Imported(p))return;
            string id=Identity(p),kind=EquipmentState.Capture(p);if(!ItemData.Valid(kind))return;
            if(store==null){var o=escrow.Reserve(id,view.world,destination,kind);Clean(Inventory.main.container,false,"",0);SendOffer(o,destination);}
            else {
                bool friend=destination==link.PeerProfile;
                if(friend && !Together)return;
                if(!friend && (!local.ContainsKey(destination)||Count(Box(destination))>=nearby[destination].capacity))return;
                if(store.Move(id,kind,"-",friend?"N"+destination:Box(destination),0)){
                    Clean(Inventory.main.container,false,"",0);scanAt=0;
                }
            }
        }
        bool FriendCommand(string diver,string[] f,int version){
            bool byHost=diver==player;
            string partner=byHost?link.PeerProfile:player;
            if(f[2]!=partner || !CargoStore.Identifier(partner))return false;
            if(!Together)return true;
            string id=f[3],action=f[5];
            string own=Bag(diver),other=Bag(partner);var item=store.Find(id);
            bool ok=false;
            if(action.StartsWith("offer:",StringComparison.Ordinal)){
                string kind=action.Substring(6);
                ok=CargoStore.Mineral(kind)&&(item!=null||store.Move(id,kind,"-","N"+partner,0));
            }else if(action=="native"){
                Pickupable p;
                if(!byHost && Backpack().TryGetValue(id,out p)){
                    ok=store.Move(id,EquipmentState.Capture(p),"-","N"+diver,0);
                    if(ok)Clean(Inventory.main.container,false,"",0);
                }else if(byHost && remoteNative.ContainsKey(id)){wanted=id;ok=true;}
                else ok=item!=null&&item.Owner=="N"+diver;
            }else if(item!=null && (action=="put"||action=="take")){
                string from=action=="take"?other:own,to="N"+(action=="take"?diver:partner);
                ok=(item.Owner==to&&item.Version==version+1)||store.Move(id,item.Kind,from,to,version);
            }
            if(ok){response=f[0]+",ok";scanAt=0;if(action.StartsWith("offer:")&&wanted==id)wanted=".";}
            return true;
        }
        void Request(string target,string id,int version,string action){
            string req=string.Join(",",new[]{Guid.NewGuid().ToString("N"),view.world,target,id,version.ToString(),action});
            if(store==null)command=req;
            else{
                Process(player,req,Player.main.transform.position);
                if(action.StartsWith("craft:",StringComparison.Ordinal))status=response.EndsWith(",ok")?"Изготовлено. Результат в шкафу.":"Проверьте питание изготовителя и материалы в шкафу.";
            }
        }
        public bool ShowsPanel {get{return panel;}}
        bool Pick(Vector3 center,float radius,Transform camera,ref float best){
            var delta=center-camera.position;float along=Vector3.Dot(delta,camera.forward);
            if(along<=0||along>4.5f||(delta-camera.forward*along).sqrMagnitude>radius*radius||along>=best)return false;
            RaycastHit hit;
            if(Physics.Raycast(camera.position,camera.forward,out hit,along,~0,QueryTriggerInteraction.Ignore)
                && hit.distance+radius+0.35f<along)return false;
            best=along;return true;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static bool InventoryKeyDown(){return Input.GetKeyDown(KeyCode.E);}
        void Interaction(){
            if(pendingClick!=null){
                var action=pendingClick;pendingClick=null;
                if(!fault && view!=null && command=="." && Player.main.IsAlive() && (store!=null || link.Visible))action();
            }
            if(Fleet.Active!=null && Fleet.Active.HasPassengerSeat){
                look=null;if(Fleet.Active.SeatKey())consumedFrame=Time.frameCount;
                return;
            }
            if(Player.main.cinematicModeActive || (uGUI.main && uGUI.main.intro && uGUI.main.intro.showing)){
                if(panel)Close();look=null;return;
            }
            if(panel){
                if((consumedFrame!=Time.frameCount && Input.GetKeyDown(KeyCode.E))||Input.GetKeyDown(KeyCode.Escape)||
                    (focus==link.PeerProfile && !Together)||(focus!=link.PeerProfile && (view==null||!view.boxes.Any(b=>b.id==focus&&Range(BoxPosition(b))<=25))))Close();
                return;
            }
            look=null;
            if(view==null||!SNCameraRoot.main||(store==null&&!link.Visible)||Time.timeScale==0||Player.main.GetPDA().isInUse)return;
            var cam=SNCameraRoot.main.GetAimingTransform();if(!cam)return;float best=float.MaxValue;
            foreach(var b in view.boxes)if(b.capacity>0 && Range(BoxPosition(b))<=25 && Pick(BoxPosition(b)+Vector3.up*.55f,.95f,cam,ref best))look=b.id;
            if(Together){
                var center=Point(link.Remote);
                // The network origin is at the feet when standing. Aim may intersect the head, torso or a swimming diver.
                if(Pick(center+Vector3.up*1.55f,.55f,cam,ref best) ||
                    Pick(center+Vector3.up*.75f,.7f,cam,ref best) || Pick(center,.8f,cam,ref best))look=link.PeerProfile;
            }
            if(look==null && Fleet.Active!=null && Fleet.Active.SeatKey()){consumedFrame=Time.frameCount;return;}
            if(look!=null && InventoryKeyDown())Open(look);
        }
        internal bool NativeStorage(StorageContainer storage){
            var furniture=storage.GetComponentInParent<Constructable>();
            bool locker=IsLocker(furniture);
            if(!locker && ((storage.containerType!=ItemsContainerType.Default && !IsSuitHold(storage)) || storage.GetComponent<Recyclotron>() || storage.GetComponentInParent<Pickupable>() || !storage.storageRoot))return true;
            string id=locker?Identity(furniture):((Fleet.Active==null?null:Fleet.Active.CargoKey(storage))??Identity(storage.storageRoot));
            if(id==null)return true;
            var boxes=view==null?new BoxView[0]:view.boxes;
            var box=boxes.FirstOrDefault(b=>b.capacity>0 && b.id==id);
            if(box==null){
                var anchor=locker?furniture.transform.position:storage.transform.position;
                var candidates=boxes.Where(b=>b.capacity>0 && b.tech==(locker?(int)furniture.techType:0) && (BoxPosition(b)-anchor).sqrMagnitude<.09f).Take(2).ToArray();
                if(candidates.Length==1)box=candidates[0];
            }
            if(box==null || fault || (store==null && !link.Visible)){ErrorMessage.AddMessage("Ожидание общего хранилища");scanAt=0;return false;}
            if(store==null && storage.container!=null && view!=null){
                foreach(var type in storage.container.GetItemTypes().ToArray()){
                    var items=storage.container.GetItems(type);
                    if(items==null)continue;
                    foreach(var item in items.ToArray()){
                        var p=item.item;string key=p?Identity(p):null;
                        if(key==null || Imported(p))continue;
                        string state=EquipmentState.Capture(p);
                        if(ItemData.Valid(state))escrow.Reserve(key,view.world,box.id,state);
                    }
                }
                Clean(storage.container,false,"",0);scanAt=0;
            }
            Open(box.id);
            return false;
        }
        void Open(string target){
            if(panel)return;
            consumedFrame=Time.frameCount;
            if(input==null){var go=new GameObject("Dive Link input");input=go.AddComponent<uGUI_InputGroup>();}
            input.Select(true);UWE.Utils.lockCursor=false;Cursor.lockState=CursorLockMode.None;Cursor.visible=true;focus=target;panel=true;
        }
        void Close(){if(panel){consumedFrame=Time.frameCount;if(input!=null)input.Deselect();}panel=false;focus=null;}
        public bool ContextKey {get{return panel||look!=null;}}
        public bool InteractionKeyHandled {get{return consumedFrame==Time.frameCount || (Fleet.Active!=null && Fleet.Active.HasPassengerSeat && Input.GetKeyDown(KeyCode.E)) || (ContextKey && Input.GetKeyDown(KeyCode.E));}}
        int consumedFrame=-1;
        static string Label(string spec){
            var f=spec.Split('!');string label=Language.main.Get(f[0]);
            if(ItemData.Fruit(f[0]) || ItemData.Ration(f[0])|| (f.Length>1 && (f[1]=="V"||f[1]=="Preview")))return label;
            if(f.Length==3)return label+" ("+(f[1]=="None"?"без батареи":Mathf.RoundToInt(ItemData.Amount(f[2])*100)+"%")+")";
            if(f.Length==2)return label+" ("+Mathf.RoundToInt(ItemData.Amount(f[1]))+")";
            return label;
        }
        Action pendingClick;
        void Contents(string owner,bool mine){
            if(view==null)return;
            string destination=focus;
            foreach(var g in view.items.Where(i=>i.owner==owner).GroupBy(i=>i.kind)){
                var item=g.First();
                if(GUILayout.Button(Label(item.kind)+"  ×"+g.Count()))pendingClick=()=>Request(destination,item.id,item.version,mine?"put":"take");
            }
            if(mine){
                foreach(var g in Backpack().Values.GroupBy(p=>NativeParcel.Preview(p))){
                    if(GUILayout.Button(Label(g.Key)+"  ×"+g.Count())){var selected=g.First();pendingClick=()=>OfferNative(selected,destination); }
                }
            }else if(focus==link.PeerProfile){
                foreach(var g in remoteNative.Where(k=>!view.items.Any(i=>i.id==k.Key)).GroupBy(k=>k.Value)){
                    if(GUILayout.Button(Label(g.Key)+"  ×"+g.Count())){string selected=g.First().Key;pendingClick=()=>Request(destination,selected,0,"native");}
                }
            }
        }
        public void Draw(){
            if(!panel){
                if(look!=null)GUI.Box(new Rect(Screen.width/2-110,Screen.height*.76f,220,26),look==link.PeerProfile?"E   Рюкзак напарника":"E   Открыть хранилище");
                return;
            }
            bool friend=focus==link.PeerProfile;
            float width=Math.Min(Screen.width-16,600);
            GUILayout.BeginArea(new Rect((Screen.width-width)/2,Screen.height*.15f,width,Screen.height*.65f),GUI.skin.window);
            try{
                GUILayout.Label(friend?"Рюкзак напарника":"Общее хранилище");
                if(fault || view==null){GUILayout.Label(status);return;}
                scroll=GUILayout.BeginScrollView(scroll);
                try{
                    GUI.enabled=command==".";
                    GUILayout.BeginHorizontal();
                    try{
                        GUILayout.BeginVertical(GUILayout.Width(width*.46f));try{GUILayout.Label("Положить из рюкзака");Contents(Bag(player),true);}finally{GUILayout.EndVertical();}
                        GUILayout.BeginVertical();try{GUILayout.Label("Забрать");Contents(friend?Bag(focus):Box(focus),false);}finally{GUILayout.EndVertical();}
                    }finally{GUILayout.EndHorizontal();}
                    if(!friend)DrawRecipes(focus);
                }finally{GUI.enabled=true;GUILayout.EndScrollView();}
                if(store==null && command=="." && !friend){
                    var retry=escrow.Offers.Values.FirstOrDefault(o=>!o.Done && o.World==view.world);
                    if(retry!=null && GUILayout.Button("Завершить отложенный перенос"))SendOffer(retry,focus);
                }
                if(status!="")GUILayout.Label(status);
                if(GUILayout.Button("Закрыть"))Close();
            }finally{GUILayout.EndArea();}
        }
    }
}

namespace BelowZeroDive {
    [HarmonyPatch(typeof(StorageContainer),"Open")]
    static class SharedStorageOpen {
        static bool Prefix(StorageContainer __instance){return SharedStation.Active==null || SharedStation.Active.NativeStorage(__instance);}
    }
    [HarmonyPatch(typeof(GameInput),"GetButtonDown")]
    static class DiveContextInput {
        static void Postfix(GameInput.Button __0,ref bool __result){
            if(__result && __0==GameInput.Button.PDA && SharedStation.Active!=null && (SharedStation.Active.InteractionKeyHandled || (Input.GetKeyDown(KeyCode.E) && Expedition.Active!=null && Expedition.Active.HasSceneInput())))__result=false;
        }
    }
}
