param([int]$ChildId=0,[int]$ParentSession=0,[string]$Channel='')
$ErrorActionPreference='Stop'
$base=Split-Path $PSScriptRoot
Add-Type -Path "$base\bin\QiNative.dll"
[void][QiNative]::SetProcessDPIAware()
. "$base\bin\OrcaLibrary.ps1"
Add-Type -ReferencedAssemblies System.Drawing -Namespace Qi -Name Focus -MemberDefinition @'
[DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flag);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,IntPtr title);
[DllImport("user32.dll")] public static extern IntPtr ChildWindowFromPointEx(IntPtr h,System.Drawing.Point p,uint flags);
[DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h,ref System.Drawing.Point p);
[DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
[StructLayout(LayoutKind.Sequential)] struct InputInfo { public uint size,time; }
[DllImport("user32.dll")] static extern bool GetLastInputInfo(ref InputInfo info);
public static long LastInput(){
    var info=new InputInfo{size=(uint)Marshal.SizeOf(typeof(InputInfo))};
    return GetLastInputInfo(ref info)?(long)info.time:-1;
}
'@
$focusDir=Join-Path $env:LOCALAPPDATA 'QiMiniDesktop\focus-v1'
function Get-ForegroundRoot([IntPtr]$fg=[QiNative]::GetForegroundWindow()) {
 if($fg -eq [IntPtr]::Zero){return $fg}
 $top=[Qi.Focus]::GetAncestor($fg,2)
 if($top -eq [IntPtr]::Zero){return $fg}
 $top
}
$session=(Get-Process -Id $PID).SessionId
if($ChildId -and ($session -ne $ChildId -or $session -eq $ParentSession -or $Channel -notmatch '^QiMini-[a-f0-9]{32}$')){throw 'Wrong child session'}
$BlockedAppFragments+=@('credentialui','credential dialog','windows security','logonui','consent','qi mini desktop','keepass','password manager')
$mutex=[Threading.Mutex]::new($false,"Local\QiMiniDesktop-Input")
$paused=if($ChildId){[Threading.EventWaitHandle]::OpenExisting("Global\$Channel-pause")}
function Assert-Running {
 if(($paused -and $paused.WaitOne(0)) -or [QiNative]::GetAsyncKeyState(27) -lt 0){throw 'Paused or Escape pressed'}
}
function Read-Window([long]$Number) {
 $handle=[IntPtr]$Number
 $p=Get-Process -Id ([QiNative]::Owner($handle)) -ErrorAction Stop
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
function Capture-Window($handle,$bounds,$req,$tree) {
 $bmp=[QiNative]::Capture($handle,$bounds.width,$bounds.height)
 try{
  if($req.annotate){
   $g=[Drawing.Graphics]::FromImage($bmp)
   try{$i=0;foreach($c in $tree.controls){$i++;if(!$c.rect){continue};$r=$c.rect
    $g.DrawRectangle([Drawing.Pens]::OrangeRed,[int]$r[0],[int]$r[1],[int]$r[2],[int]$r[3])
    $g.FillRectangle([Drawing.Brushes]::Black,[int]$r[0],[int]$r[1],30,16)
    $g.DrawString("$i",[Drawing.SystemFonts]::DefaultFont,[Drawing.Brushes]::Yellow,[float]$r[0],[float]$r[1])
   }}finally{$g.Dispose()}
  }
  if($req.crop){
   $v=$req.crop
   if($v.Count -ne 4 -or $v[0] -lt 0 -or $v[1] -lt 0 -or $v[2] -le 0 -or $v[3] -le 0 -or $v[0]+$v[2] -gt $bmp.Width -or $v[1]+$v[3] -gt $bmp.Height){throw 'Invalid crop'}
   $cut=$bmp.Clone([Drawing.Rectangle]::new($v[0],$v[1],$v[2],$v[3]),$bmp.PixelFormat);$bmp.Dispose();$bmp=$cut
  }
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
 if((Test-OrcaSensitiveElement $root) -or $root.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsPasswordProperty,$true))){throw 'Protected window'}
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
 $mode=if($req.mode){[string]$req.mode}else{'background'}
 if($mode -notin 'child','background','virtual','physical' -or (($mode -eq 'child') -ne ($ChildId -gt 0))){throw 'Session mode mismatch'}
 if($req.op -eq 'status'){return @{session=$session;mode=$mode;paused=[bool]($paused -and $paused.WaitOne(0));version='0.6.0'}}
 Assert-Running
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
 if($req.window -notmatch '^\d+-\d+-\d+-(\d+)$'){throw 'Use the window token from windows'}
 $h=[IntPtr]([long]$Matches[1])
 $w=Read-Window $h.ToInt64()
 if($w.window -cne $req.window){throw 'Stale window'}
 $root=[Windows.Automation.AutomationElement]::FromHandle($h)
 if($mode -ne 'background' -or $req.op -in 'inspect','capture'){
  $bounds=Get-OrcaWindowFrame ([pscustomobject]@{MainWindowHandle=$h}) $root
 }
 if($req.op -in 'inspect','capture'){
  $response=@{window=$w.window;title=$w.title;bounds=$bounds;focused=$w.focused}
  if($w.preferChildFor){$response.preferChildFor=$w.preferChildFor}
  if($req.op -eq 'inspect' -or $req.annotate){$response.tree=Read-Controls $root $bounds $req}
  if($req.op -eq 'capture'){
   if([QiNative]::IsIconic($h)){throw 'Restore the target first'}
   if($root.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsPasswordProperty,$true))){throw 'Password field present'}
   $response.image=Capture-Window $h $bounds $req $response.tree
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
 $appVerified=$false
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
   Assert-Running
   switch($req.op){
    'click' {
     $count=if($req.count -eq 2){2}else{1}
     Send-OrcaMouseClick $h $point.x $point.y $req.button $count $req.modifiers
    }
    'focus' {if(!(Wait-OrcaWindowFocused $h 400)){throw 'Focus denied'}}
    'move' {[void][OrcaDesktopWin32]::SetCursorPos($point.x,$point.y)}
    'scroll' {
     if($req.direction -notin 'up','down'){throw 'Specify up or down'}
     [void][OrcaDesktopWin32]::SetCursorPos($point.x,$point.y)
     $delta=if($req.direction -eq 'up'){120}else{-120}
     [OrcaDesktopWin32]::mouse_event($MouseEvents.Wheel,0,0,$delta,[UIntPtr]::Zero)
    }
    'drag' {$end=Get-Point $req.to $bounds $h;Send-OrcaDrag $h $point $end}
    'type' {Send-OrcaText $h (Get-OrcaRequiredString $req.text 'text')}
    'paste' {Send-OrcaPasteText $h (Get-OrcaRequiredString $req.text 'text')}
    'key' {Send-OrcaKey $h (Get-OrcaRequiredString $req.key 'key')}
    'hotkey' {Send-OrcaHotkey $h (Get-OrcaRequiredString $req.key 'key')}
   }
  }
 }
 $verified=$appVerified
 $observed=$null
 $changed=$false
 $wait=[Diagnostics.Stopwatch]::StartNew()
 if(!$sync -and !($mode -eq 'background' -and ($req.op -eq 'set' -or $req.expect))){Start-Sleep -Milliseconds 100}
 do{
  $changed=$changed -or $before -ne (Get-ForegroundRoot)
  if($selection){$verified=$selection.Current.IsSelected}
  elseif($req.op -eq 'set'){
   $verified=if($native -eq "Value" -and $el.Current.ControlType.ProgrammaticName -eq "ControlType.Pane"){$el.Current.Name -ceq $req.text}else{(Get-OrcaValueText $el) -ceq $req.text}
  }elseif($mode -eq 'background' -and $req.op -eq 'click'){
   try{
    if($native -eq 'Value' -or (Test-OrcaSensitiveElement $el)){break}
    $observed=[string]$el.Current.Name
    if(!$req.expect){break}
    $verified=$observed -ceq $req.expect
   }catch{$observed=$null;break}
  }
  else{break}
  if($mode -ne 'background' -or $verified -or $changed -or $wait.ElapsedMilliseconds -ge 100){break}
  Start-Sleep -Milliseconds 10
 }while($true)
 $changed=$changed -or $before -ne (Get-ForegroundRoot)
 $out=@{sent=$req.op;mode=$mode;focusChanged=$changed;verified=$verified}
 if($null -ne $observed){$out.observedName=$observed.Substring(0,[Math]::Min(180,$observed.Length))}
 if($mode -eq 'background' -and $req.op -eq 'set' -and !$verified){$out.warning='Value not confirmed. Stop and check.'}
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
  if(!$ChildId -and $request.steps){
   $rows=[Collections.Generic.List[object]]::new()
   $foreground=Get-ForegroundRoot
   foreach($step in $request.steps){
    if($step.mode -and $step.mode -ne 'background'){throw 'Background batch only'}
    if((Get-ForegroundRoot) -ne $foreground){
     $rows.Add(@{error='Foreground changed. Stop and check.'});break
    }
    try{$row=Invoke-Qi $step}catch{$row=@{error=$_.Exception.Message;line=$_.InvocationInfo.ScriptLineNumber}}
    $rows.Add($row)
    if($row.error -or $row.warning){break}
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
