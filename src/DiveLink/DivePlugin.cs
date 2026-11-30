using System;
using System.Net;
using System.Net.Sockets;
using BepInEx;
using UnityEngine;

namespace BelowZeroDive
{
    [BepInPlugin("local.belowzero.divelink", "Dive Link", "0.23.9")]
    public sealed partial class DivePlugin : BaseUnityPlugin
    {
        DiveLink link;
        DiverBody body;
        bool menu, hosting, wasInWorld;
        float nextTick;
        string address = "127.0.0.1", code = "", error = "";
        string hostCode; bool automatic; string[] launch;
        void Awake() { Camera.onPreCull+=AlignCabinView;new HarmonyLib.Harmony("local.belowzero.divelink.harvest").PatchAll(typeof(DivePlugin).Assembly);
            string file=System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DiveLinkLaunch.txt");
            if(System.IO.File.Exists(file)){ launch=System.IO.File.ReadAllLines(file); System.IO.File.Delete(file); }
            Logger.LogInfo("Dive Link ready. Press F6 in a loaded world."); }
        System.Collections.IEnumerator Start(){
            if(launch==null || launch.Length!=4 || launch[0]!="join" || !System.Text.RegularExpressions.Regex.IsMatch(launch[3],@"\Aslot[0-9]{4,8}\z"))yield break;
            uGUI_MainMenu mainMenu=null;
            while(!Player.main && (!(mainMenu=FindObjectOfType<uGUI_MainMenu>())||!SaveLoadManager.main||PlatformUtils.main==null))yield return null;
            if(Player.main)yield break;
            yield return SaveLoadManager.main.LoadSlotsAsync();
            var info=SaveLoadManager.main.GetGameInfo(launch[3]);
            if(info==null||Player.main||SaveLoadManager.main.isLoading)yield break;
            var loader=(System.Collections.IEnumerator)HarmonyLib.AccessTools.Method(typeof(uGUI_MainMenu),"LoadGameAsync").Invoke(mainMenu,
                new object[]{launch[3],info.session,info.changeSet,info.gameModePresetId,info.gameOptions,info.storyVersion});
            yield return loader;
        }
        void AlignCabinView(Camera camera){if(Fleet.Active!=null && camera==MainCamera.camera)Fleet.Active.AlignPilot(true);}
        void FixedUpdate(){if(Fleet.Active!=null)Fleet.Active.AlignPilot();}
        void LateUpdate(){if(Wildlife.Active!=null)Wildlife.Active.Animate();if(body!=null)body.Tick();if(Fleet.Active!=null)Fleet.Active.FollowFloor();}
        void Update()
        {
            TickLan();
            ReportVault();
            bool inWorld = Player.main != null;
            if (!inWorld && wasInWorld) { StopLink(); launch=null;menu = false; }
            if (!inWorld) automatic=false;
            wasInWorld = inWorld;
            if (inWorld && !automatic && launch!=null && launch.Length>=3 && SaveLoadManager.main!=null &&
                !SaveLoadManager.main.isLoading && !WaitScreen.IsWaiting && LargeWorldStreamer.main && LargeWorldStreamer.main.IsReady() && !string.IsNullOrEmpty(SaveLoadManager.main.GetCurrentSlot()))
            {
                automatic=true; address=launch[1];code=launch[2];hostCode=launch[0]=="host"?code:null;
                StartLink(launch[0]=="host");
                if(link==null)menu=true;
            }
            if(inWorld && Harvest.Active!=null)Harvest.Active.Update();
            if(inWorld && Expedition.Active!=null)Expedition.Active.Tick();
            if(inWorld && SharedStation.Active!=null){SharedStation.Active.Update();if(Construction.Active!=null)Construction.Active.Tick(SharedStation.Active.WorldId);if(Fleet.Active!=null)Fleet.Active.Update(SharedStation.Active.WorldId);}
            if(link!=null && link.Denied!=null){error=link.Denied;StopLink();menu=true;}
            if(inWorld && IngameMenu.main && Input.GetKeyDown(KeyCode.F6)){
                if(IngameMenu.main.selected)IngameMenu.main.Close();
                else if(IngameMenu.main.canBeOpen)IngameMenu.main.Open();
                menu=false;
            }
            if (!inWorld || link == null) return;
            bool send=Time.realtimeSinceStartup>=nextTick;
            if(send)nextTick=Time.realtimeSinceStartup+.1f;
            Vector3 v = Player.main.transform.position;
            link.LocalAlive=Player.main.IsAlive();
            try { link.Tick(new Position(v.x, v.y, v.z),send); }
            catch (SocketException e) { error = e.Message; menu = true; }
        }

