param(
 [Parameter(Mandatory=$true)][string]$WixBin,
 [Parameter(Mandatory=$true)][string]$NodeZip,
 [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference='Stop'
$WixBin=(Resolve-Path -LiteralPath $WixBin).Path
$NodeZip=(Resolve-Path -LiteralPath $NodeZip).Path
$Output=[IO.Path]::GetFullPath($Output)
$root=Split-Path $PSScriptRoot
$version=(Get-Content -LiteralPath "$root\package.json" -Raw|ConvertFrom-Json).version
if((Get-FileHash -LiteralPath $NodeZip).Hash -ne '4263B6F719B291CEEC663D4416100E745429F3981E76EB97D362409E635E3366'){throw 'Expected the official Node.js 22.24.0 Windows x64 ZIP'}
$stage=Join-Path $Output 'stage'
New-Item -ItemType Directory -Path $stage -ErrorAction Stop | Out-Null
Push-Location $stage
try{
 foreach($item in 'src','skill','vendor','Build.ps1','qi.mjs','package.json','README.md','SECURITY.md','LICENSE','THIRD_PARTY_NOTICES.md','CHANGELOG.md','VERIFICATION.md'){
  Copy-Item -LiteralPath (Join-Path $root $item) -Destination $stage -Recurse
 }
 & .\Build.ps1
 Add-Type -AssemblyName System.IO.Compression.FileSystem
 $zip=[IO.Compression.ZipFile]::OpenRead($NodeZip)
 try{
  [void][IO.Directory]::CreateDirectory("$stage\runtime")
  foreach($name in 'node.exe','LICENSE'){
   [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("node-v22.24.0-win-x64/$name"),"$stage\runtime\$name")
  }
 }finally{$zip.Dispose()}
 Add-Type -AssemblyName System.Windows.Forms
 $rtf=New-Object Windows.Forms.RichTextBox
 try{
  $rtf.Text="Qi Mini Desktop $version" + [Environment]::NewLine + (Get-Content LICENSE -Raw) + [Environment]::NewLine + (Get-Content THIRD_PARTY_NOTICES.md -Raw)
  $rtf.SaveFile("$stage\license.rtf")
 }finally{$rtf.Dispose()}
 & "$WixBin\candle.exe" -nologo -arch x64 "-dVersion=$version" "$PSScriptRoot\Qi.wxs"
 if($LASTEXITCODE){throw 'WiX compilation failed'}
 $base="Qi-Mini-Desktop-$version-win-x64.msi"
 & "$WixBin\light.exe" -nologo -ext WixUIExtension -cultures:en-us -spdb -out "$Output\$base" Qi.wixobj
 if($LASTEXITCODE){throw 'WiX linking failed'}
 $digest=(Get-FileHash -LiteralPath "$Output\$base").Hash.ToLowerInvariant()
 "$digest  $base" | Set-Content -LiteralPath "$Output\$base.sha256" -Encoding ascii
}finally{Pop-Location}
