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
    internal sealed class Expedition
    {
        internal static Expedition Active;
        readonly bool host;
        readonly DiveLink link;
        readonly string slot;
        readonly HashSet<string> storyFlags=new HashSet<string>(StringComparer.Ordinal);
        readonly SortedSet<string> discoveries=new SortedSet<string>(StringComparer.Ordinal);
        SnapshotStream stream=new SnapshotStream();
        string ack=",0", world, record;
        byte[] payload;
        bool applying,dirty;
        float nextWrite;
        static readonly CultureInfo culture=CultureInfo.InvariantCulture;

        internal Expedition(bool host,DiveLink link,string slot){
            this.host=host;this.link=link;this.slot=slot;
        }
        internal void Tick(){
            var manager=SaveLoadManager.main;
            if(manager && !manager.isLoading && !WaitScreen.IsWaiting && SharedStation.Active!=null)
                Bind(SharedStation.Active.WorldId);
        }
        void Bind(string id){
            if(world==id)return;
            world=null;discoveries.Clear();payload=null;ack=",0";stream=new SnapshotStream();
            if(!CargoStore.Identifier(id) || !SaveLoadManager.main || SaveLoadManager.main.isLoading || WaitScreen.IsWaiting ||
                !Story.StoryGoalManager.main || Story.StoryGoalManager.main.completedGoals==null)return;
            IndexStoryFlags(Story.StoryGoalManager.main);
            record=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"expedition",id,host?"host.tech":"guest.tech");
            if(File.Exists(record))foreach(string n in Decode(File.ReadAllText(record)))discoveries.Add(n);
            if(host){
                foreach(string n in discoveries)Apply(n);
                foreach(string goal in Story.StoryGoalManager.main.completedGoals)
                    if(SharedStoryGoal(goal))discoveries.Add("S"+goal);
                foreach(var tech in KnownTech.GetTech())discoveries.Add(((int)tech).ToString(culture));
                var pages=PDAEncyclopedia.GetEntries();
                while(pages.MoveNext()){
                    string page="E"+pages.Current.Key;
                    if(Valid(page))discoveries.Add(page);
                }
            }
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
            if(m.itemGoalTracker && m.itemGoalTracker.goalData)AddFlags(m.itemGoalTracker.goalData.goals);
        }
        internal static bool SharedStoryGoal(string goal){
            var manager=Story.StoryGoalManager.main;
            return manager && !string.IsNullOrEmpty(goal) && (Active!=null && Active.storyFlags.Contains(goal) || goal==manager.alanDownloadedGoal ||
                goal==manager.alanTransferedGoal || goal==(string)alanName.GetValue(manager));
        }
        static bool Valid(string word){
            if(word.Length==0 || word.Length>160)return false;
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
                if(key[0]=='S'){
                    var manager=Story.StoryGoalManager.main;string goal=key.Substring(1);
                    if(manager && !manager.IsGoalComplete(goal))manager.OnGoalComplete(goal);
                }
                else if(key[0]=='E'){string page=key.Substring(1);if(!PDAEncyclopedia.ContainsEntry(page))PDAEncyclopedia.Add(page,false,false);}
                else{var tech=(TechType)int.Parse(key,culture);if(!KnownTech.Contains(tech))KnownTech.Add(tech,false,false);}
            }
            finally{applying=false;}
        }
        internal string Out(){
            Bind(SharedStation.Active.WorldId);
            if(world==null)return ".";
            if(dirty && Time.realtimeSinceStartup>=nextWrite)Save();
            if(payload==null)payload=Encoding.ASCII.GetBytes(world+"|"+Values());
            string time=host && DayNightCycle.main?DayNightCycle.main.GetDayScalar().ToString("R",culture):".";
            return time+"~"+stream.Request+"~"+stream.Serve(ack,()=>payload);
        }
        internal void In(string data){
            Bind(SharedStation.Active.WorldId);
            var f=data.Split('~');if(world==null || f.Length!=3)return;
            float phase;
            if(!host && DayNightCycle.main && float.TryParse(f[0],NumberStyles.Float,culture,out phase) &&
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
                if(changed)Save();
            });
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
