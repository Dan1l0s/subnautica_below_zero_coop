using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace BelowZeroDive
{
    // Render a peer without registering a second local Player, inventory, AI target or collider.
    internal sealed class DiverBody : IDisposable
    {
        GameObject root;
        Transform[] rig, mirror;
        Quaternion[] targets;
        byte[] packed;
        Player rigPlayer;
        SkinnedMeshRenderer[] clothes, remoteClothes;
        int appearance=-1;
        readonly Dictionary<Transform,Transform> bones=new Dictionary<Transform,Transform>();
        Player source;
        Vector3 position;
        Quaternion rotation;
        bool received;
        float last;
        static readonly CultureInfo numbers=CultureInfo.InvariantCulture;
        void FindRig(Player player){
            if(rigPlayer==player && rig!=null)return;
            var skin=player.playerAnimator.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .FirstOrDefault(r=>r.name=="female_base_body_geo");
            if(!skin)return;
            rigPlayer=player;
            clothes=player.playerAnimator.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r=>r.sharedMesh && r.name.StartsWith("female_",StringComparison.Ordinal))
                .OrderBy(r=>r.name,StringComparer.Ordinal).Take(30).ToArray();
            rig=skin.bones.Where(b=>b).Distinct().Take(96).ToArray();
            packed=new byte[rig.Length*4];
        }
        static byte Encode(float value){return (byte)Mathf.Clamp(Mathf.RoundToInt(value*127)+127,0,254);}
        static float Decode(byte b){return (b-127)/127f;}
        internal string Pose(Position peer){
            var p=Player.main;if(!p || !p.playerAnimator)return ".";
            if((p.transform.position-new Vector3(peer.X,peer.Y,peer.Z)).sqrMagnitude>180*180)return ".";
            FindRig(p);if(rig==null)return ".";
            int worn=0;
            for(int i=0;i<clothes.Length;i++)if(clothes[i].enabled && clothes[i].gameObject.activeInHierarchy)worn|=1<<i;
            for(int i=0;i<rig.Length;i++){
                var q=rig[i].localRotation;int n=i*4;
                packed[n]=Encode(q.x);packed[n+1]=Encode(q.y);packed[n+2]=Encode(q.z);packed[n+3]=Encode(q.w);
            }
            return Mathf.RoundToInt(p.transform.eulerAngles.y).ToString(numbers)+","+worn.ToString(numbers)+","+Convert.ToBase64String(packed);
        }
        Transform Bone(Transform from){
            if(!from||from==source.transform)return root.transform;
            Transform result;if(bones.TryGetValue(from,out result))return result;
            if(!from.IsChildOf(source.transform))return root.transform;
            result=new GameObject(from.name).transform;
            result.SetParent(Bone(from.parent),false);
            result.localPosition=from.localPosition;result.localRotation=from.localRotation;result.localScale=from.localScale;
            bones[from]=result;return result;
        }
        void Build(){
            source=Player.main;
            root=new GameObject("Dive Link - напарник");root.SetActive(false);
            remoteClothes=new SkinnedMeshRenderer[clothes.Length];
            for(int i=0;i<clothes.Length;i++){
                var skin=clothes[i];
                var draw=Bone(skin.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
                remoteClothes[i]=draw;draw.enabled=false;
                draw.sharedMesh=skin.sharedMesh;draw.sharedMaterials=skin.sharedMaterials;
                draw.bones=skin.bones.Select(Bone).ToArray();draw.rootBone=Bone(skin.rootBone);
                draw.localBounds=skin.localBounds;draw.updateWhenOffscreen=true;
                for(int shape=0;shape<skin.sharedMesh.blendShapeCount;shape++)draw.SetBlendShapeWeight(shape,skin.GetBlendShapeWeight(shape));
            }
            mirror=rig.Select(Bone).ToArray();targets=new Quaternion[mirror.Length];
        }
        internal void Read(string value,Position point){
            if(value=="dead"){Hide();return;}
            int yaw,worn;var f=value.Split(',');
            if(f.Length!=3 || !int.TryParse(f[0],out yaw) || !int.TryParse(f[1],out worn) || worn<0 || !Player.main || !Player.main.playerAnimator)return;
            position=new Vector3(point.X,point.Y,point.Z);rotation=Quaternion.Euler(0,yaw,0);
            float distance=(Player.main.transform.position-position).sqrMagnitude;
            if(Player.main.cinematicModeActive || distance>180*180 || distance<.5f){Hide();return;}
            FindRig(Player.main);if(rig==null || f[2].Length!=((packed.Length+2)/3)*4)return;
            byte[] pose;
            try{pose=Convert.FromBase64String(f[2]);}catch(FormatException){return;}
            if(pose.Length!=packed.Length)return;
            if(!root)Build();
            if(worn!=appearance){
                for(int i=0;i<remoteClothes.Length;i++)remoteClothes[i].enabled=(worn & (1<<i))!=0;
                appearance=worn;
            }
            for(int i=0;i<targets.Length;i++){
                int n=i*4;
                targets[i]=Quaternion.Normalize(new Quaternion(Decode(pose[n]),Decode(pose[n+1]),Decode(pose[n+2]),Decode(pose[n+3])));
                if(!received)mirror[i].localRotation=targets[i];
            }
            if(!received || (root.transform.position-position).sqrMagnitude>225)root.transform.SetPositionAndRotation(position,rotation);
            if(!root.activeSelf)root.SetActive(true);

            received=true;last=Time.realtimeSinceStartup;
        }
        void Hide(){received=false;if(root&&root.activeSelf)root.SetActive(false);}
        internal void Tick(){
            if(!received)return;
            if(!root||Time.realtimeSinceStartup-last>2){Hide();return;}
            float weight=1-Mathf.Exp(-Time.unscaledDeltaTime*18);
            for(int i=0;i<mirror.Length;i++)mirror[i].localRotation=Quaternion.Slerp(mirror[i].localRotation,targets[i],weight);
            root.transform.SetPositionAndRotation(Vector3.Lerp(root.transform.position,position,weight),Quaternion.Slerp(root.transform.rotation,rotation,weight));
        }
        public void Dispose(){if(root)UnityEngine.Object.Destroy(root);bones.Clear();}
    }
}
