using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using HarmonyLib;
namespace BelowZeroDive
{
    // The host owns its native habitat. A guest edits the last received revision.
    public sealed partial class Construction : IDisposable
    {
        public static Construction Active;
        readonly bool host;readonly MonoBehaviour runner;readonly DiveLink link;readonly string folder;
        public string World;
        public bool Applying {get;private set;}
        bool closed,busy;
        readonly SnapshotStream wire=new SnapshotStream();
        readonly Dictionary<string,string> revisions=new Dictionary<string,string>();
        readonly Dictionary<string,Base> habitats=new Dictionary<string,Base>();
        readonly HashSet<string> loading=new HashSet<string>();
        string ack=",0",result=".",currentFile;
        byte[] sending={0};
        float next;
        public Construction(bool h,MonoBehaviour r,DiveLink l,string slot){host=h;runner=r;link=l;folder=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"build-v1");}
        static string Raw(Component c){var u=c.GetComponent<UniqueIdentifier>();return u?u.Id:"";}
        static string Key(Component c){return CargoStore.Id(Raw(c));}
        static string Stamp(string world,FloorPlan p){return CargoStore.Id(Convert.ToBase64String(new StationView{world=world,bases=new[]{p},boxes=new BoxView[0],items=new ItemView[0]}.Pack()));}
        static Base Find(string key){return UnityEngine.Object.FindObjectsOfType<Base>().FirstOrDefault(b=>!b.isGhost&&Key(b)==key);}
        public static void ApplyGrid(Base b,FloorPlan p){
            if(!p.Valid())throw new InvalidDataException("Некорректный план базы.");
            if(p.cells.Any(v=>!Enum.IsDefined(typeof(Base.CellType),(Base.CellType)v))||p.faces.Any(v=>!Enum.IsDefined(typeof(Base.FaceType),(Base.FaceType)v)))throw new InvalidDataException("Неизвестная деталь базы.");
            b.SetSize(new Int3(p.sx,p.sy,p.sz));
            for(int i=0;i<b.cells.Length;i++)b.cells[i]=(Base.CellType)p.cells[i];
            for(int i=0;i<b.faces.Length;i++)b.faces[i]=(Base.FaceType)p.faces[i];
            Array.Copy(p.links,b.links,b.links.Length);Array.Copy(p.glass,b.isGlass,b.isGlass.Length);
            b.cellOffset=new Int3(p.ox,p.oy,p.oz);b.anchor=new Int3(p.ax,p.ay,p.az);b.isPlaced=true;AccessTools.Method(typeof(Base),"StorePreviousFaces").Invoke(b,null);b.RebuildGeometry();
        }
        IEnumerator NativeBase(FloorPlan p,string uid,Action<Base> done){
            yield return Base.InitializeAsync();yield return BaseGhost.InitializeAsync();if(closed)yield break;
            UniqueIdentifier existing;Base b=null;
            if(UniqueIdentifier.TryGetIdentifier(uid,out existing)&&existing)b=existing.GetComponent<Base>();
            if(!b){
                var prefab=BaseGhost.GetBasePrefab();if(!prefab)yield break;
                var go=UnityEngine.Object.Instantiate(prefab,p.pos,p.rot);b=go.GetComponent<Base>();go.GetComponent<UniqueIdentifier>().Id=uid;
                if(LargeWorld.main)LargeWorldEntity.Register(go);
            }
            b.transform.SetPositionAndRotation(p.pos,p.rot);ApplyGrid(b,p);done(b);
        }
        IEnumerator Mirror(FloorPlan p,string stamp){
            try{
                Base b;
                if(habitats.TryGetValue(p.id,out b)&&b){b.transform.SetPositionAndRotation(p.pos,p.rot);ApplyGrid(b,p);}
                else yield return NativeBase(p,new Guid(CargoStore.Id(World+"habitat"+p.id)).ToString("D"),created=>habitats[p.id]=created);
                revisions[p.id]=stamp;ApplyUtilities();
            }finally{loading.Remove(p.id);}
        }
        StationView latest;
        public void ReceivePlans(StationView view){
            if(host||closed)return;World=view.world;latest=view;ApplyUtilities();
            foreach(var p in view.bases){
                string stamp=Stamp(World,p),old;
                if(revisions.TryGetValue(p.id,out old)&&old==stamp && habitats.ContainsKey(p.id)&&habitats[p.id])continue;
                if(loading.Add(p.id))runner.StartCoroutine(Mirror(p,stamp));
            }
        }
        string BaseKey(Base b){foreach(var kv in habitats)if(kv.Value==b)return kv.Key;return Key(b);}
        void Queue(string raw,string previous,StationView state){
            Guid parsed;if(!Guid.TryParse(raw,out parsed)||World==null)return;
            string dir=Path.Combine(folder,World,"out");Directory.CreateDirectory(dir);
            string name=DateTime.UtcNow.Ticks.ToString("D19")+"-"+Guid.NewGuid().ToString("N")+".edit";
            CargoStore.Publish(Path.Combine(dir,name),raw+"|"+previous+"|"+Convert.ToBase64String(state.Pack()));
        }

