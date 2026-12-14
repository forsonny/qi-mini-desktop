# Package the Windows installer

Use Windows PowerShell 5.1 with the [source build prerequisites](../README.md#build-from-source). Extract [WiX 3.14.1 binaries](https://github.com/wixtoolset/wix3/releases/download/wix3141rtm/wix314-binaries.zip) and download the official [Node.js Windows x64 ZIP](https://nodejs.org/dist/v22.24.0/node-v22.24.0-win-x64.zip). The build checks the [Node archive digest](https://nodejs.org/dist/v22.24.0/SHASUMS256.txt) and extracts only node.exe and LICENSE.

From the repository root, supply the directory containing candle.exe and light.exe, the Node ZIP and a fresh output folder outside the checkout. Adjust these example paths to match your downloads.

```powershell
powershell.exe -NoProfile -STA -File .\installer\Build-Installer.ps1 -WixBin D:\Tools\wix314 -NodeZip D:\Downloads\node-v22.24.0-win-x64.zip -Output D:\TEMP\QiRelease
```

The output folder contains the unsigned MSI, its SHA-256 sidecar and a build stage. Distribute only the MSI and sidecar. WiX ICE91 messages describe the per-user installation scope. Verify the package on an interactive Windows account, including the Start menu shortcuts, CLI status, MCP initialization and uninstall. Close the installed viewer and workers before upgrading or removing the package.
