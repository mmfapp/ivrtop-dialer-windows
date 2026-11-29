# Testing

> **Execution status:** C# tests are written but **have not run**. (The backend and its tests were removed by owner decision.)
> No SIP, UI, installer, performance or stability test has been run. Results are recorded here only after they actually run.

## Automated tests
| Suite | Location | Cases | Status |
|---|---|---|---|
| Core logic (normalizer, T9, state machine, DND/blocking policies, activation, redaction, URL templates, backoff, MOS) | `tests/IVRTOP.Dialer.Tests` | ~55 | Written, not run |
| Infrastructure / crypto / SIP URI (CSV/vCard, ECDSA, replay, DPAPI, name-addr, destination) + setup links (https/scheme/paste, several accounts, default domain, rejections) | same | ~20 | Written, not run |

## Planned
- **Native interop tests:** P/Invoke smoke test (init → add a loopback account → shutdown), struct sizes (`Marshal.SizeOf` against `sizeof` from a small C test), 10,000 init/shutdown cycles to look for leaks.
- **SIP integration (Asterisk 22 in Docker on the runner):** REGISTER UDP/TCP/TLS, 401/407, a call between two endpoints with a pjsua CLI peer, DTMF, hold, REFER, BLF, MWI.
- **UI Automation:** FlaUI/WinAppDriver: dialing, Enter, paste, RTL, accessible names (Accessibility Insights).
- **Installer and updates:** install, upgrade from N-1, uninstall with and without data, update during a call (must be deferred).
- **Memory:** dotMemory / `dotnet-counters` over 72 hours at idle + 500 calls.

## Required manual scenarios (checklist)
| # | Scenario | Result |
|---|---|---|
| 1 | Set up a real account (link) | ⬜ |
| 2 | Outgoing call + two-way audio | ⬜ |
| 3 | Incoming call (window open / in tray / Windows locked) | ⬜ |
| 4 | DTMF (IVR menu) | ⬜ |
| 5 | Mute / hold / resume | ⬜ |
| 6 | Blind transfer / attended transfer | ⬜ |
| 7 | Two calls at once + merge | ⬜ |
| 8 | DND (silence / reject / voicemail) | ⬜ |
| 9 | Block a number + anonymous | ⬜ |
| 10 | Missed call → notification → call back | ⬜ |
| 11 | Close the window and keep receiving calls | ⬜ |
| 12 | Switch audio devices mid-call; unplug the headset | ⬜ |
| 13 | Switch network Wi-Fi↔LAN, VPN, disconnect internet | ⬜ |
| 14 | Wake from Sleep and Hibernate | ⬜ |
| 15 | Multiple monitors + unplug an external monitor | ⬜ |
| 16 | Link with an invalid / truncated password; second link for the same account (update); link with 3 accounts | ⬜ |
| 17 | Software update | ⬜ |
| 18 | Uninstall | ⬜ |
| 19 | Parallel with Android on the same account (forking, "answered elsewhere") | ⬜ |
| 20 | Alongside Teams/Zoom (audio device contention) | ⬜ |
| 21 | High DPI 100/150/200%, RTL, Narrator, keyboard only | ⬜ |
| 22 | 72-hour stability | ⬜ |

## Performance (to measure; no figures exist yet)
Startup time to window · private memory at idle · CPU at idle (target ~0%) · CPU during a call · network at idle (keep-alive/registration).
