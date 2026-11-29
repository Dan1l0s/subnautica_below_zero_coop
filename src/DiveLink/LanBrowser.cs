using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace BelowZeroDive {
    // Private sessions only advertise occupancy. Open sessions answer local interfaces.
    internal sealed class LanBrowser : IDisposable {
        internal sealed class Session {
            internal IPAddress Address;
            internal bool Full;
            internal string OpenInvite;
            internal DateTime Seen;
        }
        const string Query="DiveLink LAN 0.23?";
        const string Reply="DiveLink LAN 0.23!";
        readonly UdpClient socket;
        readonly int port;
        readonly Dictionary<IPAddress,Session> sessions=new Dictionary<IPAddress,Session>();
        DateTime nextSearch;
        internal LanBrowser(bool host,int gamePort){
            port=gamePort==65535?65534:gamePort+1;
            socket=new UdpClient(new IPEndPoint(IPAddress.Any,host?port:0));
            socket.EnableBroadcast=true;
            // Windows reports ICMP from a stopped host on the next UDP receive.
            if(Environment.OSVersion.Platform==PlatformID.Win32NT)
                socket.Client.IOControl(unchecked((int)0x9800000C),new byte[4],null);
        }
        internal Session[] Sessions {get{return sessions.Values.OrderBy(s=>s.Address.ToString()).ToArray();}}
        void Send(string text,IPEndPoint peer){
            var bytes=Encoding.ASCII.GetBytes(text);socket.Send(bytes,bytes.Length,peer);
        }
        internal void Search(){
            var targets=new HashSet<IPAddress>{IPAddress.Broadcast,IPAddress.Loopback};
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                if(nic.OperationalStatus!=OperationalStatus.Up)continue;
                foreach(var ip in nic.GetIPProperties().UnicastAddresses){
                    if(ip.Address.AddressFamily!=AddressFamily.InterNetwork || ip.IPv4Mask==null)continue;
                    var raw=ip.Address.GetAddressBytes();var mask=ip.IPv4Mask.GetAddressBytes();
                    for(int i=0;i<4;i++)raw[i]=(byte)(raw[i]|~mask[i]);
                    targets.Add(new IPAddress(raw));
                }
            }
            foreach(var target in targets)try{Send(Query,new IPEndPoint(target,port));}catch(SocketException){}
            nextSearch=DateTime.UtcNow.AddSeconds(2);
        }
        // A nonce distinguishes the same host replying on several adapters.
        readonly string instance=Guid.NewGuid().ToString("N");
        readonly Dictionary<string,IPAddress> routes=new Dictionary<string,IPAddress>();
        static bool OnLocalNetwork(IPAddress address){
            if(IPAddress.IsLoopback(address))return true;
            byte[] peer=address.GetAddressBytes();
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                if(nic.OperationalStatus!=OperationalStatus.Up)continue;
                foreach(var local in nic.GetIPProperties().UnicastAddresses){
                    if(local.Address.AddressFamily!=AddressFamily.InterNetwork || local.IPv4Mask==null)continue;
                    var mask=local.IPv4Mask.GetAddressBytes();var own=local.Address.GetAddressBytes();
                    if(mask.Any(b=>b!=0) && Enumerable.Range(0,4).All(i=>(peer[i]&mask[i])==(own[i]&mask[i])))return true;
                }
            }
            return false;
        }
        internal void Tick(bool host,bool full,string openInvite=null){
            var now=DateTime.UtcNow;
            if(!host && now>=nextSearch)Search();
            for(int i=0;i<16 && socket.Available>0;i++){
                IPEndPoint peer=null;var packet=socket.Receive(ref peer);
                if(packet.Length>96)continue;
                string text=Encoding.ASCII.GetString(packet);
                if(host){if(text==Query && OnLocalNetwork(peer.Address))Send(Reply+instance+(full?"2":"1")+(full?"":openInvite),peer);continue;}
                Guid id;
                int basic=Reply.Length+33;
                string invite=text.Length==basic+16?text.Substring(basic):null;
                if(invite!=null && !invite.All(Uri.IsHexDigit))continue;
                if(peer.Port!=port || (text.Length!=basic && invite==null) || !text.StartsWith(Reply,StringComparison.Ordinal) ||
                    !Guid.TryParseExact(text.Substring(Reply.Length,32),"N",out id) || (text[basic-1]!='1' && text[basic-1]!='2'))continue;
                IPAddress route;string key=id.ToString("N");
                if(routes.TryGetValue(key,out route) && sessions.ContainsKey(route) && !route.Equals(peer.Address))continue;
                routes[key]=peer.Address;
                sessions[peer.Address]=new Session{Address=peer.Address,Full=text[basic-1]=='2',OpenInvite=invite,Seen=now};
            }
            foreach(var pair in sessions.Where(p=>(now-p.Value.Seen).TotalSeconds>7).ToArray())sessions.Remove(pair.Key);
            foreach(var key in routes.Where(p=>!sessions.ContainsKey(p.Value)).Select(p=>p.Key).ToArray())routes.Remove(key);
        }
        public void Dispose(){socket.Close();}
    }
}
