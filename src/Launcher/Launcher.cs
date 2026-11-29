using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

internal class Launcher : Form
{
    readonly TextBox game=new TextBox();
    readonly Label info=new Label();
    readonly Button update=new Button{Visible=false},manual=new Button{Visible=false};
    readonly Button check=new Button();
    ReleaseUpdate available;
    async System.Threading.Tasks.Task CheckUpdates(string repository){
        if(!check.Enabled)return;
        check.Enabled=false;info.Text="Проверяю обновления…";
        try{
            var candidate=await ReleaseUpdate.Check(repository);
            if(IsDisposed || Disposing)return;
            if(candidate==null){
                available=null;update.Visible=manual.Visible=false;
                info.Text="Установлена актуальная версия "+ReleaseUpdate.Current+".";
            }else ShowUpdate(candidate);
        }catch(Exception ex){
            if(IsDisposed || Disposing)return;
            info.Text=ex is IOException?ex.Message:"Не удалось связаться с GitHub. Можно повторить проверку или открыть релизы.";
            manual.Visible=repository.Length>0;
        }finally{if(!IsDisposed && !Disposing)check.Enabled=true;}
    }
    void ShowUpdate(ReleaseUpdate candidate){
        if(IsDisposed || candidate==null)return;
        available=candidate;
        info.Text="Доступна версия "+candidate.VersionText;
        update.Visible=manual.Visible=true;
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
    void OpenWeb(string url){
        try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
        catch(Exception error){MessageBox.Show(error.Message,Text);}
    }
    void Add(Control c,string caption,int x,int y,int w,int h)
    {c.Text=caption;c.SetBounds(x,y,w,h);Controls.Add(c);}
    public Launcher(bool preview=false)
    {
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);Text="Dive Link "+ReleaseUpdate.Current;ClientSize=new Size(842,506);FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.Dpi;BackColor=Color.FromArgb(12,26,39);ForeColor=Color.WhiteSmoke;
        Font=new Font("Segoe UI",10);DoubleBuffered=true;
        var chart=new GamePoster();chart.SetBounds(0,0,302,506);Controls.Add(chart);
        string repository=ReleaseUpdate.Repository();
        var project=new LinkLabel{TextAlign=ContentAlignment.MiddleRight,LinkColor=Color.FromArgb(113,224,210),ActiveLinkColor=Color.White};
        Add(project,"GitHub проекта",630,27,175,28);project.Visible=repository.Length>0;
        project.LinkClicked+=(s,e)=>OpenWeb("https://github.com/"+repository);
        Add(update,"Обновить сейчас",338,415,228,35);
        Add(manual,"Обновить самому",577,415,228,35);
        Add(check,"Проверить обновления",338,21,208,32);
        check.Click+=async (sender,args)=>await CheckUpdates(repository);
        if(!preview)Shown+=async (sender,args)=>await CheckUpdates(repository);
        manual.Click+=(s,e)=>OpenWeb(available==null?"https://github.com/"+repository+"/releases/latest":available.ReleasePage);
        update.Click+=async (sender,args)=>{
            update.Enabled=false;
            try{
                var installer=await available.Download();
                Process.Start(installer);Close();
            }catch(Exception error){MessageBox.Show(error.Message,Text);update.Enabled=true;}
        };
        var title=new Label{Font=new Font("Segoe UI Semibold",23),ForeColor=Color.White};
        Add(title,"Dive Link",338,60,450,50);
        Add(new Label(),"Создание мира и подключение к другу доступны в главном меню игры в разделе «Мультиплеер».",339,125,450,68);
        Add(new Label(),"Папка Below Zero",338,232,400,23);
        Add(game,Detect(),338,262,358,28);
        var browse=new Button();Add(browse,"Обзор",707,259,98,32);
        browse.Click+=(s,e)=>{using(var d=new FolderBrowserDialog()){if(d.ShowDialog()==DialogResult.OK)game.Text=d.SelectedPath;}};
        var play=new Button();Add(play,"Запустить игру",338,345,467,46);
        Add(info,"",338,462,467,43);info.ForeColor=Color.FromArgb(167,198,210);
        foreach(Control c in Controls){
            var button=c as Button;if(button!=null){button.FlatStyle=FlatStyle.Flat;button.FlatAppearance.BorderColor=Color.FromArgb(56,94,110);
                button.BackColor=Color.FromArgb(24,49,64);button.ForeColor=ForeColor;button.Cursor=Cursors.Hand;}
            var field=c as TextBox;if(field!=null){field.BackColor=Color.FromArgb(23,47,61);field.ForeColor=Color.White;field.BorderStyle=BorderStyle.FixedSingle;}
        }
        play.BackColor=Color.FromArgb(82,218,197);play.ForeColor=Color.FromArgb(7,32,44);play.Font=new Font("Segoe UI Semibold",12);
        play.Click+=(s,e)=>{try{
            if(Process.GetProcessesByName("SubnauticaZero").Length>0)throw new IOException("Игра уже открыта.");
            Files.Deploy(game.Text);File.Delete(Path.Combine(game.Text,"BepInEx","config","DiveLinkLaunch.txt"));
            Process.Start(new ProcessStartInfo("steam://rungameid/848450"){UseShellExecute=true});info.Text="Игра запускается. Выберите «Мультиплеер» в главном меню.";
        }catch(Exception ex){MessageBox.Show(ex.Message,Text);}};
    }
    [STAThread] static void Main(string[] args){
        if(args.Length==6 && args[0]=="--verify-restore"){var data=BelowZeroDive.GuestVault.Exchange(IPAddress.Parse(args[1]),int.Parse(args[5]),args[2],BelowZeroDive.GuestInstall.Account(),null);if(data==null)throw new IOException("Missing guest checkpoint.");BelowZeroDive.GuestInstall.Resume(data,args[3],args[4]);return;}
        if(args.Length==2 && args[0]=="--verify-deploy"){Files.Deploy(args[1]);return;}
        Application.EnableVisualStyles();if(args.Length==2 && args[0]=="--preview"){using(var form=new Launcher(true))using(var bitmap=new Bitmap(form.ClientSize.Width,form.ClientSize.Height)){form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.FormBorderStyle=FormBorderStyle.None;form.Show();Application.DoEvents();form.DrawToBitmap(bitmap,form.ClientRectangle);bitmap.Save(args[1],System.Drawing.Imaging.ImageFormat.Png);}return;}Application.Run(new Launcher());
    }
}