        void StopLink() {CloseLan();UnwatchBag();lastArrival=null;nextArrival=0;if(guestBackup!=null){StopCoroutine(guestBackup);guestBackup=null;}if(vault!=null){vault.Dispose();vault=null;}vaultNotice="";if(body!=null){body.Dispose();body=null;}if(Wildlife.Active!=null)Wildlife.Active.Clear();Wildlife.Active=null;Expedition.Active=null;if(Construction.Active!=null){Construction.Active.Dispose();Construction.Active=null;}if(Fleet.Active!=null){Fleet.Active.Dispose();Fleet.Active=null;} if(SharedStation.Active!=null){SharedStation.Active.Dispose();SharedStation.Active=null;} if(Harvest.Active!=null)Harvest.Active.ClearPopulation();Harvest.Active=null; if (link != null) link.Dispose(); link = null; }
        void OnDestroy() { Camera.onPreCull-=AlignCabinView;StopLink();DisposeMenuStyles(); }
        void OnGUI()
        {
            if(!Player.main || MenuReady(uGUI_MainMenu.main)){DrawLan();return;}
            if (Player.main.cinematicModeActive || (uGUI.main && uGUI.main.intro && uGUI.main.intro.showing)) return;
            if (link != null && link.Visible && link.RemoteAlive && Camera.main != null)
            {
                Position r = link.Remote;
                Vector3 v = new Vector3(r.X, r.Y, r.Z);
                Vector3 p = Camera.main.WorldToScreenPoint(v);
                if (p.z > 0 && (body==null || !body.Visible || (Player.main.transform.position-v).sqrMagnitude>100))
                    GUI.Box(new Rect(p.x - 70, Screen.height - p.y - 12, 140, 25),
                        "Напарник  " + Vector3.Distance(Player.main.transform.position, v).ToString("0") + " м");
            }
            if(Expedition.Active!=null)Expedition.Active.ScenePrompt();
            if(SharedStation.Active!=null)SharedStation.Active.Draw();
            bool paused=IngameMenu.main!=null && IngameMenu.main.selected;
            if(!menu && !paused)return;
            if(!paused && menu && IngameMenu.main && IngameMenu.main.canBeOpen){IngameMenu.main.Open();menu=false;}
            GUILayout.BeginArea(sessionPanel, GUI.skin.box);
            GUILayout.Label("Dive Link 0.23.9");
            if (link == null)
            {
                if (GUILayout.Button("Создать сессию")) StartLink(true);
                GUILayout.Label("IPv4 хоста"); address = GUILayout.TextField(address, 48);
                GUILayout.Label("Код от хоста"); code = GUILayout.TextField(code, 16);
                if (GUILayout.Button("Подключиться")) StartLink(false);
            }
            else
            {
                if(Harvest.Active!=null)GUILayout.Label(Harvest.Active.Status);
                GUILayout.Label(link.Visible ? "Напарник на связи" : "Ожидание напарника...");
                if (hosting)
                {
                    SharedStation.Active.Moderation();
                    GUILayout.Label("Код: " + link.Code);
                    if(GUILayout.Button(Time.realtimeSinceStartup<copiedUntil?"Код скопирован":"Скопировать код")){
                        GUIUtility.systemCopyBuffer=link.Code;copiedUntil=Time.realtimeSinceStartup+2;
                    }
                    GUILayout.Label("IPv4: " + localAddresses);
                }
                if (GUILayout.Button("Отключиться")) StopLink();
            }
            if(vaultNotice.Length>0)GUILayout.Label(vaultNotice);
            if (error.Length > 0) GUILayout.Label(error);
            GUILayout.EndArea();
        }

