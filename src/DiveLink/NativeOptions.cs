using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    public sealed partial class DivePlugin {
        uGUI_OptionsPanel options;
        int sessionTab;
        bool selectSession;
        string optionState;
        float nextOptions;
        static readonly System.Reflection.MethodInfo visibleTab=AccessTools.Method(typeof(uGUI_TabbedControlsPanel),"SetVisibleTab");
        static readonly System.Reflection.MethodInfo clearTab=AccessTools.Method(typeof(uGUI_TabbedControlsPanel),"ClearTab");
        static readonly System.Reflection.FieldInfo currentTab=AccessTools.Field(typeof(uGUI_TabbedControlsPanel),"currentTab");

        void OpenBrowser(uGUI_MainMenu main){
            selectSession=true;SetBrowser(true);main.OnButtonOptions();
        }
        void OpenSessionOptions(){
            var pause=IngameMenu.main;
            if(options && options.isActiveAndEnabled && (int)currentTab.GetValue(options)==sessionTab && pause.selected){pause.Close();return;}
            if(!pause.selected){if(!pause.canBeOpen)return;pause.Open();}
            var panel=pause.GetComponentInChildren<uGUI_OptionsPanel>(true);
            if(!panel)return;
            var screen=panel.transform;
            while(screen.parent && screen.parent!=pause.transform)screen=screen.parent;
            if(screen.parent!=pause.transform)return;
            selectSession=true;pause.ChangeSubscreen(screen.name);
            if(options && options.isActiveAndEnabled)SelectSessionTab();
        }
        void SelectSessionTab(){
            visibleTab.Invoke(options,new object[]{sessionTab});selectSession=false;
        }
        [HarmonyPatch(typeof(uGUI_OptionsPanel),"AddTabs")]
        static class SessionOptionsTab{
            static void Postfix(uGUI_OptionsPanel __instance){
                var mod=UnityEngine.Object.FindObjectOfType<DivePlugin>();if(!mod)return;
                mod.options=__instance;mod.sessionTab=__instance.AddTab("Мультиплеер");
                mod.optionState=null;mod.nextOptions=0;
                mod.FillSessionTab();
                mod.optionState=mod.OptionsState();
            }
        }
        void Option(string label,Action click){options.AddButton(sessionTab,label,()=>click());}
        void Title(string label){options.AddHeading(sessionTab,label);}
        void EditOption(string label,string value,int max,Action<string> commit){
            Option(label+"  "+value,()=>uGUI.main.userInput.RequestString(label,"Готово",value,max,s=>{commit(s);optionState=null;}));
        }
        void TickOptions(){
            if(!options || !options.isActiveAndEnabled){
                if(showLan && !joining && !selectSession)SetBrowser(false);
                return;
            }
            if(selectSession)SelectSessionTab();
            bool visible=(int)currentTab.GetValue(options)==sessionTab;
            if(!Player.main && !joining && visible!=showLan)SetBrowser(visible);
            if(!visible || Time.realtimeSinceStartup<nextOptions)return;
            nextOptions=Time.realtimeSinceStartup+.25f;
            string state=OptionsState();
            if(state==optionState)return;
            optionState=state;clearTab.Invoke(options,new object[]{sessionTab});FillSessionTab();
        }
        string OptionsState(){
            return (link==null?"-":link.Code+link.Visible)+error+vaultNotice+lanMessage+joining+createOpen+joinAddress+joinCode+
                (browser==null?"":string.Join(",",browser.Sessions.Select(r=>r.Address+"/"+r.Full+"/"+r.OpenInvite).ToArray()));
        }
        void FillSessionTab(){
            if(!Player.main){
                var main=uGUI_MainMenu.main;if(!main)return;
                options.AddToggleOption(sessionTab,"Вход без пароля для локальной сети",createOpen,b=>createOpen=b,"");
                Option("Создать сессию хоста",()=>{PrepareHost();main.CloseRightSide();main.ShowPrimaryOptions(true);
                    ErrorMessage.AddMessage("Выберите мир хоста");});
                Title("Игры в локальной сети");
                var rows=browser==null?new LanBrowser.Session[0]:browser.Sessions;
                foreach(var row in rows){
                    if(row.Full){Title(row.Address+"   2/2");continue;}
                    Option(row.Address+(row.OpenInvite==null?"   По коду":"   Войти без пароля"),()=>{
                        if(joining)return;joinAddress=row.Address.ToString();if(row.OpenInvite!=null)StartCoroutine(JoinOpen(main,row.OpenInvite));
                    });
                }
                EditOption("IPv4 хоста",joinAddress,48,s=>joinAddress=s);
                EditOption("Код приглашения",joinCode,16,s=>joinCode=s);
                Option("Подключиться",()=>{if(!joining)StartCoroutine(JoinFromMenu(main));});
                if(lanMessage.Length>0)Title(lanMessage);
            }else if(link==null){
                Option("Создать сессию",()=>StartLink(true));
                EditOption("IPv4 хоста",address,48,s=>address=s);
                EditOption("Код приглашения",code,16,s=>code=s);
                Option("Подключиться",()=>StartLink(false));
            }else{
                Title(link.Visible?"Напарник на связи":"Ожидание напарника");
                if(hosting){
                    Title("IPv4   "+localAddresses);
                    Option("Скопировать код   "+link.Code,()=>{GUIUtility.systemCopyBuffer=link.Code;ErrorMessage.AddMessage("Код скопирован");});
                    if(SharedStation.Active!=null)SharedStation.Active.Moderation(Option);
                }
                if(SharedStation.Active!=null)SharedStation.Active.StorageOptions(Option);
                Option("Отключиться",StopLink);
            }
            if(!string.IsNullOrEmpty(error))Title(error);
            if(!string.IsNullOrEmpty(vaultNotice))Title(vaultNotice);
        }
    }
}
