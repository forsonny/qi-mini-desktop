$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 if(Get-Process Fixture -ErrorAction SilentlyContinue){throw 'Close existing test fixture before starting another test.'}
 & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /out:bin\Fixture.exe tests\Fixture.cs
 if($LASTEXITCODE){throw 'Fixture compile failed'}
 $fixture=Start-Process -FilePath "$pwd\bin\Fixture.exe" -WindowStyle Normal -PassThru
 if(!$fixture.WaitForInputIdle(5000)){throw 'Test window unavailable'}
 node tests\smoke.mjs
 if($LASTEXITCODE){throw 'MCP smoke failed'}
 & "$PSScriptRoot\Test-Focus.ps1" $fixture.MainWindowHandle
}finally{
 if($fixture -and !$fixture.HasExited){
  [void]$fixture.CloseMainWindow()
  if(!$fixture.WaitForExit(3000)){throw 'Fixture did not close'}
 }
 Pop-Location
}
