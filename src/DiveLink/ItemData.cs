using System;
using System.Globalization;
using System.Collections.Generic;
namespace BelowZeroDive
{
    public static class ItemData
    {
        static readonly HashSet<string> batteries = Set("Battery PowerCell PrecursorIonBattery PrecursorIonPowerCell");
        static readonly HashSet<string> tanks = Set("Tank DoubleTank PlasteelTank HighCapacityTank BoosterTank");
        static readonly HashSet<string> tools = Set("Scanner Builder RepairTool Welder Flashlight LaserCutter HeatBlade Seaglide");
        static HashSet<string> Set(string names){return new HashSet<string>(names.Split(' '));}
        public static bool Battery(string type){return batteries.Contains(type);}
        public static bool Tank(string type){return tanks.Contains(type);}
        public static bool Tool(string type){return tools.Contains(type);}
        public static string Type(string spec){int i=spec.IndexOf('!');return i<0?spec:spec.Substring(0,i);}
        static readonly HashSet<string> fruits=Set("CreepvineSeedCluster HangingFruit SmallMaroonPlantFruit SnowStalkerFruit HeatFruit LeafyFruit IceFruit");
        static readonly HashSet<string> fish=Set("ArcticPeeper Bladderfish Boomerang Hoopfish Spinefish DiscusFish FeatherFish FeatherFishRed ArrowRay SpinnerFish Symbiote Triops");
        public static bool Fish(string type){return fish.Contains(type);}
        public static bool Fruit(string type){return fruits.Contains(type);}
        public static bool Ration(string type){
            return type.StartsWith("Cured",StringComparison.Ordinal)||type=="NutrientBlock"||type=="FilteredWater"||type=="DisinfectedWater"||type=="BigFilteredWater"||type=="WaterFiltrationSuitWater"||type=="SpicyFruitSalad";
        }
        public static bool Extra(string type){return Battery(type)||Tank(type)||Tool(type)||Ration(type);}
        public static string Charge(float value){return value.ToString("R",CultureInfo.InvariantCulture);}
        public static float Amount(string value){return float.Parse(value,CultureInfo.InvariantCulture);}
        public static bool Valid(string spec){
            if(string.IsNullOrEmpty(spec)||spec.Length>180000)return false;
            int native=spec.IndexOf("!V!",StringComparison.Ordinal);
            if(native>0 && native<=96){
                if(spec.Length<=native+3)return false;
                for(int i=0;i<spec.Length;i++){if(i>=native&&i<native+3)continue;
                    char c=spec[i];if(!(c>='a'&&c<='z'||c>='A'&&c<='Z'||c>='0'&&c<='9'||c=='_'||i>native&&c=='-'))return false;
                }return true;
            }
            if(spec.Length>96)return false;
            string[] f=spec.Split('!');float value;
            if(f.Length==2 && f[1]=="Fresh")return Fruit(f[0]) || Fish(f[0]);
            if(f.Length==1)return CargoStore.Plain(f[0]);
            if(f.Length==3 && Ration(f[0]) && f[1]=="C"){
                int charges;return int.TryParse(f[2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out charges) && charges>=-1 && charges<=100;
            }
            if(!float.TryParse(f[f.Length-1],NumberStyles.Float,CultureInfo.InvariantCulture,out value)||!(value>=0&&value<=10000))return false;
            if(f.Length==2)return Battery(f[0])||Tank(f[0]);
            return f.Length==3&&Tool(f[0])&&(Battery(f[1])||f[1]=="None")&&value<=1;
        }
    }
}
