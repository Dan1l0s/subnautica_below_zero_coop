using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using HarmonyLib;

namespace BelowZeroDive
{
    // The wire names only select components already present on the recipient's stock prefab.
    // Neither a CLR type nor an arbitrary object graph is constructed from a peer's type name.
    static class NativeParcel
    {
        static Pickupable Owner(Component part){
            for(var node=part.transform;node;node=node.parent){
                var pickup=node.GetComponent<Pickupable>();
                if(pickup)return pickup;
            }
            return null;
        }

        static readonly ProtobufSerializer Codec=new ProtobufSerializer();
        static readonly MethodInfo Write=AccessTools.Method(typeof(ProtobufSerializer),"Serialize",new[]{typeof(Stream),typeof(object),typeof(Type)});
        static readonly MethodInfo Read=AccessTools.Method(typeof(ProtobufSerializer),"Deserialize",new[]{typeof(Stream),typeof(object),typeof(Type),typeof(bool)});
        static string PathOf(Transform child,Transform root){
            string path="";while(child!=root){if(!child)return null;path="/"+child.GetSiblingIndex()+path;child=child.parent;}return path;
        }
        static Dictionary<string,Component> Schema(Pickupable root){
            var map=new Dictionary<string,Component>();var counts=new Dictionary<string,int>();
            foreach(var c in root.GetComponentsInChildren<MonoBehaviour>(true)){
                if(!c||c is UniqueIdentifier||c is Pickupable||c is LargeWorldEntity||c is StorageContainer||c is EnergyMixin||Owner(c)!=root)continue;
                var type=c.GetType();if(type.Assembly!=typeof(Player).Assembly||!Codec.CanSerialize(type))continue;
                string k=PathOf(c.transform,root.transform)+"@"+type.FullName;int n;counts.TryGetValue(k,out n);counts[k]=n+1;map.Add(k+"@"+n,c);
            }return map;
        }
        static List<StorageContainer> Stores(Pickupable p){
            var result=new List<StorageContainer>();
            foreach(var s in p.GetComponentsInChildren<StorageContainer>(true))if(Owner(s)==p)result.Add(s);
            return result;
        }
        internal static string Preview(Pickupable p){
            string basic=EquipmentState.Basic(p);return basic??(p.GetTechType()+"!Preview");
        }
        internal static string Capture(Pickupable p,int depth){
            if(!p||depth>6||p.GetTechType()==TechType.None)return null;
            string basic=EquipmentState.Basic(p);if(basic!=null)return basic;
            try{
                using(var output=new MemoryStream())using(var w=new BinaryWriter(output)){
                    w.Write((byte)2);
                    var map=Schema(p);w.Write(map.Count);
                    foreach(var kv in map){
                        using(var temp=new MemoryStream()){
                            var ping=kv.Value as PingInstance;
                            if(ping){
                                // The runtime ping ID belongs to the local PingManager registration.
                                var settings=new BinaryWriter(temp);settings.Write(ping.visible);settings.Write(ping.colorIndex);
                            }else Write.Invoke(Codec,new object[]{temp,kv.Value,kv.Value.GetType()});
                            if(temp.Length<1 || temp.Length>65536)return null;
                            w.Write(kv.Key);w.Write((int)temp.Length);w.Write(temp.ToArray());
                        }
                    }
                    var energy=p.GetComponent<EnergyMixin>();var battery=energy?energy.GetBatteryGameObject():null;
                    var bat=battery?battery.GetComponent<Pickupable>():null;
                    w.Write(energy!=null);if(energy){w.Write(bat?bat.GetTechType().ToString():"None");w.Write(energy.capacity>0?Mathf.Clamp01(energy.charge/energy.capacity):0);}
                    var stores=Stores(p);w.Write(stores.Count);
                    foreach(var storage in stores){
                        var list=new List<string>();
                        if(storage.container!=null)foreach(var type in storage.container.GetItemTypes())foreach(var i in storage.container.GetItems(type)){
                            string child=Capture(i.item,depth+1);if(child==null||list.Count>=256)return null;list.Add(child);
                        }
                        w.Write(list.Count);foreach(string child in list)w.Write(child);
                    }
                    if(output.Length>131072)return null;
                    return p.GetTechType()+"!V!"+Convert.ToBase64String(output.ToArray()).TrimEnd('=').Replace('+','-').Replace('/','_');
                }
            }catch(Exception e){Debug.LogWarning("Dive Link item snapshot: "+e.Message);return null;}
        }
        static int Count(BinaryReader r,int max){int n=r.ReadInt32();if(n<0||n>max)throw new InvalidDataException();return n;}
        internal static IEnumerator Restore(GameObject go,string encoded,int depth){
            if(depth>6)throw new InvalidDataException();
            string data=encoded.Replace('-','+').Replace('_','/');data+=new string('=',(4-data.Length%4)%4);
            var p=go.GetComponent<Pickupable>();var map=Schema(p);
            using(var input=new MemoryStream(Convert.FromBase64String(data)))using(var r=new BinaryReader(input)){
                byte version=r.ReadByte();if(version!=1 && version!=2)throw new InvalidDataException();
                int n=Count(r,1024);for(int i=0;i<n;i++){
                    string name=r.ReadString();int size=Count(r,65536);var bytes=r.ReadBytes(size);Component c;
                    if(bytes.Length!=size||!map.TryGetValue(name,out c))throw new InvalidDataException("Несовместимый префаб предмета.");
                    using(var temp=new MemoryStream(bytes)){
                        var ping=c as PingInstance;
                        if(ping && version==2){
                            if(bytes.Length!=5)throw new InvalidDataException();
                            var settings=new BinaryReader(temp);ping.SetVisible(settings.ReadBoolean());ping.SetColor(settings.ReadInt32());
                        }else if(ping){
                            string localId=ping._id;
                            try{Read.Invoke(Codec,new object[]{temp,c,c.GetType(),false});}finally{ping._id=localId;}
                        }else Read.Invoke(Codec,new object[]{temp,c,c.GetType(),false});
                    }
                }
                if(r.ReadBoolean()){
                    string type=r.ReadString();float charge=r.ReadSingle();var energy=go.GetComponent<EnergyMixin>();
                    if(!energy||!(charge>=0&&charge<=1))throw new InvalidDataException();
                    energy.defaultBattery=TechType.None;if(energy.GetBatteryGameObject()!=null)energy.RemoveBattery();
                    if(type!="None"){TechType b;if(!Enum.TryParse(type,out b)||!energy.compatibleBatteries.Contains(b))throw new InvalidDataException();
                        yield return energy.SetBatteryAsync(b,charge,new TaskResult<InventoryItem>());}
                }
                var stores=Stores(p);int count=Count(r,32);if(stores.Count!=count)throw new InvalidDataException();
                foreach(var storage in stores){
                    int total=Count(r,256);if(total>0&&storage.container==null)AccessTools.Method(typeof(StorageContainer),"CreateContainer").Invoke(storage,null);
                    for(int i=0;i<total;i++){
                        string spec=r.ReadString();TechType tech;
                        if(!ItemData.Valid(spec)||!Enum.TryParse(ItemData.Type(spec),out tech))throw new InvalidDataException();
                        var task=CraftData.GetPrefabForTechTypeAsync(tech,false);yield return task;
                        if(!task.GetResult())throw new InvalidDataException();
                        var child=UnityEngine.Object.Instantiate(task.GetResult(),go.transform);
                        var pickup=child.GetComponent<Pickupable>();if(!pickup)throw new InvalidDataException();
                        yield return EquipmentState.RestoreDepth(child,spec,depth+1);
                        pickup.Pickup(false);if(storage.container.AddItem(pickup)==null)throw new InvalidDataException();
                    }
                }
                if(input.Position!=input.Length)throw new InvalidDataException();
            }
        }
    }
}
