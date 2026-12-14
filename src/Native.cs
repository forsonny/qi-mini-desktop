using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Collections.Generic;
using System.Drawing;

public static class QiNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback f,IntPtr param);
    delegate bool Callback(IntPtr h,IntPtr arg);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder text,int size);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint flags);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetNamedPipeClientSessionId(IntPtr h,out uint id);
    public static bool LocalClient(NamedPipeServerStream pipe,int host){
        uint id;
        return GetNamedPipeClientSessionId(pipe.SafePipeHandle.DangerousGetHandle(),out id) && id==host;
    }
    public static NamedPipeServerStream Pipe(string name){
        var acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        return new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,65536,65536,acl);
    }
    public static int Owner(IntPtr h){int pid;GetWindowThreadProcessId(h,out pid);return pid;}
    public static string Title(IntPtr h){var b=new StringBuilder(1024);GetWindowText(h,b,b.Capacity);return b.ToString();}
    public static List<long> Windows(){
        var items=new List<long>();
        EnumWindows(delegate(IntPtr h,IntPtr a){if(IsWindowVisible(h)&&Title(h).Length>0)items.Add(h.ToInt64());return true;},IntPtr.Zero);
        return items;
    }
    public static bool Hit(IntPtr h,int x,int y){return GetAncestor(WindowFromPoint(new Point(x,y)),2)==h;}
    public static Bitmap Capture(IntPtr h,int width,int height){
        if(width<=0||height<=0||(long)width*height>40000000)throw new Exception("Unsupported window dimensions");
        var bmp=new Bitmap(width,height);
        try{
            using(var g=Graphics.FromImage(bmp)){
                IntPtr dc=g.GetHdc();
                try{if(!PrintWindow(h,dc,2))throw new Exception("Window capture unsupported");}
                finally{g.ReleaseHdc(dc);}
            }
            return bmp;
        }catch{bmp.Dispose();throw;}
    }

    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int Style(IntPtr h,int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW")] static extern IntPtr Message(IntPtr h,uint msg,IntPtr wp,string lp,uint flags,uint ms,out IntPtr result);
    public static string Pattern(IntPtr root,IntPtr h) {
        if(h==IntPtr.Zero || GetAncestor(h,2)!=root || Owner(root)!=Owner(h))return "";
        var name=new StringBuilder(256);GetClassName(h,name,256);
        string cls=name.ToString().ToUpperInvariant();
        int style=Style(h,-16);
        if(cls=="EDIT"||cls.StartsWith("WINDOWSFORMS10.EDIT.")){
            if((style&32)!=0)return "Protected";
            if((style&2048)==0)return "Value";
        }
        if(cls=="BUTTON"||cls.StartsWith("WINDOWSFORMS10.BUTTON.")){
            switch(style&15){
                case 0:case 1:case 11:return "Invoke";
                case 2:case 3:case 5:case 6:return "Toggle";
            }
        }
        return "";
    }
    public static void ControlAction(IntPtr root,IntPtr h,string expected,string text){
        if(Pattern(root,h)!=expected)throw new Exception("Control changed");
        IntPtr result;
        bool write=expected=="Value";
        if(Message(h,write?12u:245u,IntPtr.Zero,write?text:null,2,1500,out result)==IntPtr.Zero || (write&&result==IntPtr.Zero))
            throw new Exception("Control did not confirm delivery. Check its state.");
    }
}
