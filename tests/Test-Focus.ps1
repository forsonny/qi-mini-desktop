param([IntPtr]$Target)
. "$PSScriptRoot\..\src\Worker.ps1"
$prior=[Windows.Forms.Form]::new()
$parent=if(Test-Path -LiteralPath 'D:\TEMP'){'D:\TEMP'}else{[IO.Path]::GetTempPath()}
$focusDir=Join-Path $parent ("QiFocus-"+[guid]::NewGuid().ToString('N'))
try{
 $box=[Windows.Forms.TextBox]::new()
 $null=$prior.Handle
 $prior.Controls.Add($box)
 if((Get-ForegroundRoot $box.Handle) -ne $prior.Handle){throw 'Child HWND did not resolve to its parent'}
 $win=Read-Window $Target.ToInt64()
 if($win.app -ne 'Fixture'){throw 'Expected test fixture'}
 $root=[Windows.Automation.AutomationElement]::FromHandle($Target)
 $buttons=$root.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)
 $button=$buttons|Where-Object {$_.Current.Name -match '^Count '}
 $start=$button.Current.Name
 if($start -notmatch '^Count (\d+)$'){throw 'Missing counter'}
 $expected='Count '+(1+[int]$Matches[1])
 # Simulate activation only once the real button increments. The prior form stays hidden.
 function Get-ForegroundRoot {
  if(!$simulate -or $button.Current.Name -eq $start){return $prior.Handle}
  $Target
 }
 $simulate=$true
 $step=@{op='click';window=$win.window;find=$start;expect=$expected}
 $batch=@{steps=@($step,@{op='status'})}|ConvertTo-Json -Depth 4 -Compress
 $reply=Answer-Qi $batch|ConvertFrom-Json
 $row=$reply.rows[0]
 if($reply.rows.Count -ne 1 -or !$row.verified -or !$row.focusChanged -or !$row.warning -or !$row.remembered -or $row.focusRestored -ne $false){throw ($reply|ConvertTo-Json)}
 $simulate=$false
 $prefs=(Read-Window $Target.ToInt64()).preferChildFor
 if(($prefs -join ',') -ne 'click,invoke'){throw 'Unexpected preferences'}
 $step.find=$expected
 $blocked=Invoke-Qi $step
 if($blocked.sent -ne $false -or $blocked.recommendedMode -ne 'child' -or $button.Current.Name -ne $expected){throw 'Repeated action was not withheld'}
 'PASS root HWND, focus interruption, guarded restore, remembered actions and preflight'
}finally{
 $prior.Dispose()
 $mutex.Dispose()
 if(Test-Path -LiteralPath $focusDir){
  $dir=Get-Item -LiteralPath $focusDir
  if($dir.FullName -cne $focusDir -or $dir.LinkType){throw 'Unexpected test directory'}
  foreach($file in Get-ChildItem -LiteralPath $focusDir -Force){
   if($file.Name -cnotin 'Fixture.click','Fixture.invoke' -or $file.LinkType -or $file.PSIsContainer -or $file.Length){throw 'Unexpected test data'}
   Remove-Item -LiteralPath $file.FullName
  }
  [IO.Directory]::Delete($focusDir)
 }
}
