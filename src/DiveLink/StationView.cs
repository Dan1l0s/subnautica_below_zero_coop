using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace BelowZeroDive
{
    [Serializable] public class BoxView { public string id,raw,parent;public bool fabricator;public Vector3 pos;public Quaternion rot;public int tech,capacity; }
    [Serializable] public class ItemView { public string id,kind,owner;public int version; }
    [Serializable] public class FloorPlan
    {
        public string id; public Vector3 pos; public Quaternion rot;
        public int sx,sy,sz,ax,ay,az,ox,oy,oz;
        public int[] cells,faces;public byte[] links;public bool[] glass;
        public static FloorPlan Read(Base b,string id){
            Int3 s=b.GetSize();if(s.x<1||s.y<1||s.z<1||(long)s.x*s.y*s.z>4096||b.cells==null||b.faces==null)return null;
            int count=s.x*s.y*s.z;
            if(b.cells.Length<count || b.faces.Length<6*count || b.links==null || b.links.Length<count || b.isGlass==null || b.isGlass.Length<count)return null;
            return new FloorPlan{id=id,pos=b.transform.position,rot=b.transform.rotation,sx=s.x,sy=s.y,sz=s.z,
                ax=b.anchor.x,ay=b.anchor.y,az=b.anchor.z,ox=b.cellOffset.x,oy=b.cellOffset.y,oz=b.cellOffset.z,
                cells=b.cells.Take(count).Select(c=>(int)c).ToArray(),faces=b.faces.Take(6*count).Select(f=>(int)f).ToArray(),links=b.links.Take(count).ToArray(),glass=b.isGlass.Take(count).ToArray()};
        }
        public bool Valid(){
            long n=(long)sx*sy*sz;
            return sx>0&&sy>0&&sz>0&&sx<=4096&&sy<=4096&&sz<=4096&&n<=4096&&cells!=null&&cells.Length==n&&faces!=null&&faces.Length==6*n&&links!=null&&links.Length==n&&glass!=null&&glass.Length==n;
        }
    }
    [Serializable] public class StationView
    {
        public string world; public HabitatState[] utilities; public string[] removed; public BoxView[] boxes;public ItemView[] items;public FloorPlan[] bases;
        static void Pose(BinaryWriter w,Vector3 p,Quaternion q){w.Write(p.x);w.Write(p.y);w.Write(p.z);w.Write(q.x);w.Write(q.y);w.Write(q.z);w.Write(q.w);}
        static Vector3 Point(BinaryReader r){return new Vector3(Number(r),Number(r),Number(r));}
        static Quaternion Rotation(BinaryReader r){return new Quaternion(Number(r),Number(r),Number(r),Number(r));}
        static float Number(BinaryReader r){float v=r.ReadSingle();if(!(Math.Abs(v)<1000000))throw new InvalidDataException();return v;}
        static int Size(BinaryReader r,int max){int n=r.ReadInt32();if(n<0||n>max)throw new InvalidDataException();return n;}
        static string Token(BinaryReader r){string id=r.ReadString();if(!CargoStore.Identifier(id))throw new InvalidDataException();return id;}
        public byte[] Pack(){
            using(var output=new MemoryStream()){
                using(var z=new DeflateStream(output,CompressionMode.Compress,true))using(var w=new BinaryWriter(z)){
                    bool withUtilities=utilities!=null && utilities.Length>0;
                    bool extended=withUtilities || (removed!=null && removed.Length>0)||Array.Exists(boxes,b=>!string.IsNullOrEmpty(b.raw));
                    bool cellPower=withUtilities && Array.Exists(utilities,u=>u.unpowered!=null);
                    bool devices=cellPower || (withUtilities && Array.Exists(boxes,b=>b.fabricator));
                    w.Write(cellPower?5:devices?4:withUtilities?3:extended?2:1);w.Write(world);w.Write(boxes.Length);
                    foreach(var b in boxes){w.Write(b.id);Pose(w,b.pos,b.rot);w.Write(b.tech);w.Write(b.capacity);if(extended){w.Write(b.raw??"");w.Write(b.parent??"");}if(devices)w.Write(b.fabricator);}
                    if(extended){w.Write(removed==null?0:removed.Length);if(removed!=null)foreach(string rawId in removed)w.Write(rawId);}
                    w.Write(items.Length);
                    foreach(var i in items){w.Write(i.id);w.Write(i.kind);w.Write(i.owner);w.Write(i.version);}
                    w.Write(bases.Length);
                    foreach(var p in bases){
                        w.Write(p.id);Pose(w,p.pos,p.rot);
                        foreach(int i in new[]{p.sx,p.sy,p.sz,p.ax,p.ay,p.az,p.ox,p.oy,p.oz})w.Write(i);
                        foreach(int i in p.cells)w.Write((byte)i);foreach(int i in p.faces)w.Write((byte)i);
                        w.Write(p.links);foreach(bool g in p.glass)w.Write(g);
                    }
                    if(withUtilities){w.Write(utilities.Length);foreach(var u in utilities){
                        w.Write(u.id);w.Write(u.power);w.Write(u.capacity);w.Write(u.online);w.Write(u.status);
                        w.Write(u.water.Length);foreach(float level in u.water)w.Write(level);
                        if(cellPower){w.Write(u.unpowered==null?0:u.unpowered.Length);if(u.unpowered!=null)foreach(bool off in u.unpowered)w.Write(off);}
                    }}
                }return output.ToArray();
            }
        }
        public static StationView Unpack(byte[] bytes){
            using(var input=new MemoryStream(bytes))using(var z=new DeflateStream(input,CompressionMode.Decompress))using(var raw=new MemoryStream()){
                byte[] chunk=new byte[4096];int n;while((n=z.Read(chunk,0,chunk.Length))>0){if(raw.Length+n>4194304)throw new InvalidDataException();raw.Write(chunk,0,n);}
                raw.Position=0;using(var r=new BinaryReader(raw)){
                    int format=r.ReadInt32();if(format<1 || format>5)throw new InvalidDataException();var v=new StationView{world=Token(r)};
                    v.boxes=new BoxView[Size(r,4096)];
                    for(int j=0;j<v.boxes.Length;j++){
                        var b=new BoxView{id=Token(r),pos=Point(r),rot=Rotation(r),tech=r.ReadInt32(),capacity=Size(r,4096)};
                        if(format>=2){b.raw=r.ReadString();b.parent=r.ReadString();Guid uid;if(b.raw!="" && (!Guid.TryParse(b.raw,out uid)||CargoStore.Id(b.raw)!=b.id||!CargoStore.Identifier(b.parent)))throw new InvalidDataException();}
                        if(format>=4)b.fabricator=r.ReadBoolean();
                        if(b.tech!=0 && !Construction.Furniture((TechType)b.tech) && !Fleet.VehicleType((TechType)b.tech))throw new InvalidDataException();v.boxes[j]=b;
                    }
                    if(format>=2){v.removed=new string[Size(r,65536)];for(int j=0;j<v.removed.Length;j++){Guid uid;v.removed[j]=r.ReadString();if(!Guid.TryParse(v.removed[j],out uid))throw new InvalidDataException();}}
                    v.items=new ItemView[Size(r,65536)];for(int j=0;j<v.items.Length;j++){
                        var i=new ItemView{id=Token(r),kind=r.ReadString(),owner=r.ReadString(),version=r.ReadInt32()};
                        if(!CargoStore.Mineral(i.kind)||i.owner.Length!=33||!CargoStore.Identifier(i.owner.Substring(1))||i.version<1)throw new InvalidDataException();v.items[j]=i;
                    }
                    v.bases=new FloorPlan[Size(r,256)];
                    for(int j=0;j<v.bases.Length;j++){
                        var p=new FloorPlan{id=Token(r),pos=Point(r),rot=Rotation(r),sx=Size(r,4096),sy=Size(r,4096),sz=Size(r,4096),
                            ax=r.ReadInt32(),ay=r.ReadInt32(),az=r.ReadInt32(),ox=r.ReadInt32(),oy=r.ReadInt32(),oz=r.ReadInt32()};
                        long cells=(long)p.sx*p.sy*p.sz;if(cells<1||cells>4096)throw new InvalidDataException();
                        p.cells=Array.ConvertAll(r.ReadBytes((int)cells),b=>(int)b);p.faces=Array.ConvertAll(r.ReadBytes((int)cells*6),b=>(int)b);
                        p.links=r.ReadBytes((int)cells);p.glass=Array.ConvertAll(r.ReadBytes((int)cells),b=>b!=0);
                        if(!p.Valid())throw new InvalidDataException();v.bases[j]=p;
                    }
                    if(format>=3){
                        v.utilities=new HabitatState[Size(r,256)];for(int j=0;j<v.utilities.Length;j++){
                            var u=new HabitatState{id=Token(r),power=Number(r),capacity=Number(r),online=r.ReadBoolean(),status=r.ReadInt32(),water=new float[Size(r,4096)]};
                            if(!Enum.IsDefined(typeof(PowerSystem.Status),u.status))throw new InvalidDataException();
                            for(int k=0;k<u.water.Length;k++)u.water[k]=Number(r);
                            if(format>=5){u.unpowered=new bool[Size(r,4096)];for(int k=0;k<u.unpowered.Length;k++)u.unpowered[k]=r.ReadBoolean();}
                            v.utilities[j]=u;
                        }
                    }
                    if(raw.Position!=raw.Length)throw new InvalidDataException();return v;
                }
            }
        }

    }

    // Copy just renderers. Remote prefabs never register inventory, construction,
    // save identifiers or power components in the guest's native save.
    sealed class StationMirrors : IDisposable
    {
        readonly MonoBehaviour runner;
        readonly Dictionary<string,GameObject> objects=new Dictionary<string,GameObject>();
        readonly Dictionary<string,string> versions=new Dictionary<string,string>();
        readonly Dictionary<string,Coroutine> jobs=new Dictionary<string,Coroutine>();
        public StationMirrors(MonoBehaviour runner){this.runner=runner;}
        static bool Shown(Transform t,Transform root){
            while(t!=null && t!=root){if(!t.gameObject.activeSelf)return false;t=t.parent;}return true;
        }
        static GameObject CopyMeshes(GameObject source,Vector3 pos,Quaternion rot)
        {
            var display=new GameObject("Dive Link: "+source.name);
            try{
                foreach(var filter in source.GetComponentsInChildren<MeshFilter>(true)){
                    var renderer=filter.GetComponent<MeshRenderer>();
                    if(!renderer||!renderer.enabled||!filter.sharedMesh||!Shown(filter.transform,source.transform))continue;
                    var part=new GameObject(filter.name);
                    part.transform.SetParent(display.transform,false);
                    part.transform.localPosition=source.transform.InverseTransformPoint(filter.transform.position);
                    part.transform.localRotation=Quaternion.Inverse(source.transform.rotation)*filter.transform.rotation;
                    part.transform.localScale=filter.transform.lossyScale;
                    part.AddComponent<MeshFilter>().sharedMesh=filter.sharedMesh;
                    part.AddComponent<MeshRenderer>().sharedMaterials=renderer.sharedMaterials;
                }
                display.transform.SetPositionAndRotation(pos,rot);return display;
            }catch{UnityEngine.Object.Destroy(display);throw;}
        }
        IEnumerator Locker(BoxView box){
            var task=CraftData.GetPrefabForTechTypeAsync((TechType)box.tech,false);yield return task;
            var prefab=task.GetResult();if(prefab!=null)objects[box.id]=CopyMeshes(prefab,box.pos,box.rot);
        }
        IEnumerator Habitat(FloorPlan p){
            yield return Base.InitializeAsync();yield return BaseGhost.InitializeAsync();
            GameObject prefab=BaseGhost.GetBasePrefab();if(prefab==null||!p.Valid())yield break;
            var staging=new GameObject("Dive Link geometry staging");staging.SetActive(false);
            try{
                var template=UnityEngine.Object.Instantiate(prefab,staging.transform,false);
                Base b=template.GetComponent<Base>();b.isGhost=true;b.SetSize(new Int3(p.sx,p.sy,p.sz));
                for(int i=0;i<p.cells.Length;i++)b.cells[i]=(Base.CellType)p.cells[i];
                for(int i=0;i<p.faces.Length;i++)b.faces[i]=(Base.FaceType)p.faces[i];
                Array.Copy(p.links,b.links,p.links.Length);Array.Copy(p.glass,b.isGlass,p.glass.Length);
                b.anchor=new Int3(p.ax,p.ay,p.az);b.cellOffset=new Int3(p.ox,p.oy,p.oz);
                b.RebuildGeometry();objects[p.id]=CopyMeshes(template,p.pos,p.rot);
            }finally{UnityEngine.Object.Destroy(staging);}
        }
        void Schedule(string id,string revision,IEnumerator operation){
            string old;if(versions.TryGetValue(id,out old)&&old==revision)return;
            Remove(id);versions[id]=revision;jobs[id]=runner.StartCoroutine(operation);
        }
        public void Update(StationView v){
            if(v.boxes.Length==0 && v.bases.Length==0 && versions.Count==0)return;
            var keep=new HashSet<string>();
            var existing=new HashSet<string>();
            foreach(var storage in UnityEngine.Object.FindObjectsOfType<StorageContainer>()){
                var id=storage.GetComponentInParent<UniqueIdentifier>();
                if(id && !string.IsNullOrEmpty(id.Id))existing.Add(CargoStore.Id(id.Id));
            }
            foreach(var b in v.boxes){if(b.tech==0||!string.IsNullOrEmpty(b.raw)||existing.Contains(b.id))continue;keep.Add(b.id);Schedule(b.id,b.tech+"|"+b.pos.ToString("F4")+"|"+b.rot.ToString("F4"),Locker(b));}
            foreach(var p in v.bases){keep.Add(p.id);Schedule(p.id,CargoStore.Id(Convert.ToBase64String(new StationView{world=v.world,boxes=new BoxView[0],items=new ItemView[0],bases=new[]{p}}.Pack())),Habitat(p));}
            foreach(string k in new List<string>(versions.Keys))if(!keep.Contains(k))Remove(k);
        }
        void Remove(string key){
            Coroutine job;if(jobs.TryGetValue(key,out job)){runner.StopCoroutine(job);jobs.Remove(key);}
            GameObject o;if(objects.TryGetValue(key,out o)){UnityEngine.Object.Destroy(o);objects.Remove(key);}
            versions.Remove(key);
        }
        public void Dispose(){foreach(string k in new List<string>(versions.Keys))Remove(k);}
    }
}
