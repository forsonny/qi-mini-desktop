$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
 $file=Join-Path $PSScriptRoot 'vendor\runtime.ps1'
 $sha=[Security.Cryptography.SHA256]::Create()
 try{$digest=[BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($file))).Replace('-','')}
 finally{$sha.Dispose()}
 if($digest -ne '104D551F4D423C619EED22E65F0E6F74B37A104DE01DADC49CE0B7844F32597C'){throw 'Unexpected vendor source'}
 $src=[IO.File]::ReadAllText($file)
 $end=$src.LastIndexOf('if ($Serve) {')
 if($end -lt 0){throw 'Invalid provider'}
 [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'bin'))
 $src.Substring(0,$end)|Set-Content bin\OrcaLibrary.ps1 -Encoding utf8
 $ax=Join-Path ${env:ProgramFiles(x86)} 'Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\x64\AxImp.exe'
 if(!(Test-Path -LiteralPath $ax)){throw "Install the .NET Framework 4.8 SDK. Missing $ax"}
 $fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
 $csc="$fx\csc.exe"
 $wpf="$fx\WPF"
 & .\src\Build-Gpu.ps1
 & $csc /nologo /optimize+ /target:library /r:"$wpf\UIAutomationClient.dll" /r:"$wpf\UIAutomationTypes.dll" /r:"$wpf\WindowsBase.dll" /out:bin\QiNative.dll src\Native.cs src\Engine.cs
 if($LASTEXITCODE){throw 'Native build failed'}
 & $csc /nologo /optimize+ /target:exe /r:bin\QiNative.dll /r:"$wpf\UIAutomationClient.dll" /r:"$wpf\UIAutomationTypes.dll" /r:"$wpf\WindowsBase.dll" /r:"$fx\System.Web.Extensions.dll" /r:"$fx\Microsoft.CSharp.dll" /out:bin\QiWorker.exe src\Worker.cs
 if($LASTEXITCODE){throw 'Worker build failed'}
 & $ax "$env:windir\System32\mstscax.dll" /out:"$pwd\bin\AxRdp.dll"
 if($LASTEXITCODE){throw 'RDP interop failed'}
 & $csc /nologo /target:winexe /out:bin\ChildSwitch.exe src\ChildSwitch.cs
 if($LASTEXITCODE){throw 'Switch build failed'}
 & $csc /nologo /target:winexe /r:bin\AxRdp.dll /r:bin\MSTSCLib.dll /r:bin\QiNative.dll /out:bin\QiMini.exe src\Viewer.cs
 if($LASTEXITCODE){throw 'Viewer build failed'}
}finally{Pop-Location}
