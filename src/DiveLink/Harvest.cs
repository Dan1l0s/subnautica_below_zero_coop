using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;

namespace BelowZeroDive
{
    // Both peers address loose resources by species and world position rounded to 10 cm.
    // A guest request can only be granted for a matching object loaded by the host.
    public sealed class Harvest
    {
        public static Harvest Active;
        readonly DiveLink link;
        readonly HarvestLedger ledger;
        readonly HashSet<string> removed = new HashSet<string>();
        readonly Dictionary<string,Pickupable> loaded = new Dictionary<string,Pickupable>();
        readonly Dictionary<Pickupable,string> anchors = new Dictionary<Pickupable,string>();
        readonly HashSet<string> ambiguous = new HashSet<string>();
        Pickupable pending;
        string requested="", ticket="", reply=".", fault="";
        int cursor, peerCursor;
        bool granting, confirmed;
        float scanAt;
        public string Status { get { return fault.Length>0 ? fault : "Общих находок: "+(ledger==null ? cursor : ledger.Entries.Count); } }

        public Harvest(DiveLink link, bool host, string slot)
        {
            this.link=link;
            if(host)
            {
                if(string.IsNullOrEmpty(slot) || slot!=Path.GetFileName(slot)) throw new IOException("Нужен загруженный слот сохранения.");
                string path=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"harvest-v1.log");
                ledger=new HarvestLedger(path);
                foreach(string line in ledger.Entries) removed.Add(line.Split('|')[0]);
            }
            link.Outgoing=Outgoing; link.Incoming=Incoming;
        }
        static bool Supported(Pickupable p)
        {
            if(p==null) return false;
            switch(p.GetTechType()){
                case TechType.Quartz: case TechType.Salt: case TechType.Titanium: case TechType.Copper:
                case TechType.Diamond: case TechType.Lithium: case TechType.Magnetite: return true;
                default: return false;
            }
        }
        static string At(Pickupable p)
        {
            Vector3 v=p.transform.position;
            return p.GetTechType()+":"+Mathf.RoundToInt(v.x*10)+":"+Mathf.RoundToInt(v.y*10)+":"+Mathf.RoundToInt(v.z*10);
        }
        static readonly System.Reflection.FieldInfo InventoryItemField = AccessTools.Field(typeof(Pickupable), "inventoryItem");
        bool Loose(Pickupable p){return p!=null && p.gameObject.activeInHierarchy && InventoryItemField.GetValue(p)==null && !p.attached;}
        string Key(Pickupable p){string k;return anchors.TryGetValue(p,out k)?k:At(p);}
        public void Update()
        {
            if(confirmed && Loose(pending) && Inventory.main!=null && Inventory.main.container.HasRoomFor(pending) &&
               (Player.main.transform.position-pending.transform.position).sqrMagnitude<=36)
            {
                granting=true;
                try {
                    if(Inventory.main.Pickup(pending,false))
                    {
                        pending=null;confirmed=false;requested="";ticket="";Player.main.PlayGrab();
                    }
                }
                finally {granting=false;}
            }
            if (confirmed && pending==null){confirmed=false;ticket="";requested="";}
            if(Time.realtimeSinceStartup<scanAt)return;
            scanAt=Time.realtimeSinceStartup+1.5f;
            var next=new Dictionary<Pickupable,string>();
            loaded.Clear(); ambiguous.Clear();
            foreach(Pickupable p in UnityEngine.Object.FindObjectsOfType<Pickupable>())
            {
                if(!Loose(p)||!Supported(p))continue;
                string key=Key(p); next[p]=key;
                if(loaded.ContainsKey(key)) ambiguous.Add(key);
                loaded[key]=p;
                if(removed.Contains(key) && p!=pending) p.gameObject.SetActive(false);
            }
            anchors.Clear(); foreach(var pair in next) anchors.Add(pair.Key,pair.Value);
        }
        void Hide(string key)
        {
            removed.Add(key); Pickupable p;
            if(loaded.TryGetValue(key,out p) && Loose(p) && p!=pending) p.gameObject.SetActive(false);
        }
        bool Commit(string key,string id)
        {
            if(fault.Length>0)return false;
            try{return ledger.Claim(key,id);}
            catch(IOException){fault="Ошибка журнала: добыча приостановлена.";return false;}
            catch(UnauthorizedAccessException){fault="Нет доступа к журналу: добыча приостановлена.";return false;}
        }
        public bool GuardForce(Pickupable p,ref bool result)
        {
            if(!Supported(p))return false;
            result=Inventory.main.Pickup(p,false);
            return true;
        }
        public bool QueueGuestClick(Pickupable p){if(ledger!=null || !Supported(p))return false; Intercept(p);return true;}
        public bool Intercept(Pickupable p)
        {
            if(SharedStation.Active!=null && SharedStation.Active.Imported(p))return false;
            if(granting || !Supported(p))return true;
            if(!Loose(p) || !Inventory.main.container.HasRoomFor(p))return false;
            string key=Key(p);
            if(removed.Contains(key) || ambiguous.Contains(key))return false;
            if(ledger!=null)
            {
                if(!Commit(key,Guid.NewGuid().ToString("N")))return false;
                removed.Add(key); return true;
            }
            if(pending==null && link.Visible)
            {
                pending=p; requested=key; ticket=Guid.NewGuid().ToString("N");
            }
            return false;
        }
        string Outgoing()
        {
            if(ledger==null)return cursor+";"+(pending==null?".":requested+"|"+ticket);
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
                    Pickupable p; Position r=link.Remote;
                    if(loaded.TryGetValue(req[0],out p) && Loose(p) && !ambiguous.Contains(req[0]) &&
                       (p.transform.position-new Vector3(r.X,r.Y,r.Z)).sqrMagnitude<=36 && Commit(req[0],req[1]))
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
            if(Inventory.main.container.HasRoomFor(__instance) && Harvest.Active.QueueGuestClick(__instance))return false;
            return true;
        }
    }
}
