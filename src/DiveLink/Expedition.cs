using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    // Only host unlocks and discoveries made during this expedition enter the shared set.
    internal sealed partial class Expedition
    {
        internal static Expedition Active;
        internal readonly SharedWeather Weather=new SharedWeather();
        readonly bool host;
        readonly DiveLink link;
        readonly string slot;
        readonly HashSet<string> storyFlags=new HashSet<string>(StringComparer.Ordinal);
        readonly SortedSet<string> discoveries=new SortedSet<string>(StringComparer.Ordinal);
        SnapshotStream stream=new SnapshotStream();
        string ack=",0", world, record;
        byte[] payload;
        bool applying,dirty,scanNotificationsReady;
        float nextWrite;
        static readonly CultureInfo culture=CultureInfo.InvariantCulture;

        internal Expedition(bool host,DiveLink link,string slot){
            this.host=host;this.link=link;this.slot=slot;
        }
        internal void Tick(){
            SceneTick();
            var manager=SaveLoadManager.main;
            if(manager && !manager.isLoading && !WaitScreen.IsWaiting && SharedStation.Active!=null)
                Bind(SharedStation.Active.WorldId);
        }
        void Bind(string id){
            if(world==id)return;
            world=null;scanNotificationsReady=false;bodyParts.Clear();scanned.Clear();baseline.Clear();discoveries.Clear();payload=null;ack=",0";stream=new SnapshotStream();
            if(!CargoStore.Identifier(id) || !SaveLoadManager.main || SaveLoadManager.main.isLoading || WaitScreen.IsWaiting ||
                !Story.StoryGoalManager.main || Story.StoryGoalManager.main.completedGoals==null)return;
            IndexStoryFlags(Story.StoryGoalManager.main);
            record=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"expedition",id,host?"host.tech":"guest.tech");
            if(File.Exists(record))foreach(string n in Decode(File.ReadAllText(record)))discoveries.Add(n);
            if(host){
                if(!discoveries.Any(k=>k.StartsWith("B") || k.StartsWith("F")))SeedFragments();
                foreach(string n in discoveries.ToArray())Apply(n);
                foreach(string goal in Story.StoryGoalManager.main.completedGoals)
                    if(SharedStoryGoal(goal))discoveries.Add("S"+goal);
                foreach(var tech in KnownTech.GetTech())discoveries.Add(((int)tech).ToString(culture));
                var pages=PDAEncyclopedia.GetEntries();
                while(pages.MoveNext()){
                    string page="E"+pages.Current.Key;
                    if(Valid(page))discoveries.Add(page);
                }
            }
            else foreach(string key in discoveries)if(key[0]=='A' || key[0]=='F')Apply(key);
            world=id;
        }
        static readonly System.Reflection.FieldInfo alanName=AccessTools.Field(typeof(Story.StoryGoalManager),"alanNameGoal");
        void AddFlags(Story.StoryGoal[] goals){
            if(goals==null)return;
            foreach(var g in goals){
                if(g==null || g.goalType!=Story.GoalType.Story || string.IsNullOrEmpty(g.key) || g.key.Length>150 ||
                    g.key.Any(c=>c<32||c>126||c==','||c=='|'||c=='#'||c=='~'))continue;
                storyFlags.Add(g.key);
            }
        }
        void IndexStoryFlags(Story.StoryGoalManager m){
            storyFlags.Clear();
            if(m.locationGoalTracker && m.locationGoalTracker.goalData)AddFlags(m.locationGoalTracker.goalData.goals);
            if(m.biomeGoalTracker && m.biomeGoalTracker.goalData)AddFlags(m.biomeGoalTracker.goalData.goals);
            if(m.compoundGoalTracker && m.compoundGoalTracker.goalData)AddFlags(m.compoundGoalTracker.goalData.goals);
            if(m.orderedGoalTracker && m.orderedGoalTracker.goalData!=null)
                foreach(var data in m.orderedGoalTracker.goalData)if(data)AddFlags(data.goals);
            if(m.branchingGoalTracker && m.branchingGoalTracker.goalData && m.branchingGoalTracker.goalData.goals!=null)
                foreach(var branch in m.branchingGoalTracker.goalData.goals)
                    if(branch!=null)AddFlags(new[]{branch.triggerIfTrue,branch.triggerIfFalse});
            if(m.itemGoalTracker && m.itemGoalTracker.goalData)AddFlags(m.itemGoalTracker.goalData.goals);
        }
        static readonly HashSet<string> worldMilestones=new HashSet<string>(StringComparer.Ordinal){
            StoryDevices.TowerModule,StoryDevices.TowerHacked,StoryDevices.Sample,StoryDevices.Treated,
            "Log_Cine_MeetAl_P3_MainChamber","Log_Cine_MeetAl_P5_Component","DisableSanctuaryForceField","PrecursorPartsCollected","BeginPrecursorNPCTransfer","OnFabricatePrecursorNPC","Log_Alan_BodyTerminal","Log_Alan_BodyScan_PostTransfer"
        };
        internal static bool SharedStoryGoal(string goal){
            var manager=Story.StoryGoalManager.main;
            return manager && !string.IsNullOrEmpty(goal) && (worldMilestones.Contains(goal) || Active!=null && Active.storyFlags.Contains(goal) || goal==manager.alanDownloadedGoal ||
                goal==manager.alanTransferedGoal || goal==(string)alanName.GetValue(manager));
        }
        static bool Valid(string word){
            if(word.Length==0 || word.Length>160)return false;
            if(word[0]=='A')return BodyPart(word);
            if(word[0]=='F' || word[0]=='B'){TechType t;string id;int initial;return ReadScan(word,out t,out id,out initial);}
            if(word[0]=='S')return SharedStoryGoal(word.Substring(1));
            if(word[0]=='E'){
                PDAEncyclopedia.EntryData data;
                return word.IndexOfAny(new[]{',','|','\n','\r'})<0 && PDAEncyclopedia.GetEntryData(word.Substring(1),out data);
            }
            int n;
            return int.TryParse(word,NumberStyles.None,culture,out n) && n>0 && Enum.IsDefined(typeof(TechType),n);
        }
        static IEnumerable<string> Decode(string text){
            if(text.Length>256000)yield break;
            foreach(string word in text.Split(','))if(Valid(word))yield return word;
        }
        string Values(){return string.Join(",",discoveries.ToArray());}
        void Save(){
            dirty=true;payload=null;
            if(Time.realtimeSinceStartup<nextWrite)return;
            try{Fleet.ReplaceRecord(record,Values());dirty=false;}
            catch(IOException e){nextWrite=Time.realtimeSinceStartup+5;Debug.LogWarning("Dive Link expedition: "+e.Message);}
            catch(UnauthorizedAccessException e){nextWrite=Time.realtimeSinceStartup+30;Debug.LogWarning("Dive Link expedition: "+e.Message);}
        }
        internal void Discover(string key){
            if(applying || world==null || !host && !link.Visible || !Valid(key))return;
            if(discoveries.Add(key))Save();
        }
        void Apply(string key){
            applying=true;
            try{
                if(key[0]=='A')ApplyPart(key);
                else if(key[0]=='F' || key[0]=='B')ApplyScan(key);
                else if(key[0]=='S'){
                    var manager=Story.StoryGoalManager.main;string goal=key.Substring(1);
                    if(manager && !manager.IsGoalComplete(goal)){manager.OnGoalComplete(goal);StoryDevices.AfterSharedGoal(goal);}
                }
                else if(key[0]=='E'){string page=key.Substring(1);if(!PDAEncyclopedia.ContainsEntry(page))PDAEncyclopedia.Add(page,scanNotificationsReady,scanNotificationsReady);}
                else{var tech=(TechType)int.Parse(key,culture);if(!KnownTech.Contains(tech))KnownTech.Add(tech,false,scanNotificationsReady);}
            }
            finally{applying=false;}
        }
        string scene=".",lastScene="",lastToken="";
        float sceneUntil,sceneStarted,sceneScan;
        bool playingPeerScene;
        static string SceneKey(CinematicModeTriggerBase trigger){
            var p=trigger.transform.position;
            return CargoStore.Id(trigger.GetType().Name+"|"+trigger.name+"|"+trigger.storyGoal+"|"+
                Mathf.RoundToInt(p.x*10)+","+Mathf.RoundToInt(p.y*10)+","+Mathf.RoundToInt(p.z*10));
        }
        static string TimelineKey(TriggerTimelineOnGoal trigger){
            var p=trigger.transform.position;
            return CargoStore.Id("timeline|"+trigger.name+"|"+trigger.goal+"|"+
                Mathf.RoundToInt(p.x*10)+","+Mathf.RoundToInt(p.y*10)+","+Mathf.RoundToInt(p.z*10));
        }
        internal void StartedTimeline(TriggerTimelineOnGoal trigger,string goal){
            if(playingPeerScene || world==null || !link.Visible || string.IsNullOrEmpty(trigger.goal) ||
                !Story.StoryGoal.Equals(trigger.goal,goal) || !trigger.director || trigger.director.state!=UnityEngine.Playables.PlayState.Playing)return;
            PublishScene(TimelineKey(trigger));
        }
        static bool StoryScene(CinematicModeTriggerBase trigger){
            return !string.IsNullOrEmpty(trigger.storyGoal) || trigger.GetComponentInParent<PrecursorTechSite>();
        }
        internal void StartedScene(CinematicModeTriggerBase trigger){
            if(starting || playingPeerScene || world==null || !link.Visible || !StoryScene(trigger))return;
            PublishScene(SceneKey(trigger));
        }
        void PublishScene(string key){
            lastScene=key;sceneStarted=Time.realtimeSinceStartup;
            scene=key+","+Guid.NewGuid().ToString("N");sceneUntil=sceneStarted+3;
        }
        static readonly System.Reflection.MethodInfo playScene=AccessTools.Method(typeof(CinematicModeTriggerBase),"StartCinematicMode");
        void ReceiveScene(string value){
            if(value=="." || !Player.main || Time.realtimeSinceStartup<sceneScan)return;
            var f=value.Split(',');
            if(f.Length!=2 || !CargoStore.Identifier(f[0]) || !CargoStore.Identifier(f[1]) || f[1]==lastToken)return;
            if(lastScene==f[0] && Time.realtimeSinceStartup-sceneStarted<6){lastToken=f[1];return;}
            var player=Player.main;
            if(player.cinematicModeActive || player.GetMode()!=Player.Mode.Normal || player.GetPDA().isInUse)return;
            var peer=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            if((peer-player.transform.position).sqrMagnitude>144)return;
            sceneScan=Time.realtimeSinceStartup+.3f;
            foreach(var timeline in UnityEngine.Object.FindObjectsOfType<TriggerTimelineOnGoal>()){
                if(!timeline.isActiveAndEnabled || !timeline.director || string.IsNullOrEmpty(timeline.goal) ||
                    (timeline.transform.position-player.transform.position).sqrMagnitude>2500 || TimelineKey(timeline)!=f[0])continue;
                playingPeerScene=true;
                try{
                    timeline.NotifyGoalComplete(timeline.goal);
                    if(timeline.director.state==UnityEngine.Playables.PlayState.Playing){
                        lastToken=f[1];lastScene=f[0];sceneStarted=Time.realtimeSinceStartup;
                    }
                }finally{playingPeerScene=false;}
                return;
            }
            foreach(var trigger in UnityEngine.Object.FindObjectsOfType<CinematicModeTriggerBase>()){
                if(!trigger.isActiveAndEnabled || !trigger.cinematicController || !StoryScene(trigger) ||
                    (trigger.transform.position-player.transform.position).sqrMagnitude>64 || SceneKey(trigger)!=f[0] ||
                    (!string.IsNullOrEmpty(trigger.storyGoal) && !Story.StoryGoalManager.main.IsGoalComplete(trigger.storyGoal)))continue;
                playingPeerScene=true;
                try{
                    if((bool)playScene.Invoke(trigger,new object[]{player})){
                        lastToken=f[1];lastScene=f[0];sceneStarted=Time.realtimeSinceStartup;
                    }
                }finally{playingPeerScene=false;}
                return;
            }
        }
        internal string Out(){
            Bind(SharedStation.Active.WorldId);
            if(world==null)return ".";
            if(dirty && Time.realtimeSinceStartup>=nextWrite)Save();
            if(payload==null)payload=Encoding.ASCII.GetBytes(world+"|"+Values());
            string time=host && DayNightCycle.main?DayNightCycle.main.GetDayScalar().ToString("R",culture):".";
            return time+"~"+stream.Request+"~"+stream.Serve(ack,()=>payload)+"~"+(Time.realtimeSinceStartup<sceneUntil?scene:".")+"~"+(host?Weather.Frame():".")+"~"+SleepFrame()+"~"+ReadyFrame()+"~"+PodFrame();
        }
        internal void In(string data){
            Bind(SharedStation.Active.WorldId);
            var f=data.Split('~');if(world==null || (f.Length<3 || f.Length>8))return;
            if(f.Length>=4)ReceiveScene(f[3]);
            if(f.Length>=6)SleepIn(f[5]);if(f.Length>=7)ReadReady(f[6]);if(f.Length==8)ReadPod(f[7]);
            if(!host && f.Length>=5)Weather.Receive(f[4],Player.main && (Player.main.transform.position-new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z)).sqrMagnitude<22500);
            float phase;
            if(!host && DayNightCycle.main && !DayNightCycle.main.IsInSkipTimeMode() && float.TryParse(f[0],NumberStyles.Float,culture,out phase) &&
                phase>=0 && phase<=1 && Math.Abs(Mathf.DeltaAngle(DayNightCycle.main.GetDayScalar()*360,phase*360))>8)
                DayNightCycle.main.SetDayNightTime(phase);
            ack=f[1];stream.Receive(f[2],bytes=>{
                string text=Encoding.ASCII.GetString(bytes);
                if(!text.StartsWith(world+"|",StringComparison.Ordinal))return;
                bool changed=false;
                foreach(string n in Decode(text.Substring(world.Length+1))){
                    if(host)changed|=discoveries.Add(n);
                    else changed|=discoveries.Remove(n);
                    Apply(n);
                }
                scanNotificationsReady=true;
                if(changed)Save();
            });
        }
    }

    [HarmonyPatch(typeof(TriggerTimelineOnGoal),"NotifyGoalComplete")]
    static class ExpeditionTimeline{
        static void Postfix(TriggerTimelineOnGoal __instance,string __0){
            if(Expedition.Active!=null)Expedition.Active.StartedTimeline(__instance,__0);
        }
    }
    [HarmonyPatch(typeof(CinematicModeTriggerBase),"StartCinematicMode")]
    static class ExpeditionScene{
        static bool Prefix(CinematicModeTriggerBase __instance){
            return Expedition.Active==null || Expedition.Active.AllowNativeScene(__instance);
        }
        static void Postfix(CinematicModeTriggerBase __instance,bool __result){
            if(__result && Expedition.Active!=null)Expedition.Active.StartedScene(__instance);
        }
    }
    [HarmonyPatch(typeof(Story.StoryGoalManager),"OnGoalComplete")]
    static class ExpeditionStory{
        static void Postfix(string __0,bool __result){
            if(__result && Expedition.Active!=null && Expedition.SharedStoryGoal(__0))Expedition.Active.Discover("S"+__0);
        }
    }

    [HarmonyPatch(typeof(PDAEncyclopedia),"Add",new[]{typeof(string),typeof(bool),typeof(bool)})]
    static class ExpeditionPage{
        static void Postfix(string __0){
            if(Expedition.Active!=null && __0!=null && PDAEncyclopedia.ContainsEntry(__0))Expedition.Active.Discover("E"+__0);
        }
    }
    [HarmonyPatch(typeof(KnownTech),"Add")]
    static class ExpeditionDiscovery{
        static void Postfix(TechType __0,bool __result){
            if(__result && Expedition.Active!=null)Expedition.Active.Discover(((int)__0).ToString(CultureInfo.InvariantCulture));
        }
    }
}
