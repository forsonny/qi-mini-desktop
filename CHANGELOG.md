# Changelog

## Unreleased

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
