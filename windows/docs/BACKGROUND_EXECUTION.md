# Background execution

## Principles
- A normal user process (no Windows Service, which isn't justified for a per-user softphone).
- Clear separation between **closing the window** (default: hide to tray and keep running), **minimising** and a **full exit** (tray menu → Exit).
- `CloseBehavior` setting: HideToTray / Minimize / Exit.

## Start with Windows
- EXE: `HKCU\...\Run` → `"IVRTOP.Dialer.exe" --background` (starts hidden in the tray when `StartMinimized` is set).
- MSIX: `StartupTask "IVRTOPDialerStartup"` (Enabled=false until the user turns it on; managed via `StartupTask.RequestEnableAsync`).
- The user can disable it in Windows Settings → Apps → Startup too.

## Keeping the connection alive
| Event | Detection | Action |
|---|---|---|
| Registration refresh | PJSIP (expires 300 s) | Automatic re-REGISTER at ~90% |
| UDP NAT keep-alive | `ka_interval` 15 s | CRLF keep-alive |
| Network change (Wi-Fi↔LAN, VPN, IP) | `NetworkInformation.NetworkStatusChanged` + profile/adapter signature, debounce 2 s | `pjsua_handle_ip_change` (restart listeners, re-register) + reconnect failed accounts |
| Network loss | Transport failure → registration 408/503 | Backoff 2 s → 5 min with jitter |
| Sleep / Hibernate → wake | `SystemEvents.PowerModeChanged(Resume)`, delay 3 s for DHCP/Wi-Fi | Same as a network change |
| Lock / unlock | `SessionSwitch` | Logged only. Registration continues; calls still arrive (ringer + toast as the lock-screen settings allow) |
| Shutdown / restart | `AppWindow` closing / process exit | un-REGISTER (best effort, 2 s) |

## What is not promised
When the PC is off or asleep it cannot receive calls. The PBX should be configured to fork to the mobile app, voicemail or another destination
(see ASTERISK_INTEGRATION.md). This is stated explicitly in the documentation and the user-facing text.

## Background resources
At idle (no calls): no UI timers (the call timer stops), no looping animations, the sound device is released 1 s after a call (`snd_auto_close_time`),
and the log writes on a single low-priority thread.
