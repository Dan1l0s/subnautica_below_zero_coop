using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace BelowZeroDive
{
    // A stop-and-wait snapshot stream shares a UDP frame with movement and harvesting.
    // The immutable bytes stay pinned until the receiver has all chunks.
    public sealed class SnapshotStream
    {
        const int Width=384, Limit=1024*1024;
        string tx="",rx="",complete="";
        int cursor;
        readonly MemoryStream buffer=new MemoryStream();
        byte[] bytes;
        public string Request {get{return rx+","+cursor;}}
        public string Serve(string ack,Func<byte[]> capture)
        {
            string[] f=ack.Split(',');int page;
            if(f.Length!=2||!int.TryParse(f[1],out page)||page<0)return ".";
            if(bytes==null || (f[0]==tx && page==Pages)){
                byte[] next=capture();
                if(object.ReferenceEquals(next,bytes))return ".";
                if(next.Length==0||next.Length>Limit)throw new InvalidDataException("Снимок базы слишком велик.");
                string hash=CargoStore.Id(Convert.ToBase64String(next));
                if(hash==tx && bytes!=null){bytes=next;return ".";}
                bytes=next;tx=hash;
            }
            if(f[0]!=tx)page=0;
            if(page>=Pages)return ".";
            int start=page*Width;
            return tx+","+page+","+Pages+","+Convert.ToBase64String(bytes,start,Math.Min(Width,bytes.Length-start));
        }
        int Pages {get{return (bytes.Length+Width-1)/Width;}}
        public void Receive(string packet,Action<byte[]> apply)
        {
            string[] f=packet.Split(',');int i,n;
            if(f.Length!=4||!CargoStore.Identifier(f[0])||!int.TryParse(f[1],out i)||!int.TryParse(f[2],out n)||i<0||n<1||n>(Limit+Width-1)/Width||i>=n)return;
            if(rx!=f[0]){if(i!=0)return;rx=f[0];cursor=0;buffer.SetLength(0);buffer.Position=0;}
            if(cursor!=i)return;
            byte[] part;try{part=Convert.FromBase64String(f[3]);}catch(FormatException){return;}
            if(part.Length==0||part.Length>Width||(i<n-1&&part.Length!=Width)||buffer.Length+part.Length>Limit)return;
            buffer.Write(part,0,part.Length);cursor++;
            if(cursor!=n)return;
            byte[] result=buffer.ToArray();
            if(CargoStore.Id(Convert.ToBase64String(result))!=rx){rx="";cursor=0;return;}
            if(complete!=rx){
                try{apply(result);complete=rx;}
                catch{rx="";cursor=0;throw;}
            }
        }
    }
}
