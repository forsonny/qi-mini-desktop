$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$switchPath=Join-Path $root 'bin\ChildSwitch.exe'
[void][Reflection.Assembly]::LoadFrom($switchPath)
Add-Type -AssemblyName System.Windows.Forms
$hostId=[Diagnostics.Process]::GetCurrentProcess().SessionId

function Test-ChildFeature {
 $enabled=$false
 if(![ChildSwitch]::WTSIsChildSessionsEnabled([ref]$enabled)){throw 'Windows could not report the child session setting.'}
 return $enabled
}
function Get-SetupStage {
 if(Get-Process ChildSwitch -ErrorAction SilentlyContinue){return 'Temporary'}
 if(!(Test-ChildFeature)){return 'Enable'}
 if($pending.GetValue('Host',-1) -eq $hostId){return 'Restart'}
 if(Get-Process QiMini -ErrorAction SilentlyContinue | Where-Object SessionId -eq $hostId){return 'Check'}
 return 'Launch'
}
function Enable-ChildFeature {
 $p=Start-Process -FilePath $switchPath -ArgumentList '--enable' -Verb RunAs -WindowStyle Hidden -PassThru -Wait
 if($p.ExitCode -ne 0 -or !(Test-ChildFeature)){throw 'Windows did not confirm the setting. Retry setup with administrator approval.'}
 $pending.SetValue('Host',$hostId)
}
function Get-ReadyChild {
 $ErrorActionPreference="Continue"
 $node=Join-Path $root 'runtime\node.exe'
 if(!(Test-Path -LiteralPath $node)){$node='node.exe'}
 $reply=& $node (Join-Path $root 'qi.mjs') status --mode child 2>$null
 if($LASTEXITCODE -ne 0){return}
 $ErrorActionPreference="Stop"
 $status=$reply|ConvertFrom-Json
 if($status.mode -eq 'child' -and $status.session -gt 0 -and $status.session -ne $hostId){return $status.session}
}
function Show-SetupPage($stage){
 $script:page=$stage
 $back.Text='Close'
 $next.Visible=$true
 switch($stage){
  'Temporary' {
   $title.Text='Temporary mode is active'
   $body.Text='Save your work in the child desktop and end it from the Qi tray menu. Wait for temporary mode to close before checking again.'
   $next.Text='Check again'
  }
  'Enable' {
   $title.Text='1   Enable Windows child sessions'
   $body.Text="This keeps child sessions enabled on this PC after Qi closes. Windows will ask for administrator approval. You will need to sign out once and sign back in.`n`nQi stores no password or PIN and leaves credential policies alone. Close setup to keep using temporary mode."
   $next.Text='Enable on this PC'
  }
  'Restart' {
   $title.Text='2   Sign out of Windows'
   $body.Text="Child sessions are enabled. Windows needs a new sign-in to try automatic login.`n`nSave your work, close setup, then use Start > account > Sign out. Sign back in with your Windows password and reopen Qi Mini Desktop Setup. Locking the screen alone will not start a new session."
   $next.Visible=$false
  }
  'Launch' {
   $title.Text='3   Test automatic sign-in'
   $body.Text="Windows child sessions are enabled. Open Qi and wait for the viewer to park. If Windows requests credentials, enter them only in the Windows dialog. You can also cancel the prompt.`n`nReturn here to check the connection."
   $next.Text='Open Qi'
  }
  'Check' {
   $title.Text='Check the child connection'
   $body.Text='Wait for the viewer to park, then check the connection. If you canceled sign-in, close the viewer and check again to retry.'
   $next.Text='Check connection'
  }
  'Confirm' {
   $title.Text="Child session $script:observed is connected"
   $body.Text='Did Qi reach this child desktop automatically, without you entering a password or PIN inside Qi? If you are unsure, close setup and test with a fresh viewer later.'
   $next.Text='Yes, automatically'
   $back.Text='No, I signed in'
  }
  'Verified' {
   $title.Text='Automatic sign-in confirmed'
   $body.Text='Qi verified the child connection and you confirmed that no credentials were required. Open Qi Mini Desktop normally from now on.'
   $next.Visible=$false
  }
  'Manual' {
   $title.Text='Manual sign-in required'
   $body.Text='Keep the viewer parked to reuse this connection. If the feature was enabled during this Windows session, save your work, sign out of Windows, sign back in and run setup again. Windows policy can still require authentication.'
   $next.Visible=$false
  }
 }
}
[Windows.Forms.Application]::EnableVisualStyles()
$form=New-Object Windows.Forms.Form
$form.Text='Qi Mini Desktop Setup'
$form.StartPosition='CenterScreen'
$form.FormBorderStyle='FixedDialog'
$form.MaximizeBox=$false
$form.Font=[Drawing.Font]::new('Segoe UI',10)
$form.AutoScaleMode='Font'
$form.ClientSize=[Drawing.Size]::new(540,284)
$title=New-Object Windows.Forms.Label
$title.SetBounds(24,22,494,40)
$title.Font=[Drawing.Font]::new('Segoe UI',15,[Drawing.FontStyle]::Bold)
$body=New-Object Windows.Forms.Label
$body.SetBounds(26,72,488,144)
$back=New-Object Windows.Forms.Button
$back.SetBounds(168,226,160,36)
$next=New-Object Windows.Forms.Button
$next.SetBounds(338,226,176,36)
$form.Controls.AddRange(@($title,$body,$back,$next))
$back.Add_Click({
 if($script:page -eq 'Confirm'){Show-SetupPage Manual}else{$form.Close()}
})
$next.Add_Click({
 $next.Enabled=$false
 try{
  $current=Get-SetupStage
  if($script:page -eq 'Confirm' -and $current -eq 'Check'){
   if((Get-ReadyChild) -eq $script:observed){Show-SetupPage Verified}else{Show-SetupPage Check}
  }elseif($current -ne $script:page){Show-SetupPage $current}
  elseif($current -eq 'Enable'){
   Enable-ChildFeature
   Show-SetupPage Restart
  }elseif($current -eq 'Launch'){
   Start-Process -FilePath (Join-Path $root 'bin\QiMini.exe') -WindowStyle Normal
   Show-SetupPage Check
  }elseif($current -eq 'Check'){
   $script:observed=Get-ReadyChild
   if($script:observed){Show-SetupPage Confirm}
   else{$body.Text='Qi is not ready yet. Wait for the child desktop to connect and check again.'}
  }
 }catch{[void][Windows.Forms.MessageBox]::Show($form,$_.Exception.Message,$form.Text)}
 finally{$next.Enabled=$true}
})
if($MyInvocation.InvocationName -eq '.'){return}
try{
 $pending=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\QiMiniDesktop\PendingSetup',[Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree,[Microsoft.Win32.RegistryOptions]::Volatile)
 Show-SetupPage (Get-SetupStage)
 [void]$form.ShowDialog()
}catch{[void][Windows.Forms.MessageBox]::Show($form,$_.Exception.Message,$form.Text);exit 1}
finally{if($pending){$pending.Dispose()};$form.Dispose()}
