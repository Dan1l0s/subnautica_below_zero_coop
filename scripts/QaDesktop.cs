using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public sealed class QaDesktop : SafeHandleZeroOrMinusOneIsInvalid {
    readonly string desktop;
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Startup {
        public int size;
        public string reserved,desktop,title;
        public int x,y,width,height,xChars,yChars,fill,flags;
        public short show,reservedSize;
        public IntPtr reservedPtr,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Child { public IntPtr process,thread; public int pid,tid; }
    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr devmode,uint flags,uint access,IntPtr security);
    [DllImport("user32",SetLastError=true)] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string application,StringBuilder command,IntPtr security,IntPtr threadSecurity,bool inherit,uint flags,IntPtr environment,string cwd,ref Startup startup,out Child child);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr value);

    public QaDesktop(string name):base(true){
        desktop=name;
        SetHandle(CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x01ff,IntPtr.Zero));
        if(IsInvalid)throw new Win32Exception();
    }
    protected override bool ReleaseHandle(){return CloseDesktop(handle);}
    public Process Start(string dir,string arguments){
        var exe=System.IO.Path.Combine(dir,"SubnauticaZero.exe");
        var startup=new Startup{size=Marshal.SizeOf(typeof(Startup)),desktop=@"WinSta0\"+desktop};
        Child child;
        if(!CreateProcess(exe,new StringBuilder("\""+exe+"\" "+arguments),IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,dir,ref startup,out child))throw new Win32Exception();
        try{return Process.GetProcessById(child.pid);}
        finally{CloseHandle(child.thread);CloseHandle(child.process);}
    }
}