        float copiedUntil;
        static readonly Rect sessionPanel=new Rect(15,60,380,295);
        // IMGUI receives these clicks separately. Keep the game's UI module from
        // treating the same mouse press as a click outside the pause menu.
        [HarmonyLib.HarmonyPatch(typeof(FPSInputModule),"Process")]
        static class SessionPanelInput{
            static bool Prefix(){
                if(!IngameMenu.main || !IngameMenu.main.selected || !Player.main)return true;
                var p=Input.mousePosition;
                return !sessionPanel.Contains(new Vector2(p.x,Screen.height-p.y)) ||
                    !(Input.GetMouseButton(0) || Input.GetMouseButtonUp(0));
            }
        }

        static string StorageSlot(){
            var saves=SaveLoadManager.main;
            string slot=saves.GetCurrentSlot();
            if(string.IsNullOrEmpty(slot) || slot!=System.IO.Path.GetFileName(slot))throw new System.IO.IOException("Нужен игровой слот.");
            long started=(long)HarmonyLib.AccessTools.Field(typeof(SaveLoadManager),"firstStart").GetValue(saves);
            if(started<=0)throw new System.IO.IOException("Мир ещё загружается.");
            string identity=started.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string directory=System.IO.Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink",slot);
            string marker=System.IO.Path.Combine(directory,"native-start.id");
            if(!System.IO.File.Exists(marker)){
                // An unsaved new game can reuse the number of a deleted legacy save.
                bool previous=System.IO.Directory.Exists(directory) && saves.GetGameInfo(slot)==null;
                System.IO.Directory.CreateDirectory(directory);
                CargoStore.Publish(marker,previous?"legacy":identity);
            }
            return System.IO.File.ReadAllText(marker)==identity?slot:slot+"-"+identity;
        }
        string localAddresses = "";
        void StartLink(bool host)
        {
            try
            {
                if (host)
                {
                    var addresses = Array.FindAll(Dns.GetHostAddresses(Dns.GetHostName()), a => a.AddressFamily == AddressFamily.InterNetwork);
                    localAddresses = string.Join(", ", Array.ConvertAll(addresses, a => a.ToString()));
                }
                link = host ? DiveLink.Host(hostCode) : DiveLink.Join(address, code);
                string slot=StorageSlot();
                Harvest.Active=new Harvest(link,host,slot,this);
                var station=new SharedStation(link,host,slot,this);
                SharedStation.Active=station;var fleet=new Fleet(host,link,this,slot);Fleet.Active=fleet;var builds=new Construction(host,this,link,slot);Construction.Active=builds;
                var expedition=new Expedition(host,link,slot);Expedition.Active=expedition;
                var wildlife=new Wildlife(host,link,this);Wildlife.Active=wildlife;
                body=new DiverBody();
                var harvestOut=link.Outgoing;var harvestIn=link.Incoming;
                link.Outgoing=()=>{
                    string state=harvestOut()+"#"+station.Outgoing()+"#"+station.FriendOut()+"#"+fleet.Out()+"#"+builds.Out()+"#"+expedition.Out()+"#"+wildlife.Frame();
                    if(!link.Visible)return state;
                    string pose=body.Pose(link.Remote);
                    return state.Length+pose.Length+1<=DiveLink.MaxPayload?state+"#"+pose:state;
                };
                link.Incoming=data=>{var f=data.Split('#');if(f.Length>=5 && f.Length<=8){harvestIn(f[0]);station.Incoming(f[1]);station.FriendIn(f[2]);fleet.In(f[3]);builds.In(f[4]);if(f.Length>=6)expedition.In(f[5]);if(f.Length>=7)wildlife.Receive(f[6]);if(f.Length==8)body.Read(link.RemoteAlive?f[7]:"dead",link.Remote);}};
                StartVault(host,slot,station);
                hosting = host;
                error = "";
            }
            catch (Exception e) { Logger.LogError(e); StopLink(); error = e.Message; }
        }
    }
}
