using System;
using BelowZeroDive;
class NetCheck{
 static void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine(label);}
 static void Main(){
 // Exercise the protocol on a private port even when the Steam host is running.
 using(var probe=new System.Net.Sockets.UdpClient(0)){
     int port=((System.Net.IPEndPoint)probe.Client.LocalEndPoint).Port;
     typeof(DiveLink).GetField("port",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic).SetValue(null,port);
 }
 var pos=new Position(0,0,0);
 using(var host=DiveLink.Host()){
 string oldKey=host.Code;string blocked=null;host.Admitted=id=>id!=blocked;int hits=0;host.Incoming=m=>hits++;
 using(var guest=DiveLink.Join("127.0.0.1",oldKey)){
 guest.Tick(pos);host.Tick(pos);guest.Tick(pos);
 Check(host.Visible&&guest.Visible,"two-way session");
 string multi=new string('x',12000);string arrived=null;guest.Outgoing=()=>multi;host.Incoming=m=>{hits++;arrived=m;};guest.Tick(pos);host.Tick(pos);
 Check(arrived==multi,"large world update assembled across MTU-sized datagrams");
 host.Eject(false);guest.Tick(pos);Check(guest.Denied!=null&&host.Code!=oldKey&&!host.Visible,"kick notification and key rotation");
 }
 int before=hits;
 using(var old=DiveLink.Join("127.0.0.1",oldKey)){old.Tick(pos);host.Tick(pos);}
 Check(hits==before,"revoked code cannot reach world handlers");
 string newKey;
 using(var guest=DiveLink.Join("127.0.0.1",host.Code)){
 guest.Tick(pos);host.Tick(pos);guest.Tick(pos);blocked=guest.Profile;host.Eject(true);guest.Tick(pos);
 Check(guest.Denied!=null,"ban notification");newKey=host.Code;
 }
 before=hits;
 using(var banned=DiveLink.Join("127.0.0.1",newKey)){banned.Profile=blocked;banned.Tick(pos);host.Tick(pos);}
 Check(hits==before&&!host.Visible,"banned profile cannot enter with a fresh invitation");
 using(var allowed=DiveLink.Join("127.0.0.1",newKey)){allowed.Tick(pos);host.Tick(pos);allowed.Tick(pos);Check(allowed.Visible,"other profile may join");}
 }
 }}
