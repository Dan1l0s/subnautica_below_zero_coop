using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;
using BelowZeroDive;

class VaultCheck
{
    const string Secret="ABCDEF0123456789";
    static readonly string Account=new string('a',32),World=new string('b',32);
    static void Require(bool value,string label){if(!value)throw new Exception(label);Console.WriteLine(label);}
    static void Relay(Stream source,Stream target,int count){
        var reader=new BinaryReader(source);var data=reader.ReadBytes(count);
        if(data.Length!=count)throw new EndOfStreamException();target.Write(data,0,data.Length);
    }
    static void Main(string[] args){
        if(args.Length==3 && args[0]=="host"){
            using(var vault=new GuestVault(args[1],()=>Secret,int.Parse(args[2]))){Console.WriteLine("ready");Console.Out.Flush();Thread.Sleep(60000);}
            return;
        }
        string root=Path.Combine(Path.GetTempPath(),"DiveVault-"+Guid.NewGuid().ToString("N"));
        var free=new TcpListener(IPAddress.Loopback,0);free.Start();int port=((IPEndPoint)free.LocalEndpoint).Port;free.Stop();
        Process host=null;
        try{
            var saves=Path.Combine(root,"guest","saves");var native=Path.Combine(saves,"slot0000");Directory.CreateDirectory(native);
            var config=Path.Combine(root,"guest","config");Directory.CreateDirectory(config);File.WriteAllText(Path.Combine(config,"diver.id"),Account);
            var info=Path.Combine(native,"gameinfo.json");File.WriteAllText(info,"{\"dateTicks\":22,\"startTicks\":11}");
            File.WriteAllText(Path.Combine(native,"global-objects.bin"),"inventory-fixture");
            File.WriteAllText(Path.Combine(native,"scene-objects.bin"),"position-fixture");
            string receipt=Path.Combine("delivery-slots",Account,World+".id");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(config,receipt)));
            File.WriteAllText(Path.Combine(config,receipt),"slot0000");
            var bytes=GuestSave.Capture(saves,"slot0000",config,"slot0000",World);
            string vaultDir=Path.Combine(root,"host");
            Func<Process> start=()=>{
                var psi=new ProcessStartInfo(typeof(VaultCheck).Assembly.Location,"host \""+vaultDir+"\" "+port){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
                var process=Process.Start(psi);if(process.StandardOutput.ReadLine()!="ready")throw new Exception("Vault startup failed");return process;
            };
            host=start();
            Require(GuestVault.Exchange(IPAddress.Loopback,port,Secret,Account,null)==null,"new guest has no prior checkpoint");
            GuestVault.Exchange(IPAddress.Loopback,port,Secret.ToLowerInvariant(),Account,bytes);
            var proxy=new TcpListener(IPAddress.Loopback,0);proxy.Start();
            var interrupted=new Thread(delegate(){
                try{GuestVault.Exchange(IPAddress.Loopback,((IPEndPoint)proxy.LocalEndpoint).Port,Secret,Account,bytes);}
                catch(IOException){}
                catch(SocketException){}
            });
            interrupted.Start();
            using(var caller=proxy.AcceptTcpClient())using(var upstream=new TcpClient("127.0.0.1",port)){
                var clientStream=caller.GetStream();var serverStream=upstream.GetStream();
                Relay(serverStream,clientStream,32);Relay(clientStream,serverStream,65);
                Relay(serverStream,clientStream,32);Relay(clientStream,serverStream,40);
                host.Kill();host.WaitForExit();
            }
            proxy.Stop();interrupted.Join();
            host.Dispose();host=start();
            var recovered=GuestVault.Exchange(IPAddress.Loopback,port,Secret,Account,null);
            Require(bytes.SequenceEqual(recovered),"confirmed checkpoint survives termination during the next upload");
            var clean=Path.Combine(root,"clean");
            GuestInstall.Restore(recovered,Path.Combine(clean,"saves"),Path.Combine(clean,"config"));
            Require(File.ReadAllText(Path.Combine(clean,"config","diver.id"))==Account && File.ReadAllText(Path.Combine(clean,"saves","slot0000","global-objects.bin"))=="inventory-fixture","empty destination restores profile and native data");
            bool refused=false;try{GuestInstall.Restore(recovered,Path.Combine(clean,"saves"),Path.Combine(clean,"config"));}catch(IOException){refused=true;}
            Require(refused,"existing native slot preserved");
            GuestInstall.Resume(recovered,Path.Combine(clean,"saves"),Path.Combine(clean,"config"));
            GuestInstall.Resume(recovered,Path.Combine(clean,"saves"),Path.Combine(clean,"config"));
            Require(File.Exists(Path.Combine(clean,"DiveLinkGuestBackups","slot0000","gameinfo.json")),"repeat join keeps one recoverable previous native slot");
            File.WriteAllText(Path.Combine(clean,"saves","slot0000","gameinfo.json"),"{\"startTicks\":999}");
            string remapped=GuestInstall.Resume(recovered,Path.Combine(clean,"saves"),Path.Combine(clean,"config"));
            Require(remapped=="slot0001" && File.ReadAllText(Path.Combine(clean,"saves","slot0000","gameinfo.json")).Contains("999"),"solo slot preserved and guest restored separately");
            Require(File.ReadAllText(Path.Combine(clean,"config",receipt))==remapped,"delivery bound to restored slot");
            Require(remapped==GuestInstall.Resume(recovered,Path.Combine(clean,"saves"),Path.Combine(clean,"config")),"repeat join reuses remapped slot");
            File.WriteAllText(info,"{\"dateTicks\":21,\"startTicks\":11}");
            refused=false;try{GuestVault.Exchange(IPAddress.Loopback,port,Secret,Account,GuestSave.Capture(saves,"slot0000",config,"slot0000",World));}catch(IOException){refused=true;}
            Require(refused && bytes.SequenceEqual(GuestVault.Exchange(IPAddress.Loopback,port,Secret,Account,null)),"stale upload cannot replace confirmed checkpoint");
            refused=false;try{GuestVault.Exchange(IPAddress.Loopback,port,"0000000000000000",Account,null);}catch(IOException){refused=true;}
            Require(refused,"incorrect invitation cannot download save");
            File.WriteAllText(info,"{\"dateTicks\":24,\"startTicks\":11}");
            string cache=Path.Combine(native,"CellsCache");Directory.CreateDirectory(cache);
            var bulk=new byte[32*1024*1024];new Random(46).NextBytes(bulk);
            File.WriteAllBytes(Path.Combine(cache,"baked-batch-cells-0-0-0-grp0.zip"),bulk);
            var large=GuestSave.Capture(saves,"slot0000",config,"slot0000",World);
            GuestVault.Exchange(IPAddress.Loopback,port,Secret,Account,large);
            var downloaded=GuestVault.Exchange(IPAddress.Loopback,port,Secret,Account,null);
            Require(large.SequenceEqual(downloaded),"32 MiB checkpoint round trip over TCP");
        }finally{if(host!=null){if(!host.HasExited)host.Kill();host.WaitForExit();host.Dispose();}if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
