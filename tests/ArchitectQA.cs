using System;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA {
    static bool OffersPart(PrecursorPartFabricator station,TechType kind){
        foreach(var node in CraftTree.GetTree(station.craftTree).nodes)if(node.techType0==kind)return true;
        return false;
    }
    IEnumerator ArchitectTrip(){
        yield return EquipDiveTank();
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        var story=Story.StoryGoalManager.main;
        foreach(var kind in new[]{TechType.ColdSuit,TechType.ColdSuitHelmet,TechType.ColdSuitGloves}){
            var prefab=CraftData.GetPrefabForTechTypeAsync(kind,false);yield return prefab;
            var suit=CraftData.InstantiateFromPrefab(prefab.GetResult(),kind,true).GetComponent<Pickupable>();suit.Pickup(false);
            var slot=kind==TechType.ColdSuit?"Body":kind==TechType.ColdSuitHelmet?"Head":"Gloves";
            if(!Inventory.main.equipment.AddItem(slot,new InventoryItem(suit),true))throw new Exception("Cold suit did not fit "+slot);
        }
        var chamber=new Vector3(1280.5f,-953.7f,-308.5f);
        Player.main.SetPosition(chamber);
        AccessTools.Method(typeof(Player),"OnPlayerPositionCheat").Invoke(Player.main,null);
        PrecursorPartFabricator[] stations;
        float limit=Time.realtimeSinceStartup+75;
        do{
            Player.main.SetPosition(chamber);
            stations=FindObjectsOfType<PrecursorPartFabricator>().Where(v=>(v.transform.position-chamber).sqrMagnitude<3600).ToArray();
            if(stations.Length>=3)break;
            yield return new WaitForSecondsRealtime(.25f);
        }while(Time.realtimeSinceStartup<limit);
        // The staged arrival bypasses the facility entrance volume. Apply its native dry-room transition.
        Player.main.SetPrecursorOutOfWater(true);
        if(stations.Length<3)throw new Exception("Fabrication facility missing at "+chamber+" stations="+stations.Length);
        var recipes=new[]{TechType.PrecursorNPCSkeleton,TechType.PrecursorNPCOrgans,TechType.PrecursorNPCTissue};
        if(!campaign && role=="host"){
            story.OnGoalComplete(story.alanDownloadedGoal);
            foreach(var kind in recipes)KnownTech.Add(kind,false,false);
        }
        foreach(var trigger in Resources.FindObjectsOfTypeAll<CinematicModeTriggerBase>().Where(v=>v.gameObject.scene.IsValid() && (v.transform.position-chamber).sqrMagnitude<16000))
            Logger.LogInfo("Chamber control "+trigger.name+" kind="+trigger.GetType().Name+" at="+trigger.transform.position+" goal="+trigger.storyGoal);
        foreach(var tl in Resources.FindObjectsOfTypeAll<TriggerTimelineOnGoal>().Where(v=>v.gameObject.scene.IsValid() && (v.transform.position-chamber).sqrMagnitude<16000))
            Logger.LogInfo("Chamber timeline "+tl.name+" goal="+tl.goal);
        Signal(role+"-at-chamber");
        while(!Has("host-at-chamber") || !Has("guest-at-chamber"))yield return null;
        for(int i=0;i<recipes.Length;i++){
            var kind=recipes[i];
            var station=stations.First(v=>OffersPart(v,kind));
            Logger.LogInfo("Chamber "+kind+" at "+station.transform.position+" closes on "+station.closeTankStoryGoal);
            Player.main.SetPosition(station.transform.position+station.transform.forward*1.8f+Vector3.up*.5f);
            MainCameraControl.main.LookAt(station.transform.position+Vector3.up*.7f);
            while(!KnownTech.Contains(kind))yield return null;
            if(role==(i%2==0?"guest":"host")){
                foreach(var cost in TechData.GetIngredients(kind)){
                    var prefab=CraftData.GetPrefabForTechTypeAsync(cost.techType,false);yield return prefab;
                    for(int j=0;j<cost.amount;j++){
                        var item=CraftData.InstantiateFromPrefab(prefab.GetResult(),cost.techType,true).GetComponent<Pickupable>();
                        item.Pickup(false);
                        if(Inventory.main.container.AddItem(item)==null)throw new Exception("Ingredient did not fit "+cost.techType);
                    }
                }
                AccessTools.Method(typeof(GhostCrafter),"Craft").Invoke(station,new object[]{kind,5f});
            }
            limit=Time.realtimeSinceStartup+28;
            var expType=AccessTools.TypeByName("BelowZeroDive.Expedition");
            var exp=AccessTools.Field(expType,"Active").GetValue(null);
            var built=AccessTools.Method(expType,"BuiltPart");
            while(!(bool)built.Invoke(exp,new object[]{kind}) && Time.realtimeSinceStartup<limit)yield return null;
            if(!(bool)built.Invoke(exp,new object[]{kind}))throw new Exception("Missing shared body part "+kind);
            if(i==recipes.Length-1){
                while(!story.IsGoalComplete(station.closeTankStoryGoal) && Time.realtimeSinceStartup<limit)yield return null;
                if(!story.IsGoalComplete(station.closeTankStoryGoal))throw new Exception("Assembled parts did not close "+station.closeTankStoryGoal);
                yield return new WaitForSecondsRealtime(station.tankCloseAnimDuration+1);
                if(stations.Any(v=>!v || !v.tank))throw new Exception("Fabricators unloaded before closure check at "+Player.main.transform.position+" hp="+Player.main.liveMixin.health);
                if(stations.Any(v=>Math.Abs(v.tank.localPosition.y-v.tankClosedLocalY)>.1f))throw new Exception("Body tank still open");
            }
            Signal(role+"-fabricated-"+i);
            while(!Has("host-fabricated-"+i)||!Has("guest-fabricated-"+i))yield return null;
        }
        if(Environment.GetEnvironmentVariable("DIVELINK_QA_TRANSFER")=="1"){
            var terminal=Resources.FindObjectsOfTypeAll<CinematicModeTriggerBase>().First(v=>v.gameObject.scene.IsValid() && v.storyGoal=="BeginPrecursorNPCTransfer" && (v.transform.position-chamber).sqrMagnitude<16000);
            var printer=Resources.FindObjectsOfTypeAll<StoryHandTarget>().First(v=>v.gameObject.scene.IsValid() && v.goal!=null && v.goal.key=="OnFabricatePrecursorNPC" && (v.transform.position-chamber).sqrMagnitude<16000);
            Player.main.SetPosition(printer.transform.position+printer.transform.forward*1.2f);
            MainCameraControl.main.LookAt(printer.transform.position);
            Signal(role+"-at-printer");
            while(!Has("host-at-printer")||!Has("guest-at-printer"))yield return null;
            if(role=="host")printer.OnHandClick(Player.main.GetComponent<GUIHand>());
            yield return new WaitForSecondsRealtime(4);
            Player.main.SetPosition(terminal.transform.position+Vector3.up*.3f+Vector3.right*1.3f);
            MainCameraControl.main.LookAt(terminal.transform.position);
            Logger.LogInfo("Transfer waiting at "+Player.main.transform.position+" dry="+!Player.main.IsUnderwater()+" O2="+Player.main.oxygenMgr.GetOxygenAvailable()+" hp="+Player.main.liveMixin.health);
            limit=Time.realtimeSinceStartup+100;
            while(terminal && (!terminal.isActiveAndEnabled || !terminal.isValidHandTarget) && Time.realtimeSinceStartup<limit)yield return null;
            if(!terminal)throw new Exception("Facility unloaded before transfer, player="+Player.main.transform.position+" O2="+Player.main.oxygenMgr.GetOxygenAvailable()+" hp="+Player.main.liveMixin.health);
            Player.main.SetPosition(terminal.transform.position+terminal.transform.forward*1.4f+Vector3.right*(role=="host"?0:1));
            MainCameraControl.main.LookAt(terminal.transform.position);
            foreach(var hand in Resources.FindObjectsOfTypeAll<StoryHandTarget>().Where(v=>v.gameObject.scene.IsValid() && (v.transform.position-chamber).sqrMagnitude<16000))
                Logger.LogInfo("Facility terminal "+hand.name+" goal="+hand.goal.key+" active="+hand.isActiveAndEnabled);
            yield return new WaitForSecondsRealtime(2);
            Signal(role+"-transfer-ready");
            while(!Has("host-transfer-ready")||!Has("guest-transfer-ready"))yield return null;
            if(role=="host"){
                Logger.LogInfo("Transfer switch "+terminal.triggerType+" active="+terminal.isActiveAndEnabled+" hand="+terminal.isValidHandTarget);
                if(!terminal.isActiveAndEnabled || !terminal.isValidHandTarget)throw new Exception("Native transfer switch unavailable");
                story.OnGoalComplete(terminal.storyGoal);
            }
            limit=Time.realtimeSinceStartup+15;
            while(!Player.main.cinematicModeActive && Time.realtimeSinceStartup<limit)yield return null;
            if(!Player.main.cinematicModeActive)throw new Exception("Transfer cinematic did not start");
            Signal(role+"-transfer-playing");
            limit=Time.realtimeSinceStartup+135;
            while((Player.main.cinematicModeActive || !story.IsGoalComplete(story.alanTransferedGoal)) && Time.realtimeSinceStartup<limit)yield return null;
            if(Player.main.cinematicModeActive || !Player.main.IsAlive() || !story.IsGoalComplete(story.alanTransferedGoal))throw new Exception("Transfer did not finish");
            Signal(role+"-alan-transferred");
        }
        Signal(role+"-pass");
    }
}
