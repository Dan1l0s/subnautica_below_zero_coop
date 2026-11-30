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
    public sealed partial class Harvest
    {
        sealed class Crop {public int revision; public double due;public bool ripe;public string group;}
        readonly Dictionary<string,Crop> crops=new Dictionary<string,Crop>();
        Dictionary<PickPrefab,string> nextFruitKeys=new Dictionary<PickPrefab,string>();
        Dictionary<PickPrefab,string> fruitKeys=new Dictionary<PickPrefab,string>();
        readonly Queue<string[]> cropAwards=new Queue<string[]>();
        readonly SnapshotStream cropStream=new SnapshotStream();
        string cropDir,cropAck=",0",cropAsk=".";
        byte[] cropBytes;
        bool cropLoaded;
        float cropRetry;
        static readonly CultureInfo inv=CultureInfo.InvariantCulture;
        static readonly System.Reflection.MethodInfo allowedFruit=AccessTools.Method(typeof(PickPrefab),"AllowedToPickUp");
        static string GardenGroup(FruitPlant plant){
            var p=plant.transform.position;
            return CargoStore.Id(Mathf.RoundToInt(p.x*10)+"|"+Mathf.RoundToInt(p.y*10)+"|"+Mathf.RoundToInt(p.z*10));
        }
        static string CropKey(FruitPlant plant,PickPrefab fruit,int index){
            var p=plant.transform.position;
            return CargoStore.Id(fruit.pickTech+"|"+Mathf.RoundToInt(p.x*10)+"|"+Mathf.RoundToInt(p.y*10)+"|"+Mathf.RoundToInt(p.z*10)+"|"+index);
        }
        void OpenGarden(string slot){
            if(ledger==null)return;
            cropDir=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"fruit");
            if(!Directory.Exists(cropDir))return;
            foreach(string path in Directory.GetFiles(cropDir,"*.fruit")){
                var f=File.ReadAllText(path).Split('|');int n;double due;
                if((f.Length!=5 && f.Length!=6) || (f.Length==6 && !CargoStore.Identifier(f[5])) || !CargoStore.Identifier(f[0]) || !int.TryParse(f[1],out n) || n<1 ||
                    !ItemData.Fruit(f[2]) || !CargoStore.Identifier(f[3]) || !double.TryParse(f[4],NumberStyles.Float,inv,out due) ||
                    double.IsNaN(due) || double.IsInfinity(due) || Path.GetFileNameWithoutExtension(path)!=f[0]+"."+n)
                    throw new InvalidDataException("Повреждена запись об урожае");
                Crop previous;if(!crops.TryGetValue(f[0],out previous)||previous.revision<n)crops[f[0]]=new Crop{revision=n,due=due,group=f.Length==6?f[5]:f[0]};
                cropAwards.Enqueue(f);
            }
        }
        readonly Dictionary<string,PickPrefab> handPlants=new Dictionary<string,PickPrefab>();
        static string HandPlantKey(PickPrefab fruit){
            if(!HarvestLedger.HandPlant(fruit.pickTech.ToString()) || fruit.GetComponentInParent<FruitPlant>())return null;
            return "Plant."+fruit.pickTech+":"+Coordinates(fruit.transform.position);
        }
        void ScanGarden(){
            if(!DayNightCycle.main || SharedStation.Active==null)return;
            if(ledger!=null){
                if(cropAwards.Count!=0 && SharedStation.Active.AwardFruit(cropAwards.Peek()))cropAwards.Dequeue();
                foreach(var c in crops.Values)if(!c.ripe && DayNightCycle.main.timePassed>=c.due){c.ripe=true;cropBytes=null;}
            }
            handPlants.Clear();
            foreach(var part in UnityEngine.Object.FindObjectsOfType<PickPrefab>()){
                string plantKey=HandPlantKey(part);
                if(plantKey==null)continue;
                handPlants[plantKey]=part;
                if(removed.Contains(plantKey))part.SetPickedState(true);
            }
            nextFruitKeys.Clear();
            foreach(var plant in UnityEngine.Object.FindObjectsOfType<FruitPlant>()){
                if(!plant.fruitSpawnEnabled || plant.fruits==null)continue;
                for(int i=0;i<plant.fruits.Length;i++){
                    var fruit=plant.fruits[i];
                    if(!fruit || fruit.destroyOnPicked || !ItemData.Fruit(fruit.pickTech.ToString()))continue;
                    string key;if(!fruitKeys.TryGetValue(fruit,out key))key=CropKey(plant,fruit,i);nextFruitKeys[fruit]=key;
                    Crop c;if(crops.TryGetValue(key,out c) && fruit.GetPickedState()==c.ripe)fruit.SetPickedState(!c.ripe);
                }
            }
            var previous=fruitKeys;fruitKeys=nextFruitKeys;nextFruitKeys=previous;
        }
        internal bool CanRegrow(PickPrefab fruit){
            string key;Crop crop;
            return !fruitKeys.TryGetValue(fruit,out key) || !crops.TryGetValue(key,out crop) || crop.ripe;
        }
        internal bool ClickFruit(PickPrefab fruit){
            var handKey=HandPlantKey(fruit);
            if(handKey!=null){
                if(!Inventory.main.container.HasRoomFor(fruit.pickTech) || !(bool)allowedFruit.Invoke(fruit,null) || removed.Contains(handKey))return false;
                handPlants[handKey]=fruit;
                if(ledger!=null){
                    if(Commit(handKey,Guid.NewGuid().ToString("N"),link.Profile))Hide(handKey);
                }else if(link.Visible && ticket==""){requested=handKey;ticket=Guid.NewGuid().ToString("N");}
                return false;
            }
            var plant=fruit.GetComponentInParent<FruitPlant>();
            if(!plant || !plant.fruitSpawnEnabled || fruit.destroyOnPicked || !ItemData.Fruit(fruit.pickTech.ToString()) || plant.fruits==null)return true;
            int i=Array.IndexOf(plant.fruits,fruit);if(i<0)return true;
            if(!Inventory.main || !Inventory.main.container.HasRoomFor(fruit.pickTech) || !(bool)allowedFruit.Invoke(fruit,null))return false;
            string key=CropKey(plant,fruit,i);fruitKeys[fruit]=key;
            Crop c;crops.TryGetValue(key,out c);
            if(c!=null && !c.ripe)return false;
            var pos=fruit.transform.position;
            string[] f={key,(c==null?0:c.revision).ToString(inv),fruit.pickTech.ToString(),plant.fruitSpawnInterval.ToString("R",inv),
                pos.x.ToString("R",inv),pos.y.ToString("R",inv),pos.z.ToString("R",inv),GardenGroup(plant)};
            if(ledger!=null)PickCrop(f,link.Profile,Player.main.transform.position);
            else if(link.Visible && cropLoaded && (cropAsk=="." || Time.realtimeSinceStartup>=cropRetry)){
                cropAsk=string.Join(",",f);cropRetry=Time.realtimeSinceStartup+4;
            }
            return false;
        }
        void PickCrop(string[] f,string recipient,Vector3 position){
            int version;float interval,x,y,z;
            if(f.Length!=8 || !CargoStore.Identifier(f[7]) || !CargoStore.Identifier(f[0]) || !CargoStore.Identifier(recipient) || !ItemData.Fruit(f[2]) ||
                !int.TryParse(f[1],out version) || !float.TryParse(f[3],NumberStyles.Float,inv,out interval) || !(interval>0 && interval<=86400) ||
                !float.TryParse(f[4],NumberStyles.Float,inv,out x)||!float.TryParse(f[5],NumberStyles.Float,inv,out y)||!float.TryParse(f[6],NumberStyles.Float,inv,out z) ||
                !((new Vector3(x,y,z)-position).sqrMagnitude<=36))return;
            Crop c;crops.TryGetValue(f[0],out c);
            if(c!=null && (!c.ripe || c.revision!=version) || c==null && version!=0)return;
            PickPrefab local=fruitKeys.FirstOrDefault(k=>k.Value==f[0]).Key;
            if(local){
                if(local.GetPickedState() || local.pickTech.ToString()!=f[2])return;
                interval=local.GetComponentInParent<FruitPlant>().fruitSpawnInterval;
            }
            string group=local?GardenGroup(local.GetComponentInParent<FruitPlant>()):f[7];
            double start=DayNightCycle.main.timePassed;
            foreach(var crop in crops.Values)if(!crop.ripe && crop.group==group)start=Math.Max(start,crop.due);
            var next=new Crop{revision=version+1,due=start+interval,group=group};
            string[] decision={f[0],next.revision.ToString(inv),f[2],recipient,next.due.ToString("R",inv),group};
            Directory.CreateDirectory(cropDir);
            CargoStore.Publish(Path.Combine(cropDir,f[0]+"."+next.revision+".fruit"),string.Join("|",decision));
            crops[f[0]]=next;cropBytes=null;cropAwards.Enqueue(decision);
            if(local)local.SetPickedUp();
            scanAt=0;
        }
        string GardenFrame(){
            if(ledger==null)return cropStream.Request+";"+(Time.realtimeSinceStartup<cropRetry?cropAsk:".");
            if(cropBytes==null)cropBytes=Encoding.ASCII.GetBytes("-"+string.Join("|",crops.Select(k=>k.Key+","+k.Value.revision+","+(k.Value.ripe?"1":"0")).ToArray()));
            return cropStream.Serve(cropAck,()=>cropBytes);
        }
        void GardenIn(string frame){
            if(ledger!=null){
                var fields=frame.Split(';');if(fields.Length!=2)return;
                cropAck=fields[0];if(fields[1]!=".")PickCrop(fields[1].Split(','),link.PeerProfile,new Vector3(link.Remote.X,link.Remote.Y,link.Remote.Z));
            }else cropStream.Receive(frame,data=>{
                string text=Encoding.ASCII.GetString(data);if(!text.StartsWith("-"))return;
                crops.Clear();
                foreach(var row in text.Substring(1).Split('|')){
                    var f=row.Split(',');int n;
                    if(f.Length!=3 || !CargoStore.Identifier(f[0]) || !int.TryParse(f[1],out n) || n<=0)continue;
                    crops[f[0]]=new Crop{revision=n,ripe=f[2]=="1"};
                    if(cropAsk.StartsWith(f[0]+",",StringComparison.Ordinal) && !cropAsk.StartsWith(f[0]+","+f[1]+",",StringComparison.Ordinal))cropAsk=".";
                }
                cropLoaded=true;scanAt=0;
            });
        }
    }
    public sealed partial class SharedStation
    {
        internal bool AwardFruit(string[] f){
            if(store==null)return false;
            var id=CargoStore.Id("fruit|"+f[0]+"|"+f[1]);if(store.Find(id)!=null)return true;
            bool ok=store.Move(id,f[2]+"!Fresh","-","N"+f[3],0);if(ok)scanAt=0;return ok;
        }
    }
    [HarmonyPatch(typeof(PickPrefab),"SetPickedState")]
    static class SharedFruitRegrowth{
        static bool Prefix(PickPrefab __instance,bool __0){return __0 || Harvest.Active==null || Harvest.Active.CanRegrow(__instance);}
    }
    [HarmonyPatch(typeof(PickPrefab),"OnHandClick")]
    static class SharedFruitPick{
        static bool Prefix(PickPrefab __instance){return Harvest.Active==null || Harvest.Active.ClickFruit(__instance);}
    }
}
