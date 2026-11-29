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
        static string LegacyStamp(string world,FloorPlan p){return CargoStore.Id(Convert.ToBase64String(new StationView{world=world,bases=new[]{p},boxes=new BoxView[0],items=new ItemView[0]}.Pack()));}
        static string Stamp(string world,FloorPlan plan){
            // A revision describes the grid. Unity can normalize the same world rotation
            // differently when a host instantiates a guest's base.
            var p=new FloorPlan{id=plan.id,sx=plan.sx,sy=plan.sy,sz=plan.sz,ax=plan.ax,ay=plan.ay,az=plan.az,
                ox=plan.ox,oy=plan.oy,oz=plan.oz,cells=plan.cells,faces=plan.faces,links=plan.links,glass=plan.glass};
            return LegacyStamp(world,p);
        }
        readonly Dictionary<string,string> awaitingGrid=new Dictionary<string,string>();
        readonly Dictionary<string,float> acknowledged=new Dictionary<string,float>();
        readonly HashSet<string> deletedBases=new HashSet<string>();
        bool loadedDeletes;
        void LoadDeletes(){
            if(loadedDeletes || World==null)return;
            var dir=Path.Combine(folder,World,"removed-bases");
            if(Directory.Exists(dir))foreach(string file in Directory.GetFiles(dir,"*.removed"))deletedBases.Add(Path.GetFileNameWithoutExtension(file));
            loadedDeletes=true;
        }
        internal void Deleted(Base b){
            if(!b || b.isGhost || World==null)return;
            if(!host){
                string key=BaseKey(b),prior;
                if(!revisions.TryGetValue(key,out prior))return;
                Queue(Raw(b),prior,new StationView{world=World,bases=new FloorPlan[0],boxes=new BoxView[0],items=new ItemView[0],removed=new[]{key}});
                awaitingGrid[key]="removed";return;
            }
            var raw=Raw(b);Guid uid;if(!Guid.TryParse(raw,out uid))return;
            Fleet.ReplaceRecord(Path.Combine(folder,World,"removed-bases",raw+".removed"),raw);
            deletedBases.Add(raw);
        }
        void RemoveGuestBase(string raw){
            string key=CargoStore.Id(raw);Base known;
            if(habitats.TryGetValue(key,out known) && known)UnityEngine.Object.Destroy(known.gameObject);
            habitats.Remove(key);revisions.Remove(key);awaitingGrid.Remove(key);acknowledged.Remove(key);
            foreach(string uid in new[]{raw,new Guid(CargoStore.Id(World+"habitat"+key)).ToString("D")}){
                UniqueIdentifier obj;
                if(UniqueIdentifier.TryGetIdentifier(uid,out obj) && obj && obj.GetComponent<Base>())UnityEngine.Object.Destroy(obj.gameObject);
            }
        }
        static Base Find(string key){return UnityEngine.Object.FindObjectsOfType<Base>().FirstOrDefault(b=>!b.isGhost&&Key(b)==key);}
        public static void ApplyGrid(Base b,FloorPlan p){
            if(!p.Valid())throw new InvalidDataException("Некорректный план базы.");
            if(p.cells.Any(v=>!Enum.IsDefined(typeof(Base.CellType),(Base.CellType)v))||p.faces.Any(v=>!Enum.IsDefined(typeof(Base.FaceType),(Base.FaceType)v)))throw new InvalidDataException("Неизвестная деталь базы.");
            var size=new Int3(p.sx,p.sy,p.sz);
            var offset=new Int3(p.ox,p.oy,p.oz);
            if(b.GetSize()!=size || b.cellOffset!=offset){
                // SetSize drops the native cell references before RebuildGeometry can
                // remove their renderers, colliders and deconstruction targets.
                var generated=(Transform[])AccessTools.Field(typeof(Base),"cellObjects").GetValue(b);
                if(generated!=null)for(int i=0;i<generated.Length;i++){
                    var cell=generated[i];if(!cell)continue;
                    generated[i]=null;cell.gameObject.SetActive(false);
                    cell.SetParent(null,true);UnityEngine.Object.Destroy(cell.gameObject);
                }
            }
            b.SetSize(size);
            for(int i=0;i<p.cells.Length;i++)b.cells[i]=(Base.CellType)p.cells[i];
            for(int i=0;i<p.faces.Length;i++)b.faces[i]=(Base.FaceType)p.faces[i];
            Array.Copy(p.links,b.links,p.links.Length);Array.Copy(p.glass,b.isGlass,p.glass.Length);
            b.cellOffset=offset;b.anchor=new Int3(p.ax,p.ay,p.az);b.isPlaced=true;AccessTools.Method(typeof(Base),"StorePreviousFaces").Invoke(b,null);b.RebuildGeometry();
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
                else if((b=Find(p.id))){habitats[p.id]=b;ApplyGrid(b,p);}
                else yield return NativeBase(p,new Guid(CargoStore.Id(World+"habitat"+p.id)).ToString("D"),created=>habitats[p.id]=created);
                if(closed)yield break;
                if(latest!=null && latest.removed!=null && latest.removed.Any(raw=>CargoStore.Id(raw)==p.id)){
                    foreach(var raw in latest.removed.Where(raw=>CargoStore.Id(raw)==p.id))RemoveGuestBase(raw);
                    yield break;
                }
                revisions[p.id]=stamp;ApplyUtilities();
            }finally{loading.Remove(p.id);}
        }
        StationView latest;
        public void ReceivePlans(StationView view){
            if(host||closed)return;World=view.world;latest=view;ApplyUtilities();
            if(view.removed!=null)foreach(string raw in view.removed)RemoveGuestBase(raw);
            foreach(var p in view.bases){
                string stamp=Stamp(World,p),old;
                string expected;
                if(awaitingGrid.TryGetValue(p.id,out expected)){
                    if(stamp==expected){awaitingGrid.Remove(p.id);acknowledged.Remove(p.id);}
                    else continue;
                }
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

        internal void SectionRemoved(Base b){
            if(!b || b.isGhost || closed || host)return;
            string pending;
            if(awaitingGrid.TryGetValue(BaseKey(b),out pending) && pending=="removed")return;
            Finished(b);
        }
        public void Finished(Base b){
            if(Applying||World==null||!b)return;
            if(host){if(File.Exists(ParentPath(Raw(b))))RememberParent(b);return;}
            string key=BaseKey(b),prior;
            if(!revisions.TryGetValue(key,out prior))prior="-";
            var p=FloorPlan.Read(b,key);if(p==null)return;
            Queue(Raw(b),prior,new StationView{world=World,bases=new[]{p},boxes=new BoxView[0],items=new ItemView[0]});
            habitats[key]=b;awaitingGrid[key]=revisions[key]=Stamp(World,p);acknowledged.Remove(key);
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
            if(host){LoadDeletes();RecoverLockers();return;}
            foreach(var key in acknowledged.Where(pair=>Time.realtimeSinceStartup-pair.Value>5).Select(pair=>pair.Key).ToArray()){
                acknowledged.Remove(key);awaitingGrid.Remove(key);revisions.Remove(key);if(latest!=null)ReceivePlans(latest);
            }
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
            if(f[1].EndsWith(",ok")){
                var fields=File.ReadAllText(currentFile).Split('|');
                var edit=StationView.Unpack(Convert.FromBase64String(fields[2]));
                foreach(var plan in edit.bases){
                    string expected;
                    if(awaitingGrid.TryGetValue(plan.id,out expected) && expected==Stamp(World,plan))acknowledged[plan.id]=Time.realtimeSinceStartup;
                }
                File.Delete(currentFile);
            }
            else{File.Move(currentFile,currentFile+".conflict");ErrorMessage.AddMessage("Постройка пересеклась с изменением хоста. Проверьте базу.");awaitingGrid.Clear();acknowledged.Clear();revisions.Clear();if(latest!=null)ReceivePlans(latest);}
            currentFile=null;sending=new byte[]{0};
        }
        IEnumerator Handle(byte[] bytes){
            busy=true;string token=CargoStore.Id(Convert.ToBase64String(bytes));bool ok=false;
            try{
                string[] f=System.Text.Encoding.ASCII.GetString(bytes).Split('|');Guid raw;
                if(f.Length!=3||!Guid.TryParse(f[0],out raw))yield break;
                StationView state;
                try{state=StationView.Unpack(Convert.FromBase64String(f[2]));}
                catch(InvalidDataException e){Debug.LogWarning("Dive Link rejected invalid build plan: "+e.Message);yield break;}
                if(state.world!=World)yield break;
                if(state.removed!=null && state.removed.Length==1 && state.bases.Length==0 && state.boxes.Length==0){
                    string key=state.removed[0];
                    Base b=Find(key);
                    if(!b){ok=deletedBases.Any(rawId=>CargoStore.Id(rawId)==key);yield break;}
                    if(Stamp(World,FloorPlan.Read(b,key))!=f[1] || b.GetComponentsInChildren<Constructable>().Any(c=>c.constructed && !(c is ConstructableBase)))yield break;
                    AccessTools.Method(typeof(Base),"OnPreDestroy").Invoke(b,null);UnityEngine.Object.Destroy(b.gameObject);ok=true;
                }else if(state.bases.Length==1&&state.boxes.Length==0){
                    FloorPlan p=state.bases[0];Base b=Find(p.id);
                    if(f[1].StartsWith("cell:",StringComparison.Ordinal)){
                        var edit=f[1].Split(':');int index;
                        if(!b || (edit.Length!=4 && (edit.Length!=5 || !CargoStore.Identifier(edit[4]))) || Stamp(World,p)!=edit[1] ||
                            !int.TryParse(edit[2],out index) || !CanSwitchCell(b,index) || !SameLightingCell(b,p,index) || (edit[3]!="0" && edit[3]!="1"))yield break;
                        b.SetPowered(b.GetCellPointFromIndex(index),edit[3]=="1");ok=true;yield break;
                    }
                    if(b){
                        var before=FloorPlan.Read(b,p.id);string old=Stamp(World,before);
                        if(old!=Stamp(World,p)){if(old!=f[1] && LegacyStamp(World,before)!=f[1])yield break;ApplyGrid(b,p);}
                        ok=true;
                    }else if(!deletedBases.Contains(f[0]) && f[1]=="-"&&CargoStore.Id(f[0])==p.id){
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
    // The game starts this loader on a global coroutine host. Dismantling a section
    // can destroy its proxy and release the asset while the loader is yielding.
    [HarmonyPatch(typeof(WaterClipProxy),"LoadAsync")]
    static class SectionWaterClipLifetime{
        static void Postfix(WaterClipProxy __instance,ref IEnumerator __result){
            if(Construction.Active!=null)__result=WhileAlive(__instance,__result);
        }
        static IEnumerator WhileAlive(WaterClipProxy owner,IEnumerator loader){
            try{while(owner && loader.MoveNext())yield return loader.Current;}
            finally{var disposable=loader as IDisposable;if(disposable!=null)disposable.Dispose();}
        }
    }
    [HarmonyPatch(typeof(Base),"OnPreDestroy")]static class RemovedBase{
        static void Prefix(Base __instance){if(Construction.Active!=null)Construction.Active.Deleted(__instance);}
    }
    [HarmonyPatch(typeof(BaseDeconstructable),"Deconstruct")]static class SectionDeconstruction{
        static void Prefix(BaseDeconstructable __instance,out Base __state){__state=__instance.GetComponentInParent<Base>();}
        static void Postfix(Base __state){if(Construction.Active!=null)Construction.Active.SectionRemoved(__state);}
    }
    [HarmonyPatch(typeof(BaseGhost),"Finish")]static class CompletedBase{
        static void Postfix(BaseGhost __instance){if(Construction.Active!=null)Construction.Active.Finished(__instance.TargetBase);}
    }
    [HarmonyPatch(typeof(Constructable),"SetState")]static class CompletedFurniture{
        static void Postfix(Constructable __instance,bool __0,bool __result){if(__0&&__result&&Construction.Active!=null)Construction.Active.Locker(__instance);}
    }
}
