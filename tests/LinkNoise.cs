using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;
using HarmonyLib;
using BelowZeroDive;

// Test-only loopback relay. Both game clients still send and receive real UDP.
public sealed class LinkNoise : IDisposable
{
    readonly UdpClient socket=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
    readonly IPEndPoint host=new IPEndPoint(IPAddress.Loopback,DiveLink.Port);
    readonly Random random=new Random(1711);
    readonly Stopwatch time=Stopwatch.StartNew();
    sealed class Packet{public long due;public byte[] data;public IPEndPoint to;}
    readonly List<Packet> queue=new List<Packet>();
    IPEndPoint guest;
    readonly Thread worker;
    volatile bool stopping;
    int received,dropped,duplicates;
    static LinkNoise active;
    public LinkNoise(){
        socket.Client.Blocking=false;active=this;
        worker=new Thread(Pump){IsBackground=true,Name="Dive Link latency test"};worker.Start();
    }
    public static void Route(DiveLink __result){
        if(active!=null)AccessTools.Field(typeof(DiveLink),"peer").SetValue(__result,active.socket.Client.LocalEndPoint);
    }
    void Pump(){
        while(!stopping){
            long now=time.ElapsedMilliseconds;
            while(socket.Available>0){
                IPEndPoint source=null;byte[] bytes;
                try{bytes=socket.Receive(ref source);}
                catch(SocketException e){if(e.SocketErrorCode==SocketError.ConnectionReset || e.SocketErrorCode==SocketError.WouldBlock)break;throw;}
                IPEndPoint target;
                if(source.Equals(host))target=guest;else{guest=source;target=host;}
                if(target==null)continue;
                Interlocked.Increment(ref received);
                if(random.Next(100)<6){Interlocked.Increment(ref dropped);continue;}
                queue.Add(new Packet{due=now+random.Next(25,80),data=bytes,to=target});
                if(random.Next(100)==0){queue.Add(new Packet{due=now+110,data=bytes,to=target});Interlocked.Increment(ref duplicates);}
            }
            for(int i=queue.Count-1;i>=0;i--){
                var p=queue[i];if(p.due>now)continue;
                socket.Send(p.data,p.data.Length,p.to);queue.RemoveAt(i);
            }
            Thread.Sleep(3);
        }
    }
    public string Stats(){return "received="+received+" dropped="+dropped+" duplicates="+duplicates;}
    public void Dispose(){stopping=true;worker.Join();socket.Close();active=null;}
}
