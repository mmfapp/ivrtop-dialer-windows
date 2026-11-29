# Architecture

## Layers
```
┌──────────────────────────── IVRTOP.Dialer.App (WinUI 3) ────────────────────────────┐
│ AppWindows: MainWindow · CompactWindow · IncomingCallWindow                        │
│ Views (Pages / Dialogs) ──x:Bind──► ViewModels (CommunityToolkit.Mvvm)              │
│ Services: WindowManager · TrayIconService (Win32) · ActivationRouter · Incoming-    │
│   CallCoordinator · SystemEventsMonitor · BackgroundSync · VelopackUpdateService    │
└───────────────┬─────────────────────────────────────────────────────────────────────┘
                │ interfaces (Core.Abstractions)
┌───────────────▼───────────── Domain services ───────────────────────────────────────┐
│ Sip: CallManager ─► CallStateMachine (Core)   RegistrationManager   PresenceManager │
│      SipAutoDetector (DNS SRV, probes)                                              │
│ Audio: AudioDeviceManager (PJMEDIA devices + WinRT ringer)                          │
│ SetupLink (setup links) · Notifications · Integrations (Local API, CRM, HID, C2C)   │
│ Infrastructure: SQLite repositories · SettingsStore · SipAccountManager · logging   │
│ Security: DPAPI store · ECDSA envelopes · Authenticode · ReplayGuard                │
└───────────────┬─────────────────────────────────────────────────────────────────────┘
                │ ISipEngine
┌───────────────▼─────────── Sip/Engine/PjsipEngine ──────────────────────────────────┐
│ EngineWorker (1 thread, serialized native commands)                                 │
│ Channel<SipEngineEvent> pump (1 thread)  ◄── INativeSipSink ◄── NativeCallbacks     │
└───────────────┬─────────────────────────────────────────────────────────────────────┘
                │ P/Invoke (LibraryImport, function-pointer callbacks)
┌───────────────▼─────────── ivrtop_sip.dll (C, flat ABI) ────────────────────────────┐
│ pjsua: SIP UA, transports UDP/TCP/TLS(Schannel), SRTP, ICE/STUN/TURN, conf bridge   │
│ pjmedia: Opus, G.722, G.711, jitter buffer, PLC, WebRTC AEC, WMME audio             │
└─────────────────────────────────────────────────────────────────────────────────────┘
```

## Key decisions
| Decision | Why |
|---|---|
| PJSIP behind a **C** wrapper, not PJSUA2 (C++/SWIG) | Stable C ABI for P/Invoke on x64 and ARM64. No C++ exceptions crossing the boundary. Easy to version (`IVR_ABI_VERSION`) |
| `[UnmanagedCallersOnly]` function pointers instead of delegates | No delegate can be collected by the GC while native code holds it, and it is AOT-friendly |
| One worker thread for native commands + one event-pump thread | Prevents lock-order inversions with pjsua locks. Native callbacks never block. The UI thread never waits on the network |
| `CallStateMachine` as the single source of truth | Engine events and user commands become triggers. Invalid transitions are rejected and logged instead of corrupting state |
| PJSIP auto-retry disabled; RegistrationManager decides | Fail2Ban protection, controlled backoff, recovery after network change or sleep |
| Ringer played by a separate WinRT `MediaPlayer` | The ring can go to speakers while the conversation stays on the headset. PJMEDIA owns one sound device |
| Unpackaged EXE (Velopack) as the main route + MSIX in parallel | Velopack gives per-user install with no admin and delta updates. MSIX serves enterprise and Store |
| DPAPI per-user files rather than Credential Manager | No 2.5 KB blob limit or per-entry Credential Manager UI, scoped to the user and machine, one file per secret (SHA-256 file name) |
| Win32 tray (Shell_NotifyIcon) instead of a third-party library | Zero dependency, full control (TaskbarCreated, NOTIFYICON_VERSION_4, RTL menu, hotkeys on the same window) |
| Named Pipe for the Local API, not HTTP | No TCP port: no browser CSRF or DNS rebinding surface, and an ACL limited to the current user |
| SQLite without EF | Faster startup and lower memory. The schema is simple, with migrations by `user_version` |

## Threading rules
- **UI thread:** XAML, ViewModels, WindowManager, tray WndProc. Never waits on the network or SIP.
- **Engine worker:** every `NativeMethods.*` command (except light reads like stats and levels).
- **Event pump:** `ISipEngine.EventRaised` → CallManager / RegistrationManager → `IUiDispatcher.Post` to the UI.
- **PJSIP threads:** run inside `NativeCallbacks` only. They copy strings and enqueue. Nothing else.

## Startup sequence
1. `Program.Main`: Velopack hooks → single-instance check / redirection → `Application.Start`.
2. `App.OnLaunched` (synchronous and fast): settings → language → SQLite migration → accounts → resolve UI singletons → tray → window (unless `--background`).
3. Background: engine init → codecs → audio devices → registration → incoming-call coordinator → network/power monitor → HID → CRM → Local API → background sync.

## Shutdown
`App.ExitAsync`: hang up calls → stop the Local API → un-REGISTER (so the PBX stops forking to this device) → `pjsua_destroy` → stop the ringer → unregister notifications → save window placement → remove the tray icon → `Exit()`.

## Data
`%LOCALAPPDATA%\IVRTOP\Dialer\`: `dialer.db` (SQLite WAL), `settings.json`, `secrets\*.bin` (DPAPI), `logs\`, `instance.id`.
MSIX virtualizes this automatically into the package's LocalState.
