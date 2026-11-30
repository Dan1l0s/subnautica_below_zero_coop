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
        bool showLan,joining,blockedRaycasts,oldInteractable,oldRaycasts;
        CanvasGroup gatedCanvas;
        float retryLan;
        string lanMessage="",joinAddress="",joinCode="";
        Vector2 listScroll;
        void CloseLan(){
            if(browser!=null){browser.Dispose();browser=null;}
            if(advertiser!=null){advertiser.Dispose();advertiser=null;}
            showLan=false;ReleaseCanvas();
        }
        void ReleaseCanvas(){
            if(blockedRaycasts && gatedCanvas){gatedCanvas.interactable=oldInteractable;gatedCanvas.blocksRaycasts=oldRaycasts;}
            gatedCanvas=null;blockedRaycasts=false;
        }
        void SetBrowser(bool open){
            showLan=open;lanMessage="";
            if(!open){if(browser!=null){browser.Dispose();browser=null;}ReleaseCanvas();}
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
            button.onClick.AddListener(()=>SetBrowser(true));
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
                    if(!joining && Input.GetKeyDown(KeyCode.Escape))SetBrowser(false);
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
        static readonly System.Reflection.FieldInfo canvasField=AccessTools.Field(typeof(uGUI_MainMenu),"canvasGroup");
        internal static bool MenuReady(uGUI_MainMenu main){
            if(!main || !main.isActiveAndEnabled || FlashingLightsDisclaimer.IsShownSafe || !SaveLoadManager.main ||
                SaveLoadManager.main.isLoading || WaitScreen.IsWaiting)return false;
            var input=raycasterField.GetValue(main) as Behaviour;
            return input && input.isActiveAndEnabled && main.primaryOptions && main.primaryOptions.isActiveAndEnabled;
        }
        GUIStyle panelStyle,titleStyle,primaryStyle,secondaryStyle,fieldStyle;
        Texture2D panelTexture,buttonTexture,accentTexture,fieldTexture;
        static Texture2D Solid(Color32 colour){
            var tex=new Texture2D(1,1);tex.SetPixel(0,0,colour);tex.Apply();return tex;
        }
        static GUIStyle ButtonStyle(Texture2D background,Color text){
            var style=new GUIStyle(GUI.skin.button);
            style.normal.background=background;style.normal.textColor=text;style.fontSize=15;
            style.hover.background=background;style.hover.textColor=Color.white;style.border=new RectOffset();
            style.padding=new RectOffset(10,10,4,4);return style;
        }
        void MenuStyles(){
            if(panelStyle!=null)return;
            panelTexture=Solid(new Color32(13,32,47,255));buttonTexture=Solid(new Color32(32,66,84,255));
            accentTexture=Solid(new Color32(82,218,197,255));fieldTexture=Solid(new Color32(22,48,64,255));
            panelStyle=new GUIStyle();panelStyle.normal.background=panelTexture;panelStyle.padding=new RectOffset(22,22,16,16);
            titleStyle=new GUIStyle(GUI.skin.label){fontSize=23,fontStyle=FontStyle.Bold};
            primaryStyle=ButtonStyle(accentTexture,new Color32(4,30,40,255));secondaryStyle=ButtonStyle(buttonTexture,Color.white);
            fieldStyle=new GUIStyle(GUI.skin.textField){fontSize=15,padding=new RectOffset(8,8,5,5),border=new RectOffset()};
            fieldStyle.normal.background=fieldTexture;fieldStyle.focused.background=fieldTexture;
        }
        void DisposeMenuStyles(){
            foreach(var tex in new[]{panelTexture,buttonTexture,accentTexture,fieldTexture})if(tex)Destroy(tex);
        }
        void DrawLan(){
            var main=uGUI_MainMenu.main;
            if(!MenuReady(main))return;MenuStyles();
            float scale=Mathf.Clamp(Screen.height/820f,.72f,1.5f);
            var previous=GUI.matrix;GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
            try{
                float w=Screen.width/scale,h=Screen.height/scale;
                if(!showLan){
                    if(!multiplayerButton && GUI.Button(new Rect(w-225,24,200,42),"Мультиплеер",secondaryStyle))SetBrowser(true);
                    if(launch!=null && launch[0]=="host"){GUI.Box(new Rect(w-345,72,320,72),"Выберите или создайте мир хоста");if(launch.Length>3 && launch[3]=="open")GUI.Label(new Rect(w-315,106,280,32),"Вход из локальной сети без пароля");else if(GUI.Button(new Rect(w-333,104,296,32),"Скопировать код   "+launch[2]))GUIUtility.systemCopyBuffer=launch[2];}
                    return;
                }
                if(!blockedRaycasts){
                    gatedCanvas=canvasField.GetValue(main) as CanvasGroup;
                    if(gatedCanvas){oldInteractable=gatedCanvas.interactable;oldRaycasts=gatedCanvas.blocksRaycasts;gatedCanvas.interactable=false;gatedCanvas.blocksRaycasts=false;blockedRaycasts=true;}
                }
                float width=Mathf.Min(490,w-32),height=Mathf.Min(540,h-22);
                GUILayout.BeginArea(new Rect((w-width)/2,(h-height)/2,width,height),panelStyle);
                GUILayout.Label("DIVE LINK  /  BELOW ZERO");GUILayout.Label("Мультиплеер",titleStyle);
                GUILayout.Space(8);GUI.enabled=!joining;
                createOpen=GUILayout.Toggle(createOpen,"Вход без пароля для локальной сети");
                if(GUILayout.Button("Создать сессию хоста",secondaryStyle,GUILayout.Height(33)))PrepareHost();
                GUILayout.Space(8);GUILayout.Label("Игры в локальной сети");
                listScroll=GUILayout.BeginScrollView(listScroll,GUILayout.Height(98));
                var rows=browser==null?new LanBrowser.Session[0]:browser.Sessions;
                if(rows.Length==0)GUILayout.Label("Идёт поиск. Если хоста нет в списке, введите его IPv4.");
                foreach(var row in rows){
                    GUI.enabled=!joining && !row.Full;
                    if(GUILayout.Button(row.Address+"     "+(row.Full?"2/2   Занято":row.OpenInvite!=null?"1/2   Войти без пароля":"1/2   По коду"),secondaryStyle)){
                        joinAddress=row.Address.ToString();
                        if(row.OpenInvite!=null)StartCoroutine(JoinOpen(main,row.OpenInvite));
                    }
                }
                GUILayout.EndScrollView();GUI.enabled=!joining;
                GUILayout.Label("IPv4 хоста");joinAddress=GUILayout.TextField(joinAddress,48,fieldStyle);
                GUILayout.Label("Код приглашения");joinCode=GUILayout.TextField(joinCode,16,fieldStyle);
                GUILayout.Space(6);GUILayout.Label(lanMessage);
                if(GUILayout.Button("Подключиться",primaryStyle,GUILayout.Height(34)))StartCoroutine(JoinFromMenu(main));
                if(GUILayout.Button("Назад",secondaryStyle)){launch=null;SetBrowser(false);}
                GUI.enabled=true;GUILayout.EndArea();
            }finally{GUI.matrix=previous;}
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
