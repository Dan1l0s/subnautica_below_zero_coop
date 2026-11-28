using System;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
using HarmonyLib;
using BelowZeroDive;

public partial class PairQA {
    Transform portraitPeer;
    SkinnedMeshRenderer portraitTorso;
    bool aimAtPartner;
    void LateUpdate(){
        if(aimAtPartner && portraitTorso && Camera.main && MainCameraControl.main){
            MainCameraControl.main.LookAt(Player.main.transform.position+portraitTorso.bounds.center-Camera.main.transform.position);
        }
    }
    int framed,totalPortrait;
    void FramePartner(Camera cam){
        if(!aimAtPartner || cam!=Camera.main || !portraitPeer)return;
        var remote=portraitPeer.position;
        var focus=portraitTorso?portraitTorso.bounds.center:remote;
        var to=focus-cam.transform.position;
        if(to.sqrMagnitude<1)return;
        cam.transform.rotation=Quaternion.LookRotation(to.normalized,Vector3.up);
        var viewport=cam.WorldToViewportPoint(focus);
        totalPortrait++;
        if(viewport.z>0 && viewport.x>.1f && viewport.x<.9f && viewport.y>.1f && viewport.y<.9f)framed++;
    }
    IEnumerator PartnerFilm(){
        while(!Has("host-ready") || !Has("guest-ready"))yield return null;
        site=new Vector3(43,-8,-75);
        var side=role=="host"?-1f:1f;
        ReturnToWater(site+Vector3.right*2*side);
        SeaTruckMotor cab=null;
        if(role=="host")yield return CreateTrain(t=>cab=t);
        while(!cab){cab=FindObjectsOfType<SeaTruckMotor>().FirstOrDefault(m=>m.truckSegment && m.truckSegment.isMainCab);yield return null;}
        var deadline=Time.realtimeSinceStartup+35;
        while(!portraitPeer && Time.realtimeSinceStartup<deadline){
            var body=GameObject.Find("Dive Link - напарник");
            if(body)portraitPeer=body.transform;
            yield return null;
        }
        if(!portraitPeer)throw new Exception("Real partner model missing");
        portraitTorso=portraitPeer.GetComponentsInChildren<SkinnedMeshRenderer>().First(r=>r.name=="female_base_body_geo");
        var views=portraitPeer.GetComponentsInChildren<SkinnedMeshRenderer>().Where(r=>r.enabled && r.sharedMesh).Select(r=>r.name+" "+r.bounds).ToArray();
        File.WriteAllLines(Path.Combine(signals,role+"-partner-meshes.txt"),views);
        if(views.Length==0)throw new Exception("Partner model has no visible meshes");
        var input=new Harmony("local.divelink.film");
        var move=AccessTools.Method(typeof(PlayerMotor),"Update");
        input.Patch(move,postfix:new HarmonyMethod(typeof(PairQA),"Swim"));
        Camera.onPreCull+=FramePartner;
        try{
            aimAtPartner=true;
            Signal(role+"-portrait-ready");
            while(!Has("host-portrait-ready")||!Has("guest-portrait-ready"))yield return null;
            Signal(role+"-portrait-water");
            float start=Time.realtimeSinceStartup;
            while(Time.realtimeSinceStartup-start<32){
                var pos=Player.main.transform.position;
                var t=Time.realtimeSinceStartup-start;
                var target=site+new Vector3(1.65f*side,-.5f*Mathf.Sin(t*.22f),4*Mathf.Sin(t*.16f+side*.32f));
                var dir=target-pos;
                swimming=dir.magnitude>.4f;
                MainCameraControl.main.LookAt(portraitPeer.position);
                swimInput=Player.main.transform.InverseTransformDirection(dir.normalized)*.42f;
                yield return null;
            }
            swimming=false;
            Signal(role+"-portrait-water-end");
            while(!Has("host-portrait-water-end") || !Has("guest-portrait-water-end"))yield return null;
            var resourcePoint=site+Vector3.forward*.8f+Vector3.down*.25f;
            var resource=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return resource;
            var quartz=Instantiate(resource.GetResult(),resourcePoint,Quaternion.identity).GetComponent<Pickupable>();
            var rb=quartz.GetComponent<Rigidbody>();if(rb)rb.isKinematic=true;
            Signal(role+"-film-quartz-ready");
            while(!Has("host-film-quartz-ready") || !Has("guest-film-quartz-ready"))yield return null;
            yield return new WaitForSecondsRealtime(2);
            if(role=="guest"){
                start=Time.realtimeSinceStartup;
                while(Vector3.Distance(Player.main.transform.position,resourcePoint)>1.6f && Time.realtimeSinceStartup-start<9){
                    var direction=resourcePoint-Player.main.transform.position;
                    swimInput=Player.main.transform.InverseTransformDirection(direction.normalized)*.6f;swimming=true;
                    yield return null;
                }
                swimming=false;
                int baseline=Quartz();deadline=Time.realtimeSinceStartup+10;
                while(Quartz()==baseline && Time.realtimeSinceStartup<deadline){
                    if(quartz && quartz.gameObject.activeSelf)quartz.OnHandClick(Player.main.GetComponent<GUIHand>());
                    yield return new WaitForSecondsRealtime(.4f);
                }
                if(Quartz()!=baseline+1)throw new Exception("Filmed quartz pickup did not commit");
                Signal("film-took-quartz");
            }
            while(!Has("film-took-quartz"))yield return null;
            yield return new WaitForSecondsRealtime(2);
            if(quartz && quartz.gameObject.activeSelf && !Inventory.main.container.Contains(quartz))throw new Exception("Quartz still visible in world");
            Signal(role+"-film-quartz-done");
            while(!Has("host-film-quartz-done")||!Has("guest-film-quartz-done"))yield return null;
            while(!Has("host-portrait-water-end")||!Has("guest-portrait-water-end"))yield return null;
            aimAtPartner=false;
            Player.main.SetPosition(cab.transform.position+Vector3.up*2);
            cab.truckSegment.EnterHatch(Player.main);
            yield return new WaitForSecondsRealtime(1);
            if(role=="host"){
                Wheel(cab);
                deadline=Time.realtimeSinceStartup+8;
                while(!cab.IsPiloted() && Time.realtimeSinceStartup<deadline)yield return null;
                if(!cab.IsPiloted())throw new Exception("Filmed pilot could not take helm");
                Signal("film-pilot");
            }else{
                while(!Has("film-pilot"))yield return null;
                var room=Train(cab)[1];
                var pos=room.transform.TransformPoint(room.interiorBounds.position+Vector3.forward*.8f);
                Player.main.SetPosition(pos);Physics.SyncTransforms();
                aimAtPartner=true;Signal("film-passenger");
            }
            while(!Has("film-passenger"))yield return null;
            yield return new WaitForSecondsRealtime(2);
            Signal(role+"-portrait-turn");
            var heading=cab.transform.rotation;float angle=0;
            start=Time.realtimeSinceStartup;
            while(Time.realtimeSinceStartup-start<21){
                var t=Time.realtimeSinceStartup-start;
                filmSteer=role=="host";steering=filmSteer && t>3 && t<6 && angle<42;
                if(role=="guest"){
                    var room=cab.truckSegment;
                    if((Player.main.currentInterior as SeaTruckSegment)!=room || !Train(cab).Any(part=>OrientedBounds.Contains(part.interiorBounds,part.transform.InverseTransformPoint(Player.main.transform.position))))
                        throw new Exception("Filmed passenger left cabin during ordinary turn");
                }
                angle=Mathf.Max(angle,Quaternion.Angle(heading,cab.transform.rotation));
                yield return null;
            }
            if(angle<25)throw new Exception("Filmed turn too small: "+angle);
            File.WriteAllText(Path.Combine(signals,role+"-portrait-stats"),"angle="+angle+" framed="+framed+"/"+totalPortrait);
            Signal(role+"-portrait-done");
            while(!Has("host-portrait-done")||!Has("guest-portrait-done"))yield return null;
            Signal(role+"-pass");
        }finally{
            steering=false;filmSteer=false;swimming=false;swimInput=Vector3.forward;aimAtPartner=false;
            Camera.onPreCull-=FramePartner;input.Unpatch(move,HarmonyPatchType.Postfix,input.Id);
        }
    }
}
