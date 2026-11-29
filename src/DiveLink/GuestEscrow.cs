using System;
using System.IO;
using System.Collections.Generic;
namespace BelowZeroDive
{
    // Persist intent on the guest before taking anything out of the native bag.
    // The same physical id is also the host import key, including after a reconnect.
    sealed class GuestEscrow
    {
        internal class Offer {internal string Item, Kind, World, Box;internal bool Done;}
        internal readonly Dictionary<string,Offer> Offers=new Dictionary<string,Offer>();
        readonly string folder;
        internal static bool Fitting(string target){return target!=null && target.Length==33 && target[0]=='S' && CargoStore.Identifier(target.Substring(1));}
        internal GuestEscrow(string folder){
            this.folder=folder;Directory.CreateDirectory(folder);
            foreach(var path in Directory.GetFiles(folder,"*.offer")){
                string[] f=File.ReadAllText(path).Split('|');string id=Path.GetFileNameWithoutExtension(path);
                if(!CargoStore.Identifier(id)||f.Length!=4||!CargoStore.Identifier(f[0])||(!CargoStore.Identifier(f[1])&&!CargoStore.DropOwner(f[1])&&!Fitting(f[1]))||!CargoStore.Mineral(f[2])||f[3]!=CargoStore.Id(id+"|"+string.Join("|",f,0,3)))throw new InvalidDataException("Повреждена квитанция игрока.");
                Offers[id]=new Offer{Item=id,World=f[0],Box=f[1],Kind=f[2],Done=File.Exists(Path.Combine(folder,id+".done"))};
            }
        }
        internal Offer Reserve(string id,string world,string box,string kind){
            Offer prior;if(Offers.TryGetValue(id,out prior))return prior;
            if(!CargoStore.Identifier(id)||!CargoStore.Identifier(world)||(!CargoStore.Identifier(box)&&!CargoStore.DropOwner(box)&&!Fitting(box))||!CargoStore.Mineral(kind))throw new InvalidDataException();
            string data=world+"|"+box+"|"+kind;
            CargoStore.Publish(Path.Combine(folder,id+".offer"),data+"|"+CargoStore.Id(id+"|"+data));
            var o=new Offer{Item=id,World=world,Box=box,Kind=kind};Offers.Add(id,o);return o;
        }
        internal void Confirm(Offer o){if(o.Done)return;CargoStore.Publish(Path.Combine(folder,o.Item+".done"),o.World);o.Done=true;}
    }
}
