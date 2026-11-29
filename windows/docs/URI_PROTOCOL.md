# Links and URI protocols

Full contract: `contracts/deep-links.md`. Code: `Core/Activation/ActivationRequest.cs`, `Core/Activation/SetupLink.cs`.

## Registration
| Distribution | `ivrtop-dialer://`, `tel:`, `sip:`, `callto:` | `https://ivr.top/dialer/windows` |
|---|---|---|
| EXE (Velopack) | HKCU (`ProtocolRegistration`), on install and every update | Through the static page that forwards to `ivrtop-dialer://setup` |
| MSIX | `windows.protocol` in the manifest | **Directly in the app**: `uap3:AppUriHandler` for `ivr.top` / `www.ivr.top` + `/.well-known/windows-app-web-link` (with the real packageFamilyName) |
| Inno (per-machine) | HKLM | Through the page |

Command line: `"IVRTOP.Dialer.exe" --uri "%1"`.

## Single instance
`Program.Main` → `AppInstance.FindOrRegisterForKey("IVRTOP.Dialer.Windows.Main")`. A link click while the app is running is redirected to
the existing process (`RedirectActivationToAsync`, waiting with `CoWaitForMultipleObjects`, `AllowSetForegroundWindow`). Only one SIP stack ever runs.

## Browser confirmation
For a custom scheme, the browser asks "Open IVRTOP Dialer?". The page explains this. There is no way, and no attempt, to bypass it.

## Validation
Setup: see AUTO_PROVISIONING.md. Dialing fills in only; the user presses Call.
A password parameter on any action other than setup → rejected. An https link to another host or path → rejected.
