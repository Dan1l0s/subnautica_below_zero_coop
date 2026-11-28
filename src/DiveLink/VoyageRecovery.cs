using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class Fleet
    {
        readonly string slot;
        readonly HashSet<string> recoveredTrains=new HashSet<string>();
        string recoveryPath,lastSeat;
        string pendingSeat;
        bool wasConnected;
        float nextRecord;

        internal static void ReplaceRecord(string path,string text){
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                var bytes=Encoding.ASCII.GetBytes(text);
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    file.Write(bytes,0,bytes.Length);file.Flush(true);
                }
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }

        static string LocalPoint(Vector3 p){return F(p.x)+":"+F(p.y)+":"+F(p.z);}
        static string Berth(string cab,string part,SeaTruckSegment room,Player player){
            var point=room.transform.InverseTransformPoint(player.transform.position);
            var facing=Quaternion.Inverse(room.transform.rotation)*player.transform.rotation;
            return cab+"|"+part+"|"+LocalPoint(point)+":"+F(facing.x)+":"+F(facing.y)+":"+F(facing.z)+":"+F(facing.w);
        }
        internal string Arrival(){
            if(!Player.main || !Player.main.IsAlive() || Player.main.cinematicModeActive || recoveryPath==null || pendingSeat!=null && pendingSeat!="-")return "-";
            return Pose(Player.main.transform)+";"+(lastSeat??"-");
        }
        internal static bool ValidArrival(string state){
            if(string.IsNullOrEmpty(state)||state.Length>400)return false;
            var parts=state.Split(';');Vector3 p;Quaternion q;
            if(parts.Length!=2||!ReadPose(parts[0],out p,out q))return false;
            if(parts[1]=="-")return true;
            var seat=parts[1].Split('|');
            return seat.Length==3 && CargoStore.Identifier(seat[0]) && CargoStore.Identifier(seat[1]) && ReadPose(seat[2],out p,out q);
        }
        void RestoreArrival(){
            var file=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",SaveLoadManager.main.GetCurrentSlot(),"arrival");
            if(!File.Exists(file))return;
            var text=File.ReadAllText(file);string[] lines=text.Split('\n');
            if(lines.Length!=2 || lines[0]!=world || !ValidArrival(lines[1]))return;
            var receipt="DiveLink.Arrival."+CargoStore.Id(text);
            var goals=Story.StoryGoalManager.main.completedGoals;if(goals.Contains(receipt))return;
            var parts=lines[1].Split(';');Vector3 p;Quaternion q;
            if(!ReadPose(parts[0],out p,out q))return;
            if(Player.main.currentInterior!=null)Player.main.ExitCurrentInterior();
            Player.main.SetPosition(p);Player.main.transform.rotation=q;
            lastSeat=pendingSeat=parts[1];ReplaceRecord(Path.Combine(recoveryPath,"berth"),lastSeat);
            goals.Add(receipt);
        }
        static bool SamePose(string previous,string current){
            if(previous==current)return true;
            Vector3 p,q;Quaternion a,b;
            return ReadPose(previous,out p,out a) && ReadPose(current,out q,out b) &&
                (p-q).sqrMagnitude<.0004f && Quaternion.Angle(a,b)<.5f;
        }
        static bool SameBerth(string previous,string current){
            if(previous==current)return true;
            var a=previous.Split('|');var b=current.Split('|');
            return a.Length==3 && b.Length==3 && a[0]==b[0] && a[1]==b[1] && SamePose(a[2],b[2]);
        }
        void RecoverAndRecord(){
            if(Time.realtimeSinceStartup<nextRecord || !Player.main || !SaveLoadManager.main ||
                SaveLoadManager.main.isLoading || !LargeWorldStreamer.main || !LargeWorldStreamer.main.IsReady() ||
                WaitScreen.IsWaiting || string.IsNullOrEmpty(slot))return;
            nextRecord=Time.realtimeSinceStartup+.5f;
            try{
                if(recoveryPath==null){
                    recoveryPath=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot,"voyage",world);
                    var file=Path.Combine(recoveryPath,"berth");
                    lastSeat=File.Exists(file)?File.ReadAllText(file):"-";
                    pendingSeat=lastSeat;
                    if(!host)RestoreArrival();
                }
                if(!host && !link.Visible){
                    if(wasConnected)pendingSeat=lastSeat;
                    wasConnected=false;return;
                }
                wasConnected=true;
                var player=Player.main;
                var interior=player.currentInterior as SeaTruckSegment;
                var head=interior?SeaTruckSegment.GetHead(interior):null;
                foreach(var vessel in list.Values){
                    var cab=vessel.c as SeaTruckMotor;if(!cab)continue;
                    string file=Path.Combine(recoveryPath,vessel.id+".pose");
                    if(host && recoveredTrains.Add(vessel.id) && File.Exists(file)){
                        Vector3 pos;Quaternion rot;
                        if(ReadPose(File.ReadAllText(file),out pos,out rot)){
                            MoveCraft(vessel,pos,rot);
                            if(cab.useRigidbody){cab.useRigidbody.position=pos;cab.useRigidbody.rotation=rot;}
                        }
                    }
                    if(host && (head==cab.truckSegment || vessel.helm.Until>Now)){
                        string pose=Pose(cab.transform),old;
                        if(!lastPoses.TryGetValue(vessel.id,out old)||!SamePose(old,pose)){ReplaceRecord(file,pose);lastPoses[vessel.id]=pose;}
                    }
                }
                if(!string.IsNullOrEmpty(pendingSeat) && pendingSeat!="-"){
                    var f=pendingSeat.Split('|');Craft cab,part;Vector3 local;Quaternion rot;
                    if(f.Length==3 && (wrecks.Contains(f[0]) || wrecks.Contains(f[1]))){
                        pendingSeat=null;lastSeat="-";ReplaceRecord(Path.Combine(recoveryPath,"berth"),"-");return;
                    }
                    if(f.Length!=3 || !ReadPose(f[2],out local,out rot)){pendingSeat=null;return;}
                    if(!list.TryGetValue(f[0],out cab)||!list.TryGetValue(f[1],out part)||!cab.c||!part.c)return;
                    var motor=cab.c as SeaTruckMotor;
                    var room=part.c as SeaTruckSegment;if(!room && part==cab && motor)room=motor.truckSegment;
                    if(!motor||!room||SeaTruckSegment.GetHead(room)!=motor.truckSegment)return;
                    if(player.cinematicModeActive || Time.timeScale==0)return;
                    if(!Occupied(motor)){
                        if((player.currentInterior as SeaTruckSegment)!=motor.truckSegment){player.ExitCurrentInterior();room.Enter(player);}
                        PlacePassenger(player,room.transform.TransformPoint(local),room.transform.rotation*rot);
                        player.playerController.SetEnabled(true);Physics.SyncTransforms();
                    }
                    pendingSeat=null;return;
                }
                string berth="-";
                if(head && head.motor){
                    var cab=list.Values.FirstOrDefault(v=>v.c==head.motor);
                    if(cab==null)return;
                    head.GetTruckChain(passengerRooms);
                    var room=passengerRooms.FirstOrDefault(r=>Inside(r,player.transform.position));
                    if(!room)return;
                    var part=room==head?cab:list.Values.FirstOrDefault(v=>v.c==room);
                    if(part==null)return;
                    berth=Berth(cab.id,part.id,room,player);
                }
                if(!SameBerth(lastSeat,berth)){ReplaceRecord(Path.Combine(recoveryPath,"berth"),berth);lastSeat=berth;}
            }catch(IOException e){Debug.LogWarning("Dive Link recovery: "+e.Message);}
        }
        readonly Dictionary<string,string> lastPoses=new Dictionary<string,string>();
    }
}
