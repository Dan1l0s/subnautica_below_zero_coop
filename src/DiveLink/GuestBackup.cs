using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class DivePlugin
    {
        GuestVault vault;
        Coroutine guestBackup;
        ItemsContainer watchedBag;
        Equipment watchedEquipment;
        bool bagChanged;
        void BagChanged(InventoryItem item){
            bagChanged=true;
        }
        void WatchBag(){
            if(Inventory.main==null || Inventory.main.container==watchedBag && Inventory.main.equipment==watchedEquipment)return;
            UnwatchBag();
            watchedBag=Inventory.main.container;watchedEquipment=Inventory.main.equipment;
            if(watchedBag!=null){watchedBag.onAddItem+=BagChanged;watchedBag.onRemoveItem+=BagChanged;}
            if(watchedEquipment!=null){watchedEquipment.onAddItem+=BagChanged;watchedEquipment.onRemoveItem+=BagChanged;}
        }
        void UnwatchBag(){
            if(watchedBag!=null){watchedBag.onAddItem-=BagChanged;watchedBag.onRemoveItem-=BagChanged;watchedBag=null;}
            if(watchedEquipment!=null){watchedEquipment.onAddItem-=BagChanged;watchedEquipment.onRemoveItem-=BagChanged;watchedEquipment=null;}
            bagChanged=false;
        }
        string vaultNotice="";
        void StartVault(bool host,string slot,SharedStation station){
            string root=Path.Combine(BepInEx.Paths.ConfigPath,"DiveLink");
            if(host){
                var connection=link;
                vaultDir=Path.Combine(root,slot,"guest-checkpoints",station.WorldId);
                var options=(GameOptions)AccessTools.Field(typeof(GameOptionsManager),"options").GetValue(GameModeManager.GetCurrentGameOptionsManager());
                string settings=GameModeManager.GetCurrentPresetId()+"|"+JsonUtility.ToJson(options);
                vault=new GuestVault(vaultDir,()=>connection.Code,DiveLink.Port,settings);
                guestBackup=StartCoroutine(CheckpointHost());
            }else guestBackup=StartCoroutine(BackupGuest(slot,root));
        }
        string vaultDir,lastArrival;
        float nextArrival;
        string vaultProblem;
        void ReportVault(){if(vault!=null && vault.Error!=vaultProblem){vaultProblem=vault.Error;vaultNotice=vaultProblem??"";Logger.LogWarning(vaultNotice);}}
        internal void RecordArrival(string profile,string state){
            Guid id;
            if(vault==null || Time.realtimeSinceStartup<nextArrival || !Guid.TryParseExact(profile,"N",out id) || !Fleet.ValidArrival(state))return;
            nextArrival=Time.realtimeSinceStartup+.5f;
            string text=SharedStation.Active.WorldId+"\n"+state;
            if(profile+"|"+text==lastArrival)return;
            try{Fleet.ReplaceRecord(Path.Combine(vaultDir,id.ToString("N")+".arrival"),text);lastArrival=profile+"|"+text;}
            catch(IOException e){vaultNotice=e.Message;}
        }
        IEnumerator CheckpointHost(){
            var storage=PlatformUtils.main.GetUserStorage() as UserStoragePC;if(storage==null)yield break;
            string saves=(string)AccessTools.Field(typeof(UserStoragePC),"savePath").GetValue(storage);
            var info=Path.Combine(saves,SaveLoadManager.main.GetCurrentSlot(),"gameinfo.json");
            while(true){
                yield return new WaitForSecondsRealtime(3);
                if(!Player.main||!Player.main.IsAlive()||Player.main.cinematicModeActive||WaitScreen.IsWaiting ||
                    !SaveLoadManager.main||SaveLoadManager.main.isLoading||SaveLoadManager.main.isSaving)continue;
                if(File.Exists(info) && (DateTime.UtcNow-File.GetLastWriteTimeUtc(info)).TotalSeconds<120)continue;
                yield return SaveCheckpoint();
            }
        }
        IEnumerator SaveCheckpoint(){
            Texture2D shot=null;bool owns=false;
            if(!Application.isBatchMode && IngameMenu.main){
                yield return new WaitForEndOfFrame();
                if(!SaveLoadManager.main||SaveLoadManager.main.isLoading||SaveLoadManager.main.isSaving)yield break;
                try{
                    AccessTools.Method(typeof(IngameMenu),"CaptureSaveScreenshot").Invoke(IngameMenu.main,null);
                    shot=(Texture2D)AccessTools.Field(typeof(IngameMenu),"saveScreenshotScaled").GetValue(IngameMenu.main);
                }catch(Exception e){Logger.LogDebug(e.Message);}
            }
            if(!shot){shot=new Texture2D(2,2);owns=true;}
            var manager=SaveLoadManager.main;
            manager.NotifySaveInProgress(true);
            try{
                var temp=manager.SaveToTemporaryStorageAsync(shot);yield return temp;
                if((int)temp.GetResult().error==0){
                    var disk=manager.SaveToDeepStorageAsync();yield return disk;
                    if((int)disk.GetResult().error!=0)vaultNotice=disk.GetResult().errorMessage;
                }else vaultNotice=temp.GetResult().errorMessage;
            }finally{if(manager)manager.NotifySaveInProgress(false);if(owns)Destroy(shot);}
        }
        IEnumerator BackupGuest(string slot,string root){
            string account;
            try{account=GuestInstall.Account();}catch(Exception error){vaultNotice=error.Message;yield break;}
            var storage=PlatformUtils.main.GetUserStorage() as UserStoragePC;
            if(storage==null){vaultNotice="Не найдено локальное хранилище Steam.";yield break;}
            string saves=(string)AccessTools.Field(typeof(UserStoragePC),"savePath").GetValue(storage);
            string native=SaveLoadManager.main.GetCurrentSlot();
            string info=Path.Combine(saves,native,"gameinfo.json");
            var remote=IPAddress.Parse(address);
            long confirmed=0;
            float nextSave=Time.realtimeSinceStartup+45;
            while(true){
                yield return new WaitForSecondsRealtime(1);
                if(link==null||!link.Visible||SharedStation.Active==null||SharedStation.Active.WorldId==null||
                    !Player.main||!SaveLoadManager.main||SaveLoadManager.main.isSaving||SaveLoadManager.main.isLoading||WaitScreen.IsWaiting)continue;
                WatchBag();
                if(bagChanged){SharedStation.Active.ImmediateBag();bagChanged=false;}
                long stamp=File.GetLastWriteTimeUtc(info).Ticks;
                if(File.Exists(info)&&stamp!=confirmed){
                    string world=SharedStation.Active.WorldId;string invite=link.Code;string failure=null;
                    string bag=SharedStation.Active.ImmediateBag();
                    if(bag==null)continue;
                    var worker=new Thread(delegate(){
                        try{
                            var data=GuestSave.Capture(saves,native,root,slot,world);
                            if(File.GetLastWriteTimeUtc(info).Ticks!=stamp)throw new IOException("Слот изменился во время копирования.");
                            data=GuestSave.WithGuestState(data,null,profile=>bag);
                            GuestVault.Exchange(remote,DiveLink.Port,invite,account,data);
                        }catch(Exception e){failure=e.Message;}
                    });
                    worker.IsBackground=true;worker.Start();
                    while(worker.IsAlive)yield return null;
                    if(failure==null){confirmed=stamp;vaultNotice="Сохранение друга записано у хоста.";Logger.LogInfo("Guest checkpoint confirmed "+stamp);}
                    else{vaultNotice="Копия у хоста: "+failure;yield return new WaitForSecondsRealtime(4);}
                }
                if(Time.realtimeSinceStartup<nextSave ||
                    Player.main.cinematicModeActive||!Player.main.IsAlive())continue;
                bagChanged=false;
                nextSave=Time.realtimeSinceStartup+120;
                yield return SaveCheckpoint();

            }
        }
    }
}
