using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    internal sealed partial class Expedition
    {
        readonly Dictionary<TechType,HashSet<string>> scanned=new Dictionary<TechType,HashSet<string>>();
        GameObject lastFragment;
        TechType lastFragmentType;
        string lastFragmentId;
        readonly Dictionary<TechType,int> baseline=new Dictionary<TechType,int>();
        static readonly System.Reflection.MethodInfo addScan=AccessTools.Method(typeof(PDAScanner),"Add");
        static readonly System.Reflection.MethodInfo unlockScan=AccessTools.Method(typeof(PDAScanner),"Unlock");

        static bool ReadScan(string key,out TechType tech,out string identity,out int initial){
            tech=TechType.None;initial=0;identity=null;
            var f=key.Substring(1).Split('.');
            int n;
            if(f.Length!=2 || !int.TryParse(f[0],NumberStyles.None,culture,out n))return false;
            tech=(TechType)n;
            var entry=PDAScanner.GetEntryData(tech);
            if(entry==null || !entry.isFragment || entry.blueprint==TechType.None || entry.totalFragments<2)return false;
            if(key[0]=='B')return int.TryParse(f[1],NumberStyles.None,culture,out initial) && initial>0 && initial<entry.totalFragments;
            identity=f[1];return CargoStore.Identifier(identity);
        }
        void SeedFragments(){
            var entries=PDAScanner.GetPartialEntries();
            while(entries.MoveNext()){
                var e=entries.Current;
                string key="B"+(int)e.techType+"."+e.unlocked;
                if(Valid(key))discoveries.Add(key);
            }
        }
        void ApplyScan(string key){
            TechType tech;string id;int initial;
            if(!ReadScan(key,out tech,out id,out initial))return;
            HashSet<string> ids;
            if(!scanned.TryGetValue(tech,out ids))scanned.Add(tech,ids=new HashSet<string>());
            int count;baseline.TryGetValue(tech,out count);
            if(id==null){count=Math.Max(initial,count);baseline[tech]=count;}
            else if(ids.Add(id) && world!=null && link.Visible && scanNotificationsReady){
                ErrorMessage.AddMessage("Новый скан: "+Language.main.Get(tech)+". Откройте КПК.");
            }
            if(PDAScanner.ContainsCompleteEntry(tech))return;
            var entry=PDAScanner.GetEntryData(tech);
            count+=ids.Count;
            if(count>=entry.totalFragments){
                PDAScanner.CompleteAllEntriesWhichUnlocks(entry.blueprint);
                unlockScan.Invoke(null,new object[]{entry,true,true,false});
            }else addScan.Invoke(null,new object[]{tech,count});
        }
        static string FragmentId(TechType type,Vector3 p){
            return CargoStore.Id(((int)type)+"|"+Mathf.RoundToInt(p.x*10)+"|"+Mathf.RoundToInt(p.y*10)+"|"+Mathf.RoundToInt(p.z*10));
        }
        internal bool ScannedFragment(TechType type,Vector3 point){
            HashSet<string> ids;return scanned.TryGetValue(type,out ids) && ids.Contains(FragmentId(type,point));
        }
        internal string Fragment(PDAScanner.ScanTarget target,out bool seen){
            seen=false;
            if(world==null || !host && !link.Visible || !target.gameObject)return null;
            var entry=PDAScanner.GetEntryData(target.techType);
            if(entry==null || !entry.isFragment || entry.blueprint==TechType.None || entry.totalFragments<2)return null;
            if(lastFragment!=target.gameObject || lastFragmentType!=target.techType){
                lastFragment=target.gameObject;lastFragmentType=target.techType;
                var p=lastFragment.transform.position;
                lastFragmentId=FragmentId(target.techType,p);
            }
            string id=lastFragmentId;
            HashSet<string> ids;
            seen=scanned.TryGetValue(target.techType,out ids) && ids.Contains(id);
            if(seen || PDAScanner.ContainsCompleteEntry(target.techType))return null;
            return "F"+(int)target.techType+"."+id;
        }
        internal void FinishedFragment(string key){
            Discover(key);
            ApplyScan(key);
        }
    }
    [HarmonyPatch(typeof(PDAScanner),"Scan")]
    static class SharedFragmentScan
    {
        static bool Prefix(ref string __state,ref PDAScanner.Result __result){
            if(Expedition.Active==null)return true;
            bool seen;
            __state=Expedition.Active.Fragment(PDAScanner.scanTarget,out seen);
            if(!seen)return true;
            var target=PDAScanner.scanTarget;
            var entry=PDAScanner.GetEntryData(target.techType);
            if(entry.destroyAfterScan && target.gameObject)UnityEngine.Object.Destroy(target.gameObject);
            PDAScanner.scanTarget.Invalidate();
            __result=PDAScanner.Result.Known;return false;
        }
        static void Postfix(string __state,PDAScanner.Result __result){
            if(__state!=null && (__result==PDAScanner.Result.Done || __result==PDAScanner.Result.Researched))
                Expedition.Active.FinishedFragment(__state);
        }
    }
}
