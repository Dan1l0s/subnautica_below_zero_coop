using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;

namespace BelowZeroDive
{
    // Both peers address loose resources by species and world position rounded to 10 cm.
    // Distant cells use the nearby guest observation and the same durable claim.
    public sealed partial class Harvest
    {
        public static Harvest Active;
        readonly DiveLink link;
        readonly HarvestLedger ledger;
        readonly HashSet<string> caughtFish=new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> removed = new HashSet<string>();
        readonly Dictionary<string,Pickupable> loaded = new Dictionary<string,Pickupable>();
        Dictionary<Pickupable,string> anchors = new Dictionary<Pickupable,string>();
        Dictionary<Pickupable,string> nextAnchors = new Dictionary<Pickupable,string>();
        readonly HashSet<string> ambiguous = new HashSet<string>();
        Pickupable pending;
        string requested="", ticket="", reply=".", fault="";
        int cursor, peerCursor;
        bool confirmed;
        readonly Queue<KeyValuePair<string,string>> recovery=new Queue<KeyValuePair<string,string>>();
        float scanAt,retryAwardAt;
        bool deliveryDelayed;
        public string Status { get { return fault.Length>0 ? fault : deliveryDelayed ? "Добыча записана, выдача ожидает доступ к хранилищу." : "Общих находок: "+(ledger==null ? cursor : ledger.Entries.Count); } }

