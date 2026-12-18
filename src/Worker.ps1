param([int]$ChildId=0,[int]$ParentSession=0,[string]$Channel='')
$ErrorActionPreference='Stop'
$base=Split-Path $PSScriptRoot
Add-Type -Path "$base\bin\QiNative.dll"
[void][QiNative]::SetProcessDPIAware()
. "$base\bin\OrcaLibrary.ps1"
Add-Type -ReferencedAssemblies System.Drawing,"$base\bin\QiNative.dll" -Namespace Qi -Name Focus -MemberDefinition (@'
[StructLayout(LayoutKind.Sequential)]
struct Box {
    public int left,top,right,bottom;
    public Box(System.Drawing.Rectangle r){left=r.Left;top=r.Top;right=r.Right;bottom=r.Bottom;}
}
[DllImport(@"GPU_DLL")] static extern int CaptureRegion(IntPtr h,Box bounds,Box crop,IntPtr pixels,long ticks);
[DllImport(@"GPU_DLL")] static extern int CaptureRegionEx(IntPtr h,Box bounds,Box crop,IntPtr pixels,long ticks,int flags);
[DllImport(@"GPU_DLL",CharSet=CharSet.Unicode)] static extern int OcrBgra(IntPtr pixels,int width,int height,System.Text.StringBuilder outBuf,int outChars);
[DllImport(@"GPU_DLL")] static extern void CloseGpu();
static readonly object gate=new object();
static readonly System.Threading.Timer idle=new System.Threading.Timer(ReleaseIdle,null,-1,-1);
static long expires;
[DllImport(@"GPU_DLL")] static extern int StartGpu(IntPtr h);
static string active,starting,unavailable;
static long retryAt;
static void RefreshIdle(){
    expires=System.Diagnostics.Stopwatch.GetTimestamp()+45*System.Diagnostics.Stopwatch.Frequency;
    idle.Change(45100,-1);
}
static void ReleaseIdle(object unused){
    lock(gate){
        if(active!=null && System.Diagnostics.Stopwatch.GetTimestamp()>=expires){
            CloseGpu();
            active=null;
        }
    }
}
public static void StopGpu(){
    lock(gate){
        starting=null;
        if(active!=null){CloseGpu();active=null;}
    }
}
static void WarmUp(IntPtr h,string token){
    lock(gate){
        try{
            if(starting!=token)return;
            active=null;
            if(StartGpu(h)==0){
                active=token;
                RefreshIdle();
            }
        }catch(DllNotFoundException){}
        catch(EntryPointNotFoundException){}
        catch(BadImageFormatException){}
        finally{
            if(active==null){
                unavailable=token;
                retryAt=System.Diagnostics.Stopwatch.GetTimestamp()+30*System.Diagnostics.Stopwatch.Frequency;
            }
            starting=null;
        }
    }
}
public static System.Drawing.Bitmap TryGpu(IntPtr h,string token,System.Drawing.Rectangle bounds,int[] v,long ticks,out System.Drawing.Rectangle area){
    return TryGpuEx(h,token,bounds,v,ticks,false,1000000,4000000,out area);
}
public static System.Drawing.Bitmap TryGpuEx(IntPtr h,string token,System.Drawing.Rectangle bounds,int[] v,long ticks,bool allowAlpha,long maxTotal,long maxArea,out System.Drawing.Rectangle area){
    area=System.Drawing.Rectangle.Empty;
    if(v.Length==0||v.Length%4!=0||v.Length>32)return null;
    long total=0;
    for(int i=0;i<v.Length;i+=4){
        var r=new System.Drawing.Rectangle(v[i],v[i+1],v[i+2],v[i+3]);
        if(r.X<0||r.Y<0||r.Width<=0||r.Height<=0||r.X>bounds.Width-r.Width||r.Y>bounds.Height-r.Height)return null;
        total+=(long)r.Width*r.Height;
        area=i==0?r:System.Drawing.Rectangle.Union(area,r);
    }
    if(total>maxTotal||(long)area.Width*area.Height>maxArea)return null;
    if(!System.Threading.Monitor.TryEnter(gate))return null;
    try{
        if(active!=token){
            if(unavailable==token && ticks<retryAt)return null;
            if(starting==null){
                starting=token;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate{WarmUp(h,token);});
            }
            return null;
        }
        var bmp=new System.Drawing.Bitmap(area.Width,area.Height);
        bool ok=false;
        try{
            var bits=bmp.LockBits(new System.Drawing.Rectangle(0,0,area.Width,area.Height),System.Drawing.Imaging.ImageLockMode.WriteOnly,bmp.PixelFormat);
            int result;
            try{
                try{result=CaptureRegionEx(h,new Box(bounds),new Box(area),bits.Scan0,ticks,allowAlpha?2:0);}
                catch(EntryPointNotFoundException){result=CaptureRegion(h,new Box(bounds),new Box(area),bits.Scan0,ticks);}
            }finally{bmp.UnlockBits(bits);}
            RefreshIdle();
            if(result!=0 && result!=-1 && result!=-6)active=null;
            if(result!=0)return null;
            ok=true;
            return bmp;
        }catch(DllNotFoundException){return null;}
        catch(EntryPointNotFoundException){return null;}
        catch(BadImageFormatException){return null;}
        finally{if(!ok)bmp.Dispose();}
    }finally{System.Threading.Monitor.Exit(gate);}
}
public static string RunOcr(System.Drawing.Bitmap bmp){
    if(bmp==null||bmp.Width<=0||bmp.Height<=0)return null;
    var rect=new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height);
    var bits=bmp.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
    try{
        int stride=bmp.Width*4;
        var sb=new System.Text.StringBuilder(65536);
        int len;
        if(bits.Stride==stride){
            len=OcrBgra(bits.Scan0,bmp.Width,bmp.Height,sb,sb.Capacity);
        }else{
            byte[] buf=new byte[stride*bmp.Height];
            for(int y=0;y<bmp.Height;y++)Marshal.Copy(IntPtr.Add(bits.Scan0,bits.Stride*y),buf,stride*y,stride);
            var handle=GCHandle.Alloc(buf,GCHandleType.Pinned);
            try{len=OcrBgra(handle.AddrOfPinnedObject(),bmp.Width,bmp.Height,sb,sb.Capacity);}
            finally{handle.Free();}
        }
        return len>=0?sb.ToString(0,len):null;
    }catch(DllNotFoundException){return null;}
    catch(EntryPointNotFoundException){return null;}
    catch(BadImageFormatException){return null;}
    finally{bmp.UnlockBits(bits);}
}
[DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flag);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
delegate bool VisitWindow(IntPtr child,IntPtr root);
[DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr root,VisitWindow visit,IntPtr data);
public static bool HasProtectedField(IntPtr root){
    bool found=false;
    EnumChildWindows(root,delegate(IntPtr child,IntPtr parent){
        found=IsWindowVisible(child)&&QiNative.Pattern(parent,child)=="Protected";
        return !found;
    },root);
    return found;
}
[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,IntPtr title);
[DllImport("user32.dll")] public static extern IntPtr ChildWindowFromPointEx(IntPtr h,System.Drawing.Point p,uint flags);
[DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h,ref System.Drawing.Point p);
[DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
[DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
[DllImport("user32.dll")] static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
[DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point p);
[DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,IntPtr w,IntPtr l,uint flags,uint ms,out IntPtr result);
public static bool Ready(IntPtr h,int delay){
    System.Threading.Thread.Sleep(delay);
    IntPtr result;
    return SendMessageTimeout(h,0,IntPtr.Zero,IntPtr.Zero,2,80,out result)!=IntPtr.Zero;
}
static void CheckPoint(IntPtr h,int x,int y,System.Threading.EventWaitHandle pause){
    if(pause.WaitOne(0)||QiNative.GetAsyncKeyState(27)<0||GetAncestor(QiNative.GetForegroundWindow(),2)!=h||!QiNative.Hit(h,x,y))
        throw new InvalidOperationException("Pointer target changed or paused. Inspect the result.");
}
public static void Pointer(IntPtr h,int[] path,System.Threading.EventWaitHandle pause){
    int x=path[0],y=path[1];
    CheckPoint(h,x,y,pause);
    if(QiNative.GetAsyncKeyState(1)<0||!SetCursorPos(x,y))throw new InvalidOperationException("Pointer unavailable");
    CheckPoint(h,x,y,pause);
    System.Drawing.Point p;
    if(!GetCursorPos(out p)||p.X!=x||p.Y!=y)throw new InvalidOperationException("Pointer moved");
    mouse_event(2,0,0,0,UIntPtr.Zero);
    try{
        System.Threading.Thread.Sleep(12);
        for(int i=2;i<path.Length;i+=2){
            int dx=path[i]-x,dy=path[i+1]-y;
            int steps=Math.Min(32,Math.Max(1,(Math.Max(Math.Abs(dx),Math.Abs(dy))+7)/8));
            for(int j=1;j<=steps;j++){
                int a=x+dx*j/steps,b=y+dy*j/steps;
                CheckPoint(h,a,b,pause);
                if(!SetCursorPos(a,b))throw new InvalidOperationException("Drag interrupted");
                System.Threading.Thread.Sleep(4);
            }
            x=path[i];y=path[i+1];
        }
    }finally{mouse_event(4,0,0,0,UIntPtr.Zero);}
}
public static void PhysicalDrag(IntPtr h,int sx,int sy,int ex,int ey,Func<bool> aborted){
    if(aborted!=null && aborted())throw new InvalidOperationException("Physical drag interrupted by human takeover.");
    if(!SetCursorPos(sx,sy))throw new InvalidOperationException("Pointer unavailable");
    mouse_event(2,0,0,0,UIntPtr.Zero);
    try{
        System.Threading.Thread.Sleep(12);
        int dx=ex-sx,dy=ey-sy;
        int steps=Math.Min(32,Math.Max(1,(Math.Max(Math.Abs(dx),Math.Abs(dy))+7)/8));
        for(int j=1;j<=steps;j++){
            if((aborted!=null && aborted()) || QiNative.GetAsyncKeyState(27)<0)throw new InvalidOperationException("Physical drag interrupted by human takeover.");
            int a=sx+dx*j/steps,b=sy+dy*j/steps;
            if(!SetCursorPos(a,b))throw new InvalidOperationException("Drag interrupted");
            System.Threading.Thread.Sleep(5);
        }
    }finally{mouse_event(4,0,0,0,UIntPtr.Zero);}
}
public static byte[] Region(IntPtr h,int width,int height,int[] v){
    if(v.Length!=4||v[0]<0||v[1]<0||v[2]<1||v[3]<1||v[0]>width-v[2]||v[1]>height-v[3]||(long)v[2]*v[3]>1000000)
        throw new ArgumentException("Invalid watch rectangle");
    using(var bmp=QiNative.Capture(h,width,height))
        return Pixels(bmp,new System.Drawing.Rectangle(v[0],v[1],v[2],v[3]));
}
public static byte[] RegionFast(IntPtr h,string token,System.Drawing.Rectangle bounds,int[] v,long ticks){
    if(v.Length!=4||v[0]<0||v[1]<0||v[2]<1||v[3]<1||v[0]>bounds.Width-v[2]||v[1]>bounds.Height-v[3]||(long)v[2]*v[3]>1000000)
        throw new ArgumentException("Invalid watch rectangle");
    System.Drawing.Rectangle area;
    using(var gpu=TryGpuEx(h,token,bounds,v,ticks,false,1000000,1000000,out area)){
        if(gpu!=null)return Pixels(gpu,new System.Drawing.Rectangle(0,0,gpu.Width,gpu.Height));
    }
    return Region(h,bounds.Width,bounds.Height,v);
}
static byte[] Pixels(System.Drawing.Bitmap bmp,System.Drawing.Rectangle rect){
    var bits=bmp.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadOnly,bmp.PixelFormat);
    try{
        int stride=rect.Width*4;
        byte[] data=new byte[stride*rect.Height];
        for(int y=0;y<rect.Height;y++)Marshal.Copy(IntPtr.Add(bits.Scan0,bits.Stride*y),data,stride*y,stride);
        return data;
    }finally{bmp.UnlockBits(bits);}
}
// The worker serializes requests. Reuse only the encoding buffer, never a frame.
static readonly System.IO.MemoryStream png=new System.IO.MemoryStream();
static System.Drawing.Imaging.ImageCodecInfo jpegCodec;
static System.Drawing.Imaging.ImageCodecInfo GetJpegCodec(){
    if(jpegCodec!=null)return jpegCodec;
    foreach(var c in System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders())
        if(c.MimeType=="image/jpeg"){jpegCodec=c;break;}
    return jpegCodec;
}
public static string EncodeJpeg(System.Drawing.Bitmap bmp,int quality,int limit){
    var codec=GetJpegCodec();
    if(codec==null)return null;
    int q=Math.Min(100,Math.Max(1,quality));
    png.SetLength(0);
    try{
        using(var ep=new System.Drawing.Imaging.EncoderParameters(1)){
            ep.Param[0]=new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)q);
            bmp.Save(png,codec,ep);
        }
        return png.Length>limit ? null : Convert.ToBase64String(png.GetBuffer(),0,(int)png.Length);
    }finally{
        Array.Clear(png.GetBuffer(),0,(int)png.Length);
        png.SetLength(0);
        if(png.Capacity>limit*2)png.Capacity=0;
    }
}
public static string Encode(System.Drawing.Bitmap bmp,int limit){
    png.SetLength(0);
    try{
        bmp.Save(png,System.Drawing.Imaging.ImageFormat.Png);
        return png.Length>limit ? null : Convert.ToBase64String(png.GetBuffer(),0,(int)png.Length);
    }finally{
        Array.Clear(png.GetBuffer(),0,(int)png.Length);
        png.SetLength(0);
        if(png.Capacity>limit*2)png.Capacity=0;
    }
}
public static string Fingerprint(System.Drawing.Bitmap bmp,System.Drawing.Rectangle rect){
    using(var sha=System.Security.Cryptography.SHA256.Create())
        return Convert.ToBase64String(sha.ComputeHash(Pixels(bmp,rect)));
}
public static bool Different(byte[] a,byte[] b){
    for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return true;
    return false;
}
[StructLayout(LayoutKind.Sequential)] struct InputInfo { public uint size,time; }
[DllImport("user32.dll")] static extern bool GetLastInputInfo(ref InputInfo info);
public static long LastInput(){
    var info=new InputInfo{size=(uint)Marshal.SizeOf(typeof(InputInfo))};
    return GetLastInputInfo(ref info)?(long)info.time:-1;
}
'@).Replace('GPU_DLL',"$base\bin\QiGpu.dll")
$focusDir=Join-Path $env:LOCALAPPDATA 'QiMiniDesktop\focus-v1'
function Get-ForegroundRoot([IntPtr]$fg=[QiNative]::GetForegroundWindow()) {
 if($fg -eq [IntPtr]::Zero){return $fg}
 $top=[Qi.Focus]::GetAncestor($fg,2)
 if($top -eq [IntPtr]::Zero){return $fg}
 $top
}
$session=(Get-Process -Id $PID).SessionId
if($ChildId -and ($session -ne $ChildId -or $session -eq $ParentSession -or $Channel -notmatch '^QiMini-[a-f0-9]{32}$')){throw 'Wrong child session'}
$BlockedAppFragments+=@('credentialui','credential dialog','windows security','logonui','consent','qi mini desktop setup','qi mini desktop | physical control','qi mini desktop - sign in locally','qi mini desktop - child desktop','qi mini desktop - pip','keepass','password manager')
$mutex=[Threading.Mutex]::new($false,"Local\QiMiniDesktop-Input")
$paused=if($ChildId){[Threading.EventWaitHandle]::OpenExisting("Global\$Channel-pause")}
$script:activeMode='background'
$script:physicalGuard=$null
function Assert-Running {
 if($paused -and $paused.WaitOne(0)){throw 'Paused'}
 if($script:physicalGuard -and $script:physicalGuard.Tripped){throw "Physical takeover ($($script:physicalGuard.Reason)). Inspect before continuing."}
 if(($ChildId -or $script:activeMode -eq 'physical') -and [QiNative]::GetAsyncKeyState(27) -lt 0){throw 'Paused or Escape pressed'}
}
function Read-Window([long]$Number) {
 $handle=[IntPtr]$Number
 $owner=[QiNative]::Owner($handle)
 $p=if($ChildId){[Diagnostics.Process]::GetProcessById($owner)}else{Get-Process -Id $owner -ErrorAction Stop}
 if($p.ProcessName -in "QiMini","ChildSwitch" -or $p.SessionId -ne $session -or $p.Id -le 4){throw 'Wrong session'}
 $title=[QiNative]::Title($handle)
 if(!$title){throw 'Missing window'}
 Assert-OrcaProcessAllowed $p
 foreach($word in $BlockedAppFragments){if($title.ToLowerInvariant().Contains($word)){throw 'Protected window'}}
 $app=$p.ProcessName
 if($app -eq 'ApplicationFrameHost'){
  $core=[Qi.Focus]::FindWindowEx($handle,[IntPtr]::Zero,'Windows.UI.Core.CoreWindow',[IntPtr]::Zero)
  if($core -ne [IntPtr]::Zero){
   $hosted=Get-Process -Id ([QiNative]::Owner($core)) -ErrorAction Stop
   if($hosted.SessionId -ne $session){throw 'Wrong session'}
   Assert-OrcaProcessAllowed $hosted
   $app=$hosted.ProcessName
  }
 }
 $w=[pscustomobject]@{window="$session-$($p.Id)-$($p.StartTime.Ticks)-$Number";app=$p.ProcessName;title=$title;focused=((Get-ForegroundRoot) -eq $handle)}
 if($app -ne $p.ProcessName){$w|Add-Member NoteProperty hostedApp $app}
 if(!$ChildId -and $app -ne 'ApplicationFrameHost' -and $app -match '^[a-z0-9_. -]+$'){
  $risk=@(foreach($op in 'click','invoke','select','toggle','scroll','set','move','drag','photoshopSelect'){
   if([IO.File]::Exists("$focusDir\$app.$op")){$op}
  })
  if($risk.Count){$w|Add-Member NoteProperty preferChildFor $risk}
 }
 $w
}
$handles=@{}
$captureRoot=@{}
$timings=@{}
function Read-Controls($root,$bounds,$req) {
 $walker=[Windows.Automation.TreeWalker]::ControlViewWalker
 $queue=[Collections.Queue]::new()
 $queue.Enqueue(@($root,0))
 $result=[Collections.Generic.List[object]]::new()
 $limit=if($req.limit){[Math]::Min(500,[int]$req.limit)}else{80}
 $depth=if($null -ne $req.depth){[int]$req.depth}else{10}
 $seen=0
 while($queue.Count -and $seen -lt 1200 -and $result.Count -lt $limit){
  $pair=$queue.Dequeue();$el=$pair[0];$level=$pair[1];$seen++
  try {
   if(Test-OrcaSensitiveElement $el){continue}
   $role=$el.Current.ControlType.ProgrammaticName.Split('.')[-1]
   $name=[string]$el.Current.Name
   $aid=[string]$el.Current.AutomationId
   $actions=@($el.GetSupportedPatterns()|ForEach-Object {$_.ProgrammaticName.Split('.')[0].Replace('PatternIdentifiers','').Replace('Pattern','')}|Where-Object {$_ -in 'Invoke','Value','Toggle','SelectionItem','Scroll','ExpandCollapse','RangeValue'})
   $native=[QiNative]::Pattern($h,[IntPtr]$el.Current.NativeWindowHandle)
   if($native -eq "Protected"){continue}
   if($native -eq "Value" -and $role -eq "Pane"){$name="";$role="Edit"}
   if($native -and $actions -notcontains $native){$actions+=$native}
   if((!$req.interactive -or $actions.Count) -and (!$req.find -or "$name $aid $role".IndexOf([string]$req.find,[StringComparison]::OrdinalIgnoreCase) -ge 0)){
    $rid=(@($el.GetRuntimeId()) -join '_')
    if($native -and !$ChildId){
     if($handles.Count -ge 500){$handles.Clear()}
     $handles[$req.window+':'+$rid]=[IntPtr]$el.Current.NativeWindowHandle
    }
    $data=[ordered]@{id=$rid;role=$role;name=$name.Substring(0,[Math]::Min(180,$name.Length))}
    if($aid){$data.automationId=$aid}
    if($actions.Count){$data.actions=$actions}
    if($req.values -and $actions -contains 'Value'){$data.value=if($native -eq "Value" -and $el.Current.ControlType.ProgrammaticName -eq "ControlType.Pane"){([string]$el.Current.Name).Substring(0,[Math]::Min(500,([string]$el.Current.Name).Length))}else{Get-OrcaValueText $el}}
    $frame=Get-OrcaElementFrame $el $bounds
    if($frame){$data.rect=@($frame.x,$frame.y,$frame.width,$frame.height)}
    $result.Add($data)
   }
   if($level -lt $depth){
    $kid=$walker.GetFirstChild($el)
    while($kid -and $queue.Count+$seen -lt 1200){$queue.Enqueue(@($kid,($level+1)));$kid=$walker.GetNextSibling($kid)}
   }
  }catch{continue}
 }
 [pscustomobject]@{controls=$result.ToArray();truncated=($queue.Count -gt 0 -or $seen -ge 1200);depth=$depth}
}
function Format-WinRtOcr($bmp,$offsetX,$offsetY,$response) {
 $raw=[Qi.Focus]::RunOcr($bmp)
 if($null -eq $raw){return}
 $lines=@{}
 $words=[Collections.Generic.List[object]]::new()
 foreach($entry in ($raw -split "`n")){
  if(!$entry){continue}
  $parts=$entry -split "`t",3
  if($parts.Count -ne 3){continue}
  $li=[int]$parts[0]
  $nums=@($parts[1].Split(',')|ForEach-Object {[int]$_})
  $txt=$parts[2]
  if(!$lines.ContainsKey($li)){$lines[$li]=[Collections.Generic.List[string]]::new()}
  $lines[$li].Add($txt)
  $words.Add([ordered]@{text=$txt;rect=@(($nums[0]+$offsetX),($nums[1]+$offsetY),$nums[2],$nums[3])})
 }
 $joined=(@($lines.Keys|Sort-Object|ForEach-Object {$lines[$_] -join ' '}) -join "`n").Trim()
 if($joined.Length -gt 5000){$joined=$joined.Substring(0,5000)}
 $response.ocr=$joined
 $response.ocrWords=$words.ToArray()
 $response.ocrBackend='winrt'
}
function Encode-JpegPayload($bmp,$quality) {
 $q=if($null -ne $quality){[int]$quality}else{82}
 foreach($scale in 1.0,0.75,0.5,0.35){
  $target=$bmp
  $owned=$false
  try{
   if($scale -lt 1.0){
    $nw=[Math]::Max(1,[int][Math]::Round($bmp.Width*$scale))
    $nh=[Math]::Max(1,[int][Math]::Round($bmp.Height*$scale))
    $target=[Drawing.Bitmap]::new($nw,$nh)
    $owned=$true
    $g=[Drawing.Graphics]::FromImage($target)
    try{$g.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic;$g.DrawImage($bmp,0,0,$nw,$nh)}finally{$g.Dispose()}
   }
   $encoded=[Qi.Focus]::EncodeJpeg($target,$q,$MaxScreenshotPngBytes)
   if($encoded){return @{width=$target.Width;height=$target.Height;scale=$scale;mimeType='image/jpeg';base64=$encoded}}
  }finally{if($owned){$target.Dispose()}}
 }
 throw 'Capture too large'
}
function Capture-Window($handle,$bounds,$req,$response,$ticks) {
 $bmp=$null
 $tree=$response.tree
 $area=[Drawing.Rectangle]::Empty
 $regions=if($req.crops){$req.crops}else{$req.crop}
 $isJpeg=$req.format -eq 'jpeg'
 if(!$req.annotate -and $req.backend -ne 'window'){
  $frame=[Drawing.Rectangle]::new($bounds.x,$bounds.y,$bounds.width,$bounds.height)
  if($regions){
   $bmp=[Qi.Focus]::TryGpuEx($handle,$req.window,$frame,$regions,$ticks,$isJpeg,1000000,4000000,[ref]$area)
  }else{
   $full=@(0,0,$bounds.width,$bounds.height)
   $bmp=[Qi.Focus]::TryGpuEx($handle,$req.window,$frame,$full,$ticks,$isJpeg,8500000,8500000,[ref]$area)
  }
 }
 if($bmp){$response.captureBackend='gpu'}
 else{
  $area=[Drawing.Rectangle]::Empty
  $response.captureBackend='window'
  $bmp=[QiNative]::Capture($handle,$bounds.width,$bounds.height)
 }
 try{
  if($req.ocr -and !$req.crops){
   if($req.crop){
    $cv=$req.crop
    if($cv.Count -ne 4 -or $cv[0] -lt 0 -or $cv[1] -lt 0 -or $cv[2] -le 0 -or $cv[3] -le 0 -or $cv[0]+$cv[2] -gt $bounds.width -or $cv[1]+$cv[3] -gt $bounds.height){throw 'Invalid crop'}
    if($response.captureBackend -eq 'gpu'){
     Format-WinRtOcr $bmp $cv[0] $cv[1] $response
    }else{
     $ocrCut=$bmp.Clone([Drawing.Rectangle]::new($cv[0],$cv[1],$cv[2],$cv[3]),$bmp.PixelFormat)
     try{Format-WinRtOcr $ocrCut $cv[0] $cv[1] $response}finally{$ocrCut.Dispose()}
    }
   }else{
    Format-WinRtOcr $bmp 0 0 $response
   }
  }
  if($req.annotate){
   $g=[Drawing.Graphics]::FromImage($bmp)
   try{$i=0;foreach($c in $tree.controls){$i++;if(!$c.rect){continue};$r=$c.rect
    $g.DrawRectangle([Drawing.Pens]::OrangeRed,[int]$r[0],[int]$r[1],[int]$r[2],[int]$r[3])
    $g.FillRectangle([Drawing.Brushes]::Black,[int]$r[0],[int]$r[1],30,16)
    $g.DrawString("$i",[Drawing.SystemFonts]::DefaultFont,[Drawing.Brushes]::Yellow,[float]$r[0],[float]$r[1])
   }}finally{$g.Dispose()}
  }
  if($req.crops){
   $v=[int[]]$req.crops
   if($v.Length -gt 32 -or $v.Length%4){throw 'Expected 1-8 rectangles'}
   $total=0L
   $q=if($null -ne $req.quality){[int]$req.quality}else{82}
   for($i=0;$i -lt $v.Length;$i+=4){
    $rect=[Drawing.Rectangle]::new($v[$i],$v[$i+1],$v[$i+2],$v[$i+3])
    $rect.Offset(-$area.X,-$area.Y)
    $total+=[long]$rect.Width*$rect.Height
    if($rect.X -lt 0 -or $rect.Y -lt 0 -or $rect.Width -lt 1 -or $rect.Height -lt 1 -or $rect.X -gt $bmp.Width-$rect.Width -or $rect.Y -gt $bmp.Height-$rect.Height -or $total -gt 1000000){throw 'Invalid crops or more than one million pixels'}
    $item=@{width=$rect.Width;height=$rect.Height;scale=1}
    if($isJpeg){$item.mimeType='image/jpeg'}
    if($req.changed){
     $item.digest=[Qi.Focus]::Fingerprint($bmp,$rect)
     $item.unchanged=[bool]($req.previous -and $req.previous[$i/4] -ceq $item.digest)
    }
    if(!$item.unchanged){
     $cut=$bmp.Clone($rect,$bmp.PixelFormat)
     try{$item.base64=if($isJpeg){[Qi.Focus]::EncodeJpeg($cut,$q,$MaxScreenshotPngBytes)}else{[Qi.Focus]::Encode($cut,$MaxScreenshotPngBytes)}}finally{$cut.Dispose()}
     if(!$item.base64){throw 'Region too large for capture. Request a smaller region.'}
    }
    $item
   }
   return
  }
  if($req.crop){
   $v=if($response.captureBackend -eq 'gpu'){@(0,0,$bmp.Width,$bmp.Height)}else{$req.crop}
   if($v.Count -ne 4 -or $v[0] -lt 0 -or $v[1] -lt 0 -or $v[2] -le 0 -or $v[3] -le 0 -or $v[0]+$v[2] -gt $bmp.Width -or $v[1]+$v[3] -gt $bmp.Height){throw 'Invalid crop'}
   if($response.captureBackend -eq 'window'){
    $cut=$bmp.Clone([Drawing.Rectangle]::new($v[0],$v[1],$v[2],$v[3]),$bmp.PixelFormat);$bmp.Dispose();$bmp=$cut
   }
   if($isJpeg){return Encode-JpegPayload $bmp $req.quality}
   if([long]$bmp.Width*$bmp.Height*4 -le $MaxScreenshotPngBytes){
    $encoded=[Qi.Focus]::Encode($bmp,$MaxScreenshotPngBytes)
    if($encoded){return @{width=$bmp.Width;height=$bmp.Height;scale=1;base64=$encoded}}
   }
  }
  if($isJpeg){return Encode-JpegPayload $bmp $req.quality}
  $image=Get-OrcaBoundedScreenshotPayload $bmp
  if(!$image.base64){throw 'Capture too large'}
  $image
 }finally{$bmp.Dispose()}
}
function Get-Point($xy,$bounds,$h,[switch]$Virtual) {
 if($xy.Count -ne 2 -or $xy[0] -lt 0 -or $xy[1] -lt 0 -or $xy[0] -ge $bounds.width -or $xy[1] -ge $bounds.height){throw 'Point outside target'}
 $pt=Get-OrcaScreenPoint ([pscustomobject]@{x=$xy[0];y=$xy[1]}) $bounds
 if(!$Virtual -and ![QiNative]::Hit($h,$pt.x,$pt.y)){throw 'Point is obscured'}
 $pt
}
function Resolve-VirtualPoint($xy,$bounds,$h){
 $pt=Get-Point $xy $bounds $h -Virtual
 $dest=$h
 for($level=0;$level -lt 32;$level++){
  $client=[Drawing.Point]::new($pt.x,$pt.y)
  if(![Qi.Focus]::ScreenToClient($dest,[ref]$client)){throw 'Missing client area'}
  $next=[Qi.Focus]::ChildWindowFromPointEx($dest,$client,1)
  if($next -eq [IntPtr]::Zero -or ![Qi.Focus]::IsWindowEnabled($next) -or [QiNative]::Owner($next) -ne [QiNative]::Owner($h)){throw 'Expected an enabled client area in the same process'}
  if($next -eq $dest){
   if($client.X -lt 0 -or $client.Y -lt 0 -or $client.X -gt 32767 -or $client.Y -gt 32767){throw 'Invalid client coordinates'}
   $element=[Windows.Automation.AutomationElement]::FromHandle($dest)
   if(!$element -or (Test-OrcaSensitiveElement $element) -or [QiNative]::Pattern($h,$dest) -eq 'Protected'){throw 'Protected target'}
   return @{handle=$dest;x=$client.X;y=$client.Y}
  }
  $dest=$next
 }
 throw 'Window nesting limit'
}
function Send-VirtualPointer($req,$bounds,$h,$root,$before){
 if($req.op -notin 'move','click','drag' -or [QiNative]::IsIconic($h) -or ![Qi.Focus]::IsWindowVisible($h)){throw 'Expected a visible, restored virtual pointer target'}
 if((Test-OrcaSensitiveElement $root) -or [Qi.Focus]::HasProtectedField($h) -or $root.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsPasswordProperty,$true))){throw 'Protected window'}
 $start=Resolve-VirtualPoint $req.at $bounds $h
 $dest=$start.handle
 if($req.op -eq 'drag'){
  $end=Resolve-VirtualPoint $req.to $bounds $h
  if($end.handle -ne $dest){throw 'Drag must stay in one control'}
 }
 $owner=[QiNative]::Owner($h)
 $current=Get-OrcaWindowFrame ([pscustomobject]@{MainWindowHandle=$h}) $root
 foreach($key in 'x','y','width','height'){if($current.$key -ne $bounds.$key){throw 'Window moved'}}
 if((Read-Window $h.ToInt64()).window -cne $req.window){throw 'Target changed'}
 $packed=[IntPtr](($start.y -shl 16) -bor $start.x)
 $down=$false
 try{
  $steps=if($req.op -eq 'drag'){20}else{0}
  for($i=0;$i -le $steps;$i++){
   Assert-Running
   if((Get-ForegroundRoot) -ne $before -or [QiNative]::GetAsyncKeyState(1) -lt 0){throw 'Foreground or mouse button changed. Check the result.'}
   if($i){
    $x=[int]($start.x+($end.x-$start.x)*$i/$steps)
    $y=[int]($start.y+($end.y-$start.y)*$i/$steps)
    $packed=[IntPtr](($y -shl 16) -bor $x)
   }
   if([Qi.Focus]::GetAncestor($dest,2) -ne $h -or [QiNative]::Owner($dest) -ne $owner){throw 'Virtual target changed'}
   if(![Qi.Focus]::PostMessage($dest,512,[IntPtr]([int]$down),$packed)){throw 'Virtual move failed'}
   if(!$i -and $req.op -ne 'move'){
    Start-Sleep -Milliseconds 24
    Assert-Running
    if((Get-ForegroundRoot) -ne $before -or [QiNative]::GetAsyncKeyState(1) -lt 0 -or (Resolve-VirtualPoint $req.at $bounds $h).handle -ne $dest){throw 'Target or input changed before press'}
    $down=[Qi.Focus]::PostMessage($dest,513,[IntPtr]1,$packed)
    if(!$down){throw 'Virtual press failed'}
   }
   if($down){Start-Sleep -Milliseconds $(if($steps){4}else{28})}
  }
 }finally{
  if($down -and ([QiNative]::Owner($dest) -ne $owner -or [Qi.Focus]::GetAncestor($dest,2) -ne $h -or ![Qi.Focus]::PostMessage($dest,514,[IntPtr]::Zero,$packed))){throw 'Virtual release unconfirmed. Stop and inspect.'}
 }
}
function Set-PhotoshopSelection($req,$w,$h,$before){
 if($w.app -ne 'Photoshop' -or $req.rect.Count -ne 4 -or $req.document -notmatch '^[A-Za-z]:\\'){throw 'Expected a Photoshop window, absolute document path and rectangle'}
 $apps=@(Get-Process -Name Photoshop | Where-Object {$_.SessionId -eq $session})
 if($apps.Count -ne 1 -or $apps[0].MainWindowHandle -ne $h){throw 'Ambiguous Photoshop instance'}
 $app=[Runtime.InteropServices.Marshal]::GetActiveObject('Photoshop.Application')
 $identity=$app.DoJavaScript('app.activeDocument.id + "|" + app.activeDocument.fullName.fsName;')
 $id,$path=$identity.Split('|')
 if($path -cne $req.document -or !$w.title.StartsWith([IO.Path]::GetFileName($path)+' @ ')){throw 'Photoshop document mismatch'}
 $id=[int]$id
 $x,$y,$width,$height=[int[]]$req.rect
 if($x -lt 0 -or $y -lt 0 -or $width -lt 1 -or $height -lt 1 -or $x+$width -gt 300000 -or $y+$height -gt 300000){throw 'Invalid selection rectangle'}
 $right=$x+$width
 $bottom=$y+$height
 Assert-Running
 if((Read-Window $h.ToInt64()).window -cne $req.window -or (Get-ForegroundRoot) -ne $before){throw 'Foreground or target changed'}
 $result=$app.DoJavaScript(@"
(function(){
 var d=app.activeDocument;
 if(d.id!==$id || $right>d.width.as('px') || $bottom>d.height.as('px'))return 'invalid';
 var key=charIDToTypeID, command=new ActionDescriptor(), ref=new ActionReference(), box=new ActionDescriptor();
 ref.putProperty(key('Chnl'),key('fsel'));
 command.putReference(key('null'),ref);
 box.putUnitDouble(key('Top '),key('#Pxl'),$y);
 box.putUnitDouble(key('Left'),key('#Pxl'),$x);
 box.putUnitDouble(key('Btom'),key('#Pxl'),$bottom);
 box.putUnitDouble(key('Rght'),key('#Pxl'),$right);
 command.putObject(key('T   '),key('Rctn'),box);
 executeAction(key('setd'),command,DialogModes.NO);
 var b=d.selection.bounds;
 return [b[0].as('px'),b[1].as('px'),b[2].as('px'),b[3].as('px')].join(',');
})();
"@)
 if($result -eq 'invalid'){throw 'Document changed or rectangle outside canvas'}
 return $result -ceq "$x,$y,$right,$bottom"
}
function Confirm-Physical($window,$req){
 $prompt="Allow one $($req.op) action on $($window.app) ($($window.title))? This can move the mouse or change focus."
 $choice=[Windows.Forms.MessageBox]::Show($prompt,'Qi Mini Desktop | Physical control',[Windows.Forms.MessageBoxButtons]::YesNo,[Windows.Forms.MessageBoxIcon]::Warning,[Windows.Forms.MessageBoxDefaultButton]::Button2)
 if($choice -ne 'Yes'){throw 'Physical control declined'}
}
function Select-ExplorerItem($element,$window,$before){
 $shell=New-Object -ComObject Shell.Application
 $views=@($shell.Windows()|Where-Object {$_.HWND -eq $window.ToInt64()})
 if($views.Count -ne 1){throw 'Explorer view is ambiguous'}
 $doc=$views[0].Document
 $folder=$doc.Folder
 $name=$element.Current.Name
 if(!$folder.Self.IsFileSystem -or !$name -or $name -match '[\\/:]' -or $name -in '.','..'){throw 'Expected a file in a folder'}
 $list=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($element)
 $same=$list.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name))
 if($same.Count -ne 1){throw 'Explorer item is ambiguous'}
 $item=$folder.ParseName($name)
 if(!$item -or $item.Name -cne $name -or $doc.Folder.Self.Path -cne $folder.Self.Path -or $element.Current.Name -cne $name){throw 'Explorer item changed or unavailable'}
 $selection=$element.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
 Assert-Running
 if((Get-ForegroundRoot) -ne $before){throw 'Foreground changed. Stop and check.'}
 $doc.SelectItem($item,5)
 $selection
}
function Invoke-Qi($req) {
 $ticks=[Diagnostics.Stopwatch]::GetTimestamp()
 $mode=if($req.mode){[string]$req.mode}else{'background'}
 $script:activeMode=$mode
 if($mode -notin 'child','background','virtual','physical' -or (($mode -eq 'child') -ne ($ChildId -gt 0))){throw 'Session mode mismatch'}
 if($req.op -eq 'status'){return @{session=$session;mode=$mode;paused=[bool]($paused -and $paused.WaitOne(0));childBatch=[bool]$ChildId;multiCrop=$true;jpeg=$true;winrtOcr=$true;overlay=[bool]('QiOverlay' -as [type]);physicalTakeover=[bool]('QiPhysicalGuard' -as [type]);version='0.10.1'}}
 Assert-Running
 if($req.op -eq 'regions'){$req.op='capture'}
 if($req.op -eq 'windows'){
  $wins=@(foreach($n in [QiNative]::Windows()){try{$w=Read-Window $n;if(!$req.find -or "$($w.app) $($w.title)".IndexOf([string]$req.find,[StringComparison]::OrdinalIgnoreCase) -ge 0){$w}}catch{continue}})
  return @{session=$session;windows=$wins}
 }
 if($req.op -eq 'launch'){
  if(!$ChildId){throw 'Launch is child-only'}
  $exe=[string]$req.exe
  if($exe -notmatch '^[A-Za-z]:\\.+\.exe$' -or !(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Expected absolute local executable'}
  if([IO.Path]::GetFileNameWithoutExtension($exe) -in 'cmd','powershell','pwsh','wscript','cscript','mshta','rundll32','regsvr32'){throw 'Choose a desktop application'}
  $p=Start-Process -FilePath $exe -PassThru -WindowStyle Normal
  return @{started=$p.Id;session=$session;verify='Check windows in this child before interacting'}
 }
 if($req.op -eq 'overlay'){
  if($mode -notin 'background','child'){throw 'Use background or child mode for overlay'}
  if(!('QiOverlay' -as [type])){throw 'Rebuild QiNative.dll to enable overlays'}
  if($req.clear){[QiOverlay]::Clear();return @{cleared=$true;mode=$mode;session=$session}}
  $ox=0;$oy=0;$ovRoot=$null;$ovBounds=$null
  if($req.window){
   if($req.window -notmatch '^\d+-\d+-\d+-(\d+)$'){throw 'Use the window token from windows'}
   $oh=[IntPtr]([long]$Matches[1])
   $ow=Read-Window $oh.ToInt64()
   if($ow.window -cne $req.window){throw 'Stale window'}
   if([QiNative]::IsIconic($oh)){throw 'Restore the target first'}
   $ovRoot=[Windows.Automation.AutomationElement]::FromHandle($oh)
   if([Qi.Focus]::HasProtectedField($oh) -or $ovRoot.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsPasswordProperty,$true))){throw 'Protected window'}
   $ovBounds=Get-OrcaWindowFrame ([pscustomobject]@{MainWindowHandle=$oh}) $ovRoot
   $ox=[int]$ovBounds.x;$oy=[int]$ovBounds.y
  }
  $list=[Collections.Generic.List[QiOverlayItem]]::new()
  if($req.items){
   foreach($spec in $req.items){
    $rx=$null;$ry=$null;$rw=$null;$rh=$null
    if($spec.rect){
     $rx=[int]$spec.rect[0]+$ox;$ry=[int]$spec.rect[1]+$oy;$rw=[int]$spec.rect[2];$rh=[int]$spec.rect[3]
    }elseif($ovRoot -and ($spec.id -or $spec.find)){
     $el=$null
     if($spec.id){
      $el=Find-OrcaElement $ovRoot ([pscustomobject]@{index=1;runtimeId=@($spec.id.Split('_')|ForEach-Object {[int]$_})})
     }else{
      $nc=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,[string]$spec.find)
      $ac=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,[string]$spec.find)
      $found=$ovRoot.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.OrCondition]::new($nc,$ac))
      if($found.Count -ge 1){$el=$found.Item(0)}
     }
     if(!$el -or (Test-OrcaSensitiveElement $el)){throw 'Overlay target control not found or protected'}
     $ef=Get-OrcaElementFrame $el $ovBounds
     if(!$ef){throw 'Overlay target has no bounds'}
     $rx=[int]$ef.x+$ox;$ry=[int]$ef.y+$oy;$rw=[int]$ef.width;$rh=[int]$ef.height
    }else{throw 'Overlay item requires rect or window with id/find'}
    if($rw -lt 1 -or $rh -lt 1){throw 'Invalid overlay rectangle'}
    $item=[QiOverlayItem]::new()
    $item.X=$rx;$item.Y=$ry;$item.Width=$rw;$item.Height=$rh
    $item.Label=if($spec.label){([string]$spec.label).Substring(0,[Math]::Min(120,([string]$spec.label).Length))}else{''}
    $item.ColorName=if($spec.color){[string]$spec.color}else{'orange'}
    $item.Style=if($spec.style){[string]$spec.style}else{'box'}
    $list.Add($item)
   }
  }
  $note=if($req.note){([string]$req.note).Substring(0,[Math]::Min(180,([string]$req.note).Length))}else{''}
  if(!$list.Count -and !$note){throw 'Overlay requires items, note, or clear'}
  $ttl=if($null -ne $req.ttlMs){[int]$req.ttlMs}else{5000}
  $ok=[QiOverlay]::Show($list.ToArray(),$note,$ttl)
  return @{shown=[bool]$ok;count=$list.Count;ttlMs=$ttl;mode=$mode;session=$session}
 }
 if($req.window -notmatch '^\d+-\d+-\d+-(\d+)$'){throw 'Use the window token from windows'}
 $h=[IntPtr]([long]$Matches[1])
 $w=Read-Window $h.ToInt64()
 if($w.window -cne $req.window){throw 'Stale window'}
 $reuse=$req.op -eq 'capture' -and !$req.annotate -and $captureRoot.token -ceq $w.window
 $root=if($reuse){$captureRoot.element}else{[Windows.Automation.AutomationElement]::FromHandle($h)}
 if($mode -ne 'background' -or $req.op -in 'inspect','capture'){
  $bounds=Get-OrcaWindowFrame ([pscustomobject]@{MainWindowHandle=$h}) $root
 }
 if($req.op -in 'inspect','capture'){
  $response=@{window=$w.window;title=$w.title;bounds=$bounds;focused=$w.focused}
  if($w.preferChildFor){$response.preferChildFor=$w.preferChildFor}
  if($req.op -eq 'inspect' -or $req.annotate){$response.tree=Read-Controls $root $bounds $req}
  if($req.op -eq 'capture'){
   if([QiNative]::IsIconic($h)){throw 'Restore the target first'}
   try{
    if($reuse -and ($root.Current.NativeWindowHandle -ne $h.ToInt64() -or $root.Current.ProcessId -ne [QiNative]::Owner($h))){
     $root=[Windows.Automation.AutomationElement]::FromHandle($h)
    }
    if([Qi.Focus]::HasProtectedField($h) -or $root.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsPasswordProperty,$true))){throw 'Password field present'}
   }catch{
    $captureRoot.Clear()
    [Qi.Focus]::StopGpu()
    throw
   }
   $captureRoot.token=$w.window
   $captureRoot.element=$root
   if($req.crops){$response.images=@(Capture-Window $h $bounds $req $response $ticks)}
   else{$response.image=Capture-Window $h $bounds $req $response $ticks}
  }
  return $response
 }
 if($req.op -notin 'click','invoke','select','toggle','set','scroll','focus','move','drag','type','key','hotkey','resize','paste','photoshopSelect'){throw 'Unsupported command'}
 $byName=$mode -eq 'background' -and $req.op -in 'set','click' -and !$req.id -and $req.find
 $semantic=$byName -or ($req.op -in 'invoke','select','toggle','set' -or ($req.op -in 'click','scroll' -and $req.id))
 if($mode -eq 'virtual' -and ($semantic -or $req.op -notin 'move','click','drag')){throw 'Unsupported virtual action'}
 if($req.op -eq 'photoshopSelect' -and $mode -ne 'background'){throw 'Photoshop selection requires background mode'}
 if(!$semantic -and $mode -eq 'background' -and $req.op -ne 'photoshopSelect'){throw 'Unsupported in background mode. No physical fallback.'}
 if($req.op -eq 'paste' -and !$ChildId){throw 'Clipboard paste is child-only'}
 if($mode -eq 'physical'){Confirm-Physical $w $req}
 Assert-Running
 if((Read-Window $h.ToInt64()).window -cne $req.window){throw 'Target changed'}
 $sync=$false
 $selection=$null
 $before=Get-ForegroundRoot
 if($mode -in 'background','virtual' -and $before -ne $h -and $w.preferChildFor -contains $req.op){
  return @{error='Action withheld to preserve focus. Use a separately authorized child window.';sent=$false;recommendedMode='child'}
 }
 $previousOwner=[QiNative]::Owner($before)
 $inputTime=[Qi.Focus]::LastInput()
 $visual=$false
 $appVerified=$false
 $childCheck=$ChildId -and ($req.expect -or $req.watch -or $req.op -eq 'set')
 if($ChildId){
  $timingKey="$($w.app).$($req.op)"
  $delay=if($timings[$timingKey]){$timings[$timingKey]}else{16}
  if($req.watch){
   if([QiNative]::IsIconic($h) -or [Qi.Focus]::HasProtectedField($h) -or $root.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsPasswordProperty,$true))){throw 'Cannot watch a minimized or protected window'}
   $watchFrame=[Drawing.Rectangle]::new($bounds.x,$bounds.y,$bounds.width,$bounds.height)
   $priorPixels=[Qi.Focus]::RegionFast($h,$req.window,$watchFrame,$req.watch,$ticks)
  }
 }
 if($mode -eq 'virtual'){
  Send-VirtualPointer $req $bounds $h $root $before
 }elseif($req.op -eq 'photoshopSelect'){
  $appVerified=Set-PhotoshopSelection $req $w $h $before
 }elseif($semantic){
  $el=$null
  if($byName){
   $name=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$req.find)
   $aid=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$req.find)
   $found=$root.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.OrCondition]::new($name,$aid))
   if($found.Count -ne 1){throw 'Expected exactly one matching control'}
   $el=$found.Item(0)
   if($el.Current.Name -cne $req.find -and $el.Current.AutomationId -cne $req.find){throw 'Control changed'}
  }else{
   if(!$req.id -or $req.id -notmatch '^-?\d+(_-?\d+)+$'){throw 'Missing control ID'}
   $key=$req.window+':'+$req.id
   if($mode -eq 'background' -and $handles.ContainsKey($key)){
    $cached=$handles[$key]
    try{
     if([QiNative]::Pattern($h,$cached)){
      $live=[Windows.Automation.AutomationElement]::FromHandle($cached)
      if(($live.GetRuntimeId() -join '_') -ceq $req.id){$el=$live}
     }
    }catch{}
    if(!$el){$handles.Remove($key)}
   }
   if(!$el){$el=Find-OrcaElement $root ([pscustomobject]@{index=1;runtimeId=@($req.id.Split('_')|ForEach-Object {[int]$_})})}
  }
  if(!$el -or !$el.Current.IsEnabled -or (Test-OrcaSensitiveElement $el)){throw 'Control missing, disabled or protected'}
  Assert-Running
  if($mode -eq 'background' -and $before -ne (Get-ForegroundRoot)){throw 'Foreground changed. Stop and check.'}
  $handle=[IntPtr]$el.Current.NativeWindowHandle
  $native=[QiNative]::Pattern($h,$handle)
  if($native -eq "Protected"){throw "Protected field"}
  if($mode -eq 'background' -and $w.app -eq 'explorer' -and $req.op -eq 'select' -and $el.Current.ClassName -eq 'UIItem' -and [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($el).Current.ClassName -eq 'UIItemsView'){
   $selection=Select-ExplorerItem $el $h $before
   $sync=$true
  }elseif(($native -eq "Value" -and $req.op -eq "set") -or ($native -in "Invoke","Toggle" -and $req.op -in "click",$native)){
   $sync=$mode -eq 'background'
   [QiNative]::ControlAction($h,$handle,$native,$req.text)
  }else{switch($req.op){
   'set' {if($null -eq $req.text -or !(Set-OrcaElementValue $el $req.text)){throw 'Cannot set value'}}
   'click' {if(!(Invoke-OrcaPrimaryAction $el)){throw 'No supported UI Automation action'}}
   'scroll' {
    $sp=$el.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    if($req.direction -notin 'up','down'){throw 'Specify up or down'}
    $amount=if($req.direction -eq 'up'){'LargeDecrement'}else{'LargeIncrement'}
    $sp.Scroll('NoAmount',$amount)
   }
   default {if(!(Invoke-OrcaNamedAction $el $req.op)){throw 'Unsupported pattern'}}}
  }
 }else{
  if($req.op -eq 'resize'){
   if($req.rect.Count -ne 4 -or $req.rect[2] -lt 80 -or $req.rect[3] -lt 60){throw 'Expected x y width height'}
   $v=$req.rect
   if(![QiNative]::SetWindowPos($h,[IntPtr]::Zero,$v[0],$v[1],$v[2],$v[3],20)){throw 'Resize failed'}
  }else{
   if([QiNative]::IsIconic($h)){throw 'Target minimized'}
   if($req.op -in 'focus','click' -and !([QiNative]::GetForegroundWindow() -eq $h)){[void][OrcaDesktopWin32]::SetForegroundWindow($h)}
   if($req.op -notin 'click','focus' -and ! (Test-OrcaWindowFocused $h)){throw 'Focus target first'}
   if($req.op -in 'key','type','hotkey','paste'){
    $focused=[Windows.Automation.AutomationElement]::FocusedElement
    if(!$focused -or $focused.Current.ProcessId -ne [QiNative]::Owner($h) -or (Test-OrcaSensitiveElement $focused)){throw 'No safe text target'}
   }
   if($req.op -in 'click','move','scroll','drag'){$point=Get-Point $req.at $bounds $h}
   $script:physicalGuard=if($mode -eq 'physical' -and ('QiPhysicalGuard' -as [type])){[QiPhysicalGuard]::new()}else{$null}
   try{
    Assert-Running
    switch($req.op){
     'click' {
      $count=if($req.count -eq 2){2}else{1}
      if($ChildId -and $req.expect){
       $el=[Windows.Automation.AutomationElement]::FromPoint([Windows.Point]::new($point.x,$point.y))
       if(!$el -or $el.Current.ProcessId -ne [QiNative]::Owner($h) -or (Test-OrcaSensitiveElement $el)){throw 'No safe click target'}
      }
      if($ChildId -and $count -eq 1 -and !$req.modifiers -and (!$req.button -or $req.button -eq 'left')){
       [Qi.Focus]::Pointer($h,@($point.x,$point.y),$paused)
      }else{Send-OrcaMouseClick $h $point.x $point.y $req.button $count $req.modifiers}
     }
     'focus' {if(!(Wait-OrcaWindowFocused $h 400)){throw 'Focus denied'}}
     'move' {[void][OrcaDesktopWin32]::SetCursorPos($point.x,$point.y)}
     'scroll' {
      if($req.direction -notin 'up','down'){throw 'Specify up or down'}
      [void][OrcaDesktopWin32]::SetCursorPos($point.x,$point.y)
      $delta=if($req.direction -eq 'up'){120}else{-120}
      [OrcaDesktopWin32]::mouse_event($MouseEvents.Wheel,0,0,$delta,[UIntPtr]::Zero)
     }
     'drag' {
      $end=Get-Point $req.to $bounds $h
      if($ChildId){
       $path=@($point.x,$point.y)
       for($j=0;$j -lt $req.points.Count;$j+=2){
        $via=Get-Point @($req.points[$j],$req.points[$j+1]) $bounds $h
        $path+=@($via.x,$via.y)
       }
       [Qi.Focus]::Pointer($h,($path+@($end.x,$end.y)),$paused)
      }elseif($script:physicalGuard){
       [Qi.Focus]::PhysicalDrag($h,$point.x,$point.y,$end.x,$end.y,[Func[bool]]{return [bool]($script:physicalGuard -and $script:physicalGuard.Tripped)})
      }else{Send-OrcaDrag $h $point $end}
     }
     'type' {Send-OrcaText $h (Get-OrcaRequiredString $req.text 'text')}
     'paste' {Send-OrcaPasteText $h (Get-OrcaRequiredString $req.text 'text')}
     'key' {Send-OrcaKey $h (Get-OrcaRequiredString $req.key 'key')}
     'hotkey' {Send-OrcaHotkey $h (Get-OrcaRequiredString $req.key 'key')}
    }
    Assert-Running
   }finally{
    if($script:physicalGuard){$script:physicalGuard.Dispose();$script:physicalGuard=$null}
   }
  }
 }
 $verified=$appVerified
 $observed=$null
 $changed=$false
 $wait=[Diagnostics.Stopwatch]::StartNew()
 $ready=$true
 $polls=0
 if($ChildId){
  $ready=[Qi.Focus]::Ready($h,$delay)
 }elseif(!$sync -and !($mode -eq 'background' -and ($req.op -eq 'set' -or $req.expect))){Start-Sleep -Milliseconds 100}
 do{
  $changed=$changed -or $before -ne (Get-ForegroundRoot)
  if($ChildId -and $req.watch){
   if($changed){break}
   $visual=[Qi.Focus]::Different($priorPixels,[Qi.Focus]::RegionFast($h,$req.window,$watchFrame,$req.watch,[Diagnostics.Stopwatch]::GetTimestamp()))
   if($visual){break}
  }elseif($selection){$verified=$selection.Current.IsSelected}
  elseif($req.op -eq 'set'){
   $verified=if($native -eq "Value" -and $el.Current.ControlType.ProgrammaticName -eq "ControlType.Pane"){$el.Current.Name -ceq $req.text}else{(Get-OrcaValueText $el) -ceq $req.text}
  }elseif(($mode -eq 'background' -or ($ChildId -and $req.expect)) -and $req.op -eq 'click'){
   try{
    if($native -eq 'Value' -or (Test-OrcaSensitiveElement $el)){break}
    $observed=[string]$el.Current.Name
    if(!$req.expect){break}
    $verified=$observed -ceq $req.expect
   }catch{$observed=$null;break}
  }
  else{break}
  if($verified -or $changed){break}
  if($childCheck){
   if($wait.ElapsedMilliseconds -ge 800){break}
   $polls++
   Assert-Running
  }elseif($mode -ne 'background' -or $wait.ElapsedMilliseconds -ge 100){break}
  Start-Sleep -Milliseconds 10
 }while($true)
 $changed=$changed -or $before -ne (Get-ForegroundRoot)
 $out=@{sent=$req.op;mode=$mode;focusChanged=$changed;verified=$verified}
 if($null -ne $observed){$out.observedName=$observed.Substring(0,[Math]::Min(180,$observed.Length))}
 if($ChildId){
  if($req.watch){
   $out.regionChanged=[bool]$visual
   if(!$visual){$out.warning='No visible change confirmed. Stop and inspect.'}
  }
  if($childCheck){
   $sample=if(!$verified -and !$visual){100}elseif(!$polls){8}else{$delay+10*$polls}
   $timings[$timingKey]=[int][Math]::Min(100.0,[Math]::Max(8.0,0.65*$delay+0.35*$sample))
  }
  if(!$ready -and !$verified -and !$visual){$out.warning='Window response uncertain. Stop and inspect.'}
  if($changed -and $req.op -ne 'focus'){$out.warning='Child foreground changed. Check windows before continuing.'}
  if($out.warning -or ($req.expect -and !$verified) -or ($req.op -eq 'set' -and !$verified)){
   $out.recovery=@{next='windows';retry=$false}
   $active=Get-ForegroundRoot
   if($active -ne [IntPtr]::Zero -and [QiNative]::Owner($active) -eq [QiNative]::Owner($h)){
    try{
     $live=Read-Window $active.ToInt64()
     $out.recovery=@{next='inspect';window=$live.window;title=$live.title;retry=$false}
    }catch{}
   }
  }
 }
 if($mode -in 'background','child' -and $req.op -eq 'set' -and !$verified){$out.warning='Value not confirmed. Stop and check.'}
 if($req.expect -and !$verified){$out.warning='Expected name not observed. Check the control before continuing.'}
 if($selection){
  $out.method='Explorer.SelectItem'
  if(!$verified){$out.warning='Selection not confirmed. Stop and check.'}
 }
 if($mode -eq 'virtual'){$out.method='PostMessage';$out.check='Capture and verify before continuing. A queued message does not confirm an effect.'}
 if($req.op -eq 'photoshopSelect'){
  $out.method='Photoshop.selection'
  if(!$verified){$out.warning='Selection bounds differ. Stop and check.'}
 }
 if($mode -in 'background','virtual' -and $changed){
  $out.warning='Foreground changed. Stop and check.'
  if($before -ne [IntPtr]::Zero -and $before -ne $h -and (Get-ForegroundRoot) -eq $h){
   $app=if($w.hostedApp){$w.hostedApp}else{$w.app}
   $out.recommendedMode='child'
   $out.focusRestored=$false
   if($inputTime -ge 0 -and $previousOwner -gt 4 -and [QiNative]::Owner($before) -eq $previousOwner -and
      [Qi.Focus]::IsWindowVisible($before) -and ![QiNative]::IsIconic($before) -and
      (Get-ForegroundRoot) -eq $h -and [Qi.Focus]::LastInput() -eq $inputTime){
    [void][OrcaDesktopWin32]::SetForegroundWindow($before)
    $out.focusRestored=(Get-ForegroundRoot) -eq $before
   }
   if($app -ne 'ApplicationFrameHost' -and $app -match '^[a-z0-9_. -]+$'){
    try{
     [void][IO.Directory]::CreateDirectory($focusDir)
     $actions=if($req.op -in 'click','invoke'){'click','invoke'}else{$req.op}
     foreach($op in $actions){[IO.File]::Open("$focusDir\$app.$op",'OpenOrCreate','Write','Read').Dispose()}
     $out.remembered=$true
    }catch{$out.remembered=$false}
   }
  }
 }
 $out
}
function Answer-Qi([string]$line){
 $held=$false
 try{
  try{$held=$mutex.WaitOne(0)}catch [Threading.AbandonedMutexException]{$held=$true}
  if(!$held){throw 'Desktop busy'}
  $request=$line|ConvertFrom-Json
  if($request.steps){
   if($request.steps.Count -gt 8){throw 'Expected 1-8 steps'}
   if($ChildId){
    foreach($s in $request.steps){
     if($s.mode -ne 'child' -or $s.op -eq 'launch' -or $s.window -cne $request.steps[0].window){throw 'Expected one child window'}
    }
   }
   $rows=[Collections.Generic.List[object]]::new()
   $foreground=Get-ForegroundRoot
   $digests=@{}
   foreach($step in $request.steps){
    if(!$ChildId -and $step.mode -and $step.mode -ne 'background'){throw 'Background batch only'}
    if((Get-ForegroundRoot) -ne $foreground){
     $rows.Add(@{error='Foreground changed. Stop and check.'});break
    }
    if($step.crops -and $step.changed){
     $key=$step.window+':'+($step.backend -eq 'window')+':'+($step.crops -join ',')
     if($digests.ContainsKey($key)){$step|Add-Member NoteProperty previous $digests[$key] -Force}
    }
    try{$row=Invoke-Qi $step}catch{$row=@{error=$_.Exception.Message;line=$_.InvocationInfo.ScriptLineNumber}}
    if($step.crops -and $step.changed -and $row.images){$digests[$key]=@($row.images.digest)}
    $rows.Add($row)
    if($row.error -or $row.warning -or ($ChildId -and $row.focusChanged)){break}
   }
   $output=@{rows=$rows.ToArray()}
  }else{$output=Invoke-Qi $request}
  ConvertTo-Json -InputObject $output -Compress -Depth 12
 }catch{ConvertTo-Json -InputObject @{error=$_.Exception.Message;line=$_.InvocationInfo.ScriptLineNumber} -Compress}
 finally{if($held){$mutex.ReleaseMutex()}}
}
if($MyInvocation.InvocationName -eq '.'){return}
if(!$ChildId){
 while($null -ne ($line=[Console]::ReadLine())){[Console]::WriteLine((Answer-Qi $line));[Console]::Out.Flush()}
}else{
 $server=[QiNative]::Pipe($Channel)
 while($true){
  try{
   $server.WaitForConnection()
   if(![QiNative]::LocalClient($server,$ParentSession)){continue}
   $reader=[IO.StreamReader]::new($server,$utf8NoBom,$false,4096,$true)
   $read=$reader.ReadLineAsync()
   if(!$read.Wait(5000)){continue}
   $reply=Answer-Qi $read.Result
   $bytes=$utf8NoBom.GetBytes($reply+[Environment]::NewLine)
   $server.Write($bytes,0,$bytes.Length);$server.Flush();$server.WaitForPipeDrain()
  }catch{}finally{if($server.IsConnected){$server.Disconnect()}}
 }
}
