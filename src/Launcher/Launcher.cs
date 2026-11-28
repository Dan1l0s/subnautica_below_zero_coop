using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

internal class Launcher : Form
{
    TextBox game=new TextBox(), address=new TextBox(), code=new TextBox();
    RadioButton host=new RadioButton(), guest=new RadioButton();
    Label info=new Label();
    string secret;
    string LocalIP()
    {
        foreach(var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()){
            if(nic.OperationalStatus!=System.Net.NetworkInformation.OperationalStatus.Up ||
                nic.Description.IndexOf("Famatech Radmin VPN",StringComparison.OrdinalIgnoreCase)<0)continue;
            foreach(var unicast in nic.GetIPProperties().UnicastAddresses)
                if(unicast.Address.AddressFamily==AddressFamily.InterNetwork && unicast.Address.GetAddressBytes()[0]==26)return unicast.Address.ToString();
        }
        foreach(var ip in Dns.GetHostAddresses(Dns.GetHostName()))
            if(ip.AddressFamily==AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))return ip.ToString();
        return "127.0.0.1";
    }
    string Detect()
    {
        string steam=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string;
        if(steam==null)return "";
        var paths=new System.Collections.Generic.List<string>();paths.Add(steam);
        string libs=Path.Combine(steam,"steamapps","libraryfolders.vdf");
        if(File.Exists(libs))foreach(Match m in Regex.Matches(File.ReadAllText(libs),"\"path\"\\s+\"([^\"]+)\""))paths.Add(m.Groups[1].Value.Replace(@"\\",@"\"));
        foreach(string p in paths){string g=Path.Combine(p,"steamapps","common","SubnauticaZero");if(File.Exists(Path.Combine(g,"SubnauticaZero.exe")))return g;}
        return "";
    }
    void Add(Control c,string caption,int x,int y,int w,int h)
    {c.Text=caption;c.SetBounds(x,y,w,h);Controls.Add(c);}
    public Launcher()
    {
        Text="Dive Link 0.17  |  Below Zero";ClientSize=new Size(540,370);FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",10);
        Add(new Label(),"Subnautica: Below Zero",20,14,490,26);
        Add(new Label(),"Папка игры",20,48,170,24);Add(game,Detect(),20,72,408,27);
        var browse=new Button();Add(browse,"Обзор",434,70,86,30);browse.Click+=(s,e)=>{using(var d=new FolderBrowserDialog()){if(d.ShowDialog()==DialogResult.OK)game.Text=d.SelectedPath;}};
        Add(host,"Создать погружение",20,112,230,28);Add(guest,"Присоединиться",267,112,230,28);
        Add(new Label(),"IPv4 хоста",20,153,205,23);Add(new Label(),"Код погружения",267,153,240,23);
        Add(address,"",20,178,228,28);Add(code,"",267,178,253,28);
        byte[] buf=new byte[8];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(buf);secret=BitConverter.ToString(buf).Replace("-","");
        host.CheckedChanged+=(s,e)=>{address.ReadOnly=false;code.ReadOnly=host.Checked;code.Text=host.Checked?secret:"";address.Text=host.Checked?LocalIP():"";};
        host.Checked=true;
        var invite=new Button();Add(invite,"Скопировать адрес и код",20,218,240,35);invite.Click+=(s,e)=>Clipboard.SetText(address.Text+" "+code.Text);
        var play=new Button();Add(play,"Запустить Below Zero",267,218,253,35);
        Add(info,"Друг с чистой установки подключается после загрузки мира хостом. Лаунчер восстановит последний подтверждённый слот друга.",20,274,500,85);
        play.Click+=async (s,e)=>{
          play.Enabled=false;
          try{
            IPAddress ip;if(!IPAddress.TryParse(address.Text.Trim(),out ip)||ip.AddressFamily!=AddressFamily.InterNetwork)throw new FormatException("Нужен IPv4-адрес хоста.");
            if(!Regex.IsMatch(code.Text.Trim(),@"\A[0-9a-fA-F]{16}\z"))throw new FormatException("Введите 16 символов кода.");
            if(Process.GetProcessesByName("SubnauticaZero").Length>0)throw new IOException("Сначала закройте запущенную игру.");
            Files.Deploy(game.Text);
            string resumeSlot=null;
            if(!host.Checked){
                string saves=Path.Combine(game.Text,"SNAppData","SavedGames");
                {
                    string inviteCode=code.Text.Trim().ToUpperInvariant();
                    info.Text="Проверяю сохранение у хоста...";
                    var copy=await System.Threading.Tasks.Task.Run(()=>BelowZeroDive.GuestVault.Exchange(ip,28546,inviteCode,BelowZeroDive.GuestInstall.Account(),null));
                    if(copy!=null)resumeSlot=BelowZeroDive.GuestInstall.Resume(copy,saves,Path.Combine(game.Text,"BepInEx","config","DiveLink"));
                }
            }
            Files.WriteAtomic(Path.Combine(game.Text,"BepInEx","config","DiveLinkLaunch.txt"),System.Text.Encoding.UTF8.GetBytes((host.Checked?"host":"join")+"\n"+ip+"\n"+code.Text.Trim()+(resumeSlot==null?"":"\n"+resumeSlot)));
            Process.Start(new ProcessStartInfo("steam://rungameid/848450"){UseShellExecute=true});
            info.Text="Игра запускается через Steam. Загрузите свой кооперативный слот. Для прямого соединения нужен доступ к TCP и UDP 28546 на ПК хоста.";
          }catch(Exception ex){MessageBox.Show(ex.Message,Text);}finally{play.Enabled=true;}
        };
    }
    [STAThread] static void Main(string[] args){
        if(args.Length==6 && args[0]=="--verify-restore"){var data=BelowZeroDive.GuestVault.Exchange(IPAddress.Parse(args[1]),int.Parse(args[5]),args[2],BelowZeroDive.GuestInstall.Account(),null);if(data==null)throw new IOException("Missing guest checkpoint.");BelowZeroDive.GuestInstall.Resume(data,args[3],args[4]);return;}
        if(args.Length==2 && args[0]=="--verify-deploy"){Files.Deploy(args[1]);return;}
        Application.EnableVisualStyles();Application.Run(new Launcher());
    }
}
