using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed class CabinChair : MonoBehaviour {
        internal Fleet owner;
        internal string roomId;
        internal Bench bench;
        internal SeaTruckSegment room;
        static readonly System.Reflection.FieldInfo person=AccessTools.Field(typeof(Bench),"currentPlayer");
        static readonly System.Reflection.FieldInfo sitting=AccessTools.Field(typeof(Bench),"isSitting");
        internal bool Occupied {get{return bench && (Player)person.GetValue(bench) && (bool)sitting.GetValue(bench);}}
        internal void RestoreControl(Player player){
            if(!player || !room || !player.IsAlive())return;
            var center=room.interiorBounds.position;
            var local=room.transform.InverseTransformPoint(player.transform.position);
            local.x=center.x;local.z=center.z;local.y=center.y;
            player.SetPosition(room.transform.TransformPoint(local),room.transform.rotation);
            MainCameraControl.main.cinematicMode=false;
            player.playerController.SetEnabled(true);
            Physics.SyncTransforms();
        }
        internal void Leave(){
            if(Occupied)AccessTools.Method(typeof(Bench),"ExitSittingMode").Invoke(bench,new object[]{Player.main,false});
        }
    }
    public sealed partial class Fleet {
        readonly HashSet<string> placingChairs=new HashSet<string>();
        readonly Dictionary<string,CabinChair> chairs=new Dictionary<string,CabinChair>();
        readonly Helm chairLease=new Helm();
        string otherChair="",chairToken="",chairAck=".";
        CabinChair chosen;
        bool hadSeat,sitRequested;
        double chairDeadline,checkChairsAt,chairConfirmed;
        static readonly System.Reflection.FieldInfo aimedAt=AccessTools.Field(typeof(GUIHand),"activeTarget");
        string ChairRequest {get{return chosen?chosen.roomId+","+chairToken:".";}}
        IEnumerator FitChair(string id,SeaTruckSegment room){
            try{
                var job=CraftData.GetPrefabForTechTypeAsync(TechType.StarshipChair2,false);yield return job;
                if(closed || !room || !job.GetResult())yield break;
                var mount=new GameObject("Dive Link passenger seat");mount.SetActive(false);
                mount.transform.SetParent(room.transform,false);
                var bounds=room.interiorBounds;
                var bed=room.GetComponentInChildren<Bed>(true);
                float bedSide=bed?Vector3.Dot(room.transform.InverseTransformPoint(bed.transform.position)-bounds.position,bounds.rotation*Vector3.right):1;
                float side=bedSide>=0?-1:1;
                mount.transform.localPosition=bounds.position+bounds.rotation*new Vector3(side*Mathf.Max(0,bounds.extents.x-.47f),-bounds.extents.y+.05f,0);
                mount.transform.localRotation=bounds.rotation*Quaternion.Euler(0,-side*90,0);
                var prefab=UnityEngine.Object.Instantiate(job.GetResult(),mount.transform,false);
                prefab.transform.localPosition=Vector3.zero;prefab.transform.localRotation=Quaternion.identity;
                foreach(var c in prefab.GetComponentsInChildren<Constructable>(true))UnityEngine.Object.DestroyImmediate(c);
                foreach(var c in prefab.GetComponentsInChildren<LargeWorldEntity>(true))UnityEngine.Object.DestroyImmediate(c);
                foreach(var c in prefab.GetComponentsInChildren<UniqueIdentifier>(true))UnityEngine.Object.DestroyImmediate(c);
                foreach(var rb in prefab.GetComponentsInChildren<Rigidbody>(true))UnityEngine.Object.DestroyImmediate(rb);
                var bench=prefab.GetComponentInChildren<Bench>(true);
                if(!bench){UnityEngine.Object.Destroy(mount);yield break;}
                var seat=mount.AddComponent<CabinChair>();seat.owner=this;seat.roomId=id;seat.bench=bench;seat.room=room;
                chairs[id]=seat;prefab.SetActive(true);mount.SetActive(true);
            }finally{placingChairs.Remove(id);}
        }
        void ChairsTick(){
            if(Now>=checkChairsAt){
                checkChairsAt=Now+1;
                foreach(var craft in list.Values){
                    if(craft.tech!=TechType.SeaTruckSleeperModule || !craft.c)continue;
                    CabinChair seat;
                    if(chairs.TryGetValue(craft.id,out seat) && seat){
                        if(seat.room==craft.c && seat.bench){
                            if(!seat.gameObject.activeSelf)seat.gameObject.SetActive(true);
                            continue;
                        }
                        if(seat==chosen)ReleaseChair();
                        UnityEngine.Object.Destroy(seat.gameObject);chairs.Remove(craft.id);
                    }
                    if(placingChairs.Add(craft.id))runner.StartCoroutine(FitChair(craft.id,(SeaTruckSegment)craft.c));
                }
            }
            if(!link.Visible || !link.RemoteAlive){
                chairLease.Clear();otherChair="";
                if(!host && chosen){ReleaseChair();ErrorMessage.AddMessage("Связь с хостом потеряна. Кресло освобождено.");}
            }
            if(chosen){
                if(chosen.Occupied)hadSeat=true;
                if(!Player.main || !Player.main.IsAlive() || !chosen.room ||
                    (!host && (!link.Visible || Now-chairConfirmed>2)) ||
                    (!chosen.Occupied && (hadSeat || Now>chairDeadline)))ReleaseChair();
            }
        }
        internal bool ClickSeat(CabinChair seat,GUIHand hand){
            if(!seat || !hand || seat.owner!=this || !Player.main || !Player.main.IsAlive())return false;
            if(seat.Occupied){seat.Leave();ReleaseChair();return false;}
            if(chosen || (Player.main.transform.position-seat.transform.position).sqrMagnitude>16)return false;
            var inside=Player.main.currentInterior as SeaTruckSegment;
            if(!inside || SeaTruckSegment.GetHead(inside)!=SeaTruckSegment.GetHead(seat.room))return false;
            if(host && otherChair==seat.roomId && chairLease.Until>Now)return false;
            if(!host && !link.Visible)return false;
            chosen=seat;hadSeat=false;sitRequested=false;chairConfirmed=Now;chairDeadline=Now+3;chairToken=Guid.NewGuid().ToString("N");
            if(host)SitNative(hand);
            return false;
        }
        void SitNative(GUIHand hand){
            if(!chosen || !hand)return;
            var player=Player.main;var bench=chosen.bench;
            if(!(bool)AccessTools.Method(typeof(Bench),"GetCanBeUsedBy").Invoke(bench,new object[]{player}) ||
                Convert.ToInt32(AccessTools.Method(typeof(Bench),"GetSide").Invoke(bench,new object[]{player}))==0 ||
                !Inventory.main.ReturnHeld(true)){ReleaseChair();return;}
            sitRequested=true;
            player.SetPosition(bench.playerTarget.position,bench.playerTarget.rotation);
            var entered=new CinematicModeEventData(UnityEngine.EventSystems.EventSystem.current);
            entered.player=player;entered.cinematicController=bench.cinematicController;
            AccessTools.Method(typeof(Bench),"OnCinematicEnd").Invoke(bench,new object[]{entered});
        }
        void ReleaseChair(){
            if(chosen && chosen.Occupied)chosen.Leave();
            chosen=null;hadSeat=false;chairToken="";
        }
        void AcceptChair(string value){
            chairAck=".";
            if(value=="." || !link.Visible || !link.RemoteAlive){otherChair="";chairLease.Clear();return;}
            var f=value.Split(',');CabinChair seat;
            if(f.Length!=2 || !CargoStore.Identifier(f[0]) || !CargoStore.Identifier(f[1]) ||
                !chairs.TryGetValue(f[0],out seat) || !seat)return;
            var p=link.Remote;var delta=new Vector3(p.X,p.Y,p.Z)-seat.transform.position;
            if(delta.sqrMagnitude>36 || (chosen && chosen.roomId==f[0]) ||
                (otherChair!=f[0] && chairLease.Until>Now) || !chairLease.Claim(link.PeerProfile,f[1],Now,seat.Occupied)){
                chairAck=f[1]+",no";return;
            }
            otherChair=f[0];chairAck=f[1]+",ok";
        }
        void ConfirmChair(string reply){
            if(!chosen || string.IsNullOrEmpty(chairToken))return;
            if(reply==chairToken+",no"){ReleaseChair();return;}
            if(reply!=chairToken+",ok")return;
            chairConfirmed=Now;
            if(!sitRequested && !chosen.Occupied && Now<=chairDeadline){
                SitNative(Player.main.GetComponent<GUIHand>());
            }
        }
        internal bool HasPassengerSeat {get{return chosen && chosen.Occupied;}}
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static bool SeatKeyDown(){return Input.GetKeyDown(KeyCode.E);}
        internal bool SeatKey(){
            if(!SeatKeyDown() || !Player.main || Player.main.GetPDA().isInUse || (IngameMenu.main && IngameMenu.main.selected))return false;
            if(chosen && chosen.Occupied){ReleaseChair();return true;}
            var hand=Player.main.GetComponent<GUIHand>();if(!hand)return false;
            var target=(GameObject)aimedAt.GetValue(hand);var seat=target?target.GetComponentInParent<CabinChair>():null;
            if(!seat || seat.owner!=this)return false;
            ClickSeat(seat,hand);return true;
        }
        void ClearChairs(){
            ReleaseChair();
            foreach(var seat in chairs.Values)if(seat)UnityEngine.Object.Destroy(seat.gameObject);
            chairs.Clear();
        }
    }
    [HarmonyPatch(typeof(Bench),"ExitSittingMode")]
    static class SharedSeatExit {
        static void Prefix(Bench __instance,ref bool __1,out CabinChair __state){
            __state=__instance.GetComponentInParent<CabinChair>();
            if(__state && __state.Occupied)__1=true;
            else __state=null;
        }
        static void Postfix(Player __0,CabinChair __state){if(__state)__state.RestoreControl(__0);}
    }
    [HarmonyPatch(typeof(Bench),"OnHandClick")]
    static class SharedSeatClick {
        static bool Prefix(Bench __instance,GUIHand __0){
            var seat=__instance.GetComponentInParent<CabinChair>();
            return !seat || seat.owner==null || seat.owner.ClickSeat(seat,__0);
        }
    }
}
