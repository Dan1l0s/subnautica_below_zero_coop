using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using BelowZeroDive;
class Tests {
 static string item=CargoStore.Id("physical quartz"),box="B"+CargoStore.Id("locker"),p1="P"+CargoStore.Id("host"),p2="P"+CargoStore.Id("guest");
 static void Check(bool b,string label){if(!b)throw new Exception(label);Console.WriteLine(label);}
 static void Main(string[] args){
   if(args.Length==2){
      using(var db=new CargoStore(args[1])){
         if(args[0]=="after")db.Move(item,"Quartz",box,p2,1);
         Console.WriteLine("barrier");Console.Out.Flush();Thread.Sleep(60000);
      }return;
   }
   string root=Path.Combine(Path.GetTempPath(),"DiveTxn-"+Guid.NewGuid().ToString("N"));
   try{
    using(var db=new CargoStore(root)){
      Check(db.Move(item,"Quartz","-",box,0),"native quartz committed to locker");
      Check(!db.Move(item,"Quartz","-",box,0),"replayed native import rejected");
      bool locked=false;try{using(var b=new CargoStore(root)){} }catch(IOException){locked=true;}Check(locked,"second writer excluded");
    }
    var chargerDir=Path.Combine(root,"charger-journal");
    string cell=CargoStore.Id("test charger cell");
    using(var db=new CargoStore(chargerDir)){
      Check(db.Move(cell,"Battery!12","-",box,0) && db.Move(cell,"Battery!18",box,box,1),"charge committed to the same battery");
      Check(!db.Move(cell,"Battery!12",box,box,2) && !db.Move(cell,"PowerCell!20",box,box,2),"stale or different battery state rejected");
    }
    using(var db=new CargoStore(chargerDir)){
      Check(db.Find(cell).Kind=="Battery!18" && db.Move(cell,"Battery!18",box,p1,2) && !db.Move(cell,"Battery!18",box,p2,2),"restarted charger delivers one charged cell");
    }
    string path=Path.Combine(root,"harvest.log"),legacy="Quartz:1:2:3",fresh="Gold:4:5:6";
    string ticket=Guid.NewGuid().ToString("N"),recipient=Guid.NewGuid().ToString("N");
    File.WriteAllText(path,legacy+"|"+ticket+"\n");
    var harvest=new HarvestLedger(path);
    Check(harvest.Claim(fresh,ticket,recipient),"durable harvest grant with recipient");
    Check(HarvestLedger.ValidKey("RockLimestoneChunk.Copper:1:2:3") && !HarvestLedger.ValidKey("RockUnknown.Copper:1:2:3"),"outcrop grant has a distinct durable identity");
    string plant="Plant.GenericRibbon:11:22:33",lead="RockBreakableLead.Lead:44:55:66";
    var gathering=new HarvestLedger(Path.Combine(root,"gather.log"));
    Check(gathering.Claim(plant,ticket,recipient) && gathering.Claim(lead,ticket,recipient),"hand plant and galena grants");
    var resumed=new HarvestLedger(Path.Combine(root,"gather.log"));
    Check(!resumed.Claim(lead,Guid.NewGuid().ToString("N"),recipient) && !resumed.Claim(plant,Guid.NewGuid().ToString("N"),recipient)
        && !HarvestLedger.ValidKey("RockBreakableLead.GenericRibbon:1:2:3"),"plant and galena claims remain unique on reload");
    string fishKey="Fish.ArcticPeeper:"+Guid.NewGuid().ToString("D");
    Check(harvest.Claim(fishKey,ticket,recipient) && !new HarvestLedger(path).Claim(fishKey,Guid.NewGuid().ToString("N"),recipient)
        && ItemData.Valid("ArcticPeeper!Fresh"),"one durable catch per host fish identity");
    string tankFish="Fish.ArcticPeeper:"+Guid.NewGuid().ToString("D");
    string tankOwner="B"+Guid.NewGuid().ToString("N");
    Check(harvest.Claim(tankFish,ticket,tankOwner) && new HarvestLedger(path).Recipients[tankFish]==tankOwner &&
        !new HarvestLedger(path).Claim(tankFish,Guid.NewGuid().ToString("N"),recipient),"aquarium catch survives restart and cannot also enter a backpack");
    File.AppendAllText(path,"Titanium:7:8:");
    harvest=new HarvestLedger(path);
    Check(harvest.Owner(legacy)==ticket && harvest.Recipients[fresh]==recipient &&
        !harvest.Claim(fresh,Guid.NewGuid().ToString("N"),recipient) && harvest.Recipients[fishKey]==recipient && harvest.Entries.Count==4,
        "legacy claim and grant survived interrupted append; duplicate rejected");
    foreach(string cut in new[]{"before","after"}){
      var start=new ProcessStartInfo(typeof(Tests).Assembly.Location,cut+" \""+root+"\""){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
      using(var proc=Process.Start(start)){if(proc.StandardOutput.ReadLine()!="barrier")throw new Exception("child");proc.Kill();proc.WaitForExit();}
      using(var db=new CargoStore(root)){
         Check(db.Items.Count()==1 && db.Find(item).Owner==(cut=="before"?box:p2),"forced process exit "+cut+" commit: exactly one owner");
      }
    }
    using(var db=new CargoStore(root)){
      Check(!db.Move(item,"Quartz",box,p1,1)&&!db.Move(item,"Quartz",box,p2,1),"stale simultaneous withdrawal rejected after reconnect");
      Check(db.Move(item,"Quartz",p2,box,2),"guest deposits into the same locker");
      Check(!db.Move(item,"Quartz",box,p1,1),"old network packet rejected after item returned to locker");
      Check(db.Move(item,"Quartz",box,p1,3),"new legitimate withdrawal accepted");
    }
    File.WriteAllText(Path.Combine(root,"unpublished.tmp"),"partial");
    using(var db=new CargoStore(root)){Check(db.Items.Count()==1&&db.Find(item).Version==4,"unpublished files ignored");}
    var rand=new Random(93);
    string[] ids=Enumerable.Range(0,24).Select(x=>CargoStore.Id("object"+x)).ToArray();
    var expected=new Dictionary<string,Tuple<string,int>>();
    for(int run=0;run<8;run++)using(var db=new CargoStore(root)){
      foreach(string id in ids)if(db.Find(id)==null){db.Move(id,"Quartz","-",box,0);expected[id]=Tuple.Create(box,1);}
      for(int t=0;t<100;t++){
       var id=ids[rand.Next(ids.Length)];var e=expected[id];string dest=e.Item1==box?p2:box;
       bool stale=rand.Next(3)==0;int ver=e.Item2-(stale?1:0);
       if(db.Move(id,"Quartz",e.Item1,dest,ver)==stale)throw new Exception("property transition");
       if(!stale)expected[id]=Tuple.Create(dest,ver+1);
      }
      foreach(var kv in expected)if(db.Find(kv.Key).Owner!=kv.Value.Item1||db.Find(kv.Key).Version!=kv.Value.Item2)throw new Exception("ownership");
    }
    Console.WriteLine("800 randomized transfers and 8 store reloads match independent ownership model");
    var sender=new SnapshotStream(); var receiver=new SnapshotStream();byte[] src=new byte[65000];rand.NextBytes(src);
    int applied=0;string old=".";for(int n=0;n<4000&&applied==0;n++){
      string packet=sender.Serve(receiver.Request,()=>src);
      if(n%4==1)receiver.Receive(old,b=>{throw new Exception("unexpected completion from stale page");});
      if(n%3!=0)receiver.Receive(packet,b=>{if(!b.SequenceEqual(src))throw new Exception("torn snapshot");applied++;});
      old=packet;
    }
    Check(applied==1,"65 KB snapshot survived dropped and reordered packets");
    string guestDir=Path.Combine(root,"guest");
    var guest=new GuestEscrow(guestDir);
    string world=CargoStore.Id("host world"),boxId=box.Substring(1),token=CargoStore.Id("guest native salt");
    string fittingId=CargoStore.Id("test fitting");
    string fittingTarget="S"+CargoStore.Id("vehicle slot");
    var fittingEscrow=new GuestEscrow(Path.Combine(root,"fitting-guest"));
    fittingEscrow.Reserve(fittingId,world,fittingTarget,"ExosuitDrillArmModule!V!AgAAAAAAAAAA");
    fittingEscrow=new GuestEscrow(Path.Combine(root,"fitting-guest"));
    Check(fittingEscrow.Offers[fittingId].Box==fittingTarget && !fittingEscrow.Offers[fittingId].Done,"pending fitting destination survives restart before host acknowledgement");
    guest.Reserve(token,world,boxId,"Salt");guest=new GuestEscrow(guestDir);
    Check(!guest.Offers[token].Done && guest.Offers.Count==1,"guest restart after reserving native salt: same transfer pending");
    using(var db=new CargoStore(root)){Check(db.Move(token,"Salt","-",box,0),"host imports guest item");}
    guest=new GuestEscrow(guestDir);
    using(var db=new CargoStore(root)){Check(!db.Move(token,"Salt","-",box,0) && db.Find(token).Version==1,"guest reconnect after lost deposit acknowledgement: exactly one import");}
    guest.Confirm(guest.Offers[token]);guest=new GuestEscrow(guestDir);
    Check(guest.Offers[token].Done && guest.Offers.Count==1,"guest receipt survives restart");
    string craftRoot=Path.Combine(root,"craft");string second=CargoStore.Id("second"),order=CargoStore.Id("recipe");
    using(var db=new CargoStore(craftRoot)){
        db.Move(item,"Quartz","-",box,0);db.Move(second,"Quartz","-",box,0);
        string ingredients=item+".1:"+second+".1";int energy=10;
        Check(db.Recipe(order,box,"Glass",1,ingredients,()=>{energy-=5;return true;},box.Substring(1)),"recipe commits inputs and output");
        Check(!db.Recipe(order,box,"Glass",1,ingredients,()=>{energy-=5;return true;}) && energy==5,"replayed recipe charges once");
    }
    using(var db=new CargoStore(craftRoot)){
        Check(db.PowerOrders.Single().Key==order && db.PowerOrders.Single().Value==box.Substring(1) && db.Items.Count(i=>i.Owner==box && i.Kind=="Glass")==1 && db.Find(item).Owner=="C"+order &&
            !db.Move(second,"Quartz",box,p2,1),"recipe survives rollback with both source IDs retired");
    }
    File.AppendAllText(Directory.GetFiles(root,"*.txn")[0],"damage");
    bool blocked=false;try{using(var db=new CargoStore(root)){} }catch(InvalidDataException){blocked=true;}
    Check(blocked,"corrupt committed history fails closed");
   }finally{Directory.Delete(root,true);}
 }}
