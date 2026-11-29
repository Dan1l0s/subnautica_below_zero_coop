using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BelowZeroDive
{
    internal sealed class GuestVault : IDisposable
    {
        readonly TcpListener listener;
        readonly Func<string> key;
        readonly string directory;
        readonly byte[] gameSettings;
        volatile bool closed;
        internal volatile string Error;
        internal GuestVault(string path,Func<string> code,int port,string settings=null){
            gameSettings=settings==null?null:Encoding.UTF8.GetBytes(settings);
            directory=path;key=code;Directory.CreateDirectory(path);
            listener=new TcpListener(IPAddress.Any,port);listener.Start(4);
            new Thread(Run){IsBackground=true,Name="Dive Link guest saves"}.Start();
        }
        static byte[] Exact(BinaryReader r,int size){
            var b=r.ReadBytes(size);if(b.Length!=size)throw new EndOfStreamException();return b;
        }
        static byte[] Signature(string code,byte[] nonce,byte action,string name){
            using(var mac=new HMACSHA256(Encoding.ASCII.GetBytes(code.ToUpperInvariant()))){
                var bytes=new byte[nonce.Length+1+32];nonce.CopyTo(bytes,0);bytes[nonce.Length]=action;
                Encoding.ASCII.GetBytes(name).CopyTo(bytes,nonce.Length+1);return mac.ComputeHash(bytes);
            }
        }
        static bool Equal(byte[] a,byte[] b){int diff=a.Length^b.Length;for(int i=0;i<Math.Min(a.Length,b.Length);i++)diff|=a[i]^b[i];return diff==0;}
        static byte[] ReadBundle(BinaryReader r){
            int size=r.ReadInt32();if(size<1||size>GuestSave.Limit)throw new InvalidDataException();
            byte[] expected=Exact(r,32),bytes=Exact(r,size);
            using(var sha=SHA256.Create())if(!Equal(expected,sha.ComputeHash(bytes)))throw new InvalidDataException("Guest checkpoint checksum mismatch.");
            GuestSave.Read(bytes,null);return bytes;
        }
        static void WriteBundle(BinaryWriter w,byte[] bytes){
            w.Write(bytes.Length);using(var sha=SHA256.Create())w.Write(sha.ComputeHash(bytes));w.Write(bytes);
        }
        static byte[] Load(string path){
            using(var file=File.OpenRead(path))using(var r=new BinaryReader(file))return ReadBundle(r);
        }
        void Run(){
            while(!closed)try{
                using(var client=listener.AcceptTcpClient()){
                    client.SendTimeout=client.ReceiveTimeout=15000;
                    using(var stream=client.GetStream()){
                        var r=new BinaryReader(stream);var w=new BinaryWriter(stream);
                        var session=key();
                        var nonce=new byte[32];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(nonce);
                        w.Write(nonce);byte action=r.ReadByte();string name=Encoding.ASCII.GetString(Exact(r,32));Guid id;
                        if(!Guid.TryParseExact(name,"N",out id)||(action>1 && (action!=4 || gameSettings==null))||!Equal(Exact(r,32),Signature(session,nonce,action,name)))continue;
                        w.Write(Signature(session,nonce,(byte)(action+2),name));
                        var path=Path.Combine(directory,id.ToString("N")+".save");
                        if(action==4){w.Write(gameSettings.Length);w.Write(gameSettings);}
                        if(action==0 || action==4){
                            if(!File.Exists(path)){w.Write((byte)0);continue;}
                            var data=Load(path);
                            data=GuestSave.WithGuestState(data,profile=>{
                                Guid diver;if(!Guid.TryParseExact(profile,"N",out diver))return null;
                                var arrival=Path.Combine(directory,diver.ToString("N")+".arrival");
                                return File.Exists(arrival)?File.ReadAllText(arrival):null;
                            },profile=>{var bag=Path.Combine(directory,profile.ToLowerInvariant()+".bag");return File.Exists(bag)?File.ReadAllText(bag):null;});
                            w.Write((byte)1);WriteBundle(w,data);
                        }else{
                            var data=ReadBundle(r);var tmp=path+".tmp";
                            if(File.Exists(path)){
                                var prior=Load(path);
                                if(GuestSave.NativeTime(prior,"startTicks")!=GuestSave.NativeTime(data,"startTicks") ||
                                   GuestSave.NativeTime(prior,"dateTicks")>GuestSave.NativeTime(data,"dateTicks"))
                                    throw new IOException("Гостевой слот старше сохранения хоста или создан для другого персонажа.");
                            }
                            using(var f=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)){var writer=new BinaryWriter(f);WriteBundle(writer,data);writer.Flush();f.Flush(true);}
                            if(key()!=session)throw new IOException("Приглашение отозвано.");
                            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                            w.Write((byte)1);
                        }
                    }
                }
            }catch(Exception e){if(!closed)Error=e.Message;}
        }
        internal static byte[] Exchange(IPAddress address,int port,string code,string name,byte[] data){
            string ignored;return Exchange(address,port,code,name,data,false,out ignored);
        }
        internal static byte[] Join(IPAddress address,int port,string code,string name,out string settings){
            return Exchange(address,port,code,name,null,true,out settings);
        }
        static byte[] Exchange(IPAddress address,int port,string code,string name,byte[] data,bool join,out string settings){
            settings=null;
            using(var client=new TcpClient()){
                var connect=client.BeginConnect(address,port,null,null);
                using(var wait=connect.AsyncWaitHandle)if(!wait.WaitOne(4000))throw new IOException("Хост не ответил на запрос сохранения.");
                client.EndConnect(connect);client.SendTimeout=client.ReceiveTimeout=20000;
                using(var stream=client.GetStream()){
                    var r=new BinaryReader(stream);var w=new BinaryWriter(stream);
                    var nonce=Exact(r,32);byte action=(byte)(join?4:data==null?0:1);w.Write(action);
                    w.Write(Encoding.ASCII.GetBytes(name));w.Write(Signature(code,nonce,action,name));
                    if(!Equal(Exact(r,32),Signature(code,nonce,(byte)(action+2),name)))throw new IOException("Не удалось подтвердить хост.");
                    if(join){int size=r.ReadInt32();if(size<1 || size>16384)throw new InvalidDataException("Некорректные настройки мира.");settings=Encoding.UTF8.GetString(Exact(r,size));}
                    if(data!=null)WriteBundle(w,data);
                    var result=r.ReadByte();if(data!=null && result!=1)throw new IOException("Хост не подтвердил сохранение.");
                    return data==null && result==1?ReadBundle(r):null;
                }
            }
        }
        public void Dispose(){closed=true;listener.Stop();}
    }
}
