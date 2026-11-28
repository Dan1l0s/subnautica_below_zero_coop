using System;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    static class StoryDevices {
        internal const string TowerModule="RadioTowerTOMConnected",TowerHacked="RadioTowerHacked";
        internal const string Sample="OnFrozenCreatureAntidoteInserted",Treated="OnFrozenCreatureAntidoteInjected";
        static readonly System.Reflection.FieldInfo module=AccessTools.Field(typeof(RadioTowerController),"insertedItem");
        static readonly System.Reflection.FieldInfo animator=AccessTools.Field(typeof(RadioTowerController),"insertedItemAnimator");
        static readonly System.Reflection.MethodInfo showCanister=AccessTools.Method(typeof(MobileExtractorMachine),"SetCanisterState");
        internal static void AfterSharedGoal(string key){
            if(key==TowerModule){
                foreach(var tower in UnityEngine.Object.FindObjectsOfType<RadioTowerController>()){
                    var fitted=(GameObject)module.GetValue(tower);
                    if(fitted && !fitted.activeSelf){
                        fitted.SetActive(true);
                        var draw=(Animator)animator.GetValue(tower);if(draw)draw.SetBool(AnimatorHashID.inserted,true);
                    }
                }
            }else if((key==Sample || key==Treated) && MobileExtractorMachine.main){
                var machine=MobileExtractorMachine.main;
                Restore(machine);
                showCanister.Invoke(machine,new object[]{machine.hasSample});
                if(machine.sampleHandTarget)machine.sampleHandTarget.SetActive(!machine.hasSample);
            }
        }
        internal static void Restore(MobileExtractorMachine machine){
            var story=Story.StoryGoalManager.main;if(Expedition.Active==null || !story)return;
            if(story.IsGoalComplete(Treated)){machine.hasSample=true;machine.inPosition=true;machine.busy=false;}
            else if(story.IsGoalComplete(Sample))machine.hasSample=true;
        }
    }
    [HarmonyPatch(typeof(MobileExtractorMachine),"Start")]
    static class RestoreStoryExtractor {
        static void Prefix(MobileExtractorMachine __instance){StoryDevices.Restore(__instance);}
    }
}
