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
    public Launcher(bool preview=false)
    {
        Text="Dive Link 0.23.1";ClientSize=new Size(842,506);FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.Dpi;BackColor=Color.FromArgb(12,26,39);ForeColor=Color.WhiteSmoke;
        Font=new Font("Segoe UI",10);DoubleBuffered=true;
        var chart=new GamePoster();chart.SetBounds(0,0,302,506);Controls.Add(chart);
        var update=new Button{Visible=false};
        Add(update,"",631,26,174,31);
        ReleaseUpdate available=null;
        if(!preview)Shown+=async (sender,args)=>{
            try{
                available=await ReleaseUpdate.Check(ReleaseUpdate.Repository());
                if(!IsDisposed && available!=null){update.Text="Обновить до "+available.VersionText;update.Visible=true;update.BringToFront();}
            }catch(Exception ex){Debug.WriteLine(ex.Message);}
        };
        update.Click+=async (sender,args)=>{
            update.Enabled=false;
            try{
                var installer=await available.Download();
                Process.Start(installer);Close();
            }catch(Exception error){MessageBox.Show(error.Message,Text);update.Enabled=true;}
        };
        var title=new Label{Font=new Font("Segoe UI Semibold",21),ForeColor=Color.White};Add(title,"Совместная игра",335,21,465,46);
        Add(host,"Создать сессию",338,80,205,30);Add(guest,"Присоединиться",568,80,225,30);
        Add(new Label(),"Папка Below Zero",338,132,400,23);Add(game,Detect(),338,159,358,28);
        var browse=new Button();Add(browse,"Обзор",707,155,98,32);
        browse.Click+=(s,e)=>{using(var d=new FolderBrowserDialog()){if(d.ShowDialog()==DialogResult.OK)game.Text=d.SelectedPath;}};
        Add(new Label(),"IPv4 хоста",338,207,200,23);Add(new Label(),"Код приглашения",573,207,220,23);
        Add(address,"",338,235,214,30);Add(code,"",573,235,232,30);
        byte[] buf=new byte[8];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(buf);secret=BitConverter.ToString(buf).Replace("-","");
        var invite=new Button();Add(invite,"Скопировать приглашение",338,282,228,33);
        var openLan=new CheckBox();Add(openLan,"Без пароля по LAN",578,282,227,33);
        openLan.CheckedChanged+=(s,e)=>{
            info.Text=openLan.Checked?"Друг сможет войти из списка игр в главном меню.":"Отправьте приглашение другу и загрузите мир.";
        };
        invite.Click+=(s,e)=>Clipboard.SetText(address.Text+" "+code.Text);
        var play=new Button();Add(play,"",338,342,467,42);
        var open=new Button();Add(open,"Открыть главное меню игры",338,394,467,34);
        Add(info,"",338,448,472,50);info.ForeColor=Color.FromArgb(167,198,210);
        host.CheckedChanged+=(s,e)=>{address.ReadOnly=false;code.ReadOnly=host.Checked;code.Text=host.Checked?secret:"";address.Text=host.Checked?LocalIP():"";invite.Visible=host.Checked;openLan.Visible=host.Checked;
            play.Text=host.Checked?"Создать погружение":"Подключиться к хосту";
            info.Text=host.Checked && openLan.Checked?"Друг сможет войти из списка игр в главном меню.":host.Checked?"Отправьте приглашение другу и загрузите мир.":"Лаунчер загрузит сохранение гостя с компьютера хоста.";};
        host.Checked=true;
        foreach(Control c in Controls){
            var button=c as Button;if(button!=null){button.FlatStyle=FlatStyle.Flat;button.FlatAppearance.BorderColor=Color.FromArgb(56,94,110);
                button.BackColor=Color.FromArgb(24,49,64);button.ForeColor=ForeColor;button.Cursor=Cursors.Hand;}
            var field=c as TextBox;if(field!=null){field.BackColor=Color.FromArgb(23,47,61);field.ForeColor=Color.White;field.BorderStyle=BorderStyle.FixedSingle;}
        }
        play.BackColor=Color.FromArgb(82,218,197);play.ForeColor=Color.FromArgb(7,32,44);play.Font=new Font("Segoe UI Semibold",12);
        open.Click+=(s,e)=>{try{
            if(Process.GetProcessesByName("SubnauticaZero").Length>0)throw new IOException("Игра уже открыта.");
            Files.Deploy(game.Text);File.Delete(Path.Combine(game.Text,"BepInEx","config","DiveLinkLaunch.txt"));
            Process.Start(new ProcessStartInfo("steam://rungameid/848450"){UseShellExecute=true});info.Text="Игра запускается. Выберите «Мультиплеер» в главном меню.";
        }catch(Exception ex){MessageBox.Show(ex.Message,Text);}};
        play.Click+=async (s,e)=>{
          Enabled=false;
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
            Files.WriteAtomic(Path.Combine(game.Text,"BepInEx","config","DiveLinkLaunch.txt"),System.Text.Encoding.UTF8.GetBytes((host.Checked?"host":"join")+"\n"+ip+"\n"+code.Text.Trim()+(host.Checked && openLan.Checked?"\nopen":resumeSlot==null?"":"\n"+resumeSlot)));
            Process.Start(new ProcessStartInfo("steam://rungameid/848450"){UseShellExecute=true});
            info.Text="Игра запускается через Steam. Загрузите свой кооперативный слот. Для прямого соединения нужен доступ к TCP и UDP 28546 на ПК хоста.";
          }catch(Exception ex){MessageBox.Show(ex.Message,Text);}finally{Enabled=true;}
        };
    }
    [STAThread] static void Main(string[] args){
        if(args.Length==6 && args[0]=="--verify-restore"){var data=BelowZeroDive.GuestVault.Exchange(IPAddress.Parse(args[1]),int.Parse(args[5]),args[2],BelowZeroDive.GuestInstall.Account(),null);if(data==null)throw new IOException("Missing guest checkpoint.");BelowZeroDive.GuestInstall.Resume(data,args[3],args[4]);return;}
        if(args.Length==2 && args[0]=="--verify-deploy"){Files.Deploy(args[1]);return;}
        Application.EnableVisualStyles();if(args.Length==2 && args[0]=="--preview"){using(var form=new Launcher(true))using(var bitmap=new Bitmap(form.ClientSize.Width,form.ClientSize.Height)){form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.FormBorderStyle=FormBorderStyle.None;form.code.Text="DEMO000000000000";form.address.Text="192.168.1.42";form.Show();Application.DoEvents();form.DrawToBitmap(bitmap,form.ClientRectangle);bitmap.Save(args[1],System.Drawing.Imaging.ImageFormat.Png);}return;}Application.Run(new Launcher());
    }
}
