using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Threading;
using AxMSTSCLib;

class Viewer:Form {
 [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSIsChildSessionsEnabled(out bool enabled);
 [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSGetChildSessionId(out uint id);
 [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSLogoffSession(IntPtr server,uint id,bool wait);
 [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr handle,int id,int flags,int key);
 [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr handle,int id);
 readonly AxMsRdpClient9NotSafeForScripting viewer=new AxMsRdpClient9NotSafeForScripting();
 [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint cmd);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
 readonly IntPtr previous=QiNative.GetForegroundWindow();
 readonly string channel="QiMini-"+Guid.NewGuid().ToString("N");
 readonly string state=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QiMiniDesktop");
 readonly string bin=AppDomain.CurrentDomain.BaseDirectory;
 readonly NotifyIcon tray=new NotifyIcon{Icon=SystemIcons.Application,Text="Qi Mini Desktop"};
 readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=500};
 readonly Stopwatch watch=Stopwatch.StartNew();
 readonly int parent=Process.GetCurrentProcess().SessionId;
 readonly EventWaitHandle pause;
 long login=-1;
 uint child=uint.MaxValue;
 bool launched,parked,pip,closing,disconnected;
 readonly bool demo=Array.IndexOf(Environment.GetCommandLineArgs(),"--test")>=0;
 readonly int desktopWidth,desktopHeight;
 static int ParseDim(string flag,int fallback,int min,int max){
  var args=Environment.GetCommandLineArgs();
  int idx=Array.IndexOf(args,flag);
  int val;
  if(idx>=0 && idx+1<args.Length && int.TryParse(args[idx+1],out val) && val>=min && val<=max)return val;
  return fallback;
 }
 static bool ShellReady(uint sessionId){
  try{
   foreach(var p in Process.GetProcessesByName("explorer")){
    try{if((uint)p.SessionId==sessionId)return true;}catch{}
    finally{p.Dispose();}
   }
  }catch{}
  return false;
 }
 string Marker {get{return Path.Combine(state,"viewer-"+parent+".txt");}}
 bool OwnChild(){uint id;return child!=uint.MaxValue && WTSGetChildSessionId(out id) && id==child && id>0 && id!=parent;}
 void Notify(string msg){tray.ShowBalloonTip(4000,"Qi Mini Desktop",msg,ToolTipIcon.Info);}
 void ShowDesktop(){
  parked=false;pip=false;TopMost=false;viewer.Enabled=true;ShowInTaskbar=true;WindowState=FormWindowState.Normal;
  ClientSize=new Size(960,600);
  Location=new Point(Screen.PrimaryScreen.WorkingArea.Left+80,Screen.PrimaryScreen.WorkingArea.Top+80);
  Text="Qi Mini Desktop - child desktop";
  Show();Activate();
 }
 void ShowPip(){
  if(!launched)return;
  parked=false;pip=true;viewer.Enabled=false;ShowInTaskbar=false;WindowState=FormWindowState.Normal;TopMost=true;
  var work=Screen.PrimaryScreen.WorkingArea;
  ClientSize=new Size(420,270);
  int x=work.Right-Width-16,y=work.Bottom-Height-16;
  Text=pause.WaitOne(0)?"Qi Mini Desktop - PiP (paused)":"Qi Mini Desktop - PiP";
  Show();
  QiNative.SetWindowPos(Handle,new IntPtr(-1),x,y,Width,Height,0x0010|0x0040);
 }
 void Park(){
  if(!launched||parked)return;
  pip=false;TopMost=false;viewer.Enabled=false;
  if(QiNative.GetForegroundWindow()==Handle){
   if(previous!=IntPtr.Zero && IsWindowVisible(previous) && !QiNative.IsIconic(previous))SetForegroundWindow(previous);
   if(QiNative.GetForegroundWindow()==Handle){
    for(IntPtr other=GetWindow(Handle,2);other!=IntPtr.Zero;other=GetWindow(other,2)){
     if(IsWindowVisible(other)&&!QiNative.IsIconic(other)&&QiNative.Title(other).Length>0&&QiNative.Owner(other)!=Process.GetCurrentProcess().Id){
      SetForegroundWindow(other);break;
     }
    }
   }
  }
  if(QiNative.GetForegroundWindow()==Handle){Notify("Select a working window, then use tray Park.");return;}
  WindowState=FormWindowState.Normal;
  var area=SystemInformation.VirtualScreen;
  if(!QiNative.SetWindowPos(Handle,IntPtr.Zero,area.Left-Width-256,area.Top-Height-256,0,0,21)){ShowDesktop();return;}
  parked=true;Notify("Parked off-screen. Double-click the tray icon to show. Ctrl+Alt+F11 pauses actions.");
 }
 void Pause(bool value){
  if(value)pause.Set();else pause.Reset();
  tray.Text=value?"Qi Mini Desktop - paused":"Qi Mini Desktop";
  if(pip)Text=value?"Qi Mini Desktop - PiP (paused)":"Qi Mini Desktop - PiP";
  Notify(value?"Paused. Resume from the tray.":"Ready.");
 }
 protected override void WndProc(ref Message msg){
  if(msg.Msg==0x312 && pause!=null)Pause(true);
  base.WndProc(ref msg);
 }
 public Viewer(){
  desktopWidth=ParseDim("--width",1280,800,3840);
  desktopHeight=ParseDim("--height",800,600,2160);
  pause=new EventWaitHandle(false,EventResetMode.ManualReset,@"Global\"+channel+"-pause");
  Text="Qi Mini Desktop - sign in locally";StartPosition=FormStartPosition.CenterScreen;
  ClientSize=new Size(960,600);MinimumSize=new Size(320,200);
  ((ISupportInitialize)viewer).BeginInit();Controls.Add(viewer);viewer.Dock=DockStyle.Fill;((ISupportInitialize)viewer).EndInit();
  var menu=new ContextMenuStrip();
  menu.Items.Add("Show desktop",null,(s,e)=>ShowDesktop());
  menu.Items.Add("Mini preview (PiP)",null,(s,e)=>ShowPip());
  menu.Items.Add("Park off-screen",null,(s,e)=>Park());
  menu.Items.Add("Pause input",null,(s,e)=>Pause(true));
  menu.Items.Add("Resume",null,(s,e)=>Pause(false));
  menu.Items.Add("End child session...",null,(s,e)=>Close());
  tray.ContextMenuStrip=menu;tray.DoubleClick+=(s,e)=>ShowDesktop();
  viewer.OnLoginComplete+=(s,e)=>{login=watch.ElapsedMilliseconds;Text="Qi Mini Desktop - child desktop";};
  viewer.OnDisconnected+=(s,e)=>{if(!closing){disconnected=true;Notify("Disconnected ("+e.discReason+").");BeginInvoke(new Action(Close));}};
  Resize+=(s,e)=>{if(!closing && launched && WindowState==FormWindowState.Minimized)BeginInvoke(new Action(Park));};
  Activated+=(s,e)=>{if(parked)BeginInvoke(new Action(()=>{if(parked)ShowDesktop();}));};
  timer.Tick+=(s,e)=>{try{TickSession();}catch(Exception ex){timer.Stop();ShowDesktop();MessageBox.Show(this,ex.Message,Text);Close();}};
 }
 protected override void OnShown(EventArgs e){
  base.OnShown(e);
  try{
   Directory.CreateDirectory(state);
   tray.Visible=true;
   if(demo)Text="Qi Mini Desktop - sign in locally | test closes in four minutes";
   if(!RegisterHotKey(Handle,1,3,122))Notify("Pause shortcut unavailable. Use tray Pause input.");
   bool enabled;uint id;
   if(!WTSIsChildSessionsEnabled(out enabled))throw new Win32Exception();
   if(WTSGetChildSessionId(out id))throw new Exception("A child session already exists. Qi will not attach to another session.");
   if(!enabled){
    var elevate=Process.Start(new ProcessStartInfo(Path.Combine(bin,"ChildSwitch.exe"),Process.GetCurrentProcess().Id.ToString()){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden});
    for(int i=0;i<50&&!elevate.HasExited;i++){
     if(WTSIsChildSessionsEnabled(out enabled)&&enabled)break;
     Thread.Sleep(100);
    }
    if(!enabled)throw new Exception("Child sessions could not be enabled.");
   }
   var settings=(MSTSCLib.IMsRdpExtendedSettings)viewer.GetOcx();
   viewer.Server="localhost";viewer.DesktopWidth=desktopWidth;viewer.DesktopHeight=desktopHeight;
   viewer.AdvancedSettings8.RedirectClipboard=false;viewer.AdvancedSettings8.RedirectDrives=false;viewer.AdvancedSettings8.RedirectPrinters=false;
   object mode=true;settings.set_Property("ConnectToChildSession",ref mode);
   viewer.AdvancedSettings9.EnableCredSspSupport=true;viewer.AdvancedSettings9.SmartSizing=true;viewer.AdvancedSettings9.EnableAutoReconnect=false;
   if(!true.Equals(settings.get_Property("ConnectToChildSession"))||WTSGetChildSessionId(out id))throw new Exception("Local-only connection unavailable");
   timer.Start();viewer.Connect();
  }catch(Exception ex){MessageBox.Show(this,ex.Message,Text);Close();}
 }
 void TickSession(){
  if(login<0)return;
  if(demo && watch.ElapsedMilliseconds-login>240000){Close();return;}
  uint id;
  if(child==uint.MaxValue && WTSGetChildSessionId(out id) && id>0 && id!=parent && id!=uint.MaxValue)child=id;
  if(!OwnChild())return;
  long sinceLogin=watch.ElapsedMilliseconds-login;
  if(!launched && (sinceLogin>8000 || (sinceLogin>1500 && ShellReady(child)))){
   var script=Path.GetFullPath(Path.Combine(bin,@"..\src\StartWorker.ps1"));
   var p=Process.Start(new ProcessStartInfo("powershell.exe","-NoProfile -NonInteractive -File \""+script+"\" "+child+" "+parent+" "+channel){UseShellExecute=false,CreateNoWindow=true});
   if(!p.WaitForExit(15000)||p.ExitCode!=0)throw new Exception("Could not start the child worker.");
   launched=true;
   File.WriteAllText(Marker,channel+"\n"+child+"\n"+Process.GetCurrentProcess().Id);
   Park();
  }
 }
 protected override void OnFormClosing(FormClosingEventArgs e){
  if(!demo && !disconnected && OwnChild() && e.CloseReason==CloseReason.UserClosing &&
   MessageBox.Show("Sign out the Qi child session and close its apps? Save work first.","Qi Mini Desktop",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){e.Cancel=true;return;}
  closing=true;timer.Stop();pause.Set();
  if(File.Exists(Marker)&&File.ReadAllText(Marker).StartsWith(channel))File.Delete(Marker);
  if(!disconnected && OwnChild() && !WTSLogoffSession(IntPtr.Zero,child,false))MessageBox.Show("Windows could not sign out the child. Check its status.");
  tray.Visible=false;tray.Dispose();UnregisterHotKey(Handle,1);pause.Dispose();
  base.OnFormClosing(e);
 }
 [STAThread] static void Main(){
  bool created;
  using(var gate=new Mutex(true,@"Local\QiMiniDesktop-Viewer",out created)){
   if(!created){MessageBox.Show("Qi Mini Desktop is already open. Use its tray icon.");return;}
   Application.EnableVisualStyles();Application.Run(new Viewer());
  }
 }
}
