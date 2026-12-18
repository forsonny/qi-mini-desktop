<h1 align="center"><img src=".github/desktop.svg" alt="Qi Mini Desktop" width="100%"></h1>

<p align="center">
  <a href="https://github.com/forsonny/qi-mini-desktop/actions/workflows/windows.yml"><img src="https://github.com/forsonny/qi-mini-desktop/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows build"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache_2.0-16766d" alt="Apache 2.0"></a>
  <a href="VERIFICATION.md"><img src="https://img.shields.io/badge/Windows_11_Pro-preview-245b9e" alt="Windows 11 Pro preview"></a>
</p>

**Keep using your mouse while an agent works in Windows.** Qi Mini Desktop lets you inspect native controls, fill fields and click buttons from a local CLI or MCP client. When an app needs a real pointer, open it on a child desktop with its own input.

[Download for Windows](https://github.com/forsonny/qi-mini-desktop/releases/latest) &nbsp; / &nbsp; [Quick start](#quick-start) &nbsp; / &nbsp; [MCP setup](#connect-an-mcp-client) &nbsp; / &nbsp; [Automatic sign-in](#set-up-automatic-sign-in) &nbsp; / &nbsp; [Commands](#commands) &nbsp; / &nbsp; [Test results](VERIFICATION.md)

| Mode | When to use it | Effect on your desktop |
| --- | --- | --- |
| Background (default) | Inspect controls and invoke supported actions | No pointer movement. The target app can change focus. |
| Virtual | Address a custom control using window coordinates | Sends mouse messages without moving the system cursor. Apps can ignore messages or change focus. |
| Child | Work in a separate Windows session | Independent pointer. Shares the Windows account and files. |
| Physical | Use an app that requires local input | Can move the pointer and change focus. Requires approval per action. |

Only connect trusted local clients. Read the [security notes](SECURITY.md) before granting desktop access.

## Quick start

### Install on Windows x64

Windows PowerShell 5.1 and .NET Framework 4.8 are required. The installer includes a private Node.js runtime. For other versions, use the checksum in the [corresponding release notes](https://github.com/forsonny/qi-mini-desktop/releases).

#### Install the unsigned v0.10.0 MSI

**This installer is unsigned.** Windows may show **Unknown publisher** or **Windows protected your PC**. Only continue if you trust the project and downloaded the MSI from [the official v0.10.0 release](https://github.com/forsonny/qi-mini-desktop/releases/tag/v0.10.0).

1. Download `Qi-Mini-Desktop-0.10.0-win-x64.msi` and its matching `.msi.sha256` file into the same folder. In File Explorer, open the folder containing the download, click the address bar, type `powershell` and press Enter.
2. Paste this check into PowerShell. It reads the file without launching it.

```powershell
$expected = ([IO.File]::ReadAllText((Get-Item -LiteralPath '.\Qi-Mini-Desktop-0.10.0-win-x64.msi.sha256' -ErrorAction Stop).FullName) -split '\s+')[0]
$sha = [System.Security.Cryptography.SHA256]::Create()
try {
    $file = Get-Item -LiteralPath '.\Qi-Mini-Desktop-0.10.0-win-x64.msi' -ErrorAction Stop
    $hash = $sha.ComputeHash([IO.File]::ReadAllBytes($file.FullName))
    [BitConverter]::ToString($hash).Replace('-', '') -eq $expected
} finally { $sha.Dispose() }
```

3. **Stop if you see `False` or an error.** Check the filename and version, then download a fresh copy from the official release. `True` confirms that the file matches the published checksum. It does not verify the publisher or guarantee safety.
4. Double-click the verified MSI. If SmartScreen says **Windows protected your PC**, select **More info** and check the filename. Choose **Run anyway** only if Windows offers it and you trust this download. If Windows reports malware, blocks installation, or gives no option to continue, stop. Leave security protections enabled and contact your administrator on a managed PC.
5. Follow the installer prompts to finish installing for your Windows account.

#### After installation

Qi installs in `%LOCALAPPDATA%\Qi Mini Desktop`. For a separate desktop, open **Qi Mini Desktop Setup** from Start and follow the [sign-in steps](#set-up-automatic-sign-in). Use **Qi Mini Desktop** for subsequent launches. Background mode skips this step.

To check the installed worker and print the paths for an MCP client, run this in PowerShell.

```powershell
$qi = Join-Path $env:LOCALAPPDATA 'Qi Mini Desktop'
$node = Join-Path $qi 'runtime\node.exe'
$cli = Join-Path $qi 'qi.mjs'
& $node $cli status
@{command=$node; args=@($cli,'mcp')} | ConvertTo-Json
```

Use `& $node $cli` in place of `node qi.mjs` in the examples below. The installer leaves PATH, MCP registration and Windows child sessions unchanged.

### Build from source

Qi is a Windows preview tested on Windows 11 Pro x64 with Node.js 22 and Windows PowerShell 5.1. Install the .NET Framework 4.8 SDK with the x64 AxImp tool and the .NET Framework 4.8 runtime. The source build also requires Visual Studio 2022 C++ x64 build tools and a Windows SDK with C++/WinRT headers for IGraphicsCaptureSession5 (10.0.26100 or later). The viewer uses the Windows Remote Desktop ActiveX control. OCR uses built-in Windows WinRT OCR (`Windows.Media.Ocr.OcrEngine`) by default and falls back to Tesseract at `%ProgramFiles%\Tesseract-OCR\tesseract.exe` if unavailable.

In PowerShell, clone the repository, build the local binaries and check the background worker. No npm dependencies or Orca installation are required.

```powershell
git clone https://github.com/forsonny/qi-mini-desktop.git
Set-Location qi-mini-desktop
npm run build
node qi.mjs status
node qi.mjs windows --find "Calculator"
```

Status returns JSON with the mode, session number, pause state and version. The window list can be empty if Calculator is closed. Background mode works without enabling child sessions. The build creates `bin` locally and does not install shortcuts or register an MCP server.

## Set up automatic sign-in

1. Run `node qi.mjs setup` from the project folder after building. If Qi is using temporary mode, save your work and end the child session from the tray first.
2. If the feature is off, choose **Enable on this PC** and approve ChildSwitch.exe in Windows. This machine-wide setting stays enabled after Qi closes. Close setup without enabling it to keep temporary mode.
3. When prompted, save your work, sign out of Windows and sign back in with your Windows password. Locking the screen is insufficient. Reopen setup. Qi never signs you out of the main desktop.
4. Choose **Open Qi** if the viewer is closed. Wait for it to park, then choose **Check connection**. With a connected viewer, setup can check the existing session. Choose **Yes, automatically** only if you observed that sign-in required no input inside Qi. If you entered credentials, choose **No, I signed in**. If unsure, close setup and test a fresh viewer after saving your work.
5. Use the regular viewer for future launches. Windows can still require authentication. Setup leaves credential delegation policies unchanged. A volatile per-user registry value under `HKCU\Software\QiMiniDesktop\PendingSetup` holds the Windows session number after enabling the feature.

## Use the viewer

For a separate desktop, run `node qi.mjs open`. Approve ChildSwitch.exe if Windows asks to enable child sessions. Sign in only in the local Windows dialog. Wait for the viewer to park off-screen. Use the notification area icon to show, park, pause, resume or end the session. Double-click the icon to show the viewer. Ctrl+Alt+F11 requests pause if the shortcut is available. Holding Escape blocks new actions. Pause does not undo an action already sent.

**Keep the viewer open between tasks to reuse sign-in.** The local RDP control requests Windows' native child sign-in. Windows may still require authentication on each fresh connection. Qi saves no password, PIN, credential file or automatic logon policy. Closing the viewer signs out the child after confirmation. Save work first. When Qi temporarily enables the Windows feature, a helper attempts to restore it on viewer exit. Windows may leave its on-demand RDP services running.

The child has its own input desktop and shares the account, files and profile. Do not use it as a security sandbox. A single-instance app may open on the main desktop instead. Verify the child window before doing anything else. Never send credentials to the CLI, MCP, or agent. Only request captures where the target contains no sensitive information. Password detection cannot recognize every custom control.

## Commands

Run these commands from the project root in PowerShell.

```powershell
node qi.mjs status
node qi.mjs windows --find "Calculator"
node qi.mjs setup
node qi.mjs open
node qi.mjs status --mode child
node qi.mjs windows --mode child
```

Use the window token returned by windows in place of WINDOW and a control ID from inspect in place of ID. Keep window tokens in their original session. For virtual input, use a host token from background mode. These examples describe command syntax and require compatible targets.

```powershell
node qi.mjs inspect --window WINDOW --interactive --limit 30
node qi.mjs click --window WINDOW --find "Count" --expect "Count 1"
node qi.mjs capture --window WINDOW --annotate --out new-image.png
node qi.mjs click --mode child --window WINDOW --at 80,120
```

For JSON input, use `node qi.mjs json` with a single request or a JSON array of one to eight requests on stdin. In MCP, use `qi_desktop` for an object or `qi_batch` with a steps array. Batches stop on errors or warnings. They do not offer rollback or exclusive ownership between commands. One agent should own each interaction sequence.

### GPU capture

For single captures, `crop`, and `crops`, the default `backend` is `auto`. A persistent worker starts Windows Graphics Capture in the background, keeps the latest frame cached in a 3-buffer pool, and uses PrintWindow during startup. Check `captureBackend` on each response. A value of `gpu` means Direct3D 11 copied the requested area from the live GPU frame. A value of `window` means PrintWindow supplied the image. A fresh frame can show an unfinished transition.

The worker keeps one window capture session open for about 45 seconds after the last GPU attempt and requests borderless capture when supported. For a PrintWindow reference, replace WINDOW with a current token and run the following command.

```powershell
node qi.mjs capture --mode child --window WINDOW --crop 55,37,180,50 --backend window
```

Use `format: "jpeg"` (with optional `quality` 1–100, default 82) for smaller payloads when lossless PNG is not needed. Annotations use PrintWindow. Automatic capture also falls back to PrintWindow when the GPU is unavailable, window geometry or pixel format is unsuitable, or a lossless PNG crop includes transparency. The GPU path accepts up to one million requested pixels for `crops` (within a four-million-pixel bounding box) and up to 8.5 million pixels for full-window single captures.

### Capture several regions

When status reports `multiCrop: true`, use `capture` with `crops` for several parts of the same window at one instant. Replace WINDOW with a fresh window token and adjust the coordinates to fit. This example returns two lossless PNGs as base64 in JSON.

```powershell
node qi.mjs capture --mode child --window WINDOW --crops 55,37,180,50,8,100,44,200
```

Supply one to eight groups of x, y, width and height in window pixels, up to one million pixels total. A fresh window render supplies every region in order. Each region must fit the 900,000-byte PNG limit at full resolution. Request smaller regions if necessary. Use single `crop` for annotation, OCR or `--out`.

In a persistent MCP client, add `changed: true` to both the first and subsequent requests with the same mode, window, backend setting and ordered rectangles. Qi compares fresh pixels using SHA-256. The first call returns all images. Each subsequent call omits PNGs marked `unchanged: true` in the ordered `images` metadata. Match the remaining entries to the image blocks in order. The server retains up to 20 sets of region hashes. A missing baseline returns all images. Omit `changed` to request every image.

### Checked child input

Run `node qi.mjs status --mode child`. A worker with `childBatch: true` can execute up to eight same-window steps in one request. Launch stays separate. The client supports ordinary actions on older workers and rejects unsupported checks and paths. Save child work before closing a viewer to load an updated worker.

```powershell
node qi.mjs click --mode child --window WINDOW --at 60,130 --expect "Count 1"
node qi.mjs click --mode child --window WINDOW --at 60,130 --watch 35,111,170,45
node qi.mjs drag --mode child --window WINDOW --at 40,240 --points 55,245,65,248 --to 80,252
```

These are independent examples. Replace WINDOW and coordinates using a current child inspection or capture. An exact resulting accessible name can verify a click by ID or position. Child field writes check the value. Qi adjusts the initial wait by application and operation during the worker lifetime. Checks poll for up to about 800 ms without sending the input again.

Use `watch` instead of `expect` for a child click, drag, key, hotkey or type operation. Supply a full-window rectangle in pixels, up to one million pixels. Qi captures the window and compares only that rectangle. Choose a stable region without animations or a blinking caret. `regionChanged: true` indicates a difference and leaves `verified` false. Confirm the intended effect before a dependent action.

A drag accepts up to 64 intermediate points as alternating x and y coordinates. Qi holds the button through the path and releases it on interruption. A changed foreground, failed check or error stops the child batch. Review how many rows returned. Use the suggested `recovery` window when available or list windows again. Never blindly replay an action.

### Compound background actions

Background edits and clicks check the target after acting by default. Use one `qi_batch` call for related actions. For example, on a test window with a button labeled Count, replace WINDOW with its exact token. This example assumes the button changes its own name to Count 1.

```json
{"steps":[
  {"op":"click","window":"WINDOW","find":"Count","expect":"Count 1"},
  {"op":"inspect","window":"WINDOW","find":"Count","interactive":true}
]}
```

For background `click` and `set`, use an inspected `id` or supply `find` alone to match exactly one accessible name or automation ID. Inspection still uses substring matching. A click with `expect` checks that same control's resulting accessible name. A set checks the field value. Qi reads immediately and polls for up to about 100 ms without repeating the action. If a check fails, inspect the result before continuing. Click returns up to 180 characters of the current control name in `observedName` when available. Without `expect`, the click stays unverified. Inspect any effect you depend on before proceeding.

Qi automatically groups compatible background steps within one batch into a single worker request. It stops that group on an unconfirmed field value, failed expectation, error or focus warning. Separate MCP calls remain separate. Restart the MCP client after updating Qi to load the new server and worker.

### Background focus protection

Check `preferChildFor` in `windows` or `inspect`. When a listed action targets an unfocused window, Qi returns `sent: false` and `recommendedMode: "child"`. A separate instance requires authorization. Check child status and obtain a fresh window token and control IDs in that session. Qi never transfers the action automatically.

The first action can still bring an app forward. A foreground change stops the batch, even if Qi restores focus. Check the result before continuing and never replay a sent action. Qi attempts restoration only while the target stays in front, the previous window is visible and unminimized with the same owner, and Windows reports no new input. `focusRestored` reports whether the previous window regained foreground status. Windows can update its input timestamp during automation.

When the target comes forward, Qi remembers the process name and action in empty files under `%LOCALAPPDATA%\QiMiniDesktop\focus-v1`. Click and invoke share a preference. Where available, `hostedApp` identifies the app inside a Windows frame. A manual switch to the target during the action can also register a preference. To reset one app, remove only its matching marker files, such as `CalculatorApp.click` and `CalculatorApp.invoke`.

For supported File Explorer lists, background `select` uses `Explorer.SelectItem` and checks the resulting selection through UI Automation. Use a single unambiguous file system view and item name.

### Virtual mouse and Photoshop selections

These commands require Qi 0.6.0 or later. Use background controls first. If a custom surface has no usable control, use background mode for `windows`, `inspect` and `capture`. Set `mode` to `virtual` only for the pointer action. Use only a current, clearly identified target. A covered window can receive virtual actions. Convert screenshot points to full-window pixels by dividing by the image scale and adding any crop offset.

```powershell
node qi.mjs capture --window WINDOW --out before.png
node qi.mjs click --mode virtual --window WINDOW --at 26,112
node qi.mjs capture --window WINDOW --out after.png
```

Replace WINDOW and the example coordinates with values for your target. Virtual mode supports move, single left click and drag. Drag endpoints must resolve to the same client control. Send virtual actions and `photoshopSelect` individually through `qi_desktop`. `qi_batch` rejects them. A `PostMessage` result with `verified: false` means the messages were queued. Check the effect before continuing. Some apps read physical button state and can ignore a drag. Stop on a focus warning or uncertain result. Do not repeat the action automatically.

Photoshop 2024 accepted virtual toolbar clicks but ignored a canvas drag in testing. For rectangular selections, use the dedicated background command. Supply the main Photoshop window token, the exact absolute path of the active saved document and a rectangle in document pixels measured from the top left. The command replaces the selection and checks its bounds. It does not save the file. One Photoshop process must be running in the session.

```powershell
node qi.mjs photoshopSelect --window WINDOW --document "D:\TEMP\sample.bmp" --rect 40,35,120,80
```

Replace the sample path with your open file’s exact path, including capitalization. For this example, `verified: true` confirms selection bounds of 40, 35, 160 and 115 pixels (left, top, right and bottom).

### Operation reference

| Operation | Inputs and limits |
| --- | --- |
| status, windows | Mode, optional find filter for windows. The session number identifies the desktop. |
| inspect | window, optional interactive, find, values, changed, limit and depth. Default 80 results, maximum 500, maximum 1,200 visited nodes. Deltas require the same query and a persistent server process. |
| capture | window, optional [backend auto or window](#gpu-capture), format png or jpeg (with quality 1–100), crop x,y,width,height, annotate and ocr, or [crops with optional changed](#capture-several-regions). Boxes follow control order starting at 1. Convert image coordinates to window pixels by dividing by image.scale and adding the crop origin. PrintWindow can return a blank image for some surfaces. OCR uses built-in Windows OCR and returns `ocr` text plus word bounding boxes (`ocrWords`) in window pixels. |
| overlay | Background or child. Click-through, non-activating visual highlights (`items` with `rect`, `id`, or `find`, `label`, `color`, `style: box\|pulse\|arrow`), top banner `note`, `ttlMs` (default 5000), or `clear: true`. |
| tile | Background or child. Arrange 2–4 `windows` side-by-side without overlap (`layout: horizontal\|vertical\|grid`). |
| click, invoke, toggle, select, set | window and control id. Background click and set also accept an exact find selector. Use text for set. Background uses UI Automation or compatible Win32 buttons and edits. A control can change focus on its own. |
| scroll | window, direction up or down and a supported control id, or at coordinates in child or physical mode. |
| launch | Child only. Give an absolute local desktop exe path. No arguments. |
| focus, resize | Child or physical. Use rect x,y,width,height for resize. |
| photoshopSelect | Background only. Use window, document and rect x,y,width,height. Send individually. |
| move, click, drag | Virtual, child or physical. Use at x,y relative to the full window. Drag adds to x,y. Child and physical click accept button, count 1 or 2 and modifiers. |
| type, key, hotkey, paste | Focus the target first. Use text for type or paste and key for a key or shortcut. Paste is child-only. |
| physical mode | Only with prior user permission. The local confirmation defaults to No. Each action must be confirmed individually and aborts immediately on physical mouse movement or double-Escape. Physical batches are rejected. |

A sent action can be unverified. Inspect or capture its actual effect before continuing, particularly after a timeout. Focus warnings require a check before more input. Background mode does not automatically escalate. When virtual input and app commands are unsuitable, launch a separate instance on the child desktop if appropriate. Keep the viewer parked, since a minimized RDP viewer may suppress input.

## Build and verify

Close Qi and its MCP workers before rebuilding. The build uses the Windows SDK .NET Framework 4.8 tools, AxImp, and the installed .NET Framework compiler. The pinned source under vendor is the Windows helper from [Orca v1.4.207](https://github.com/stablyai/orca/blob/v1.4.207/native/computer-use-windows/runtime.ps1), covered by the [MIT notice](vendor/LICENSE). Build.ps1 checks its digest and extracts the helper functions without the CLI entry point.

```powershell
powershell.exe -NoProfile -File .\Build.ps1
powershell.exe -NoProfile -STA -File .\tests\Test-Setup.ps1
powershell.exe -NoProfile -File .\tests\Test-Background.ps1
```

The background test builds and closes a disposable window. For a live child test open the viewer, complete Windows sign-in, and run `node tests\smoke.mjs --child` after the background test. Add `--reuse` to repeat against the same child fixture. For 1,000 checked clicks and a final counter inspection, run `node tests\smoke.mjs --child --stress` with a fresh fixture. Keep normal work out of the test fixture. The fixture exits automatically after eight minutes.

To package a source build, see the [Windows installer instructions](https://github.com/forsonny/qi-mini-desktop/blob/main/installer/README.md).

## Connect an MCP client

In T3 Code or another local stdio MCP client, add a server named `qi-mini-desktop`. For an MSI installation use the command and arguments printed by the quick start. For a source checkout use command `node`. Use the absolute path to `qi.mjs` as the first argument and `mcp` as the second. To print the exact arguments from your checkout, run the following in PowerShell.

```powershell
@((Resolve-Path .\qi.mjs).Path, 'mcp') | ConvertTo-Json -Compress
```

Keep paths with spaces as a single argument. Verify that the client lists `qi_desktop` and `qi_batch`. Request `{"op":"status"}` through `qi_desktop` to check the background worker. For clients supporting agent skills, copy [SKILL.md](skill/SKILL.md) into a skill directory named `qi-mini-desktop`.

## Removal

Save your work, end the child desktop from the tray, stop the MCP server, and remove the client registration and any skill or shortcuts you installed. For an MSI installation, uninstall **Qi Mini Desktop** from Windows Settings under Apps > Installed apps. For a source build, remove the project folder. Both leave the Windows child sessions setting unchanged.

## License

Qi Mini Desktop's original code is licensed under [Apache-2.0](LICENSE). The bundled Orca runtime retains its [MIT license](vendor/LICENSE). See [third-party notices](THIRD_PARTY_NOTICES.md), [verification notes](VERIFICATION.md) and the [changelog](CHANGELOG.md).
