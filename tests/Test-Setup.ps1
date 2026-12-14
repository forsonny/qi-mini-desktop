. "$PSScriptRoot\..\src\Setup.ps1"
$pending=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\QiMiniDesktop\PendingSetup',[Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree,[Microsoft.Win32.RegistryOptions]::Volatile)
try{
 $stage=Get-SetupStage
 "Windows stage $stage"
 if($stage -eq 'Check'){"Live Qi child $(Get-ReadyChild)"}
 foreach($name in 'Enable','Restart','Launch','Temporary','Check','Confirm','Verified','Manual'){
  Show-SetupPage $name
  foreach($label in $title,$body){
   $size=[Windows.Forms.TextRenderer]::MeasureText($label.Text,$label.Font,[Drawing.Size]::new($label.Width,1000),[Windows.Forms.TextFormatFlags]::WordBreak)
   if($size.Height -gt $label.Height){throw "Clipped $name $size"}
  }
 }
}finally{$pending.Dispose()}
$pending=[pscustomobject]@{hostId=-1}
$pending|Add-Member ScriptMethod GetValue {return $this.hostId}
$pending|Add-Member ScriptMethod SetValue {$this.hostId=$args[1]}
$enabled=$false
$running=$false
$temporary=$false
$ready=$null
function Get-Process($Name){
 if(($Name -eq 'QiMini' -and $running) -or ($Name -eq 'ChildSwitch' -and $temporary)){[pscustomobject]@{SessionId=$hostId}}
}
function Test-ChildFeature {return $script:enabled}
function Start-Process($FilePath,$ArgumentList,$Verb,$WindowStyle,[switch]$PassThru,[switch]$Wait){
 if($ArgumentList -eq '--enable' -and $Verb -eq 'RunAs'){$script:enabled=$true;return [pscustomobject]@{ExitCode=0}}
 if($FilePath -like '*\QiMini.exe'){$script:running=$true;return}
 throw 'Unexpected process'
}
function Get-ReadyChild {return $script:ready}
function Assert-Page($expected){if($script:page -ne $expected){throw "Expected $expected, saw $script:page"}}
$form.ShowInTaskbar=$false
$form.Opacity=0
$form.Show()
try{
 $temporary=$true
 Show-SetupPage (Get-SetupStage)
 Assert-Page Temporary
 $temporary=$false
 $next.PerformClick()
 Assert-Page Enable
 $next.PerformClick()
 Assert-Page Restart
 Show-SetupPage (Get-SetupStage)
 Assert-Page Restart
 $hostId++
 Show-SetupPage (Get-SetupStage)
 Assert-Page Launch
 $next.PerformClick()
 Assert-Page Check
 $next.PerformClick()
 Assert-Page Check
 $ready=45
 $next.PerformClick()
 Assert-Page Confirm
 $back.PerformClick()
 Assert-Page Manual
 Show-SetupPage (Get-SetupStage)
 $next.PerformClick()
 $ready=46
 $next.PerformClick()
 Assert-Page Check
 $next.PerformClick()
 $next.PerformClick()
 Assert-Page Verified
 'PASS wizard pages, sign-out boundary, connection changes and confirmation'
}finally{$form.Dispose()}
