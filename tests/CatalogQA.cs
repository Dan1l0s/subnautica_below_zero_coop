using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

public partial class DiveQA
{
    IEnumerator Catalog(){
        var report=Path.Combine(Environment.GetEnvironmentVariable("DIVELINK_QA_SIGNALS"),"item-catalog.tsv");
        var codec=typeof(BelowZeroDive.SharedStation).Assembly.GetType("BelowZeroDive.EquipmentState");
        var capture=codec.GetMethod("Capture");var restore=codec.GetMethod("Restore");
        while(!FindObjectOfType<uGUI_MainMenu>() || PlatformUtils.main==null)yield return null;
        UserStoragePC storage=null;
        while(storage==null){try{storage=PlatformUtils.main.GetUserStorage() as UserStoragePC;}catch(NullReferenceException){}yield return null;}
        HarmonyLib.AccessTools.Field(typeof(UserStoragePC),"savePath").SetValue(storage,Path.Combine(testRoot,"saves"));
        HarmonyLib.AccessTools.Method(typeof(uGUI_MainMenu),"StartNewGameAsync").Invoke(FindObjectOfType<uGUI_MainMenu>(),new object[]{GameModePresetId.Creative,null});
        while(!Player.main || !LargeWorldStreamer.main || !LargeWorldStreamer.main.IsReady() || SaveLoadManager.main.isLoading)yield return null;
        var staging=new GameObject("QA inventory catalogue");staging.transform.position=Player.main.transform.position+Vector3.up*40;
        int visited=0;
        string box="B"+BelowZeroDive.CargoStore.Id("catalog-locker"),recipient="N"+BelowZeroDive.CargoStore.Id("catalog-friend");
        using(var ledger=new BelowZeroDive.CargoStore(Path.Combine(testRoot,"catalog-store")))
        using(var writer=new StreamWriter(report,false,new System.Text.UTF8Encoding(true))){
            writer.WriteLine("TechType\tResult\tDetail");
            foreach(var tech in Enum.GetValues(typeof(TechType)).Cast<TechType>().Distinct()){
                string result="no-prefab",detail="";
                if(!string.IsNullOrEmpty(CraftData.GetClassIdForTechType(tech))){
                    var request=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return request;
                    var prefab=request.GetResult();
                    if(prefab && prefab.GetComponent<Pickupable>()){
                        GameObject first=null,second=null;string state=null;string[] pingIds=null;IEnumerator op=null;
                        first=Instantiate(prefab,staging.transform,false);second=Instantiate(prefab,staging.transform,false);
                        yield return null;
                        try{
                            pingIds=second.GetComponentsInChildren<PingInstance>(true).Select(x=>x._id).ToArray();
                            state=(string)capture.Invoke(null,new object[]{first.GetComponent<Pickupable>()});
                            if(!BelowZeroDive.ItemData.Valid(state))throw new InvalidDataException("Unsupported item state "+(state??"(empty)"));
                            string id=BelowZeroDive.CargoStore.Id(tech.ToString());
                            if(!ledger.Move(id,state,"-",box,0) || !ledger.Move(id,state,box,recipient,1) || ledger.Move(id,state,box,recipient,1))
                                throw new InvalidDataException("Locker ownership failed");
                            op=(IEnumerator)restore.Invoke(null,new object[]{second,ledger.Find(id).Kind});
                        }catch(Exception e){detail=e.GetBaseException().Message;}
                        if(op!=null)yield return Exercise(op,e=>detail=e.GetBaseException().Message);
                        if(detail==""){
                            try{
                                var clone=(string)capture.Invoke(null,new object[]{second.GetComponent<Pickupable>()});
                                if(!pingIds.SequenceEqual(second.GetComponentsInChildren<PingInstance>(true).Select(x=>x._id)))detail="Local ping identity changed";
                                else if(state!=clone)detail="State differs after restore";
                                else if(BelowZeroDive.ItemData.Type(state)!=tech.ToString())detail="Native type "+BelowZeroDive.ItemData.Type(state);
                            }catch(Exception e){detail=e.GetBaseException().Message;}
                        }
                        result=detail==""?"roundtrip":detail.StartsWith("Native type ",StringComparison.Ordinal)?"native-alias":"review";
                        if(first)Destroy(first);if(second)Destroy(second);
                    }else result=prefab?"not-pickupable":"missing-asset";
                    if(++visited%30==0){writer.Flush();yield return Resources.UnloadUnusedAssets();}
                }
                writer.WriteLine(tech+"\t"+result+"\t"+detail.Replace('\n',' ').Replace('\r',' ').Replace('\t',' '));
            }
        }
        Destroy(staging);Logger.LogInfo("QA_DONE_"+System.Diagnostics.Process.GetCurrentProcess().Id);
    }

    static IEnumerator Exercise(IEnumerator task,Action<Exception> failed){
        var stack=new Stack<IEnumerator>();stack.Push(task);
        try{
            while(stack.Count>0){
                IEnumerator current=stack.Peek();bool more;object value=null;
                try{more=current.MoveNext();if(more)value=current.Current;}
                catch(Exception e){failed(e);yield break;}
                if(!more){stack.Pop();var d=current as IDisposable;if(d!=null)d.Dispose();continue;}
                if(value is IEnumerator)stack.Push((IEnumerator)value);else yield return value;
            }
        }finally{while(stack.Count>0){var d=stack.Pop() as IDisposable;if(d!=null)d.Dispose();}}
    }
}
