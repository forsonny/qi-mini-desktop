# Qi Mini Desktop verification

Local Windows 11 Pro checks. This is a supervised preview.

| Check | Evidence and result |
| --- | --- |
| Build and CLI | Windows PowerShell Build.ps1 exited 0. Node syntax and status checks passed. |
| Source checkout | The Windows build creates bin from the staged sources. The pinned runtime matches its SHA-256 digest. An altered test copy produces Unexpected vendor source. The Windows workflow checks JavaScript syntax, the source build and background status. |
| Installer | Per-user MSI installation on Windows 11 Pro x64 passed. The installed CLI, MCP handshake and setup connection check ran with system Node removed from the test process PATH. All 21 payload files matched the staging directory. |
| Native sign-in | Windows child sessions enabled in host 7 remained enabled in host 9 after sign-out and password sign-in. Qi reported child 10 connected. The user confirmed no credential entry inside Qi. |
| Setup | The installed shortcut and CLI open the wizard. Test-Setup.ps1 checks live feature status and page layout. Simulated states cover temporary mode, enabling, the sign-out reminder, launch, unavailable or changed connections, and both sign-in answers. The elevated transition from disabled through the wizard is unverified. |
| Compound background actions | The smoke test checks field values, observed click names, matching and incorrect expectations, delayed updates, duplicate selectors, disabled controls and stopping before a second click on failure. |
| Virtual input | The fixture receives the expected client coordinates for a click and drag, including the left-button flag during movement. High-level controls can ignore those messages. The MCP suite rejects invalid coordinates, cross-control drags, unsupported options, virtual batches and a non-Photoshop selection target. |
| Photoshop 2024 | Virtual clicks select Move and Rectangular Marquee while T3 stays in front. A virtual canvas drag produces no selection. The Photoshop command selects a 120 by 80 pixel rectangle at (40,35) on a 320 by 200 BMP. Photoshop reports bounds (40,35,160,115). A second 180 by 92 pixel selection at (75,60) returns bounds (75,60,255,152). Captures confirm both selections. A wrong path and an out-of-bounds rectangle are rejected. |
| Focus regression | npm test runs Test-Focus.ps1 with a real fixture button and simulated foreground changes. It checks child window ancestry, batch interruption, a hidden restoration target, paired click and invoke preferences and refusal before a second click. |
| Host application checks | Calculator displayed 4 after a two-digit batch stopped on activation. Its input timestamp changed and focus restoration was skipped. A new Calculator instance stayed at 0 when Qi withheld a background click. Explorer selected QiAlpha.txt with the same foreground window and pointer position. Character Map selected a character and About Windows closed without a focus change. |
| Host background | Test-Background.ps1 passed against an unfocused WinForms fixture. Its counter increased and its field matched the requested value. Background pointer and key requests, invalid windows and stale IDs were rejected. |
| Physical fallback | One supervised pointer action returned sent=click with focusChanged=true. Inspection showed Count 2 before and Count 3 after. The user participated, so this is not an isolated unattended input benchmark. |
| Child desktop | Main session 1, child sessions 5 and 6. Windows requested interactive authentication. In session 6 the viewer occupied (-1232,-895) to (-256,-256), outside the display, with active=False and minimized=False. |
| Child UI | MCP smoke passed twice in session 6 with the same signed-in viewer. A real pointer click increased the count. Ctrl+A and typing produced the expected value. A separate paste check returned the exact test string. A host request using a child token failed. |
| Tools | The MCP handshake, tool inventory, delta inspection, annotation, cropped PNG, batch and OCR were exercised. OCR misread some characters. A resize returned matching bounds. Drag, move, scroll and Home reported dispatch only. |
| Transport | A dropped response occurred on a child inspection. The worker now waits for pipe drain. The replacement worker passed 100 sequential status calls and two fixture runs. |
| Pause | The pause event rejected an operation and status reported paused. Execution resumed after reset. The physical hotkey itself was not exercised. |
| Installation | The T3 environment returned the enabled MCP command and arguments. The installed skill passed quick_validate.py. The shortcut target resolved to QiMini.exe. The current agent tested stdio directly. A fresh T3 thread was not exercised. |
| Shutdown | Child sessions disabled, no active child, no viewer or switch process, and zero QiMini temporary scheduled tasks after the test. |

The viewer used its disposable test option, which signs out the test child automatically. Normal operation requires confirmation to end the child. No password was captured. Long-running idle behavior, simultaneous continuous human input, multi-monitor DPI changes and broader GPU-editor compatibility remain unverified. No end-to-end token or speed improvement over Orca is claimed.
