using System;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    internal sealed class SharedWeather
    {
        static readonly System.Reflection.MethodInfo setTarget=AccessTools.Method(typeof(WeatherManager),"SetTargetWeatherEvent");
        WeatherEvent sent, applied;
        string sentProfile,sentOrigin, packet=".", lastPacket;
        float leaseUntil;
        internal bool FollowsHost { get { return Time.realtimeSinceStartup<leaseUntil; } }

        internal string Frame(){
            var manager=WeatherManager.main;
            if(!manager)return ".";
            var profile=manager.GetCurrentWeatherProfile();
            var weather=manager.GetTargetWeather();
            string profileName=profile?profile.name:"";
            if(weather==null || !weather.eventData || weather.parameters==null)return ".";
            if(weather==sent && profileName==sentProfile)return packet;
            var p=weather.parameters;
            using(var buffer=new MemoryStream())
            using(var writer=new BinaryWriter(buffer)){
                writer.Write(profileName);
                writer.Write(weather.eventData.weatherId);
                foreach(float value in new[]{p.temperature,p.windSpeed,p.windDir,p.cloudCoverage,p.fogDensity,p.fogHeight,
                    p.smokinessIntensity,p.snowIntensity,p.rainIntensity,p.hailIntensity,p.lightningIntensity,p.meteorIntensity,p.auroraBorealisIntensity})
                    writer.Write(value);
                packet=Convert.ToBase64String(buffer.ToArray());
            }
            sent=weather;sentProfile=profileName;
            return packet;
        }
        internal void Receive(string value,bool nearby){
            var manager=WeatherManager.main;
            if(!manager || value.Length>384 || value=="."){leaseUntil=0;return;}
            var profile=manager.GetCurrentWeatherProfile();
            string profileName=profile?profile.name:"";
            if(manager.allWeatherEventDatas==null)return;
            if((string.IsNullOrEmpty(sentOrigin)?nearby:profileName==sentOrigin) && value==lastPacket && manager.GetTargetWeather()==applied && profileName==sentProfile){
                leaseUntil=Time.realtimeSinceStartup+2;return;
            }
            try{
                using(var stream=new MemoryStream(Convert.FromBase64String(value)))
                using(var reader=new BinaryReader(stream)){
                    string origin=reader.ReadString();
                    if(origin.Length==0?!nearby:origin!=profileName){leaseUntil=0;return;}
                    string id=reader.ReadString();
                    if(stream.Length-stream.Position!=52)return;
                    var data=Array.Find(manager.allWeatherEventDatas,d=>d && d.weatherId==id);
                    if(!data)return;
                    var f=new float[13];
                    for(int i=0;i<f.Length;i++){
                        f[i]=reader.ReadSingle();
                        if(float.IsNaN(f[i]) || float.IsInfinity(f[i]) || Mathf.Abs(f[i])>100000)return;
                    }
                    var current=manager.GetTargetWeather();
                    if(current==null)return;
                    var weather=new WeatherEvent(current);
                    weather.eventData=data;
                    weather.parameters=new WeatherParameters{temperature=f[0],windSpeed=f[1],windDir=f[2],cloudCoverage=f[3],
                        fogDensity=f[4],fogHeight=f[5],smokinessIntensity=f[6],snowIntensity=f[7],rainIntensity=f[8],
                        hailIntensity=f[9],lightningIntensity=f[10],meteorIntensity=f[11],auroraBorealisIntensity=f[12]};
                    setTarget.Invoke(manager,new object[]{weather,true});
                    applied=weather;lastPacket=value;sentOrigin=origin;sentProfile=profileName;leaseUntil=Time.realtimeSinceStartup+2;
                }
            }catch(FormatException){}catch(IOException){}
        }
    }
    [HarmonyPatch(typeof(WeatherManager),"AdvanceSimulation")]
    static class GuestWeatherForecast
    {
        static bool Prefix(){return Expedition.Active==null || !Expedition.Active.Weather.FollowsHost;}
    }
}
