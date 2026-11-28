using System;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    internal sealed partial class Expedition
    {
        CinematicModeTriggerBase choice;
        string choiceId=".",vote=".",peerChoice=".",peerVote=".",commit=".",completed=".";
        float commitUntil;
        bool starting;
        bool Paired {get{return world!=null && link.Visible && link.LocalAlive && link.RemoteAlive;}}
        bool Eligible(CinematicModeTriggerBase trigger){
            return trigger && trigger.isActiveAndEnabled && trigger.isValidHandTarget && trigger.cinematicController &&
                trigger.triggerType==CinematicModeTriggerBase.TriggerType.HandTarget && StoryScene(trigger) &&
                Player.main && !Player.main.cinematicModeActive && !Player.main.GetPDA().isInUse &&
                (Player.main.transform.position-trigger.transform.position).sqrMagnitude<=25;
        }
        CinematicModeTriggerBase Aimed(){
            if(!Player.main)return null;
            var hand=Player.main.GetComponent<GUIHand>();
            var target=hand?hand.GetActiveTarget():null;
            return target?target.GetComponentInParent<CinematicModeTriggerBase>():null;
        }
        internal bool HasSceneInput(){return Paired && Eligible(Aimed());}
        internal bool RegisterChoice(CinematicModeTriggerBase trigger){
            if(!Paired || starting || trigger.triggerType!=CinematicModeTriggerBase.TriggerType.HandTarget || !StoryScene(trigger))return true;
            if(!Eligible(trigger))return false;
            string id=SceneKey(trigger);
            if(choiceId!=id){choice=trigger;choiceId=id;vote=Guid.NewGuid().ToString("N");}
            return false;
        }
        internal void SceneTick(){
            if(!Paired){ClearChoice();peerChoice=peerVote=commit=".";return;}
            if(choice && !Eligible(choice) || !choice && choiceId!=".")ClearChoice();
            if(Input.GetKeyDown(KeyCode.E) && HasSceneInput())RegisterChoice(Aimed());
        }
        void ClearChoice(){choice=null;choiceId=vote=".";}
        internal void ScenePrompt(){
            if(!Paired || !Player.main || Player.main.cinematicModeActive)return;
            var t=choice?choice:Aimed();
            if(!Eligible(t))return;
            string key=SceneKey(t);
            int count=(choiceId==key?1:0)+(peerChoice==key?1:0);
            GUI.Box(new Rect(Screen.width/2-155,Screen.height*.68f,310,28),
                (choiceId==key?"Ожидание напарника":"E   Готов к катсцене")+"   "+count+"/2");
        }
        string ReadyFrame(){
            return choiceId+","+vote+","+(host && Time.realtimeSinceStartup<commitUntil?commit:".");
        }
        internal bool AllowNativeScene(CinematicModeTriggerBase t){
            return starting || !Paired || t.triggerType!=CinematicModeTriggerBase.TriggerType.HandTarget || !StoryScene(t);
        }
        bool StartChoice(){
            if(!Eligible(choice))return false;
            starting=true;
            try{return (bool)playScene.Invoke(choice,new object[]{Player.main});}
            finally{starting=false;}
        }
        void ReadReady(string message){
            var f=message.Split(',');
            if(!Paired || f.Length!=3)return;
            peerChoice=CargoStore.Identifier(f[0])?f[0]:".";
            peerVote=CargoStore.Identifier(f[1])?f[1]:".";
            if(vote=="." || !Eligible(choice))return;
            if(host){
                if(peerChoice!=choiceId || peerVote==".")return;
                var remote=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
                if((remote-choice.transform.position).sqrMagnitude>25)return;
                string proposal=choiceId+":"+peerVote;
                if(StartChoice()){commit=proposal;commitUntil=Time.realtimeSinceStartup+10;ClearChoice();}
            }else if(f[2]==choiceId+":"+vote && f[2]!=completed && StartChoice()){
                completed=f[2];ClearChoice();
            }
        }
    }
    [HarmonyPatch(typeof(CinematicModeTriggerBase),"OnHandClick")]
    static class StoryInteraction {
        static bool Prefix(CinematicModeTriggerBase __instance){return Expedition.Active==null || Expedition.Active.RegisterChoice(__instance);}
    }
}
