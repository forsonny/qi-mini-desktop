# Security and privacy

Qi runs with your Windows account's access. A connected client can inspect windows, read exposed values, capture images and act on applications. The child desktop shares your files and profile. Use only trusted local clients and keep sensitive content out of target windows.

- Enter credentials only in Windows. Never send passwords, PINs or private keys through the CLI, MCP, an agent or a bug report.
- Review the target before approving physical input. Hold Escape to block new actions or use the tray to pause child input. Actions already dispatched can still take effect.
- Setup can leave Windows child sessions enabled for the computer. Closing the viewer ends the child session after confirmation. Save work first.
- Automatic regional capture can keep a Windows capture session open for about five idle seconds. Use `backend: "window"` from the first capture to avoid starting one. Keep private content out of the window throughout the session.
- Screenshots, window titles, command output and logs can contain personal information. Reproduce problems with disposable data.

## Reporting

Use GitHub's private vulnerability reporting option if it is available on the repository. Otherwise ask the maintainer for a private contact channel without posting details publicly. Include the Qi version, Windows edition, mode, expected behavior and a minimal reproduction with synthetic data.
