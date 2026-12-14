using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
public class ChildSwitch {
 [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSEnableChildSessions(bool enable);
 [DllImport("wtsapi32.dll",SetLastError=true)] public static extern bool WTSIsChildSessionsEnabled(out bool enabled);
 static int Main(string[] args){
  bool enabled; int pid;
  if(args.Length==1 && args[0]=="--enable"){
   if(!WTSIsChildSessionsEnabled(out enabled))return 11;
   if(!enabled && !WTSEnableChildSessions(true))return 12;
   return WTSIsChildSessionsEnabled(out enabled)&&enabled?0:13;
  }
  if(args.Length!=1 || !int.TryParse(args[0],out pid))return 10;
  using(Process owner=Process.GetProcessById(pid)){
   if(owner.SessionId!=Process.GetCurrentProcess().SessionId || !WTSIsChildSessionsEnabled(out enabled) || enabled)return 11;
   if(!WTSEnableChildSessions(true))return Marshal.GetLastWin32Error();
   try { owner.WaitForExit(); }
   finally { for(int i=0;i<3;i++){if(WTSEnableChildSessions(false)) break; Thread.Sleep(500);} }
   return WTSIsChildSessionsEnabled(out enabled)&&!enabled?0:12;
  }
 }
}
