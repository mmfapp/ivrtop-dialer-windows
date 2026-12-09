# IVRTOP Dialer for macOS – plan

Status: **engine spike in progress** (2026-12-06). Owner chose **baresip/libre** (2026-12-06). Nothing below has been built or tested yet. Items marked **[spike]** are open
questions that a short prototype must answer before the decision is final.

## 1. Goal
A native macOS softphone with the same behaviour as the Windows app, sold through the **Mac App Store**:
- Same setup and dial links (`contracts/deep-links.md`): `https://ivr.top/dialer/mac?user=…&pass=…`, `ivrtop-dialer://…`, `tel:`, `sip:`, `sips:`, `callto:`.
- Same rules as Windows: no backend, credentials only in the Keychain, never dial without a user action, confirm before saving
  an account, Fail2Ban-safe registration (at most 2 auth failures), never downgrade TLS, Hebrew by default, numbers always LTR.

## 2. Technology (native only)
| Layer | Windows | macOS |
|---|---|---|
| UI | WinUI 3 + C# | **SwiftUI** (AppKit where SwiftUI is missing), Swift 6 |
| App logic | C# Core/Sip/Infrastructure | Swift packages (rewrite; C# cannot be reused) |
| SIP engine | PJSIP behind `ivrtop_sip.h` | **baresip/libre behind the same `ivrtop_sip.h` ABI** (see §3) |
| TLS | Schannel | OpenSSL 3 (Apache-2.0) linked into the engine |
| Audio | WASAPI via PJMEDIA | CoreAudio; echo cancellation via baresip `webrtc_aec` (WebRTC AEC3; owner's choice over Voice-Processing I/O) |
| Secrets | DPAPI | Keychain (`kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly`) |
| Storage | SQLite + JSON | SQLite (GRDB, MIT) + JSON in the sandbox container |
| Tray | Win32 tray | `MenuBarExtra` (menu-bar icon) |
| Start at login | Startup task | `SMAppService.mainApp` |
| Updates | Velopack / Store | Mac App Store only |
| Notifications | App Notifications | `UserNotifications` with call actions |

Minimum OS: **macOS 13** (needed for `MenuBarExtra` and `SMAppService`). Universal binary (arm64 + x86_64).
Write the Swift packages so the future iOS app can share them (Domain, Core, setup-link parser, engine bindings).

## 3. SIP engine and licence: why not PJSIP on the Mac App Store
- The App Store terms add restrictions that GPL forbids. The copyright holder of a piece of code can grant an extra permission
  (a GPLv3 §7 "additional permission", as Signal does). **Only the copyright holder can grant it.**
- **Our own code:** we own it, so we can add an App Store permission to `LICENSE` (see §8). Publishing the source on GitHub
  is still required, but **publishing the source alone does not resolve the conflict**: the extra permission does.
- **PJSIP:** GPL-2.0-or-later, copyright Teluu. We cannot add a permission for their code. On the App Store it needs Teluu's
  paid commercial licence (licensing@teluu.com; price not verified).
- **Linphone/liblinphone:** GPLv3 with a commercial licence option, so it has the same problem.
- **baresip + libre: BSD-3-Clause.** It supports macOS and iOS and has TLS, SRTP (SDES/DTLS), Opus and AEC modules. All of
  its dependencies we would use are permissive (libsrtp BSD, Opus BSD, OpenSSL 3 Apache-2.0). It is compatible with the
  App Store and with our GPLv3.

**Recommendation:** use baresip/libre on macOS (and later iOS). Implement the existing flat C ABI `ivrtop_sip.h` on top of
it (`native/apple/ivrtop_sip_baresip.c`) so the Swift layer mirrors the C# `PjsipEngine` design. Windows stays on PJSIP for now.
Revisit after the Mac release whether Windows should move to the same engine, so there is only one engine to maintain.

Alternative: buy a PJSIP commercial licence and reuse `ivrtop_sip.c` almost unchanged. That costs less engineering time
and more money. It is the owner's call.

### Engine spike (do first, ~1–2 weeks) **[spike]**
Build baresip + libre + OpenSSL + libsrtp + Opus as an xcframework and check against the real Asterisk 22 / PJSIP PBX:
1. REGISTER over TLS/TCP/UDP to `sip.ivr.top`. **Automatic re-REGISTER after a failure can be disabled** so that
   `RegistrationManager` owns retries (Fail2Ban rule 6). This is a blocker if it cannot be done.
2. Outgoing and incoming calls, SRTP (SDES) with Asterisk, Opus/G.711 negotiation.
3. DTMF RFC 4733 + SIP INFO, hold/unhold, blind + attended transfer, 3-way conference, call recording.
4. BLF (SUBSCRIBE dialog/presence) for `ivr_buddy_*`.
5. Echo cancellation quality: VPIO vs `webrtc_aec`. Device switching mid-call. The microphone is only open during a call
   (the same idle-mic bug that was fixed on Windows).
6. Runs inside the App Sandbox.
Write the results in `docs/MACOS_PLAN.md` and decide. If a blocker fails, fall back to the PJSIP commercial licence.

### Spike results (2026-12-06, Windows x64; code in `mac/native/`, harness in `mac/spike/`)
Built: libre + baresip 4.13.0 static (OpenSSL 4.1, Opus 1.5.2), modules g711/opus/srtp/presence/wasapi/stun/turn/ice, and
`ivrtop_sip_bs.dll` implementing `ivrtop_sip.h` (ABI 3). 0 build errors/warnings. **Nothing tested against the PBX yet.**
| Item | Result |
|---|---|
| Licence | ✅ libre and baresip `LICENSE` files: BSD-3-Clause (checked in the source) |
| Fail2Ban retry control | ✅ tested against `mac/spike/mock_pbx.py --auth-fail` (401 to everything): exactly one REGISTER pair (unauthenticated + authenticated), then 75 s of silence and no SUBSCRIBE. libre's `sipreg` would retry on its own (30 s..30 min); the wrapper calls `ua_stop_register()` after every failure. Still to repeat once against Asterisk with a test extension |
| TLS verification | ✅ verification + hostname check are on by default; OpenSSL gets roots from the Windows ROOT store (`ivr_sysroots_win.c`). The macOS version (`ivr_sysroots_apple.c`, Keychain anchors) is written but not built |
| SRTP | ✅ libre has SRTP built in (no libsrtp). Loopback call: `srtp=1` |
| Call between two engine instances (LAN IP, UDP) | ✅ INVITE → incoming → answer → CONFIRMED on both sides, Opus 48 kHz, hold/resume seen by the peer (`remote_hold` 1 → 0) |
| DTMF RFC 4733 | ✅ `1 5 9 #` received by the peer. The first failure was not DTMF: no RTP was sent at all (see the microphone row) |
| Hang-up / end codes | ✅ BYE + 200 OK on the wire (SIP trace). Codes now match pjsua for CallStateMachine: answered → 200 "Normal call clearing" on both sides (whoever hangs up); reject → 603 Decline; caller cancels → 487 on both sides. The CANCEL's Reason header (Asterisk "Call completed elsewhere") is passed on in the reason text. libre reports a peer BYE/CANCEL as ECONNRESET, so the wrapper translates it |
| Microphone capture | ✅ root cause found: the config passed an empty device name; wasapi then calls `GetDevice("")` instead of the default endpoint and the capture thread exits, and baresip sends no RTP until the source delivers audio. Now the device is always `default` (coreaudio accepts it too). Real microphone → RTP confirmed |
| REGISTER / calls / transfer / BLF against Asterisk 22 | ⏳ needs a test extension (owner) |
| BLF | ✅ against the mock: own subscriber on libre `sipevent`, "presence" package (PIDF), same as the PJSIP build (the Windows app also uses presence, not dialog). Asterisk notes Ready / On the phone / Ringing / On hold / Unavailable → AVAILABLE / BUSY / RINGING / HOLD / OFFLINE (same rules as `map_blf`). Subscribes only once an account is registered. After 401/403/407 no retry until the next successful REGISTER (Fail2Ban); other failures back off 1..30 min; removing sends Expires: 0. Still to check against Asterisk hints |
| Audio devices | ✅ list (driver's capture + playback lists, one index table like pjmedia), rescan (reloads the driver module, only when no call is active), selection (stored for the next call: the microphone is never opened while idle; active calls switch at once). Mid-call switch confirmed (sending continued). wasapi names are endpoint ids; coreaudio gives real names |
| Capture level, echo test | ✅ level from the microphone frames (an audio filter in calls, the test's source otherwise), 0 when idle; echo test = the call devices' source played back through a small buffer, refused during a call. Engine test [18] |
| Echo cancellation | ✅ WebRTC AEC3: baresip's `webrtc_aec` audio filter with webrtc-audio-processing 1.3 (BSD-3, abseil Apache-2.0 inside), built static by `build-engine.sh`; `IVR_AUDIO_EC` at init and through `ivr_audio_set_processing` (new calls). Opus runs mono (`opus_stereo no`; SDP still `opus/48000/2`). `baresip-webrtc-aec.patch`: a filter that refuses a stream is skipped instead of stopping the call's audio. Engine test [19]: a simulated room echo, about 61 dB removed locally (Windows), about 64 dB on the Mac (Codemagic run 30) |
| Recording | ✅ own "ivrrec" audio filter after the echo canceller: one WAV with both sides, like pjsua's recorder; engine test [20] (Codemagic run 32) |
| In-band DTMF | ✅ own "ivrdtmf" audio filter (120 ms tones, 80 ms gap, as pjmedia's tone generator); engine test [21] decodes the digits from what the far end receives (Codemagic run 33) |
| Conference | ✅ own "ivrconf" audio filter (each call sends the others' far end, resampled between rates); engine test [22] with Opus 48 kHz + G.711 8 kHz (Codemagic run 34) |
| macOS (Codemagic, Mac mini M2, 2026-12-07) | ✅ universal arm64 + x86_64 build and `IVRTOPSip.xcframework`. `test-engine.sh`: 22/23 on the first run. The one failure (`#` of `159#` not received) was the test's timing and reproduced on Windows too: the hold re-INVITE came 500 ms after 4 queued digits that need ~1 s, and cut off the last one. With 2.5 s all 9 call checks pass (Windows). Real microphone/speakers on a Mac not tested yet (CI uses the test tone) |

Lessons: incoming INVITEs need `call_accept yes` (otherwise baresip waits for a UI module to accept). baresip ignores
127.0.0.1, so loopback tests use the LAN IP. The Opus codec name must be `opus/48000/2`.
Automated loopback tests use `IVR_TEST_AUDIO=1` (spike build): a 440 Hz tone instead of the microphone and playback into a
WAV file, so tests don't touch the user's microphone or speakers.

## 4. Links and deep links (same as Windows)
| Link | macOS mechanism |
|---|---|
| `ivrtop-dialer://setup?…`, `ivrtop-dialer://call?…`, `contact`, `open` | `CFBundleURLTypes` in `Info.plist`, handled in SwiftUI `.onOpenURL` |
| `tel:`, `sip:`, `sips:`, `callto:` | Also declared in `CFBundleURLTypes`. A "Make default dialer" button calls `NSWorkspace.setDefaultApplication(at:toOpenURLsWithScheme:)`, and macOS asks the user to confirm |
| `https://ivr.top/dialer/mac?…` | **Universal Link**: `com.apple.developer.associated-domains` = `applinks:ivr.top`, plus a file on the site (below). Safari opens the app directly. Other browsers show the static page |
| Static fallback page `web/dialer/mac/` | Like `web/dialer/windows/`: forwards to `ivrtop-dialer://setup?…` (same params). If the app is not installed it shows the Mac App Store button |

Site file (**live-site change, needs owner approval**) `https://ivr.top/.well-known/apple-app-site-association`:
```json
{ "applinks": { "details": [ { "appIDs": ["<TEAMID>.top.ivr.dialer"], "components": [ { "/": "/dialer/mac*" } ] } ] } }
```
Served as `application/json`, no redirect. Adding the iOS paths later goes in the same file.

Contract changes (same commit, per CLAUDE.md):
- `contracts/deep-links.md`: add the `/dialer/mac` row. Parameters and validation stay identical (2048/4096 limits, password only on setup, host/user/port checks).
- `web/dialer/mac/` page plus setup page: offer the Mac link.
- The Swift `SetupLink` parser gets the same test vectors as `SetupLinkTests` in C#. Put shared vectors in `contracts/` as JSON
  so all platforms test the same cases.

**No Store install referrer on macOS.** The Mac App Store has no campaign ID like Microsoft Store's `cid`. After a fresh install
the user taps the setup link again, or uses "Paste setup link". The clipboard is read only when the user presses that button.

## 5. Sandbox and entitlements (Mac App Store requires App Sandbox)
- `com.apple.security.app-sandbox`
- `com.apple.security.network.client` + `com.apple.security.network.server` (SIP/RTP incoming)
- `com.apple.security.device.audio-input` + `NSMicrophoneUsageDescription` (he + en)
- `com.apple.developer.associated-domains`
- HID headset buttons: `com.apple.security.device.usb` / IOHIDManager behaviour in the sandbox **[spike]**
- Global hotkey: Carbon `RegisterEventHotKey` (no Accessibility permission, no key monitoring) **[spike]**: check that it works in the sandbox
- Local API: Windows uses a named pipe. On the Mac it would be a Unix socket in an App Group container, so only apps in our
  group can reach it. External CRM tools would need a different route **[decide later; not in v1]**
- Hardened Runtime on.

## 6. Apple account and App Store Connect (owner already has an Apple Developer account)
1. Identifiers: Bundle ID `top.ivr.dialer` (one ID for macOS + iOS = *universal purchase*), with Associated Domains enabled.
2. Certificates: Apple Distribution + Mac Installer Distribution. Keys stay off Git (the repo is public), in the CI secrets only.
3. App Store Connect: new macOS app record, category Business.
   - Privacy policy URL `https://ivr.top/dialer/privacy` (add a macOS section).
   - App Privacy labels (no data collected; SIP traffic goes only to the user's PBX). macOS Contacts are read on the Mac
     only when the user turns it on, for caller names, and never leave it (not "collected" in Apple's sense).
   - Export compliance: the app uses standard encryption (TLS/SRTP), so set `ITSAppUsesNonExemptEncryption` accordingly after checking Apple's questions.
4. **Review account:** a restricted test extension on the PBX (owner action, like the Microsoft one), plus a setup link in the review notes.
   Without it the review will be rejected.
5. Screenshots: 1280×800 or 2880×1800, Hebrew + English.
6. TestFlight for macOS, then submit.

## 7. Build and CI
- CI for the Mac runs on **Codemagic** (owner's choice): `codemagic.yaml`, workflow `macos`, Mac mini M2. The Windows app
  stays on GitHub Actions. Steps: core tests (`swift test` in `mac/Packages/IVRTOPCore`, shared vectors), engine build, engine
  tests, app build (`mac/scripts/build-app.sh`: XcodeGen, Release arm64 + x86_64, ad-hoc signed, checks entitlements, URL schemes
  and he/en resources). Artifacts: xcframework, unsigned app zip (testing only), test logs.
- `mac/scripts/build-engine.sh` builds, with pinned versions, OpenSSL 3.5 LTS and Opus (static, per arch + `lipo`), libre and
  baresip (static, universal arm64 + x86_64), and `mac/spike` (engine dylib + `ivr_spike` CLI + the production static library without
  the test hooks). It packs `mac/build/dist/IVRTOPSip.xcframework` (one static library, `ivrtop_sip.h`, a `module.modulemap` so Swift can
  `import IVRTOPSip`). No libsrtp: libre has SRTP built in.
- `mac/scripts/test-engine.sh` runs the engine tests on the Mac with no real PBX and no secrets: loopback calls (Opus + SRTP, DTMF,
  hold, end codes 200 / 603 / 487), BLF and the Fail2Ban stop against `mac/spike/mock_pbx.py`.
- Codemagic setup (owner): add the GitHub repo as an app in Codemagic and choose the `codemagic.yaml` configuration. Builds start on
  every push that changes `mac/`, `contracts/test-vectors/`, `ivrtop_sip.h`, `generate-resw.py` or `codemagic.yaml`.
- Later: a release workflow that signs the app and uploads it to App Store Connect (Codemagic's App Store Connect integration, keys
  stay in Codemagic, never in Git).

## 8. Licence work (before the first Mac release)
- Add a GPLv3 §7 additional permission to the repo for App Store distribution, only for code we own (wording modelled on Signal's,
  reviewed by a lawyer). Mention it in `windows/docs/LICENSING.md` (move to a root `LICENSING.md`).
- Contributions from people outside the company need a CLA (or a DCO plus agreement to the App Store permission). Otherwise their code
  cannot ship on the App Store.
- Track every Mac dependency and its licence in the licensing doc. Each one must be GPLv3-compatible **and** carry no App Store
  conflict (permissive licences: BSD/MIT/Apache-2.0).

## 9. Repository layout
```
mac/
  project.yml          XcodeGen spec (IVRTOPDialer.xcodeproj and Support/ are generated, not in Git)
  App/                 SwiftUI app: AppModel, Views, Engine/SipEngine.swift (ABI bindings), Infrastructure (Keychain, accounts, log)
    Resources/         Localizable.xcstrings, InfoPlist.xcstrings (generated by windows/scripts/generate-resw.py)
  Packages/
    IVRTOPCore/        Domain types, SetupLink, ActivationParser, PhoneNumberNormalizer, LogRedactor, CallStateMachine,
                       RegistrationPolicy (Fail2Ban), SipUri. Platform-independent (iOS later). Split further when it grows.
  native/              ivrtop_sip_baresip.c (implements ivrtop_sip.h), system roots
  spike/               engine test CLI + mock PBX
  scripts/             build-engine.sh, test-engine.sh, build-app.sh
```
UI text: `windows/scripts/generate-resw.py` has a macOS section (`mac(...)`, reusing the Windows entries) and also writes the
`.xcstrings` files. Never hardcode strings.

## 10. Phases
| Phase | Content | Exit criteria |
|---|---|---|
| 0 | Licence decision (§3, §8), Apple identifiers | Owner decision recorded |
| 1 | Engine spike (§3) | All spike items pass against the real PBX, or fall back to PJSIP commercial |
| 2 | Core in Swift + tests (SetupLink with shared vectors, normalizer, state machine, redactor) | Unit tests pass in CI |
| 3 | MVP app: one account, register, dial/answer/hang up, keypad, history, menu bar, notifications, deep links | Manual test against the PBX |
| 4 | Parity: multi-account, transfer, conference, BLF, contacts/vCard, DND, recordings, CRM screen-pop/webhooks, hotkey | Feature list in `windows/docs/PRODUCT_SPECIFICATION.md` checked off |
| 5 | Store: entitlements review, privacy, screenshots, review account, `apple-app-site-association` on the site (owner approval), TestFlight | Approved by App Review |

## 11. Owner decisions needed
1. Engine: baresip (free, needs the spike and more engineering) **or** PJSIP commercial licence (paid, reuses `ivrtop_sip.c`).
2. Approve adding the App Store additional permission to the licence, and a CLA for outside contributors.
3. Bundle ID `top.ivr.dialer` (shared with iOS).
4. Approval later to upload `apple-app-site-association` and `web/dialer/mac/` to the live site.
5. A review test extension on the PBX.
