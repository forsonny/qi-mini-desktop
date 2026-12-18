$ErrorActionPreference='Stop'
$vswhere="${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs){throw 'Install Visual Studio C++ x64 build tools and the Windows SDK.'}
$originalPath=$env:Path
Push-Location (Split-Path $PSScriptRoot)
try{
 [void][IO.Directory]::CreateDirectory("$pwd\bin")
 $env:Path="$(Split-Path $vswhere);$originalPath"
 $vcvars="$vs\VC\Auxiliary\Build\vcvars64.bat"
 & $env:ComSpec /d /c "call `"$vcvars`" >nul && cl /nologo /std:c++17 /O2 /MT /EHsc /LD /Fobin\QiGpu.obj src\Gpu.cpp /link /OUT:bin\QiGpu.dll /IMPLIB:bin\QiGpu.lib windowsapp.lib d3d11.lib dwmapi.lib user32.lib ole32.lib oleaut32.lib"
 if($LASTEXITCODE){throw 'GPU capture build failed'}
}finally{$env:Path=$originalPath;Pop-Location}