        public Harvest(DiveLink link, bool host, string slot,MonoBehaviour runner)
        {
            this.link=link;this.runner=runner;
            if(host)
            {
                if(string.IsNullOrEmpty(slot) || slot!=Path.GetFileName(slot)) throw new IOException("Нужен загруженный слот сохранения.");
                string path=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"harvest-v1.log");
                ledger=new HarvestLedger(path);
                foreach(var award in ledger.Recipients)recovery.Enqueue(award);
                foreach(string line in ledger.Entries) Remember(line.Split('|')[0]);
            }
            OpenRocks(slot);OpenGarden(slot);OpenVeins(slot);
            link.Outgoing=()=>Outgoing()+"~"+RockFrame()+"~"+GardenFrame()+"~"+PopulationOut()+"~"+VeinFrame();
            link.Incoming=data=>{var frames=data.Split('~');Incoming(frames[0]);if(frames.Length>=2)ReadRockFrame(frames[1]);if(frames.Length>=3)GardenIn(frames[2]);if(frames.Length>=4)PopulationIn(frames[3]);if(frames.Length>=5)ReadVeins(frames[4]);};
        }
        static readonly HashSet<TechType> minerals=new HashSet<TechType>(Array.ConvertAll(HarvestLedger.Minerals,
            name=>(TechType)Enum.Parse(typeof(TechType),name)));
        static bool Supported(Pickupable p){return p && (minerals.Contains(p.GetTechType()) || HarvestLedger.HandPlant(p.GetTechType().ToString()) && !p.GetComponentInParent<Planter>());}
        static string At(Pickupable p)
        {
            Vector3 v=p.transform.position;
            return p.GetTechType()+":"+Mathf.RoundToInt(v.x*10)+":"+Mathf.RoundToInt(v.y*10)+":"+Mathf.RoundToInt(v.z*10);
        }
        static readonly System.Reflection.FieldInfo InventoryItemField = AccessTools.Field(typeof(Pickupable), "inventoryItem");
        bool Loose(Pickupable p){return p!=null && p.gameObject.activeInHierarchy && InventoryItemField.GetValue(p)==null && (!p.attached || p.isPickupable && HarvestLedger.HandPlant(p.GetTechType().ToString()) && !p.GetComponentInParent<Planter>());}
        string Key(Pickupable p){string k;if(anchors.TryGetValue(p,out k))return k;
            var uid=p.GetComponent<UniqueIdentifier>();return uid && dropKeys.TryGetValue(uid.Id,out k)?k:At(p); }
        public void Update()
        {
            if(recovery.Count>0 && SharedStation.Active!=null && Time.realtimeSinceStartup>=retryAwardAt){
                var award=recovery.Peek();
                try{
                    deliveryDelayed=!SharedStation.Active.AwardHarvest(award.Key,award.Value);
                    if(!deliveryDelayed)recovery.Dequeue();
                }catch(IOException){deliveryDelayed=true;}
                catch(UnauthorizedAccessException){deliveryDelayed=true;}
                if(deliveryDelayed)retryAwardAt=Time.realtimeSinceStartup+3;
            }
            if(confirmed){
                var item=pending;confirmed=false;
                if(Supported(item) && SharedStation.Active!=null && SharedStation.Active.TakeClaimedMineral(requested,item))replicas.Remove(requested);
                pending=null;Hide(requested);ticket="";requested="";
                if(item && Loose(item))item.gameObject.SetActive(false);
                Player.main.PlayGrab();
            }
            if(Time.realtimeSinceStartup<scanAt)return;
            scanAt=Time.realtimeSinceStartup+1.5f;
            ScanRocks();ScanGarden();
            nextAnchors.Clear();
            loaded.Clear(); ambiguous.Clear();
            foreach(Pickupable p in UnityEngine.Object.FindObjectsOfType<Pickupable>())
            {
                if(!Supported(p)){
                    if(ledger!=null && caughtFish.Count>0 && ItemData.Fish(p.GetTechType().ToString()) && Loose(p)){
                        var identity=p.GetComponent<PrefabIdentifier>();if(identity && RetiredFish(identity.Id))p.gameObject.SetActive(false);
                    }
                    continue;
                }
                if(!Loose(p))continue;
                string key=Key(p); nextAnchors[p]=key;
                Pickupable previousItem;GameObject mirror;
                if(loaded.TryGetValue(key,out previousItem)){
                    if(replicas.TryGetValue(key,out mirror) && (mirror==p.gameObject || mirror==previousItem.gameObject)){
                        replicas.Remove(key);mirror.SetActive(false);UnityEngine.Object.Destroy(mirror);
                        if(mirror==p.gameObject)continue;
                    }else ambiguous.Add(key);
                }
                loaded[key]=p;
                if(removed.Contains(key) && p!=pending) p.gameObject.SetActive(false);
            }
            var previous=anchors;anchors=nextAnchors;nextAnchors=previous;ScanPopulation();
        }
        void Remember(string key){
            removed.Add(key);
            if(key.StartsWith("Fish.",StringComparison.Ordinal))caughtFish.Add(key.Split(':')[1]);
        }
        internal bool RetiredFish(string id){return caughtFish.Contains(id);}
        void Hide(string key)
        {
            Remember(key); Pickupable p;
            PickPrefab plant;
            if(handPlants.TryGetValue(key,out plant) && plant && !plant.GetPickedState())plant.SetPickedState(true);
            if(key.StartsWith("Fish.",StringComparison.Ordinal) && Wildlife.Active!=null){
                p=Wildlife.Active.CatchTarget(key);if(p && p!=pending)p.gameObject.SetActive(false);
                return;
            }
            if(loaded.TryGetValue(key,out p) && Loose(p) && p!=pending) p.gameObject.SetActive(false);
        }
        bool ReachableResource(string key,Vector3 diver){
            Pickupable item;
            if(key.StartsWith("Fish.",StringComparison.Ordinal)){var target=Wildlife.Active==null?null:Wildlife.Active.CatchTarget(key);return target && (target.transform.position-diver).sqrMagnitude<=36;}
            if(key.StartsWith("Rock",StringComparison.Ordinal)){
                int dot=key.IndexOf('.'), colon=key.IndexOf(':');
                if(dot<5 || colon<=dot)return false;
                string source=key.Substring(4,dot-4)+key.Substring(colon);
                string kind;
                if(!stones.TryGetValue(source,out kind) || StoneKey(source,kind)!=key)return false;
                UniqueIdentifier drop;
                if(UniqueIdentifier.TryGetIdentifier(StoneId(source),out drop) && drop && drop.gameObject.activeInHierarchy)
                    return (drop.transform.position-diver).sqrMagnitude<=36;
            }
            PickPrefab plant;
            if(handPlants.TryGetValue(key,out plant) && plant && !plant.GetPickedState())return (plant.transform.position-diver).sqrMagnitude<=36;
            if(ambiguous.Contains(key))return false;
            if(loaded.TryGetValue(key,out item) && Loose(item))return (item.transform.position-diver).sqrMagnitude<=36;
            // Independent Steam slots stream different resource populations. In a distant cell
            // reserve the guest-observed mineral against the same permanent host ledger.
            var f=key.Split(':');
            var point=new Vector3(int.Parse(f[1]),int.Parse(f[2]),int.Parse(f[3]))*.1f;
            return Player.main && ((point-Player.main.transform.position).sqrMagnitude>256*256 || dropKeys.ContainsValue(key)) &&
                (point-diver).sqrMagnitude<=36;
        }
        internal bool AquariumCollect(SeaTruckAquarium tank,Pickupable fish){
            if(ledger==null)return false;
            var storage=tank.storageContainer;
            if(!storage || !storage.storageRoot || !fish || Wildlife.Active==null || SharedStation.Active==null)return false;
            var key=Wildlife.Active.CatchKey(fish);string id=CargoStore.Id(storage.storageRoot.Id);
            if(key==null || !SharedStation.Active.AquariumHasRoom(id) || removed.Contains(key))return false;
            string owner="B"+id;
            if(Commit(key,Guid.NewGuid().ToString("N"),owner)){
                Remember(key);fish.gameObject.SetActive(false);
                try{SharedStation.Active.AwardHarvest(key,owner);}
                catch(IOException){deliveryDelayed=true;}
                catch(UnauthorizedAccessException){deliveryDelayed=true;}
            }
            return false;
        }
        bool Commit(string key,string id,string recipient)
        {
            if(fault.Length>0)return false;
            try{
                if(SharedStation.Active==null || !ledger.Claim(key,id,recipient))return false;
                recovery.Enqueue(new KeyValuePair<string,string>(key,recipient));
                return true;
            }
            catch(IOException){fault="Ошибка журнала: добыча приостановлена.";return false;}
            catch(UnauthorizedAccessException){fault="Нет доступа к журналу: добыча приостановлена.";return false;}
        }
        public bool GuardForce(Pickupable p,ref bool result)
        {
            if(!Supported(p) && (Wildlife.Active==null || Wildlife.Active.CatchKey(p)==null))return false;
            result=Inventory.main.Pickup(p,false);
            return true;
        }
        public bool QueueClick(Pickupable p){return !Intercept(p);}
        public bool Intercept(Pickupable p)
        {
            if(SharedStation.Active!=null && SharedStation.Active.Imported(p))return false;
            if(Wildlife.Active!=null && Wildlife.Active.HiddenFish(p))return false;
            string fish=Wildlife.Active==null || !p?null:Wildlife.Active.CatchKey(p);
            if(!Supported(p) && fish==null)return true;
            if(!Loose(p) || !Inventory.main.container.HasRoomFor(p))return false;
            string key=fish??Key(p);
            if(removed.Contains(key) || ambiguous.Contains(key))return false;
            if(ledger!=null)
            {
                if(Commit(key,Guid.NewGuid().ToString("N"),link.Profile)){
                    Remember(key);
                    if(Supported(p) && SharedStation.Active.TakeClaimedMineral(key,p))replicas.Remove(key);
                    else p.gameObject.SetActive(false);
                    Player.main.PlayGrab();
                }
                return false;
            }
            if(ticket=="" && link.Visible)
            {
                pending=p; requested=key; ticket=Guid.NewGuid().ToString("N");
            }
            return false;
        }
        string Outgoing()
        {
            if(ledger==null)return cursor+";"+(ticket==""?".":requested+"|"+ticket);
            string entry=peerCursor>=0 && peerCursor<ledger.Entries.Count ? ledger.Entries[peerCursor]:".";
            return peerCursor+";"+entry+";"+reply;
        }
        void Incoming(string text)
        {
            string[] fields=text.Split(';'); int index;
            if(fields.Length<2 || !int.TryParse(fields[0],out index) || index<0)return;
            if(ledger!=null)
            {
                peerCursor=Math.Min(index,ledger.Entries.Count); reply=".";
                string[] req=fields[1].Split('|');
                if(req.Length!=2 || !HarvestLedger.ValidKey(req[0]) || !HarvestLedger.ValidTicket(req[1]))return;
                string owner=ledger.Owner(req[0]);
                if(owner.Length==0)
                {
                    Position r=link.Remote;
                    if(ReachableResource(req[0],new Vector3(r.X,r.Y,r.Z)) && Commit(req[0],req[1],link.PeerProfile))
                    {owner=req[1];Hide(req[0]);}
                }
                reply=req[1]+"|"+(owner==req[1]?"yes":"no");
            }
            else if(fields.Length==3)
            {
                if(index==cursor && fields[1]!=".")
                {
                    string[] e=fields[1].Split('|');
                    if(e.Length==2 && HarvestLedger.ValidKey(e[0]) && HarvestLedger.ValidTicket(e[1])){Hide(e[0]);cursor++;}
                }
                string[] answer=fields[2].Split('|');
                if(answer.Length!=2 || ticket.Length==0 || answer[0]!=ticket)return;
                if(answer[1]=="yes")
                {
                    removed.Add(requested); confirmed=true;
                }
                else if(answer[1]=="no")
                {
                    string key=requested;pending=null;ticket="";requested="";
                    if(removed.Contains(key))Hide(key);
                }
            }
        }
    }

    [HarmonyPatch(typeof(Inventory),"Pickup",new Type[]{typeof(Pickupable),typeof(bool)})]
    static class HarvestPatch
    {
        static bool Prefix(Pickupable __0, ref bool __result)
        {
            if(Harvest.Active==null || Harvest.Active.Intercept(__0))return true;
            __result=false;return false;
        }
    }
    [HarmonyPatch(typeof(Inventory),"ForcePickup")]
    static class ForcePatch
    {
        static bool Prefix(Pickupable __0, ref bool __result)
        {
            if(Harvest.Active==null || !Harvest.Active.GuardForce(__0,ref __result))return true;
            return false;
        }
    }

    [HarmonyPatch(typeof(Pickupable),"OnHandClick")]
    static class ClickPatch
    {
        static readonly System.Reflection.MethodInfo Allowed = AccessTools.Method(typeof(Pickupable),"AllowedToPickUp");
        static bool Prefix(Pickupable __instance,GUIHand __0)
        {
            if(Harvest.Active==null || !__0.IsFreeToInteract() || !(bool)Allowed.Invoke(__instance,null))return true;
            // A queued network request is not a full inventory. Bypass the vanilla warning.
            if(Inventory.main.container.HasRoomFor(__instance) && Harvest.Active.QueueClick(__instance))return false;
            return true;
        }
    }
}
