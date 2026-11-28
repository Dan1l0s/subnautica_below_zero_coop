using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class SharedStation
    {
        readonly Dictionary<string,LooseCargo> loose=new Dictionary<string,LooseCargo>();
        readonly HashSet<string> loadingLoose=new HashSet<string>();
        bool disposed;
        static readonly System.Reflection.MethodInfo canDrop=AccessTools.Method(typeof(Inventory),"CanDropItemHere");
        static string DropAt(Vector3 p){
            var b=new byte[16];
            Buffer.BlockCopy(new[]{Mathf.RoundToInt(p.x*10),Mathf.RoundToInt(p.y*10),Mathf.RoundToInt(p.z*10),0},0,b,0,16);
            return "D"+new Guid(b).ToString("N");
        }
        static Vector3 DropPosition(string owner){
            var b=new Guid(owner.Substring(1)).ToByteArray();
            return new Vector3(BitConverter.ToInt32(b,0),BitConverter.ToInt32(b,4),BitConverter.ToInt32(b,8))*.1f;
        }
        internal bool Drop(Pickupable item,bool notify,bool center,ref bool result){
            if(view==null || !item || !Player.main || !Inventory.main.container.Contains(item))return true;
            string type=item.GetTechType().ToString();
            if(!CargoStore.Plain(type) && !ItemData.Battery(type) && !ItemData.Tank(type) && !ItemData.Tool(type))return true;
            if(!(bool)canDrop.Invoke(Inventory.main,new object[]{item,notify}) || fault)return false;
            string id=Identity(item);
            if(id==null || Imported(item))return false;
            var state=EquipmentState.Capture(item);if(!ItemData.Valid(state))return true;
            var camera=MainCameraControl.main.transform;
            var p=center?Player.main.playerController.GetPlayerCenterPosition():camera.position+camera.forward;
            var bytes=new Guid(id).ToByteArray();
            p+=new Vector3((bytes[0]/255f-.5f)*.5f,0,(bytes[1]/255f-.5f)*.5f);
            var owner=DropAt(p);
            try{
                if(store!=null){
                    if(!store.Move(id,state,"-",owner,0))return false;
                }else{
                    var offer=escrow.Reserve(id,view.world,owner,state);
                    if(command=="." && link.Visible)SendOffer(offer,owner);
                }
                Clean(Inventory.main.container,false,"",0);
                scanAt=0;result=true;
            }catch(Exception e){Fail(e);}
            return false;
        }
        bool GroundCommand(string diver,string[] f,int version,Vector3 pos){
            string location=f[2];if(!CargoStore.DropOwner(location))return false;
            var point=DropPosition(location);if(point.sqrMagnitude>100000000)return true;
            var item=store.Find(f[3]);bool ok=false;
            if(f[5].StartsWith("offer:",StringComparison.Ordinal)){
                string kind=f[5].Substring(6);
                ok=item!=null || store.Move(f[3],kind,"-",location,0);
            }else if(f[5]=="take" && item!=null && (point-pos).sqrMagnitude<=36){
                ok=(item.Owner=="N"+diver && item.Version==version+1) || store.Move(item.Id,item.Kind,location,"N"+diver,version);
            }
            if(ok){response=f[0]+",ok";scanAt=0;}
            return true;
        }
        internal void PickLoose(LooseCargo cargo){
            if(view==null || !Player.main.IsAlive() || !cargo || !cargo.gameObject.activeInHierarchy ||
                !Inventory.main.container.HasRoomFor(cargo.kind) || command!="." || (!link.Visible && store==null))return;
            Request(cargo.state.owner,cargo.state.id,cargo.state.version,"take");
        }
        void UpdateLoose(){
            if(view==null || !Player.main)return;
            var near=new HashSet<string>();
            foreach(var entry in view.items){
                if(!CargoStore.DropOwner(entry.owner))continue;
                var p=DropPosition(entry.owner);
                if((p-Player.main.transform.position).sqrMagnitude>6400)continue;
                near.Add(entry.id);
                if(!loose.ContainsKey(entry.id) && loadingLoose.Add(entry.id))driver.StartCoroutine(ShowLoose(entry,p));
            }
            foreach(string id in loose.Keys.Where(k=>!near.Contains(k)).ToArray()){
                if(loose[id])UnityEngine.Object.Destroy(loose[id].gameObject);loose.Remove(id);
            }
        }
        IEnumerator ShowLoose(ItemView entry,Vector3 point){
            try{
                TechType tech;if(!Enum.TryParse(ItemData.Type(entry.kind),out tech))yield break;
                var task=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return task;
                if(disposed || view==null || !view.items.Any(e=>e.id==entry.id && e.owner==entry.owner) || !task.GetResult())yield break;
                var prefab=task.GetResult();var root=new GameObject("Dive Link "+tech);
                root.transform.position=point;
                var cargo=root.AddComponent<LooseCargo>();cargo.state=entry;cargo.kind=tech;
                cargo.CreateModel(prefab);
                root.AddComponent<SphereCollider>().radius=.19f;
                loose.Add(entry.id,cargo);
            }finally{loadingLoose.Remove(entry.id);}
        }
        void ClearLoose(){
            disposed=true;
            foreach(var cargo in loose.Values)if(cargo)UnityEngine.Object.Destroy(cargo.gameObject);
            loose.Clear();
        }
    }
    public sealed class LooseCargo:HandTarget,IHandTarget
    {
        internal ItemView state;
        internal TechType kind;
        readonly List<Mesh> baked=new List<Mesh>();
        void AddMesh(GameObject prefab,Renderer source,Mesh mesh){
            var part=new GameObject(source.name);part.transform.SetParent(transform,false);
            part.transform.localPosition=Quaternion.Inverse(prefab.transform.rotation)*(source.transform.position-prefab.transform.position);
            part.transform.localRotation=Quaternion.Inverse(prefab.transform.rotation)*source.transform.rotation;
            part.transform.localScale=source.transform.lossyScale;
            part.AddComponent<MeshFilter>().sharedMesh=mesh;
            part.AddComponent<MeshRenderer>().sharedMaterials=source.sharedMaterials;
        }
        internal void CreateModel(GameObject prefab){
            var lowerDetails=new HashSet<Renderer>();
            foreach(var group in prefab.GetComponentsInChildren<LODGroup>(true)){
                var lod=group.GetLODs();
                for(int i=1;i<lod.Length;i++)foreach(var renderer in lod[i].renderers)lowerDetails.Add(renderer);
                if(lod.Length!=0)foreach(var renderer in lod[0].renderers)lowerDetails.Remove(renderer);
            }
            foreach(var source in prefab.GetComponentsInChildren<MeshFilter>(true)){
                var render=source.GetComponent<MeshRenderer>();
                if(render && render.enabled && source.sharedMesh && !lowerDetails.Contains(render))AddMesh(prefab,render,source.sharedMesh);
            }
            if(transform.childCount!=0)return;
            foreach(var skin in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)){
                if(!skin || !skin.sharedMesh || lowerDetails.Contains(skin))continue;
                var mesh=new Mesh();skin.BakeMesh(mesh);baked.Add(mesh);AddMesh(prefab,skin,mesh);
            }
        }
        void OnDestroy(){foreach(var mesh in baked)if(mesh)Destroy(mesh);}
        public void OnHandHover(GUIHand hand){
            HandReticle.main.SetTextRaw(HandReticle.TextType.Hand,Language.main.Get(kind)+" (E)");
            HandReticle.main.SetIcon(HandReticle.IconType.Hand,1);
            if(Input.GetKeyDown(KeyCode.E))OnHandClick(hand);
        }
        public void OnHandClick(GUIHand hand){if(SharedStation.Active!=null)SharedStation.Active.PickLoose(this);}
    }
    [HarmonyPatch(typeof(Inventory),"InternalDropItem")]
    static class SharedInventoryDrop
    {
        static bool Prefix(Pickupable __0,bool __1,bool __2,ref bool __result){
            return SharedStation.Active==null || SharedStation.Active.Drop(__0,__1,__2,ref __result);
        }
    }
}
