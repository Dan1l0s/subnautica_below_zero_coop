using System;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    internal sealed partial class Expedition
    {
        Bed bed;
        bool allowingSleep;
        string sleepVote="", sleepStart=".";
        float voteUntil, announceUntil;
        static readonly System.Reflection.MethodInfo canSleep=AccessTools.Method(typeof(Bed),"GetCanSleep");
        static readonly System.Reflection.MethodInfo side=AccessTools.Method(typeof(Bed),"GetSide");
        static bool HasSpace(Bed chosen,Player player){return Convert.ToInt32(side.Invoke(chosen,new object[]{player}))!=0;}
        internal bool VoteForSleep(Bed chosen,GUIHand hand){
            if(allowingSleep || world==null || !link.Visible)return true;
            if(!hand || !hand.player || !(bool)canSleep.Invoke(chosen,new object[]{hand.player,true}))return false;
            if(!HasSpace(chosen,hand.player))return true;
            if(bed!=chosen || Time.realtimeSinceStartup>=voteUntil){
                bed=chosen;sleepVote=Guid.NewGuid().ToString("N");
                ErrorMessage.AddMessage("Ждём, когда напарник ляжет спать.");
            }
            voteUntil=Time.realtimeSinceStartup+30;
            return false;
        }
        bool ReadyToSleep(){
            var p=Player.main;
            return bed && p && p.IsAlive() && link.Visible && Time.realtimeSinceStartup<voteUntil &&
                (bed.transform.position-p.transform.position).sqrMagnitude<25 && (bool)canSleep.Invoke(bed,new object[]{p,false}) && HasSpace(bed,p);
        }
        string SleepFrame(){
            if(host && Time.realtimeSinceStartup<announceUntil)return sleepStart;
            if(string.IsNullOrEmpty(sleepVote))return ".";
            if(ReadyToSleep())return sleepVote;
            sleepVote="";bed=null;return ".";
        }
        void SleepIn(string value){
            if(sleepVote=="" || !ReadyToSleep())return;
            if(host){
                if(!CargoStore.Identifier(value))return;
                sleepStart=sleepVote+","+value;announceUntil=Time.realtimeSinceStartup+4;
            }else{
                var ids=value.Split(',');
                if(ids.Length!=2 || !CargoStore.Identifier(ids[0]) || ids[1]!=sleepVote)return;
            }
            var chosen=bed;bed=null;sleepVote="";allowingSleep=true;
            try{chosen.OnHandClick(Player.main.GetComponent<GUIHand>());}
            finally{allowingSleep=false;}
        }
    }
    [HarmonyPatch(typeof(Bed),"OnHandClick")]
    static class SharedBed
    {
        static bool Prefix(Bed __instance,GUIHand __0){
            return Expedition.Active==null || Expedition.Active.VoteForSleep(__instance,__0);
        }
    }
}
