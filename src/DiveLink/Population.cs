using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class Harvest
    {
        const float PopulationRadius=48;
        readonly SnapshotStream population=new SnapshotStream();
        string populationAck=",0";
        byte[] populationBytes={46};
        readonly Dictionary<string,Quaternion> wantedPopulation=new Dictionary<string,Quaternion>();
        readonly Dictionary<GameObject,string> hiddenPopulation=new Dictionary<GameObject,string>();
        readonly Dictionary<string,GameObject> replicas=new Dictionary<string,GameObject>();
        readonly HashSet<string> loadingPopulation=new HashSet<string>();
        Vector3 populationCenter;
        bool hasPopulation;

        string PopulationOut(){return ledger==null?population.Request:population.Serve(populationAck,()=>populationBytes);}
        static string Coordinates(Vector3 point){
            return Mathf.RoundToInt(point.x*10)+":"+Mathf.RoundToInt(point.y*10)+":"+Mathf.RoundToInt(point.z*10);
        }
        static bool ParseCoordinates(string[] parts,int offset,out Vector3 result){
            int x,y,z;result=Vector3.zero;
            if(parts.Length!=offset+3 || !int.TryParse(parts[offset],out x) || !int.TryParse(parts[offset+1],out y) || !int.TryParse(parts[offset+2],out z) ||
                Math.Abs((long)x)>100000 || Math.Abs((long)y)>100000 || Math.Abs((long)z)>100000)return false;
            result=new Vector3(x,y,z)*.1f;return true;
        }
        IEnumerable<KeyValuePair<string,GameObject>> Natural(Vector3 center){
            foreach(var tag in UnityEngine.Object.FindObjectsOfType<PrefabIdentifier>()){
                if((tag.transform.position-center).sqrMagnitude>=PopulationRadius*PopulationRadius)continue;
                var type=CraftData.GetTechType(tag.gameObject);var entry=PDAScanner.GetEntryData(type);
                if(entry==null || !entry.isFragment || entry.totalFragments<2 ||
                    tag.GetComponentInParent<Player>() || tag.GetComponentInParent<SubRoot>())continue;
                string key=type+":"+Coordinates(tag.transform.position);
                if(Expedition.Active!=null && Expedition.Active.ScannedFragment(type,tag.transform.position)){
                    tag.gameObject.SetActive(false);continue;
                }
                yield return new KeyValuePair<string,GameObject>(key,tag.gameObject);
            }
            foreach(var pair in handPlants){
                if(pair.Value && !removed.Contains(pair.Key) && CraftData.GetTechType(pair.Value.gameObject)==pair.Value.pickTech)
                    yield return new KeyValuePair<string,GameObject>(pair.Key,pair.Value.gameObject);
            }
            foreach(var pair in rocks)if(pair.Value && !stones.ContainsKey(pair.Key))
                yield return new KeyValuePair<string,GameObject>(pair.Key,pair.Value.gameObject);
            foreach(var pair in loaded)if(pair.Value && Loose(pair.Value) && !pair.Key.StartsWith("Rock",StringComparison.Ordinal) && !removed.Contains(pair.Key) &&
                !pair.Value.GetComponentInParent<SubRoot>() && !pair.Value.GetComponentInParent<Player>())
                yield return new KeyValuePair<string,GameObject>(pair.Key,pair.Value.gameObject);
        }
        static bool FragmentPoint(string key,out TechType type,out Vector3 point){
            point=Vector3.zero;var parts=key.Split(':');
            if(!Enum.TryParse(parts[0],out type) || type.ToString()!=parts[0] || !ParseCoordinates(parts,1,out point))return false;
            var entry=PDAScanner.GetEntryData(type);return entry!=null && entry.isFragment && entry.totalFragments>=2;
        }
        bool UsedFragment(string key){
            TechType type;Vector3 point;
            return Expedition.Active!=null && FragmentPoint(key,out type,out point) && Expedition.Active.ScannedFragment(type,point);
        }
        void PopulationIn(string frame){
            if(ledger!=null){populationAck=frame;return;}
            population.Receive(frame,bytes=>{
                var records=Encoding.ASCII.GetString(bytes).Split('|');
                Vector3 center;
                if(!ParseCoordinates(records[0].Split(':'),0,out center)){hasPopulation=false;return;}
                var next=new Dictionary<string,Quaternion>();
                for(int i=1;i<records.Length;i++){
                    var fields=records[i].Split(',');Vector3 angles,point;TechType fragment;
                    if(fields.Length!=2 || !(HarvestLedger.ValidKey(fields[0]) || RockPoint(fields[0],out point) || FragmentPoint(fields[0],out fragment,out point)) ||
                        !ParseCoordinates(fields[1].Split(':'),0,out angles))return;
                    next[fields[0]]=Quaternion.Euler(angles);
                }
                wantedPopulation.Clear();foreach(var pair in next)wantedPopulation.Add(pair.Key,pair.Value);
                hasPopulation=true;populationCenter=center;scanAt=0;
            });
        }
        void ScanPopulation(){
            if(!Player.main || !LargeWorldStreamer.main || !LargeWorldStreamer.main.IsReady())return;
            if(ledger!=null){
                Vector3 center=new Vector3(Mathf.Round(link.Remote.X/12)*12,Mathf.Round(link.Remote.Y/12)*12,Mathf.Round(link.Remote.Z/12)*12);
                if(!link.Visible || (Player.main.transform.position-center).sqrMagnitude>64*64){populationBytes=new byte[]{46};return;}
                var records=Natural(center).Where(p=>p.Value.activeInHierarchy && (p.Value.transform.position-center).sqrMagnitude<PopulationRadius*PopulationRadius)
                    .OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>p.Key+","+Coordinates(p.Value.transform.eulerAngles));
                populationBytes=Encoding.ASCII.GetBytes(string.Join("|",new[]{Coordinates(center)}.Concat(records).ToArray()));
                return;
            }
            if(!hasPopulation || !link.Visible || (Player.main.transform.position-populationCenter).sqrMagnitude>80*80)return;
            var existing=new HashSet<string>();
            foreach(var pair in Natural(populationCenter)){
                var obj=pair.Value;
                if((obj.transform.position-populationCenter).sqrMagnitude>=PopulationRadius*PopulationRadius)continue;
                if(wantedPopulation.ContainsKey(pair.Key)){existing.Add(pair.Key);continue;}
                // A miner can already be striking an outcrop as a neighbouring cell arrives.
                if(obj.GetComponent<BreakableResource>() && (Player.main.transform.position-obj.transform.position).sqrMagnitude<=9)continue;
                hiddenPopulation[obj]=pair.Key;obj.SetActive(false);
            }
            foreach(var pair in hiddenPopulation.ToArray()){
                if(!pair.Key){hiddenPopulation.Remove(pair.Key);continue;}
                if(wantedPopulation.ContainsKey(pair.Value) && !UsedFragment(pair.Value) && !removed.Contains(pair.Value) && !stones.ContainsKey(pair.Value)){
                    pair.Key.SetActive(true);hiddenPopulation.Remove(pair.Key);existing.Add(pair.Value);
                }
            }
            foreach(var pair in wantedPopulation){
                GameObject replica;
                if(UsedFragment(pair.Key) || existing.Contains(pair.Key) || removed.Contains(pair.Key) || stones.ContainsKey(pair.Key) || (replicas.TryGetValue(pair.Key,out replica) && replica))continue;
                if(loadingPopulation.Add(pair.Key))runner.StartCoroutine(ShowNatural(pair.Key,pair.Value));
            }
        }
        IEnumerator ShowNatural(string key,Quaternion rotation){
            try{
                var fields=key.Split(':');Vector3 point;TechType type;
                var token=fields[0].StartsWith("Plant.",StringComparison.Ordinal)?fields[0].Substring(6):fields[0];
                if(!Enum.TryParse(token,out type) || !ParseCoordinates(fields,1,out point))yield break;
                var asset=CraftData.GetPrefabForTechTypeAsync(type,false);yield return asset;
                if(Active!=this || UsedFragment(key) || !hasPopulation || !wantedPopulation.ContainsKey(key) || removed.Contains(key) || stones.ContainsKey(key) || !asset.GetResult())yield break;
                Pickupable existingItem;BreakableResource existingRock;
                if(loaded.TryGetValue(key,out existingItem) && Loose(existingItem) ||
                    rocks.TryGetValue(key,out existingRock) && existingRock && existingRock.gameObject.activeInHierarchy)yield break;
                if(key.StartsWith("Plant.",StringComparison.Ordinal) && !asset.GetResult().GetComponent<PickPrefab>())yield break;
                var obj=UnityEngine.Object.Instantiate(asset.GetResult(),point,rotation);
                replicas[key]=obj;
                var item=obj.GetComponent<Pickupable>();if(item){anchors[item]=key;loaded[key]=item;}
                var rock=obj.GetComponent<BreakableResource>();if(rock)rocks[key]=rock;
            }finally{loadingPopulation.Remove(key);}
        }
        internal void ClearPopulation(){
            foreach(var pair in hiddenPopulation)if(pair.Key && !removed.Contains(pair.Value) && !stones.ContainsKey(pair.Value))pair.Key.SetActive(true);
            foreach(var obj in replicas.Values)if(obj)UnityEngine.Object.Destroy(obj);
            hiddenPopulation.Clear();replicas.Clear();
        }
    }
}
