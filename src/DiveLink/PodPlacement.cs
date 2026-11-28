using System;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace BelowZeroDive
{
    internal sealed partial class Expedition
    {
        LifepodDrop pod;
        float podSearch;
        string lastPlacement=".";
        LifepodDrop LocalPod(){
            if(!pod && Time.realtimeSinceStartup>=podSearch){
                podSearch=Time.realtimeSinceStartup+1;
                pod=UnityEngine.Object.FindObjectOfType<LifepodDrop>();
            }
            return pod;
        }
        string PodFrame(){
            if(!host)return ".";
            var current=LocalPod();if(!current || !current.dropComplete)return lastPlacement;
            var p=current.transform.position;var q=current.transform.rotation;
            lastPlacement=string.Join(",",new[]{p.x,p.y,p.z,q.x,q.y,q.z,q.w}.Select(v=>v.ToString("R",culture)).ToArray());
            return lastPlacement;
        }
        void ReadPod(string frame){
            if(host || frame=="." || !Player.main || Player.main.cinematicModeActive)return;
            var current=LocalPod();if(!current || !current.dropComplete)return;
            var f=frame.Split(',');if(f.Length!=7)return;
            var n=new float[7];
            for(int i=0;i<n.Length;i++)if(!float.TryParse(f[i],NumberStyles.Float,culture,out n[i]) || !(Math.Abs(n[i])<10000))return;
            var p=new Vector3(n[0],n[1],n[2]);var q=new Quaternion(n[3],n[4],n[5],n[6]);
            var tr=current.transform;
            if(Mathf.Abs(Quaternion.Dot(q,q)-1)>.005f || ((tr.position-p).sqrMagnitude<.000001f && Quaternion.Angle(tr.rotation,q)<.05f))return;
            var player=Player.main;
            bool inside=player.currentInterior==(IInteriorSpace)current;
            var offset=tr.InverseTransformPoint(player.transform.position);
            var facing=Quaternion.Inverse(tr.rotation)*player.transform.rotation;
            tr.SetPositionAndRotation(p,q);
            if(inside)player.SetPosition(tr.TransformPoint(offset),q*facing);
            Physics.SyncTransforms();
        }
    }
}
