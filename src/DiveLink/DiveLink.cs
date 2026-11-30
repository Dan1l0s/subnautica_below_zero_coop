using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace BelowZeroDive
{
    public struct Position
    {
        public float X, Y, Z;
        public Position(float x, float y, float z) { X = x; Y = y; Z = z; }
    }

    public sealed class DiveLink : IDisposable
    {
        static int port = 28546;
        public static int Port {get{return port;}}
        const byte ProtocolVersion = 9;
        public bool LocalAlive=true;
        public bool RemoteAlive {get;private set;}
        const int PacketSize = 62;
        const int ChunkSize = 1100;
        string[] pieces;
        int receivedPieces;
        public const int MaxPayload = 16*1024;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly bool host;
        readonly byte[] key;
        UdpClient socket;
        IPEndPoint peer;
        long lastSeen = -1;
        int sequence, lastSequence = -1;
        public string Profile=Guid.NewGuid().ToString("N");
        public string PeerProfile {get;private set;}
        public string Denied {get;private set;}
        public Func<string,bool> Admitted;
        public Func<string> Outgoing;
        public void Eject(bool ban){
            if(!host || peer==null)return;
            var msg=new byte[PacketSize]; msg[0]=66;msg[1]=90;msg[2]=ProtocolVersion;msg[3]=(byte)(ban?3:2);key.CopyTo(msg,4);
            try{socket.Send(msg,msg.Length,peer);}catch(SocketException){}
            using(var rand=RandomNumberGenerator.Create())rand.GetBytes(key);
            peer=null;PeerProfile=null;lastSeen=-1;lastSequence=-1;
        }
        public Action<string> Incoming;
        public Position Local {get;private set;}
        public Position Remote { get; private set; }
        public bool Visible { get { return lastSeen >= 0 && clock.ElapsedMilliseconds - lastSeen < 2500; } }
        public string Code { get { return BitConverter.ToString(key).Replace("-", ""); } }

        DiveLink(bool isHost, byte[] secret, IPEndPoint endpoint)
        {
            host = isHost;
            key = secret;
            peer = endpoint;
            socket = new UdpClient(new IPEndPoint(IPAddress.Any, host ? Port : 0));
            socket.Client.Blocking = false;
        }

        public static DiveLink Host(string fixedCode = null)
        {
            byte[] secret = new byte[8];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(secret);
            if (fixedCode != null) { if (fixedCode.Length != 16) throw new FormatException(); for (int i=0; i<8; i++) secret[i]=Convert.ToByte(fixedCode.Substring(i*2,2),16); }
            return new DiveLink(true, secret, null);
        }

        public static DiveLink Join(string address, string code)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(address.Trim(), out ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                throw new FormatException("Нужен IPv4-адрес хоста.");
            code = code.Trim();
            if (code.Length != 16) throw new FormatException("В коде сессии 16 символов.");
            var secret = new byte[8];
            for (int i = 0; i < secret.Length; i++) secret[i] = Convert.ToByte(code.Substring(i * 2, 2), 16);
            return new DiveLink(false, secret, new IPEndPoint(ip, Port));
        }

        long nextMotion;
        internal Func<System.Collections.Generic.IEnumerable<string>> GroundOut;
        internal Action<string,int> GroundIn;
        internal Func<System.Collections.Generic.IEnumerable<string>> WildlifeOut;
        internal Action<string> WildlifeIn;
        public void Tick(Position local,bool send=true)
        {
            Local=local;
            if(Denied!=null)return;
            if (lastSeen >= 0 && clock.ElapsedMilliseconds - lastSeen > 5000)
            {
                lastSeen = -1;
                lastSequence = -1;
                if (host) peer = null;
            }
            for (int i = 0; i < 32 && socket.Client.Poll(0, SelectMode.SelectRead); i++)
            {
                IPEndPoint sender = null;
                byte[] p;
                try { p = socket.Receive(ref sender); }
                catch (SocketException err)
                {
                    if (err.SocketErrorCode == SocketError.ConnectionReset || err.SocketErrorCode == SocketError.WouldBlock) break;
                    throw;
                }
                if (p.Length < PacketSize || p.Length > PacketSize+ChunkSize || p[0] != 66 || p[1] != 90 || p[2] != ProtocolVersion) continue;
                if (peer != null && !peer.Equals(sender)) continue;
                bool valid = true;
                for (int n = 0; n < key.Length; n++) valid &= p[n + 4] == key[n];
                if(!valid)continue;
                if(!host && (p[3]==2 || p[3]==3)){Denied=p[3]==3?"Хост заблокировал доступ.":"Хост завершил ваше подключение.";lastSeen=-1;return;}
                if(p[3]==4 || p[3]==5){
                    if(!host && Visible && PeerProfile==System.Text.Encoding.ASCII.GetString(p,28,32)){
                        var records=System.Text.Encoding.ASCII.GetString(p,PacketSize,p.Length-PacketSize);
                        if(p[3]==4 && WildlifeIn!=null)WildlifeIn(records);
                        if(p[3]==5 && GroundIn!=null)GroundIn(records,BitConverter.ToInt32(p,12));
                    }
                    continue;
                }
                if((p[3] & 127)!=(host?0:1))continue;
                string profile=System.Text.Encoding.ASCII.GetString(p,28,32);Guid parsed;
                if(!Guid.TryParseExact(profile,"N",out parsed)||(host && Admitted!=null && !Admitted(profile)))continue;
                if(peer!=null && Visible && PeerProfile!=null && PeerProfile!=profile)continue;
                int seq = BitConverter.ToInt32(p, 12);
                var pos = new Position(BitConverter.ToSingle(p, 16), BitConverter.ToSingle(p, 20), BitConverter.ToSingle(p, 24));
                if (!valid || (seq<lastSequence || seq==lastSequence && pieces==null) || !(Math.Abs(pos.X) < 100000 && Math.Abs(pos.Y) < 100000 && Math.Abs(pos.Z) < 100000)) continue;
                int index=p[60],parts=p[61];
                if(parts<1 || parts>(MaxPayload+ChunkSize-1)/ChunkSize || index>=parts ||
                    (index+1<parts && p.Length!=PacketSize+ChunkSize) ||
                    index*ChunkSize+p.Length-PacketSize>MaxPayload)continue;
                if(seq!=lastSequence){pieces=new string[parts];receivedPieces=0;}
                if(pieces==null || pieces.Length!=parts || pieces[index]!=null)continue;
                peer = sender;PeerProfile=profile;
                lastSeen = clock.ElapsedMilliseconds;
                lastSequence = seq;
                Remote = pos;RemoteAlive=(p[3] & 128)==0;
                pieces[index]=System.Text.Encoding.ASCII.GetString(p,PacketSize,p.Length-PacketSize);
                if(++receivedPieces==parts){
                    var content=string.Concat(pieces);pieces=null;
                    if(Incoming!=null)Incoming(content);
                }
            }
            if(peer==null)return;
            bool sendMotion=host && Visible && (WildlifeOut!=null || GroundOut!=null) && clock.ElapsedMilliseconds>=nextMotion;
            if(!send && !sendMotion)return;
            byte[] header=new byte[PacketSize];
            header[0]=66;header[1]=90;header[2]=ProtocolVersion;header[3]=(byte)((host?1:0) | (LocalAlive?0:128));
            key.CopyTo(header,4);
            BitConverter.GetBytes(++sequence).CopyTo(header,12);
            BitConverter.GetBytes(local.X).CopyTo(header,16);
            BitConverter.GetBytes(local.Y).CopyTo(header,20);
            BitConverter.GetBytes(local.Z).CopyTo(header,24);
            System.Text.Encoding.ASCII.GetBytes(Profile).CopyTo(header,28);
            if(send){
                byte[] extension = System.Text.Encoding.ASCII.GetBytes(Outgoing == null ? string.Empty : Outgoing());
                if(extension.Length>MaxPayload)extension=new byte[0];
                int partsToSend=Math.Max(1,(extension.Length+ChunkSize-1)/ChunkSize);
                header[61]=(byte)partsToSend;
                for(int i=0;i<partsToSend;i++){
                    int offset=i*ChunkSize,length=Math.Min(ChunkSize,extension.Length-offset);
                    var packet=new byte[PacketSize+length];
                    header.CopyTo(packet,0);packet[60]=(byte)i;
                    Buffer.BlockCopy(extension,offset,packet,PacketSize,length);
                    socket.Send(packet,packet.Length,peer);
                }
            }
            if(sendMotion){
                nextMotion=clock.ElapsedMilliseconds+33;
                if(WildlifeOut!=null)SendRecords(header,4,WildlifeOut());
                if(GroundOut!=null)SendRecords(header,5,GroundOut());
            }
        }
        void SendRecords(byte[] header,byte channel,System.Collections.Generic.IEnumerable<string> records){
            header[3]=channel;
            var batch=new System.Text.StringBuilder();
            foreach(var record in records){
                if(record.Length==0 || record.Length>ChunkSize)continue;
                if(batch.Length+1+record.Length>ChunkSize){SendBatch(header,batch.ToString());batch.Length=0;}
                if(batch.Length>0)batch.Append('|');
                batch.Append(record);
            }
            if(batch.Length>0)SendBatch(header,batch.ToString());
        }
        void SendBatch(byte[] header,string records){
            var packet=new byte[PacketSize+records.Length];
            header.CopyTo(packet,0);
            System.Text.Encoding.ASCII.GetBytes(records,0,records.Length,packet,PacketSize);
            socket.Send(packet,packet.Length,peer);
        }

        public void Dispose() { socket.Close(); }
    }
}
