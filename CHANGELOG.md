# Changelog

## Unreleased

## [0.10.1] - 2026-12-18

### Fixed

- Tightened Qi's self-protection window-title blocklist to exact Qi viewer/setup/confirmation dialog titles so unrelated editors, terminals, File Explorer windows, and browser tabs mentioning "Qi Mini Desktop" in their titles are no longer blocked.
- `overlay` `find` now matches case-insensitively with a `Descendants` substring fallback so deeply nested controls in Electron/Chromium apps resolve directly in one call.
- Multi-monitor `overlay` guidance banners now appear on the monitor containing the highlighted target instead of always defaulting to the primary monitor.

## [0.10.0] - 2026-12-18

### Added

- Pre-compiled native C# worker (`bin\QiWorker.exe`, built from `src\Worker.cs` + `src\Engine.cs` in `QiNative.dll`) eliminating PowerShell 5.1 startup and `Add-Type` cold-compile overhead.
- Multi-agent child desktop sharing: persistent multi-instance named pipes (up to 8 concurrent connections), queued mutex turn-taking (instead of instant `Desktop busy` errors), non-blocking read-only `status`/`windows`/`overlay` calls, and a `tile` operation (`horizontal`, `vertical`, `grid`) to arrange 2–4 windows side-by-side without overlap.
- Click-through, non-activating on-screen visual overlays (`overlay` op) supporting control/rect highlights, arrows, labels, top banner notes, auto-expiry (`ttlMs`), and `clear: true` in background and child modes.
- Built-in Windows WinRT OCR (`OcrBgra` in `QiGpu.dll`) returning recognized text (`ocr`), word-level bounding boxes in window pixels (`ocrWords`), and `ocrBackend: "winrt"` with automatic fallback to Tesseract if unavailable.
- Optional JPEG capture format (`format: "jpeg"`, optional `quality` 1–100) for single captures and multi-region `crops`, with dynamic `mimeType` passthrough in MCP image blocks.
- Physical-mode-only human takeover guard (`QiPhysicalGuard`) that aborts active physical input on genuine mouse movement or double-Escape without affecting background, virtual, or child multitasking.
- Child viewer Mini preview (PiP) tray mode, configurable `--width` / `--height` startup resolution, and shell-readiness polling instead of a fixed 8-second post-login delay.

### Changed

- `windows` enumeration now uses direct Win32 process queries (`TryGetProcessMeta`), cutting window listing latency by ~35–40×.
- `inspect` uses batched UIA `CacheRequest` with leaf-control skipping; capture password verification uses native C++ UIA3 (`CUIAutomation8` `UiaHasPassword`).
- Windows Graphics Capture (`QiGpu.dll`) now drains frames continuously in `FrameArrived` (3-buffer pool), caches the latest frame with 0 ms static-window reads and 64-bit pixel scans, clamps full-window captures cleanly to `DWMWA_EXTENDED_FRAME_BOUNDS`, extends idle keep-alive to 45 seconds, supports full-window GPU captures and GPU-backed child `watch` polling, and requests borderless capture when supported.
- `qi.mjs` maintains a persistent child named-pipe connection and caches child worker capabilities per pipe to avoid redundant `status` round-trips and reconnects.
- `QiNative.SetProcessDPIAware()` now prefers Per-Monitor DPI Awareness V2 with automatic fallback.
- Host background and virtual modes no longer abort on stray Escape key presses in unrelated apps.

## [0.9.0] - 2026-12-14

### Added

- Automatic Windows Graphics Capture and Direct3D 11 acceleration for single and grouped regions. Capture responses identify the backend. Use `backend: "window"` to request PrintWindow.

### Changed

- Repeated captures reuse the validated accessibility root and check for protected fields on each request.
- Source builds require C++ x64 build tools and the Windows SDK. The x64 installer includes the native GPU helper.

### Security

- Visible native password edits block capture, watched input and virtual pointer actions even if UI Automation omits the password flag.

## [0.8.0] - 2026-12-14

### Added

- Capture supports up to eight lossless regions from one window render. Matching requests can omit unchanged images.

## [0.7.0] - 2026-12-14

### Added

- Child clicks support an expected control name. Child input can check a watched region for visual changes. Child drags accept intermediate points.
- Warnings can identify a window to inspect after interrupted child input.

### Changed

- Compatible child batches execute in one worker request and stop on foreground changes. Child pointer input uses native clicks and continuous drags, with adaptive waiting for checked actions.

## [0.6.0] - 2026-12-14

### Added

- Virtual mode delivers window-relative moves, single left clicks and drags to custom controls without moving the system cursor. Each request requires separate verification.
- The background photoshopSelect operation replaces a rectangular selection in an active saved Photoshop document and checks the resulting pixel bounds.

## [0.5.0] - 2026-12-14

### Added

- Background actions record per-app focus conflicts and withhold affected operations on unfocused windows. Results recommend a separately authorized child instance.
- Qi attempts to restore the previous foreground window when the target takes focus and the input and window checks pass.

### Fixed

- Foreground checks recognize nested Windows controls and identify hosted apps separately.
- Background selection in supported File Explorer lists uses the shell selection API and verifies the selected item.

## [0.4.0] - 2026-12-14

### Added

- Background set and click can target an exact unique control name or automation ID. Click returns the observed name when available and can verify it with `expect`.

### Changed

- The agent skill defaults to compound background actions and groups related steps into one request.
- Compatible background batches share a worker request and stop on unconfirmed edits. Native controls use revalidated handles and immediate checks with bounded retries for delayed effects.

## [0.3.0] - 2026-12-14

### Added

- Per-user Windows x64 MSI with Start menu entries for the viewer and setup wizard, a private Node.js runtime and a SHA-256 checksum.
- WiX build instructions and installed MCP client configuration.

## [0.2.1] - 2026-12-14

### Added

- Qi Mini Desktop Setup guides Windows child session enablement, sign-out and connection checks. The user confirms whether sign-in required input.
- The setup wizard is available through `node qi.mjs setup`.
- Windows build workflow, source setup instructions, security guidance and third-party notices.

### Fixed

- Clean checkouts create the build directory and preserve the exact vendor file bytes. The SHA-256 check works under npm and Windows PowerShell.

## [0.1.0] - 2026-12-14

### Added

- Local Windows background controls, reusable child viewer and supervised physical input.
- CLI and stdio MCP tools for window inspection, actions, screenshots, optional OCR and batches.
- Agent skill, Windows build instructions and disposable interaction tests.
