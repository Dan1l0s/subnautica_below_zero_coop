using System;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms;

internal class Setup
{
    static void Install(string folder)
    {
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("launcher"))
        using(var data=new MemoryStream()){stream.CopyTo(data);Files.WriteAtomic(Path.Combine(folder,"Dive Link.exe"),data.ToArray());}
    }
    static Form Window()
    {
        var background=Color.FromArgb(12,26,39);
        var muted=Color.FromArgb(165,196,209);
        bool updating=File.Exists(Path.Combine(Files.Home,"Dive Link.exe"));
        var form=new Form{
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath),Text="Установка Dive Link "+ProductVersion.Current,
            StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,
            Font=new Font("Segoe UI",10),BackColor=background,ForeColor=Color.WhiteSmoke,
            AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi,ClientSize=new Size(780,450)
        };
        var poster=new GamePoster{Bounds=new Rectangle(0,0,268,450)};
        var title=new Label{Text=updating?"Обновление Dive Link":"Установка Dive Link",Font=new Font("Segoe UI Semibold",22),
            Bounds=new Rectangle(301,49,452,55)};
        var description=new Label{Text="Кооператив для Subnautica: Below Zero. Лаунчер и мод входят в комплект.",
            ForeColor=muted,Bounds=new Rectangle(305,112,418,60)};
        var caption=new Label{Text="Папка лаунчера",ForeColor=muted,Bounds=new Rectangle(305,203,410,24)};
        var path=new TextBox{Text=Files.Home,ReadOnly=true,BorderStyle=BorderStyle.None,BackColor=Color.FromArgb(23,47,61),
            ForeColor=Color.White,Dock=DockStyle.Fill};
        var field=new Panel{Bounds=new Rectangle(305,232,433,39),BackColor=path.BackColor,Padding=new Padding(12,9,12,6)};
        field.Controls.Add(path);
        var install=new Button{Text=updating?"Обновить и открыть":"Установить и открыть",Font=new Font("Segoe UI Semibold",12),
            Bounds=new Rectangle(305,342,433,48),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(82,218,197),
            ForeColor=Color.FromArgb(7,32,44),Cursor=Cursors.Hand};
        install.FlatAppearance.BorderSize=0;
        form.Controls.AddRange(new Control[]{poster,title,description,caption,field,install});
        form.AcceptButton=install;form.ActiveControl=install;
        install.Click+=(s,e)=>{try{
            Install(Files.Home);
            string exe=Path.Combine(Files.Home,"Dive Link.exe");
            string programs=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string target=Path.Combine(programs,"Dive Link - Below Zero.lnk");
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut=shell.CreateShortcut(target);shortcut.TargetPath=exe;shortcut.WorkingDirectory=Files.Home;shortcut.Save();
            Process.Start(exe);form.Close();
        }catch(Exception ex){MessageBox.Show(ex.Message,form.Text);}};
        return form;
    }

    [STAThread] static void Main(string[] args)
    {
        if(args.Length==2 && args[0]=="--verify-install"){Install(args[1]);return;}
        Application.EnableVisualStyles();
        using(var form=Window()){
            if(args.Length==2 && args[0]=="--preview"){
                form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;
                form.Location=new Point(-20000,-20000);form.FormBorderStyle=FormBorderStyle.None;
                form.Show();Application.DoEvents();
                using(var bitmap=new Bitmap(form.ClientSize.Width,form.ClientSize.Height)){
                    form.DrawToBitmap(bitmap,form.ClientRectangle);
                    bitmap.Save(args[1],System.Drawing.Imaging.ImageFormat.Png);
                }
                return;
            }
            Application.Run(form);
        }
    }
}
