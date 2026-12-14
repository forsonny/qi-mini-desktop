param([int]$ChildId=0,[int]$ParentSession=0,[string]$Channel='')
$ErrorActionPreference='Stop'
$base=Split-Path $PSScriptRoot
Add-Type -Path "$base\bin\QiNative.dll"
[void][QiNative]::SetProcessDPIAware()
. "$base\bin\OrcaLibrary.ps1"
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
 [pscustomobject]@{window="$session-$($p.Id)-$($p.StartTime.Ticks)-$Number";app=$p.ProcessName;title=$title;focused=([QiNative]::GetForegroundWindow() -eq $handle)}
}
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
function Get-Point($xy,$bounds,$h) {
 if($xy.Count -ne 2 -or $xy[0] -lt 0 -or $xy[1] -lt 0 -or $xy[0] -ge $bounds.width -or $xy[1] -ge $bounds.height){throw 'Point outside target'}
 $pt=Get-OrcaScreenPoint ([pscustomobject]@{x=$xy[0];y=$xy[1]}) $bounds
 if(![QiNative]::Hit($h,$pt.x,$pt.y)){throw 'Point is obscured'}
 $pt
}
function Confirm-Physical($window,$req){
 $prompt="Allow one $($req.op) action on $($window.app) ($($window.title))? This can move the mouse or change focus."
 $choice=[Windows.Forms.MessageBox]::Show($prompt,'Qi Mini Desktop | Physical control',[Windows.Forms.MessageBoxButtons]::YesNo,[Windows.Forms.MessageBoxIcon]::Warning,[Windows.Forms.MessageBoxDefaultButton]::Button2)
 if($choice -ne 'Yes'){throw 'Physical control declined'}
}
function Invoke-Qi($req) {
 $mode=if($req.mode){[string]$req.mode}else{'background'}
 if($mode -notin 'child','background','physical' -or (($mode -eq 'child') -ne ($ChildId -gt 0))){throw 'Session mode mismatch'}
 if($req.op -eq 'status'){return @{session=$session;mode=$mode;paused=[bool]($paused -and $paused.WaitOne(0));version='0.3.0'}}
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
 $bounds=Get-OrcaWindowFrame ([pscustomobject]@{MainWindowHandle=$h}) $root
 if($req.op -in 'inspect','capture'){
  $response=@{window=$w.window;title=$w.title;bounds=$bounds;focused=$w.focused}
  if($req.op -eq 'inspect' -or $req.annotate){$response.tree=Read-Controls $root $bounds $req}
  if($req.op -eq 'capture'){
   if([QiNative]::IsIconic($h)){throw 'Restore the target first'}
   if($root.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsPasswordProperty,$true))){throw 'Password field present'}
   $response.image=Capture-Window $h $bounds $req $response.tree
  }
  return $response
 }
 if($req.op -notin 'click','invoke','select','toggle','set','scroll','focus','move','drag','type','key','hotkey','resize','paste'){throw 'Unsupported command'}
 $semantic=($req.op -in 'invoke','select','toggle','set' -or ($req.op -in 'click','scroll' -and $req.id))
 if(!$semantic -and $mode -eq 'background'){throw 'Unsupported in background mode. No physical fallback.'}
 if($req.op -eq 'paste' -and !$ChildId){throw 'Clipboard paste is child-only'}
 if($mode -eq 'physical'){Confirm-Physical $w $req}
 Assert-Running
 if((Read-Window $h.ToInt64()).window -cne $req.window){throw 'Target changed'}
 $before=[QiNative]::GetForegroundWindow()
 if($semantic){
  if(!$req.id -or $req.id -notmatch '^-?\d+(_-?\d+)+$'){throw 'Missing control ID'}
  $el=Find-OrcaElement $root ([pscustomobject]@{index=1;runtimeId=@($req.id.Split('_')|ForEach-Object {[int]$_})})
  if(!$el -or !$el.Current.IsEnabled -or (Test-OrcaSensitiveElement $el)){throw 'Control missing, disabled or protected'}
  $handle=[IntPtr]$el.Current.NativeWindowHandle
  $native=[QiNative]::Pattern($h,$handle)
  if($native -eq "Protected"){throw "Protected field"}
  if(($native -eq "Value" -and $req.op -eq "set") -or ($native -in "Invoke","Toggle" -and $req.op -in "click",$native)){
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
 Start-Sleep -Milliseconds 100
 $changed=$before -ne [QiNative]::GetForegroundWindow()
 $out=@{sent=$req.op;mode=$mode;focusChanged=$changed;verified=$false}
 if($req.op -eq 'set'){$out.verified=if($native -eq "Value" -and $el.Current.ControlType.ProgrammaticName -eq "ControlType.Pane"){$el.Current.Name -ceq $req.text}else{(Get-OrcaValueText $el) -ceq $req.text}}
 if($mode -eq 'background' -and $changed){$out.warning='Foreground changed. Stop and check.'}
 $out
}
function Answer-Qi([string]$line){
 $held=$false
 try{
  try{$held=$mutex.WaitOne(0)}catch [Threading.AbandonedMutexException]{$held=$true}
  if(!$held){throw 'Desktop busy'}
  $request=$line|ConvertFrom-Json
  $output=Invoke-Qi $request
  ConvertTo-Json -InputObject $output -Compress -Depth 12
 }catch{ConvertTo-Json -InputObject @{error=$_.Exception.Message;line=$_.InvocationInfo.ScriptLineNumber} -Compress}
 finally{if($held){$mutex.ReleaseMutex()}}
}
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