        public void Finished(Base b){
            if(Applying||World==null||!b)return;
            if(host){if(File.Exists(ParentPath(Raw(b))))RememberParent(b);return;}
            string key=BaseKey(b),prior;
            if(!revisions.TryGetValue(key,out prior))prior="-";
            var p=FloorPlan.Read(b,key);if(p==null)return;
            Queue(Raw(b),prior,new StationView{world=World,bases=new[]{p},boxes=new BoxView[0],items=new ItemView[0]});
            habitats[key]=b;revisions[key]=Stamp(World,p);
        }
        internal static bool Furniture(TechType type){
            return type==TechType.SmallLocker || type==TechType.Locker || TechData.GetBuildable(type);
        }
        internal void QueueVehicle(string raw, BoxView craft){
            Queue(raw,"vehicle",new StationView{world=World,bases=new FloorPlan[0],boxes=new[]{craft},items=new ItemView[0]});
        }
        public void Locker(Constructable c){
            if(Applying||World==null||!c.constructed||(c is ConstructableBase || !Furniture(c.techType)))return;
            var parent=c.GetComponentInParent<Base>();if(!parent)return;
            var box=new BoxView{id=Key(c),pos=c.transform.position,rot=c.transform.rotation,tech=(int)c.techType,capacity=64};
            var state=new StationView{world=World,bases=new FloorPlan[0],boxes=new[]{box},items=new ItemView[0]};
            if(host){RememberParent(parent);Fleet.ReplaceRecord(LockerPath(box.id),Raw(parent)+"|"+Raw(c)+"|"+Convert.ToBase64String(state.Pack()));return;}
            Queue(Raw(c),BaseKey(parent),state);
        }
        public void Tick(string world){
            if(world==null||closed)return;World=world;
            if(host){RecoverLockers();return;}
            if(currentFile!=null||Time.realtimeSinceStartup<next)return;
            next=Time.realtimeSinceStartup+1;
            MirrorLockers();
            string dir=Path.Combine(folder,world,"out");if(!Directory.Exists(dir))return;
            currentFile=Directory.GetFiles(dir,"*.edit").OrderBy(x=>x).FirstOrDefault();
            if(currentFile!=null)sending=System.Text.Encoding.ASCII.GetBytes(File.ReadAllText(currentFile));
        }
        public string Out(){return host?wire.Request+"~"+result:wire.Serve(ack,()=>sending);}
        public void In(string data){
            if(World==null)return;
            if(host){
                wire.Receive(data,bytes=>{if(bytes.Length>2&&!busy)runner.StartCoroutine(Handle(bytes));});return;
            }
            var f=data.Split('~');if(f.Length!=2)return;ack=f[0];
            if(currentFile==null||!f[1].StartsWith(CargoStore.Id(Convert.ToBase64String(sending))+",",StringComparison.Ordinal))return;
            if(f[1].EndsWith(",ok"))File.Delete(currentFile);
            else{File.Move(currentFile,currentFile+".conflict");ErrorMessage.AddMessage("Постройка пересеклась с изменением хоста. Проверьте базу.");revisions.Clear();if(latest!=null)ReceivePlans(latest);}
            currentFile=null;sending=new byte[]{0};
        }
        IEnumerator Handle(byte[] bytes){
            busy=true;string token=CargoStore.Id(Convert.ToBase64String(bytes));bool ok=false;
            try{
                string[] f=System.Text.Encoding.ASCII.GetString(bytes).Split('|');Guid raw;
                if(f.Length!=3||!Guid.TryParse(f[0],out raw))yield break;
                var state=StationView.Unpack(Convert.FromBase64String(f[2]));if(state.world!=World)yield break;
                if(state.bases.Length==1&&state.boxes.Length==0){
                    FloorPlan p=state.bases[0];Base b=Find(p.id);
                    if(b){
                        string old=Stamp(World,FloorPlan.Read(b,p.id));
                        if(old!=Stamp(World,p)){if(old!=f[1])yield break;ApplyGrid(b,p);}
                        ok=true;
                    }else if(f[1]=="-"&&CargoStore.Id(f[0])==p.id){
                        yield return NativeBase(p,f[0],created=>ok=true);
                    }
                }else if(state.boxes.Length==1&&state.bases.Length==0){
                    var box=state.boxes[0];
                    if(CargoStore.Id(f[0])!=box.id)yield break;
                    if(f[1]=="vehicle" && Fleet.Active!=null && Fleet.VehicleType((TechType)box.tech)){
                        yield return Fleet.Active.ReceiveBuild(f[0],box,accepted=>ok=accepted);
                        yield break;
                    }
                    if(!Furniture((TechType)box.tech))yield break;
                    var b=Find(f[1]);if(!b)yield break;
                    string path=LockerPath(box.id);
                    if(File.Exists(path) && IsRemoved(box.id))yield break;
                    yield return PlaceLocker(f[0],b,box,created=>{
                        RememberParent(b);
                        Fleet.ReplaceRecord(path,Raw(b)+"|"+f[0]+"|"+f[2]);
                        ok=true;
                    });
                }
            }finally{busy=false;result=token+(ok?",ok":",conflict");}
        }
        public void Dispose(){closed=true;}
    }
    [HarmonyPatch(typeof(BaseGhost),"Finish")]static class CompletedBase{
        static void Postfix(BaseGhost __instance){if(Construction.Active!=null)Construction.Active.Finished(__instance.TargetBase);}
    }
    [HarmonyPatch(typeof(Constructable),"SetState")]static class CompletedFurniture{
        static void Postfix(Constructable __instance,bool __0,bool __result){if(__0&&__result&&Construction.Active!=null)Construction.Active.Locker(__instance);}
    }
}
