using System;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class Fleet {
        static readonly string[] suitFloats={"move_speed_x","move_speed_y","move_speed_z","thrustIntensity"};
        static readonly string[] suitBools={"sit","onGround","powersliding","use_tool_left","use_tool_right"};
        Exosuit animatedSuit;
        readonly float[] suitValues=new float[suitFloats.Length];
        int suitFlags;
        static Animator Drill(Transform mount){
            var arm=mount?mount.GetComponentInChildren<ExosuitDrillArm>():null;
            return arm?arm.animator:null;
        }
        static string SuitAnimation(Component component){
            var suit=component as Exosuit;if(!suit || !suit.mainAnimator)return "";
            var a=suit.mainAnimator;int bits=0;
            for(int i=0;i<suitBools.Length;i++)if(a.GetBool(suitBools[i]))bits|=1<<i;
            var left=Drill(suit.leftArmAttach);var right=Drill(suit.rightArmAttach);
            if(left && left.GetBool("use_tool"))bits|=32;
            if(right && right.GetBool("use_tool"))bits|=64;
            return "!"+bits+":"+string.Join(":",Array.ConvertAll(suitFloats,k=>F(a.GetFloat(k))));
        }
        void ReadSuitAnimation(Craft craft,string[] pose){
            var suit=craft.c as Exosuit;if(!suit || pose.Length!=2)return;
            var fields=pose[1].Split(':');int flags;
            if(fields.Length!=5 || !int.TryParse(fields[0],out flags) || flags<0 || flags>127)return;
            for(int i=0;i<suitValues.Length;i++){
                float value;if(!float.TryParse(fields[i+1],NumberStyles.Float,CultureInfo.InvariantCulture,out value) || !(Math.Abs(value)<100))return;
                suitValues[i]=value;
            }
            suitFlags=flags;animatedSuit=suit;ApplySuitAnimation(suit);
        }
        internal void ApplySuitAnimation(Exosuit suit){
            if(animatedSuit!=suit || !suit.mainAnimator)return;
            var craft=movingCab;
            if(craft==null || craft.c!=suit){
                craft=null;foreach(var v in list.Values)if(v.c==suit){craft=v;break;}
            }
            if(Occupied(suit)){animatedSuit=null;return;}
            bool remote=craft!=null && RemotelyDriven(craft);
            var left=Drill(suit.leftArmAttach);var right=Drill(suit.rightArmAttach);
            if(left)left.SetBool("use_tool",remote && (suitFlags&32)!=0);
            if(right)right.SetBool("use_tool",remote && (suitFlags&64)!=0);
            suit.mainAnimator.SetBool("player_in",remote);
            if(!remote){animatedSuit=null;return;}
            for(int i=0;i<suitFloats.Length;i++)suit.mainAnimator.SetFloat(suitFloats[i],suitValues[i]);
            for(int i=0;i<suitBools.Length;i++)suit.mainAnimator.SetBool(suitBools[i],(suitFlags&(1<<i))!=0);
        }
    }
    [HarmonyPatch(typeof(Exosuit),"UpdateAnimations")]
    static class RemoteSuitAnimation{
        static void Postfix(Exosuit __instance){if(Fleet.Active!=null)Fleet.Active.ApplySuitAnimation(__instance);}
    }
}
