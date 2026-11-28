using System;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace BelowZeroDive {
    // The game stores the worm as an optimized, non-humanoid avatar. Its skin
    // exposes no bones. Play the native clip on a visual copy without damage triggers.
    sealed class WormView {
        readonly DiveLink link;
        readonly System.Collections.Generic.List<AnimatorClipInfo> info=new System.Collections.Generic.List<AnimatorClipInfo>();
        Animator original,observer;
        GameObject holder;
        AnimationClip[] clips;
        SkinnedMeshRenderer[] skins,draws;
        PlayableGraph graph;
        AnimationPlayableOutput output;
        AnimationClipPlayable track;
        int activeClip=-1;
        float lastPose;
        static readonly CultureInfo culture=CultureInfo.InvariantCulture;
        internal WormView(DiveLink link){this.link=link;}
        bool Ready(){
            var manager=IceWormPhantomManager.main;
            if(!manager || !manager.IceWormAnimator || !manager.IceWormAnimator.runtimeAnimatorController)return false;
            if(original!=manager.IceWormAnimator){
                Clear();original=manager.IceWormAnimator;
                skins=original.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                clips=original.runtimeAnimatorController.animationClips.Distinct().OrderBy(c=>c.name,StringComparer.Ordinal).ToArray();
            }
            return skins.Length>0 && skins.Length<=32;
        }
        internal string Send(){
            var manager=IceWormPhantomManager.main;
            if(!link.Visible || !manager || !manager.IsPlayingAnimation || !Ready())return ".";
            var t=original.transform;var p=t.position;var peer=link.Remote;
            if((p-new Vector3(peer.X,peer.Y,peer.Z)).sqrMagnitude>125*125)return ".";
            original.GetCurrentAnimatorClipInfo(0,info);
            if(info.Count==0)return ".";
            var selected=info[0];for(int i=1;i<info.Count;i++)if(info[i].weight>selected.weight)selected=info[i];
            int index=Array.IndexOf(clips,selected.clip);if(index<0)return ".";
            int mask=0;for(int i=0;i<skins.Length;i++)if(skins[i].enabled && skins[i].gameObject.activeInHierarchy)mask|=1<<i;
            if(mask==0)return ".";
            float progress=original.GetCurrentAnimatorStateInfo(0).normalizedTime;
            var q=t.rotation;
            return string.Format(culture,"{0}:{1}:{2:R}:{3:R}:{4:R}:{5:R}:{6:R}:{7:R}:{8:R}:{9:R}",index,mask,
                selected.clip.isLooping?Mathf.Repeat(progress,1):Mathf.Clamp01(progress),p.x,p.y,p.z,q.x,q.y,q.z,q.w);
        }
        void Create(){
            holder=new GameObject("Dive Link - Ice Worm");holder.SetActive(false);
            var clone=UnityEngine.Object.Instantiate(original.gameObject,holder.transform,false);
            foreach(var script in clone.GetComponentsInChildren<MonoBehaviour>(true))UnityEngine.Object.DestroyImmediate(script);
            foreach(var hit in clone.GetComponentsInChildren<Collider>(true))hit.enabled=false;
            foreach(var rb in clone.GetComponentsInChildren<Rigidbody>(true)){rb.isKinematic=true;rb.detectCollisions=false;}
            foreach(var renderer in clone.GetComponentsInChildren<Renderer>(true))renderer.enabled=false;
            observer=clone.GetComponent<Animator>();observer.runtimeAnimatorController=null;observer.fireEvents=false;
            observer.applyRootMotion=false;observer.cullingMode=AnimatorCullingMode.AlwaysAnimate;
            clone.transform.localPosition=Vector3.zero;clone.transform.localRotation=Quaternion.identity;clone.transform.localScale=original.transform.lossyScale;
            draws=clone.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach(var r in draws){for(var t=r.transform;t!=holder.transform;t=t.parent)t.gameObject.SetActive(true);r.updateWhenOffscreen=true;}
            graph=PlayableGraph.Create("Dive Link worm observer");graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            output=AnimationPlayableOutput.Create(graph,"Visible attack",observer);
        }
        internal void Receive(string value){
            if(value=="." || !Player.main || !Ready() || IceWormPhantomManager.main.IsPlayingAnimation){Hide();return;}
            var f=value.Split(':');int index,mask;
            if(f.Length!=10 || !int.TryParse(f[0],out index) || index<0 || index>=clips.Length || !int.TryParse(f[1],out mask))return;
            var n=new float[8];
            for(int i=0;i<n.Length;i++)if(!float.TryParse(f[i+2],NumberStyles.Float,culture,out n[i]) || !(Mathf.Abs(n[i])<100000))return;
            var p=new Vector3(n[1],n[2],n[3]);var q=new Quaternion(n[4],n[5],n[6],n[7]);
            if(n[0]<0 || n[0]>1 || Mathf.Abs(Quaternion.Dot(q,q)-1)>.05f || (p-Player.main.transform.position).sqrMagnitude>130*130){Hide();return;}
            if(!holder)Create();
            if(activeClip!=index){
                if(track.IsValid())graph.DestroyPlayable(track);
                track=AnimationClipPlayable.Create(graph,clips[index]);output.SetSourcePlayable(track);
                track.SetSpeed(0);activeClip=index;
            }
            holder.transform.SetPositionAndRotation(p,Quaternion.Normalize(q));
            for(int i=0;i<draws.Length;i++)draws[i].enabled=(mask & (1<<i))!=0;
            if(!holder.activeSelf)holder.SetActive(true);
            track.SetTime(n[0]*clips[index].length);graph.Evaluate(0);lastPose=Time.realtimeSinceStartup;
        }
        internal void Tick(){
            if(holder && holder.activeSelf && (!link.Visible || Time.realtimeSinceStartup-lastPose>1 ||
                !original || !IceWormPhantomManager.main || IceWormPhantomManager.main.IsPlayingAnimation))Hide();
        }
        void Hide(){if(holder && holder.activeSelf)holder.SetActive(false);}
        internal void Clear(){
            if(graph.IsValid())graph.Destroy();
            if(holder)UnityEngine.Object.Destroy(holder);
            holder=null;original=null;activeClip=-1;
        }
    }
}
