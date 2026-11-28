using System;
using System.Collections;
using UnityEngine;
namespace BelowZeroDive
{
    static class EquipmentState
    {
        public static string Capture(Pickupable item){return NativeParcel.Capture(item,0);}
        public static string Basic(Pickupable item){
            string type=item.GetTechType().ToString();
            if(CargoStore.Plain(type))return type;
            if(ItemData.Ration(type)){var food=item.GetComponent<Eatable>();return food!=null&&!food.decomposes?type+"!C!"+food.charges:null;}
            if(ItemData.Battery(type)){
                var battery=item.GetComponent<Battery>();if(battery!=null)return type+"!"+ItemData.Charge(battery.charge);
            }
            if(ItemData.Tank(type)){
                var oxygen=item.GetComponent<Oxygen>();if(oxygen!=null)return type+"!"+ItemData.Charge(oxygen.oxygenAvailable);
            }
            if(ItemData.Tool(type)){
                var energy=item.GetComponent<EnergyMixin>();if(energy==null)return null;
                var obj=energy.GetBatteryGameObject();
                if(obj==null)return type+"!None!0";
                var battery=obj.GetComponent<Battery>();var p=obj.GetComponent<Pickupable>();
                if(battery==null||p==null||battery.capacity<=0||!ItemData.Battery(p.GetTechType().ToString()))return null;
                return type+"!"+p.GetTechType()+"!"+ItemData.Charge(Mathf.Clamp01(battery.charge/battery.capacity));
            }
            return null;
        }
        public static IEnumerator Restore(GameObject go,string kind){return RestoreDepth(go,kind,0);}
        public static IEnumerator RestoreDepth(GameObject go,string kind,int depth){
            string[] f=kind.Split('!');if(f.Length==1 || (f.Length==2 && f[1]=="Fresh" && (ItemData.Fruit(f[0]) || ItemData.Fish(f[0]))))yield break;
            if(f.Length==3&&f[1]=="V"){yield return NativeParcel.Restore(go,f[2],depth);yield break;}
            float value=ItemData.Amount(f[f.Length-1]);
            if(ItemData.Ration(f[0])){go.GetComponent<Eatable>().charges=(int)value;yield break;}
            if(ItemData.Battery(f[0])){go.GetComponent<Battery>().charge=value;yield break;}
            if(ItemData.Tank(f[0])){go.GetComponent<Oxygen>().oxygenAvailable=value;yield break;}
            var energy=go.GetComponent<EnergyMixin>();
            energy.defaultBattery=TechType.None;
            if(energy.GetBatteryGameObject()!=null)energy.RemoveBattery();
            if(f[1]!="None"){
                TechType b=(TechType)Enum.Parse(typeof(TechType),f[1]);
                var result=new TaskResult<InventoryItem>();
                yield return energy.SetBatteryAsync(b,value,result);
            }
        }
    }
}
