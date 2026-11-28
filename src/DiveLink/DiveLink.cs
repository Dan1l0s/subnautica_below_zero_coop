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
        const int PacketSize = 60;
        public const int MaxPayload = 4096-PacketSize;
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
            var msg=new byte[PacketSize]; msg[0]=66;msg[1]=90;msg[2]=5;msg[3]=(byte)(ban?3:2);key.CopyTo(msg,4);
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

        public void Tick(Position local)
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
                if (p.Length < PacketSize || p.Length > PacketSize+MaxPayload || p[0] != 66 || p[1] != 90 || p[2] != 5) continue;
                if (peer != null && !peer.Equals(sender)) continue;
                bool valid = true;
                for (int n = 0; n < key.Length; n++) valid &= p[n + 4] == key[n];
                if(!valid)continue;
                if(!host && (p[3]==2 || p[3]==3)){Denied=p[3]==3?"Хост заблокировал доступ.":"Хост завершил ваше подключение.";lastSeen=-1;return;}
                if(p[3]!=(host?0:1))continue;
                string profile=System.Text.Encoding.ASCII.GetString(p,28,32);Guid parsed;
                if(!Guid.TryParseExact(profile,"N",out parsed)||(host && Admitted!=null && !Admitted(profile)))continue;
                if(peer!=null && Visible && PeerProfile!=null && PeerProfile!=profile)continue;
                int seq = BitConverter.ToInt32(p, 12);
                var pos = new Position(BitConverter.ToSingle(p, 16), BitConverter.ToSingle(p, 20), BitConverter.ToSingle(p, 24));
                if (!valid || seq <= lastSequence || !(Math.Abs(pos.X) < 100000 && Math.Abs(pos.Y) < 100000 && Math.Abs(pos.Z) < 100000)) continue;
                peer = sender;PeerProfile=profile;
                lastSeen = clock.ElapsedMilliseconds;
                lastSequence = seq;
                Remote = pos;
                if (Incoming != null) Incoming(System.Text.Encoding.ASCII.GetString(p, PacketSize, p.Length - PacketSize));
            }
            if (peer == null) return;
            byte[] extension = System.Text.Encoding.ASCII.GetBytes(Outgoing == null ? string.Empty : Outgoing());
            byte[] packet = new byte[PacketSize + extension.Length];
            extension.CopyTo(packet, PacketSize);
            packet[0] = 66; packet[1] = 90; packet[2] = 5; packet[3] = (byte)(host ? 1 : 0);
            key.CopyTo(packet, 4);
            BitConverter.GetBytes(++sequence).CopyTo(packet, 12);
            BitConverter.GetBytes(local.X).CopyTo(packet, 16);
            BitConverter.GetBytes(local.Y).CopyTo(packet, 20);
            BitConverter.GetBytes(local.Z).CopyTo(packet, 24);
            System.Text.Encoding.ASCII.GetBytes(Profile).CopyTo(packet,28);
            socket.Send(packet, packet.Length, peer);
        }

        public void Dispose() { socket.Close(); }
    }
}
