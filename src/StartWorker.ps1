param([int]$ChildId,[int]$ParentSession,[string]$Channel)
$ErrorActionPreference='Stop'
if($ParentSession -ne (Get-Process -Id $PID).SessionId -or $ChildId -le 0 -or $ChildId -eq $ParentSession -or $Channel -notmatch '^QiMini-[a-f0-9]{32}$'){throw 'Invalid child'}
Add-Type -Name ChildStatus -Namespace Qi -MemberDefinition '[System.Runtime.InteropServices.DllImport("wtsapi32.dll")] public static extern bool WTSGetChildSessionId(out uint id);'
$actual=[uint32]0
if(![Qi.ChildStatus]::WTSGetChildSessionId([ref]$actual) -or $actual -ne $ChildId){throw 'Child changed'}
$svc=New-Object -ComObject Schedule.Service
$svc.Connect()
$root=$svc.GetFolder('\')
$task=$svc.NewTask(0)
$task.Settings.AllowDemandStart=$true
$task.Settings.DisallowStartIfOnBatteries=$false
$task.Settings.StopIfGoingOnBatteries=$false
$task.Settings.ExecutionTimeLimit='PT0S'
$task.Principal.LogonType=3
$task.Principal.RunLevel=0
$act=$task.Actions.Create(0)
$nativeWorker=Join-Path (Split-Path $PSScriptRoot) 'bin\QiWorker.exe'
if(Test-Path -LiteralPath $nativeWorker -PathType Leaf){
 $act.Path=$nativeWorker
 $act.Arguments="$ChildId $ParentSession $Channel"
}else{
 $act.Path="$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
 $act.Arguments="-NoProfile -NonInteractive -WindowStyle Hidden -STA -File ""$PSScriptRoot\Worker.ps1"" $ChildId $ParentSession $Channel"
}
$reg=$root.RegisterTaskDefinition($Channel,$task,2,$null,$null,3)
try{
 $run=$reg.RunEx($null,4,$ChildId,$null)
 for($i=0;$i -lt 80;$i++){
  Start-Sleep -Milliseconds 100
  if([IO.Directory]::GetFiles('\\.\pipe\') -contains "\\.\pipe\$Channel"){exit 0}
 }
 throw 'Worker did not become ready'
}finally{$root.DeleteTask($Channel,0)}
