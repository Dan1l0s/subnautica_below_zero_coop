using System;
using HarmonyLib;

namespace BelowZeroDive
{
    internal sealed partial class Expedition
    {
        static bool BodyPart(string key){
            return key=="APrecursorNPCSkeleton" || key=="APrecursorNPCOrgans" || key=="APrecursorNPCTissue";
        }
        readonly System.Collections.Generic.HashSet<string> bodyParts=new System.Collections.Generic.HashSet<string>();
        internal bool BuiltPart(TechType tech){return world!=null && bodyParts.Contains("A"+tech);}
        internal void CompletePart(TechType tech){
            var key="A"+tech;
            if(world==null || !BodyPart(key))return;
            Discover(key);bodyParts.Add(key);
        }
        void ApplyPart(string key){
            if(bodyParts.Add(key))Story.ItemGoalTracker.OnConstruct((TechType)Enum.Parse(typeof(TechType),key.Substring(1)));
        }
    }

    [HarmonyPatch(typeof(PrecursorPartFabricator),"OnCraftingEnd")]
    static class FinishedArchitectPart
    {
        static void Postfix(PrecursorPartFabricator __instance){
            if(Expedition.Active!=null && __instance.crafterLogic)Expedition.Active.CompletePart(__instance.crafterLogic.craftingTechType);
        }
    }

    [HarmonyPatch(typeof(GhostCrafter),"Craft")]
    static class ArchitectRecipe
    {
        static bool Prefix(GhostCrafter __instance,TechType __0){
            return !(__instance is PrecursorPartFabricator) || Expedition.Active==null || !Expedition.Active.BuiltPart(__0);
        }
    }
}
