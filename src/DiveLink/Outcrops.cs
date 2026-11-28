using System;
using System.Collections;
using System.Collections.Generic;

using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class Harvest
    {
        MonoBehaviour runner;
        string rockDirectory,rockRequest=".";
        float rockRequestUntil;
        int rockCursor,peerRockCursor;
        readonly List<string> breaks=new List<string>();
        readonly Dictionary<string,string> stones=new Dictionary<string,string>();
        readonly Dictionary<string,string> dropKeys=new Dictionary<string,string>();
        readonly HashSet<string> spawningStone=new HashSet<string>();
        readonly Dictionary<string,BreakableResource> rocks=new Dictionary<string,BreakableResource>();

        static readonly System.Reflection.MethodInfo roll=AccessTools.Method(typeof(BreakableResource),"ChooseRandomResource");
        static string RockKey(BreakableResource rock){
            var tech=CraftData.GetTechType(rock.gameObject).ToString();
            if(!HarvestLedger.OutcropTypes.Contains(tech) || rock.numChances!=1 || !minerals.Contains(rock.defaultPrefabTechType) ||
                rock.prefabList==null || rock.prefabList.Any(r=>!minerals.Contains(r.prefabTechType)))return null;
            var p=rock.transform.position;
            return tech+":"+Mathf.RoundToInt(p.x*10)+":"+Mathf.RoundToInt(p.y*10)+":"+Mathf.RoundToInt(p.z*10);
        }
        static bool RockPoint(string key,out Vector3 point){
            point=Vector3.zero;var f=key.Split(':');int x,y,z;
            if(f.Length!=4 || !HarvestLedger.OutcropTypes.Contains(f[0]) || !int.TryParse(f[1],out x)||!int.TryParse(f[2],out y)||!int.TryParse(f[3],out z) ||
                Math.Abs((long)x)>100000 || Math.Abs((long)y)>100000 || Math.Abs((long)z)>100000)return false;
            point=new Vector3(x,y,z)*.1f;return true;
        }
        static string StoneId(string key){return new Guid(CargoStore.Id("outcrop|"+key)).ToString("D");}
        // The location in the harvest journal always refers to the outcrop, even after the loose stone rolls downhill.
        static string StoneKey(string rock,string mineral){int colon=rock.IndexOf(':');return "Rock"+rock.Substring(0,colon)+"."+mineral+rock.Substring(colon);}
        void OpenRocks(string slot){
            if(ledger==null)return;
            rockDirectory=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"outcrops");
            if(!Directory.Exists(rockDirectory))return;
            foreach(var path in Directory.GetFiles(rockDirectory,"*.rock").OrderBy(p=>p,StringComparer.Ordinal)){
                string record=File.ReadAllText(path);var f=record.Split(',');
                if(!ValidRock(f) || Path.GetFileNameWithoutExtension(path)!=breaks.Count.ToString("D10")+"-"+CargoStore.Id(f[0]))throw new InvalidDataException("Повреждена запись о залежи");
                RememberRock(f);
            }
        }
        static bool ValidRock(string[] f){
            Vector3 pos;return f.Length==2 && RockPoint(f[0],out pos) && Array.IndexOf(HarvestLedger.Minerals,f[1])>=0;
        }
        void RememberRock(string[] f){
            if(stones.ContainsKey(f[0]))return;
            stones.Add(f[0],f[1]);breaks.Add(f[0]+","+f[1]);
            dropKeys.Add(StoneId(f[0]),StoneKey(f[0],f[1]));
            BreakableResource rock;if(rocks.TryGetValue(f[0],out rock) && rock)ShowBreak(rock);
            if(rockRequest.StartsWith(f[0]+",",StringComparison.Ordinal))rockRequest=".";
            scanAt=0;
        }
        static void ShowBreak(BreakableResource rock){
            var obj=rock.gameObject;if(!obj.activeInHierarchy)return;
            obj.SendMessage("OnBreakResource",SendMessageOptions.DontRequireReceiver);
            if(!string.IsNullOrEmpty(rock.customGoalText)&&GoalManager.main)GoalManager.main.OnCustomGoalEvent(rock.customGoalText);
            if(rock.breakSound)FMODUWE.PlayOneShot(rock.breakSound,rock.transform.position,1f);
            if(rock.breakFX)Utils.PlayOneShotPS(rock.breakFX,rock.transform.position,rock.transform.rotation,null);
            obj.SetActive(false);
        }
        readonly Dictionary<string,Rigidbody> activeStones=new Dictionary<string,Rigidbody>();
        readonly Dictionary<string,Vector3> struckFrom=new Dictionary<string,Vector3>();
        int motionCursor;
        string StoneMotion(){
            if(!link.Visible || activeStones.Count==0)return ".";
            var records=new List<string>();var peer=new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z);
            var nearby=activeStones.Where(pair=>pair.Value && pair.Value.gameObject.activeInHierarchy && (pair.Value.position-peer).sqrMagnitude<10000).ToArray();
            for(int i=0;i<Math.Min(8,nearby.Length);i++){
                var pair=nearby[(motionCursor+i)%nearby.Length];
                records.Add(pair.Key+","+Coordinates(pair.Value.position));
            }
            if(nearby.Length>0)motionCursor=(motionCursor+records.Count)%nearby.Length;
            return string.Join("|",records.ToArray());
        }
        void ReadStoneMotion(string frame){
            foreach(var record in frame.Split('|')){
                var f=record.Split(',');Vector3 pos;Rigidbody body;
                if(f.Length==2 && activeStones.TryGetValue(f[0],out body) && body && body.gameObject.activeInHierarchy &&
                    ParseCoordinates(f[1].Split(':'),0,out pos))SharedDropMotion.Follow(body,pos);
            }
        }
        void ScanRocks(){
            activeStones.Clear();
            rocks.Clear();
            foreach(var rock in UnityEngine.Object.FindObjectsOfType<BreakableResource>()){
                string key=RockKey(rock);if(key==null)continue;
                rocks[key]=rock;if(stones.ContainsKey(key))rock.gameObject.SetActive(false);
            }
            foreach(var pair in stones){
                var key=StoneKey(pair.Key,pair.Value);if(removed.Contains(key))continue;
                Vector3 pos;RockPoint(pair.Key,out pos);
                if(!Player.main || (pos-Player.main.transform.position).sqrMagnitude>6400 || !LargeWorldStreamer.main || !LargeWorldStreamer.main.IsReady())continue;
                string uid=StoneId(pair.Key);UniqueIdentifier old;
                if(UniqueIdentifier.TryGetIdentifier(uid,out old) && old){
                    activeStones[uid]=old.GetComponent<Rigidbody>();continue;
                }
                if(!spawningStone.Add(uid))continue;
                runner.StartCoroutine(SpawnStone(uid,pair.Value,pos,key));
            }
        }
        IEnumerator SpawnStone(string uid,string mineral,Vector3 position,string key){
            try{
                TechType kind=(TechType)Enum.Parse(typeof(TechType),mineral);
                var asset=CraftData.GetPrefabForTechTypeAsync(kind,false);yield return asset;
                UniqueIdentifier old;
                if(Active!=this || removed.Contains(key) || !asset.GetResult() || UniqueIdentifier.TryGetIdentifier(uid,out old)&&old)yield break;
                Vector3 origin;
                if(!struckFrom.TryGetValue(uid,out origin))origin=Player.main.transform.position;
                var direction=(origin-position).normalized;
                bool clear=false;
                foreach(var axis in new[]{direction,Vector3.up,Vector3.right,Vector3.left,Vector3.forward,Vector3.back,Vector3.down}){
                    Vector3 outside=position+axis*1.2f;
                    if(Physics.CheckSphere(outside,.22f,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))continue;
                    var candidate=SharedStation.SafeDrop(outside,position+axis*.35f);
                    if(Physics.CheckSphere(candidate,.18f,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))continue;
                    position=candidate;clear=true;break;
                }
                if(!clear)yield break;
                var obj=UnityEngine.Object.Instantiate(asset.GetResult(),position,Quaternion.identity);
                obj.GetComponent<UniqueIdentifier>().Id=uid;LargeWorldEntity.Register(obj);
                var item=obj.GetComponent<Pickupable>();var body=obj.GetComponent<Rigidbody>();
                if(body){body.isKinematic=false;body.drag=4;body.useGravity=true;body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;body.WakeUp();}
                activeStones[uid]=body;struckFrom.Remove(uid);anchors[item]=key;loaded[key]=item;
            }finally{spawningStone.Remove(uid);}
        }
        void DecideRock(string[] f){
            if(stones.ContainsKey(f[0]))return;
            Directory.CreateDirectory(rockDirectory);
            CargoStore.Publish(Path.Combine(rockDirectory,breaks.Count.ToString("D10")+"-"+CargoStore.Id(f[0])+".rock"),string.Join(",",f));
            RememberRock(f);
        }
        public bool AllowBreak(BreakableResource rock){
            string key=RockKey(rock);if(key==null)return true;
            if(stones.ContainsKey(key) || ledger==null && (rockRequest!="." || !link.Visible))return false;
            rocks[key]=rock;struckFrom[StoneId(key)]=Player.main.transform.position;
            var choice=roll.Invoke(rock,null);
            var mineral=rock.defaultPrefabTechType;
            if(choice!=null)foreach(var entry in rock.prefabList)if(object.ReferenceEquals(entry.prefabReference,choice)){mineral=entry.prefabTechType;break;}
            var f=new[]{key,mineral.ToString()};
            if(ledger!=null)DecideRock(f);else{rockRequest=string.Join(",",f);rockRequestUntil=Time.realtimeSinceStartup+8;}
            return false;
        }
        string RockFrame(){
            if(ledger==null && Time.realtimeSinceStartup>rockRequestUntil)rockRequest=".";
            if(ledger==null)return rockCursor+";"+rockRequest;
            return peerRockCursor+";"+(peerRockCursor<breaks.Count?breaks[peerRockCursor]:".")+";"+StoneMotion();
        }
        void ReadRockFrame(string frame){
            var parts=frame.Split(';');int index;
            if((parts.Length!=2 && parts.Length!=3) || !int.TryParse(parts[0],out index) || index<0)return;
            if(ledger==null && parts.Length==3)ReadStoneMotion(parts[2]);
            var f=parts[1].Split(',');
            if(ledger!=null){
                peerRockCursor=Math.Min(index,breaks.Count);
                if(!ValidRock(f) || stones.ContainsKey(f[0]))return;
                Vector3 pos;RockPoint(f[0],out pos);
                var p=link.Remote;if((pos-new Vector3(p.X,p.Y,p.Z)).sqrMagnitude>36)return;
                BreakableResource rock;
                if(rocks.TryGetValue(f[0],out rock) && rock && rock.defaultPrefabTechType.ToString()!=f[1] &&
                    !rock.prefabList.Any(r=>r.prefabTechType.ToString()==f[1]))return;
                struckFrom[StoneId(f[0])]=new Vector3(p.X,p.Y,p.Z);DecideRock(f);
            }else if(index==rockCursor && ValidRock(f)){RememberRock(f);rockCursor++;}
        }
    }
    [HarmonyPatch(typeof(BreakableResource),"BreakIntoResources")]
    static class SharedOutcrop{
        static bool Prefix(BreakableResource __instance){return Harvest.Active==null || Harvest.Active.AllowBreak(__instance);}
    }
}
