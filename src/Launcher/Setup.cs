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
    [STAThread] static void Main(string[] args)
    {
        if(args.Length==2 && args[0]=="--verify-install"){Install(args[1]);return;}
        Application.EnableVisualStyles();
        using(var form=new Form()){
            form.Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);form.Text="Установка Dive Link 0.23.3";form.ClientSize=new Size(490,188);form.StartPosition=FormStartPosition.CenterScreen;
            form.Font=new Font("Segoe UI",10);form.FormBorderStyle=FormBorderStyle.FixedDialog;form.MaximizeBox=false;
            var label=new Label(){Text="Лаунчер для Subnautica: Below Zero. Все компоненты мода входят в установщик.\n\nПапка: "+Files.Home,Left=18,Top=16,Width=450,Height=100};
            var install=new Button(){Text="Установить и открыть",Left=230,Top=124,Width=237,Height=42};
            install.Click+=(s,e)=>{try{
                Install(Files.Home);
                string exe=Path.Combine(Files.Home,"Dive Link.exe");
                string programs=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                string target=Path.Combine(programs,"Dive Link - Below Zero.lnk");
                dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic shortcut=shell.CreateShortcut(target);shortcut.TargetPath=exe;shortcut.WorkingDirectory=Files.Home;shortcut.Save();
                Process.Start(exe);form.Close();
            }catch(Exception ex){MessageBox.Show(ex.Message,form.Text);}};
            form.Controls.Add(label);form.Controls.Add(install);Application.Run(form);
        }
    }
}
