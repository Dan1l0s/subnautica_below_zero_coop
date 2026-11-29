using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using BelowZeroDive;

class LanCheck {
    static void Observe(LanBrowser host,LanBrowser browser,bool full,int count,int timeout,string invite=null){
        var until=DateTime.UtcNow.AddSeconds(timeout);
        do {
            if(host!=null)host.Tick(true,full,invite);
            browser.Tick(false,false);
            var rows=browser.Sessions;
            if(rows.Length==count && (count==0 || (rows[0].Full==full && rows[0].OpenInvite==(full?null:invite))))return;
            Thread.Sleep(20);
        }while(DateTime.UtcNow<until);
        throw new Exception("LAN session count or occupancy did not converge");
    }
    static void Main(){
        int port;
        using(var probe=new UdpClient(0))port=((IPEndPoint)probe.Client.LocalEndPoint).Port-1;
        using(var browser=new LanBrowser(false,port)){
            using(var host=new LanBrowser(true,port)){
                Observe(host,browser,false,1,5);
                const string open="87A92E4D57B68F3C";
                browser.Search();Observe(host,browser,false,1,5,open);
                browser.Search();Observe(host,browser,true,1,5,open);
                browser.Search();Observe(host,browser,false,1,5);
            }
            Observe(null,browser,false,0,12);
        }
        Console.WriteLine("PASS LAN discovery, occupancy, expiry");
    }
}
