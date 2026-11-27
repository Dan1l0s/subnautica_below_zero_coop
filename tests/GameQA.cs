using System;
using System.IO;
using System.Collections;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using BelowZeroDive;
[BepInPlugin("local.divelink.qa","Dive Link QA","1.0")]
public partial class DiveQA : BaseUnityPlugin
{
 static string testRoot;
 static void StoragePath(ref string __0){__0=Path.Combine(testRoot,"saves");}
 static bool CachePath(ref string __result){__result=Path.Combine(testRoot,"cache");return false;}
 void Awake(){
    testRoot=Path.Combine(Paths.GameRootPath,"QA-World-"+System.Diagnostics.Process.GetCurrentProcess().Id);
    Directory.CreateDirectory(Path.Combine(testRoot,"saves"));Directory.CreateDirectory(Path.Combine(testRoot,"cache"));
    var patcher=new Harmony("local.dive.qa.paths");
    patcher.Patch(AccessTools.Constructor(typeof(UserStoragePC),new[]{typeof(string)}),prefix:new HarmonyMethod(typeof(DiveQA),"StoragePath"));
    patcher.Patch(AccessTools.PropertyGetter(typeof(PlatformUtils),"temporaryCachePath"),prefix:new HarmonyMethod(typeof(DiveQA),"CachePath"));
 }
 IEnumerator Start(){
        FMOD.OUTPUTTYPE output;
        if(FMODUnity.RuntimeManager.CoreSystem.getOutput(out output)!=FMOD.RESULT.OK || output!=FMOD.OUTPUTTYPE.NOSOUND)
            throw new Exception("QA audio output must be NOSOUND");
        Logger.LogInfo("QA_AUDIO_NOSOUND");
  yield return new WaitForSecondsRealtime(4);
  Logger.LogInfo("QA_BEGIN");
  if(Environment.GetEnvironmentVariable("DIVELINK_QA_CATALOG")=="1"){yield return Catalog();yield break;}
  var locker=CraftData.GetPrefabForTechTypeAsync(TechType.Locker,false);yield return locker;
  var quartz=CraftData.GetPrefabForTechTypeAsync(TechType.Quartz,false);yield return quartz;
  if(!locker.GetResult()||!quartz.GetResult())throw new Exception("missing prefabs");
  var world=new GameObject("QA staging");
  var l=UnityEngine.Object.Instantiate(locker.GetResult(),world.transform);
  var storage=l.GetComponentInChildren<StorageContainer>(true);
  var q=UnityEngine.Object.Instantiate(quartz.GetResult(),world.transform);
  var pickup=q.GetComponent<Pickupable>();
  var inv=new ItemsContainer(6,6,world.transform,"test",null);
  if(inv.AddItem(pickup)==null)throw new Exception("add real quartz");
  string native=q.GetComponent<UniqueIdentifier>().Id;
  Logger.LogInfo("QA_REAL_PREFABS");
  string slot="qa-"+Guid.NewGuid().ToString("N").Substring(0,8);
  var built=l.GetComponentInChildren<Constructable>(true);
  built._constructed=true;built.constructedAmount=1;
  string box=CargoStore.Id(built.GetComponent<UniqueIdentifier>().Id);
  var boxInfo=new BoxView{id=box,tech=(int)TechType.Locker,pos=l.transform.position,rot=l.transform.rotation,capacity=storage.width*storage.height};
  if(storage.container==null)typeof(StorageContainer).GetMethod("CreateContainer",BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance).Invoke(storage,null);
  if(!inv.RemoveItem(pickup,true)||storage.container.AddItem(pickup)==null)throw new Exception("native transfer into locker");
  using(var link=DiveLink.Host())using(var s=new SharedStation(link,true,slot,this)){
   var clean=typeof(SharedStation).GetMethod("Clean",BindingFlags.Instance|BindingFlags.NonPublic);
   typeof(SharedStation).GetMethod("Scan",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(s,null);
   if(storage.container.count!=0)throw new Exception("native locker retained duplicate");
   if(inv.count!=0)throw new Exception("physical quartz was not removed");
   var restored=UnityEngine.Object.Instantiate(quartz.GetResult(),world.transform);
   restored.GetComponent<UniqueIdentifier>().Id=native;
   if(inv.AddItem(restored.GetComponent<Pickupable>())==null)throw new Exception("rollback fixture");
   clean.Invoke(s,new object[]{inv,false,"",0});
   if(inv.count!=0)throw new Exception("old inventory duplicate survived");
  }
  using(var db=new CargoStore(Path.Combine(Paths.ConfigPath,"DiveLink",slot,"cargo-v1"))){
    var item=db.Find(CargoStore.Id(native));if(item==null||item.Owner!="B"+box||item.Version!=1)throw new Exception("wrong stored owner");
  }
  Logger.LogInfo("QA_NATIVE_ROLLBACK_OK");
  var flags=BindingFlags.Instance|BindingFlags.NonPublic;
  // Reopen with the native locker absent, as after a pre-construction save rollback.
  l.SetActive(false);
  using(var h=DiveLink.Host())using(var g=DiveLink.Join("127.0.0.1",h.Code))
  using(var server=new SharedStation(h,true,slot,this))using(var client=new SharedStation(g,false,slot+"-guest",this)){
   var scan=typeof(SharedStation).GetMethod("Scan",flags);scan.Invoke(server,null);
   h.Incoming=server.Incoming;h.Outgoing=server.Outgoing;g.Incoming=client.Incoming;g.Outgoing=client.Outgoing;
   var position=new Position(boxInfo.pos.x,boxInfo.pos.y,boxInfo.pos.z);
   var vf=typeof(SharedStation).GetField("view",flags);
   for(int i=0;i<20;i++){g.Tick(position);h.Tick(position);}
   var state=(StationView)vf.GetValue(client);
   if(state==null||state.boxes.Length!=1||state.items.Length!=1||state.items[0].owner!="B"+box)throw new Exception("initial wire snapshot");
   typeof(SharedStation).GetMethod("Move",flags).Invoke(client,new object[]{state.boxes[0],state.items[0],"take"});
   g.Tick(position);h.Tick(position); // host commits; guest has not consumed the reply
  }
  using(var h=DiveLink.Host())using(var g=DiveLink.Join("127.0.0.1",h.Code))
  using(var server=new SharedStation(h,true,slot,this))using(var client=new SharedStation(g,false,slot+"-guest",this)){
   typeof(SharedStation).GetMethod("Scan",flags).Invoke(server,null);
   h.Incoming=server.Incoming;h.Outgoing=server.Outgoing;g.Incoming=client.Incoming;g.Outgoing=client.Outgoing;
   var position=new Position(boxInfo.pos.x,boxInfo.pos.y,boxInfo.pos.z);
   for(int i=0;i<20;i++){g.Tick(position);h.Tick(position);}
   var state=(StationView)typeof(SharedStation).GetField("view",flags).GetValue(client);
   string diver=(string)typeof(SharedStation).GetField("player",flags).GetValue(client);
   if(state==null||state.items.Length!=1||state.items[0].owner!="N"+diver||state.items[0].version!=2)throw new Exception("reconnect inventory mismatch");
  }
  Logger.LogInfo("QA_RECOVERY_LOCKER_RECONNECT_OK");
  var mirror=typeof(SharedStation).Assembly.GetType("BelowZeroDive.StationMirrors");
  object renderer=Activator.CreateInstance(mirror,new object[]{this});
  var boxView=new BoxView{id=box,tech=(int)TechType.Locker,rot=Quaternion.identity};
  var job=(IEnumerator)mirror.GetMethod("Locker",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(renderer,new object[]{boxView});
  yield return StartCoroutine(job);
  var rendered=(System.Collections.IDictionary)mirror.GetField("objects",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(renderer);
  if(((GameObject)rendered[box]).GetComponentsInChildren<MeshRenderer>().Length==0)throw new Exception("no locker mesh");
  Logger.LogInfo("QA_LOCKER_MESH_OK");
  yield return Base.InitializeAsync();yield return BaseGhost.InitializeAsync();
  var temp=new GameObject("qa base");temp.SetActive(false);
  var b=UnityEngine.Object.Instantiate(BaseGhost.GetBasePrefab(),temp.transform,false).GetComponent<Base>();
  b.isGhost=true;b.SetSize(new Int3(3,3,3));b.SetCorridor(new Int3(1,1,1),Base.NorthMask|Base.SouthMask,false);
  var plan=FloorPlan.Read(b,CargoStore.Id("qa habitat"));
  var station=new StationView{world=CargoStore.Id("qa world"),boxes=new[]{boxView},items=new ItemView[0],bases=new[]{plan}};
  var loaded=StationView.Unpack(station.Pack());if(!loaded.bases[0].Valid())throw new Exception("grid round trip");
  var job2=(IEnumerator)mirror.GetMethod("Habitat",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(renderer,new object[]{loaded.bases[0]});
  yield return StartCoroutine(job2);
  if(((GameObject)rendered[plan.id]).GetComponentsInChildren<MeshRenderer>().Length==0)throw new Exception("no habitat mesh");
  Logger.LogInfo("QA_HABITAT_MESH_OK");
  var batteryTask=CraftData.GetPrefabForTechTypeAsync(TechType.Battery,false);yield return batteryTask;
  var donor=UnityEngine.Object.Instantiate(batteryTask.GetResult());donor.GetComponent<Battery>().charge=27.5f;
  var equip=typeof(SharedStation).Assembly.GetType("BelowZeroDive.EquipmentState");
  string spec=(string)equip.GetMethod("Capture").Invoke(null,new object[]{donor.GetComponent<Pickupable>()});
  if(spec!="Battery!27.5")throw new Exception("battery capture "+spec);
  var received=UnityEngine.Object.Instantiate(batteryTask.GetResult());
  yield return StartCoroutine((IEnumerator)equip.GetMethod("Restore").Invoke(null,new object[]{received,spec}));
  var nativeGrant=typeof(SharedStation).GetMethod("AddToBackpack",BindingFlags.NonPublic|BindingFlags.Static);
  var marks=new System.Collections.Generic.HashSet<string>();
  var parameters=new object[]{received.GetComponent<Pickupable>(),inv,marks,"QA-receipt"};
  if(!(bool)nativeGrant.Invoke(null,parameters)||(bool)nativeGrant.Invoke(null,parameters)||received.GetComponent<Battery>().charge!=27.5f||inv.count!=1)throw new Exception("ordinary inventory battery");
  Logger.LogInfo("QA_BATTERY_REPLAY_OK");
  var grp=new GameObject("QA E input").AddComponent<uGUI_InputGroup>();grp.Select(true);
  if(!grp.selected)throw new Exception("input focus");grp.Deselect();
  Logger.LogInfo("QA_INPUT_OK");
  // Drive two distinct inventories through the production friend request handlers.
  var fakeRoot=new GameObject("QA isolated inventory");fakeRoot.SetActive(false);
  var fakeInventory=fakeRoot.AddComponent<Inventory>();
  var oldInventory=Inventory.main; Inventory.main=fakeInventory;
  var bagField=typeof(Inventory).GetField("_container",flags);
  var hb=new ItemsContainer(6,6,world.transform,"QA host bag",null);
  var gb=new ItemsContainer(6,6,world.transform,"QA guest bag",null);
  var gem=UnityEngine.Object.Instantiate(quartz.GetResult()).GetComponent<Pickupable>();
  string gemId=CargoStore.Id(gem.GetComponent<UniqueIdentifier>().Id);hb.AddItem(gem);
  var cell=UnityEngine.Object.Instantiate(batteryTask.GetResult()).GetComponent<Pickupable>();cell.GetComponent<Battery>().charge=19;
  string cellId=CargoStore.Id(cell.GetComponent<UniqueIdentifier>().Id);gb.AddItem(cell);
  string guestId=Guid.NewGuid().ToString("N");
  using(var h=DiveLink.Host())using(var g=DiveLink.Join("127.0.0.1",h.Code))
  using(var server=new SharedStation(h,true,slot+"-friend",this))using(var client=new SharedStation(g,false,slot+"-friendguest",this)){
   typeof(SharedStation).GetField("player",flags).SetValue(client,guestId);g.Profile=guestId;
   var scan=typeof(SharedStation).GetMethod("Scan",flags);var pub=typeof(SharedStation).GetMethod("PublishBackpack",flags);
   Action refresh=()=>{bagField.SetValue(fakeInventory,hb);scan.Invoke(server,null);pub.Invoke(server,null);bagField.SetValue(fakeInventory,gb);pub.Invoke(client,null);};
   refresh();
   h.Outgoing=()=>server.Outgoing()+"#"+server.FriendOut();g.Outgoing=()=>client.Outgoing()+"#"+client.FriendOut();
   h.Incoming=msg=>{var f=msg.Split('#');server.Incoming(f[0]);server.FriendIn(f[1]);};
   g.Incoming=msg=>{var f=msg.Split('#');client.Incoming(f[0]);client.FriendIn(f[1]);};
   var posn=new Position(1,2,3);
   Action tick=()=>{bagField.SetValue(fakeInventory,gb);g.Tick(posn);bagField.SetValue(fakeInventory,hb);h.Tick(posn);};
   for(int j=0;j<12;j++)tick();
   var req=typeof(SharedStation).GetMethod("Request",flags);req.Invoke(client,new object[]{h.Profile,gemId,0,"native"});
   for(int j=0;j<5;j++)tick();
   var db=(CargoStore)typeof(SharedStation).GetField("store",flags).GetValue(server);
   if(hb.count!=0||db.Find(gemId)==null||db.Find(gemId).Owner!="N"+g.Profile)throw new Exception("guest pulls host quartz");
   var process=typeof(SharedStation).GetMethod("Process",flags);
   process.Invoke(server,new object[]{h.Profile,Guid.NewGuid().ToString("N")+","+db.World+","+g.Profile+","+cellId+",0,native",new Vector3(1,2,3)});
   for(int j=0;j<12;j++)tick();
   if(gb.count!=0||db.Find(cellId)==null||db.Find(cellId).Owner!="N"+h.Profile||db.Find(cellId).Kind!="Battery!19")throw new Exception("host pulls guest battery");
   Logger.LogInfo("QA_NATIVE_PEER_PULL_BOTH_DIRECTIONS_OK");
  }
  Inventory.main=oldInventory;
  var beaconAsset=CraftData.GetPrefabForTechTypeAsync(TechType.Beacon,false);yield return beaconAsset;
  var beacon=UnityEngine.Object.Instantiate(beaconAsset.GetResult());
  beacon.GetComponent<Beacon>().label="Ледяная гавань 7";
  string parcel=(string)equip.GetMethod("Capture").Invoke(null,new object[]{beacon.GetComponent<Pickupable>()});
  if(!ItemData.Valid(parcel)||!parcel.StartsWith("Beacon!V!"))throw new Exception("missing native snapshot");
  var clone=UnityEngine.Object.Instantiate(beaconAsset.GetResult());
  yield return StartCoroutine((IEnumerator)equip.GetMethod("Restore").Invoke(null,new object[]{clone,parcel}));
  if(clone.GetComponent<Beacon>().label!="Ледяная гавань 7")throw new Exception("native beacon name lost");
  Logger.LogInfo("QA_GENERIC_BEACON_OK");
  var helm=new Helm();
  if(!helm.Claim("guest","trip1",0,false)||helm.Claim("host","trip2",.01,false)||!helm.Owns("guest","trip1",2)||helm.Owns("guest","trip1",3))throw new Exception("helm exclusion");
  if(!helm.Claim("host","trip2",3.1,false)||helm.Owns("guest","trip1",3.2)||helm.Claim("guest","trip3",7,true))throw new Exception("helm fencing");
  Logger.LogInfo("QA_HELM_EXCLUSION_OK");
  b.SetFaceType(new Base.Face(new Int3(1,1,1),Base.Direction.North),Base.FaceType.Hatch);
  var room=FloorPlan.Read(b,CargoStore.Id("walkable-room"));
  var isolatedStorage=PlatformUtils.main.GetUserStorage() as UserStoragePC;
  if(isolatedStorage==null)throw new Exception("expected PC save storage");
  AccessTools.Field(typeof(UserStoragePC),"savePath").SetValue(isolatedStorage,Path.Combine(testRoot,"saves"));
  if((string)AccessTools.Field(typeof(UserStoragePC),"savePath").GetValue(isolatedStorage)!=Path.Combine(testRoot,"saves"))throw new Exception("save isolation failed");
  Logger.LogInfo("QA_LOADING_TEMP_WORLD");
  AccessTools.Method(typeof(uGUI_MainMenu),"StartNewGameAsync").Invoke(UnityEngine.Object.FindObjectOfType<uGUI_MainMenu>(),new object[]{GameModePresetId.Creative,null});
  while(!Player.main||!LargeWorld.main||LargeWorld.main.streamer==null||SaveLoadManager.main.isLoading||Player.main.GetPDA()==null)yield return null;
  yield return new WaitForSecondsRealtime(3);
  room.pos=Player.main.transform.position+Vector3.forward*15;
  Logger.LogInfo("QA_LOADED_TEMP_WORLD");
  using(var link=DiveLink.Host())using(var build=new Construction(false,this,link,slot)){
    Base nativeBase=null;build.World=station.world;
    var create=typeof(Construction).GetMethod("NativeBase",flags);
    yield return StartCoroutine((IEnumerator)create.Invoke(build,new object[]{room,Guid.NewGuid().ToString("D"),new Action<Base>(v=>nativeBase=v)}));
    if(!nativeBase||nativeBase.isGhost||nativeBase.GetComponentsInChildren<Collider>(true).Length==0||!nativeBase.GetComponent<SubRoot>())throw new Exception("missing physical base");
    if(nativeBase.GetFace(new Base.Face(new Int3(1,1,1),Base.Direction.North))!=Base.FaceType.Hatch)throw new Exception("hatch missing");
    Logger.LogInfo("QA_PHYSICAL_BASE_HATCH_OK");
  }
  Logger.LogInfo("QA_DONE_"+System.Diagnostics.Process.GetCurrentProcess().Id);
 }
}
