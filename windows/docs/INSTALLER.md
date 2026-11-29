# Installers

| File | Technology | For | Admin | Updates |
|---|---|---|---|---|
| `IVRTOP-Dialer-Setup-x64.exe` / `-arm64.exe` | **Velopack** (MIT) | Most customers. The download from the setup link | ❌ per-user (`%LOCALAPPDATA%\IVRTOP.Dialer`) | Automatic, delta, in-app |
| `IVRTOP-Dialer-x64.msix` / `-arm64.msix` | MSIX (Windows App SDK) | Enterprises (Intune/SCCM), App Installer, future Microsoft Store | ❌ | App Installer (`.appinstaller`) / Store |
| `IVRTOP-Dialer-Machine-Setup-x64.exe` | Inno Setup 6 (`installer/IVRTOP-Dialer.iss`) | Per-machine install for IT departments | ✅ | Manual / IT |

Why Velopack over WiX/MSI for the main route: no admin, updates built in, delta packages, simple signing, MIT.
WiX/MSI was considered and isn't needed. Organisations that require MSI can use MSIX or Inno.

## What installation does (Velopack)
1. Extracts the self-contained app (.NET 10 + Windows App SDK self-contained, so there are no separate runtimes to install).
2. `OnFirstRun` → `FirstRunTasks.Run`: registers `ivrtop-dialer://` + tel/sip/callto capabilities (HKCU) and start with Windows (toggle in settings).
3. Start-menu shortcut (Velopack). A desktop shortcut is optional.
4. Architecture is detected automatically by the setup link page (separate downloads) and the installer won't run on the wrong architecture.

## Upgrade
Velopack swaps the `current` folder atomically. User data lives in `%LOCALAPPDATA%\IVRTOP\Dialer` (outside the install folder), so it survives.
`OnAfterUpdateFastCallback` re-registers protocols (the exe path may change).
Updates are never applied during an active call.

## Uninstall
`OnBeforeUninstallFastCallback`: removes the protocol registration and Run key. User data is **kept** by default (reinstall / upgrade).
Full removal: Settings → Privacy → "Delete all my data" before uninstalling, or `IVRTOP_PURGE_DATA=1`. Inno asks the user.

## Requirements
Windows 10 1809 (17763)+ / Windows 11, x64 or ARM64. Microphone permission: Settings → Privacy → Microphone → "Let desktop apps access your microphone".
