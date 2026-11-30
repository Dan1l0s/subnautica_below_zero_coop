using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using System.Linq;

namespace BelowZeroDive {
    public sealed partial class DivePlugin {
        LanBrowser browser,advertiser;
        bool createOpen;
        bool showLan,joining;
        float retryLan;
        string lanMessage="",joinAddress="",joinCode="";
        void CloseLan(){
            if(browser!=null){browser.Dispose();browser=null;}
            if(advertiser!=null){advertiser.Dispose();advertiser=null;}
            showLan=false;
        }
        void SetBrowser(bool open){
            showLan=open;lanMessage="";
            if(!open){if(browser!=null){browser.Dispose();browser=null;}}
        }
        Button multiplayerButton;
        void AttachMenuButton(uGUI_MainMenu main){
            if((multiplayerButton && multiplayerButton.transform.IsChildOf(main.primaryOptions.transform)) || !MenuReady(main))return;
            var options=main.primaryOptions.GetComponentsInChildren<Button>(false);
            var source=options.FirstOrDefault(b=>b.GetComponentInChildren<TMPro.TMP_Text>(true));
            if(!source)return;
            var button=Instantiate(source,source.transform.parent,false);
            button.name="DiveLinkMultiplayer";
            button.onClick=new Button.ButtonClickedEvent();
            button.onClick.AddListener(()=>OpenBrowser(main));
            foreach(var localized in button.GetComponentsInChildren<uGUI_LocalizeText>(true))localized.enabled=false;
            button.GetComponentInChildren<TMPro.TMP_Text>(true).text="Мультиплеер";
            var siblings=options.Where(b=>b.transform.parent==source.transform.parent).ToArray();
            if(source.transform.parent.GetComponent<LayoutGroup>()){
                button.transform.SetSiblingIndex(source.transform.GetSiblingIndex()+1);
            }else{
                var ordered=siblings.OrderByDescending(b=>b.transform.localPosition.y).ToArray();
                var last=ordered[ordered.Length-1].transform;
                float gap=ordered.Length>1?ordered[ordered.Length-2].transform.localPosition.y-last.localPosition.y:0;
                button.transform.localPosition=last.localPosition-Vector3.up*(gap>0?gap:((RectTransform)last).rect.height);
            }
            multiplayerButton=button;
        }
        void TickLan(){
            var main=uGUI_MainMenu.main;
            if(main && main.primaryOptions && main.primaryOptions.isActiveAndEnabled)AttachMenuButton(main);
            if(Player.main && showLan && (!main || !main.isActiveAndEnabled))SetBrowser(false);
            try{
                if(link!=null && hosting && Player.main){
                    if(advertiser==null && Time.realtimeSinceStartup>=retryLan)advertiser=new LanBrowser(true,DiveLink.Port);
                    if(advertiser!=null)advertiser.Tick(true,link.Visible,launch!=null && launch.Length>3 && launch[0]=="host" && launch[3]=="open"?link.Code:null);
                }else if(advertiser!=null){advertiser.Dispose();advertiser=null;}
                if(showLan){
                    if(browser==null && Time.realtimeSinceStartup>=retryLan)browser=new LanBrowser(false,DiveLink.Port);
                    if(browser!=null)browser.Tick(false,false);

                }
            }catch(SocketException ex){
                if(advertiser!=null){advertiser.Dispose();advertiser=null;}
                if(browser!=null){browser.Dispose();browser=null;}
                retryLan=Time.realtimeSinceStartup+5;
                lanMessage="Поиск LAN недоступен. Можно ввести IPv4 вручную.";
                Logger.LogWarning("LAN discovery: "+ex.SocketErrorCode);
            }
        }
        void PrepareHost(){
            byte[] bytes=new byte[8];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
            launch=new[]{ "host","127.0.0.1",BitConverter.ToString(bytes).Replace("-",""),createOpen?"open":"private" };
            SetBrowser(false);
        }
        static readonly System.Reflection.FieldInfo raycasterField=AccessTools.Field(typeof(uGUI_MainMenu),"graphicRaycaster");
        internal static bool MenuReady(uGUI_MainMenu main){
            if(!main || !main.isActiveAndEnabled || FlashingLightsDisclaimer.IsShownSafe || !SaveLoadManager.main ||
                SaveLoadManager.main.isLoading || WaitScreen.IsWaiting)return false;
            var input=raycasterField.GetValue(main) as Behaviour;
            return input && input.isActiveAndEnabled && main.primaryOptions && main.primaryOptions.isActiveAndEnabled;
        }
        IEnumerator JoinOpen(uGUI_MainMenu main,string invite){
            joinCode=invite;
            try{yield return JoinFromMenu(main);}finally{joinCode="";}
        }
        IEnumerator JoinFromMenu(uGUI_MainMenu main){
            if(joining)yield break;
            IPAddress ip;string invite=joinCode.Trim().ToUpperInvariant();
            if(!IPAddress.TryParse(joinAddress.Trim(),out ip) || ip.AddressFamily!=AddressFamily.InterNetwork ||
               !System.Text.RegularExpressions.Regex.IsMatch(invite,@"\A[0-9A-F]{16}\z")){
                lanMessage="Введите IPv4 хоста и 16 символов приглашения.";yield break;
            }
            if(browser!=null && Array.Exists(browser.Sessions,s=>s.Address.Equals(ip)&&s.Full)){lanMessage="В этой сессии уже два игрока.";yield break;}
            var storage=PlatformUtils.main==null?null:PlatformUtils.main.GetUserStorage() as UserStoragePC;
            if(storage==null){lanMessage="Дождитесь загрузки профиля.";yield break;}
            string saves=(string)AccessTools.Field(typeof(UserStoragePC),"savePath").GetValue(storage);
            string config=Path.Combine(Paths.ConfigPath,"DiveLink");int port=DiveLink.Port;
            joining=true;lanMessage="Проверяю приглашение и сохранение...";
            try{
                string settings=null;
                var task=Task.Run(()=>{var copy=GuestVault.Join(ip,port,invite,GuestInstall.Account(),out settings);
                    return copy==null?null:GuestInstall.Resume(copy,saves,config);});
                while(!task.IsCompleted)yield return null;
                if(task.IsFaulted){lanMessage=task.Exception.GetBaseException().Message;yield break;}
                if(!main || Player.main || SaveLoadManager.main.isLoading)yield break;
                var modeFields=settings.Split(new[]{'|'},2);GameModePresetId mode;
                if(modeFields.Length!=2 || !Enum.TryParse(modeFields[0],out mode)){lanMessage="Не удалось прочитать режим хоста.";yield break;}
                var options=JsonUtility.FromJson<GameOptions>(modeFields[1]);
                string slot=task.Result;launch=slot==null?new[]{"join",ip.ToString(),invite}:new[]{"join",ip.ToString(),invite,slot};
                SetBrowser(false);
                if(slot!=null)yield return Start();
                else AccessTools.Method(typeof(uGUI_MainMenu),"StartNewGameAsync").Invoke(main,new object[]{mode,options});
            }finally{joining=false;}
        }
    }
}
