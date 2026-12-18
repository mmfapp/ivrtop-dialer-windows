# TODO – IVRTOP Dialer

Legend: 🔴 blocks release · 🟠 important · 🟢 improvement

## Build (first build done 2026-11-26 — x64 OK, 111/111 tests)
- ✅ The VC++ runtime ships app-local in the installer (release.ps1).
- 🟠 Install the beta installer on a clean machine (no Visual Studio) and check it starts.
- 🟠 ARM64: install "MSVC ARM64 build tools" and build `build-pjsip.ps1 -Arch ARM64`.
- 🟠 Visually check the compact window after the letters fix.
- 🟠 Check beta.3 by hand: one notification on an incoming call, tray left-click opens the window, new icon + logo.
- ✅ `build.ps1`: `dotnet` builds `IVRTOP.Dialer.Managed.slnf` (without the .vcxproj; MSB4278 fixed, 2026-12-09).
- ✅ Analyzer warnings cleaned up: 232 → 0 (fixes + documented rules in `windows/.editorconfig`, 2026-12-18).

## Microsoft Store (product reserved 2026-11-29 as "MSIX or PWA app")
- ✅ Store identity in `windows/installer/store-identity.json`; `windows/scripts/store-package.ps1 -Version 1.0.0` builds the unsigned Store MSIX
  (built 2026-11-29: `artifacts/store/IVRTOP-Dialer-Store-1.0.0-x64.msix`, contents checked).
- 🔴 Confirm by hand that the mic indicator (taskbar / Settings → Privacy → Microphone) stays off while idle, turns on in a call,
  and that switching headset mid-call still works (mic fix of 2026-11-29, built, not yet checked).
- 🔴 Upload `IVRTOP-Dialer-Store-1.0.0-x64.msix` in Partner Center → Packages. Optional before: run the Windows App Certification Kit on it.
- 🟠 ARM64 Store package (needs the ARM64 toolchain, see Build).
- 🔴 Upload `web1/dialer/privacy/index.html` to `https://ivr.top/dialer/privacy` (owner action: live site). Support email is cs@ivr.top.
- 🟢 After the Store release: upload `web1/.well-known/windows-app-web-link` (now holds the Store PFN `mmfApps.2865553CD0DDE_add6z9g3pthbw`).
- 🔴 Create a restricted test extension on the PBX for Microsoft certification and fill it into `windows/docs/STORE_LISTING.md` (owner action: PBX).
- 🟠 Screenshots (≥ 1366×768) from the real app; review the listing features against what was actually tested.
- 🔴 Upload `windows/artifacts/store/IVRTOP-Dialer-Store-1.0.1-x64.msix` (built 2026-12-06, includes the Store install referrer) in Partner Center.
- 🔴 Store install referrer: the unit tests (`StoreInstallCodeTests`) run in windows-ci (part of 143/143); still to test end to end
  with a real Store install from a link with `&cid=` (new code → confirmation card; used/expired code → 404 → nothing; offline → retried next launch).
- 🔴 Privacy policy (`web1/dialer/privacy/index.html`, he + en) and Store listing: mention that a fresh Store install sends the
  one-time install code to `ivr.top` once (no other data). Owner to approve the wording.
- 🟠 Setup page: add `&cid=<code>` to the Store link it sends to (owner / server side; not part of this repo's app code).

## Blockers before distribution
- ✅ PJSIP license: resolved 2026-11-29. The app is open source under GPL-3.0-or-later (LICENSE, LICENSING.md); no Teluu license needed.
- 🔴 Publish the source repository publicly before the first Store release, and tag each release (GPL: source of every shipped version).
  Before pushing: `git status --ignored` and confirm no `.pfx/.key/.pem/.crt`, `certs/` or password files are tracked (checked 2026-11-29: all ignored).
- 🔴 Code-signing certificate: Azure Artifact Signing identity validation submitted 2026-11-27 (account `ahavat-israel`, In Progress).
  When Completed: create a Public Trust certificate profile, fill `CertificateProfileName` + verify `Endpoint` in
  `windows/installer/trusted-signing.json`, grant the CI identity the signer role, copy the profile's Subject into the MSIX Publisher.
  If rejected: OV certificate from a CA (see CODE_SIGNING.md). A self-signed **test** certificate
  exists in `certs/` (Subject `CN=Ahavat Israel, O=Ahavat Israel, L=Zefat, C=IL`, matching the manifest); see CODE_SIGNING.md.
  When the real certificate arrives, copy its Subject into `Package.appxmanifest` + `IVRTOP-Dialer.appinstaller.template`.
  Note (2026-11-27): self-signed certificates (`MyAppCertificate`, `www.ivr.top`, root `certificate.crt`) do **not** remove SmartScreen.
  Only the real certificate plus download reputation will. After the next sign/rebuild, regenerate `windows/artifacts/SHA256SUMS.txt` (stale now).
- 🔴 Generate the ECDSA key (`windows/scripts/generate-signing-key.js`) for signing the update feed and put the public key into `SignatureVerifier.TrustedKeys`.
- 🔴 Set `AuthenticodeVerifier.ExpectedPublisherCn` to the real certificate CN.
- 🔴 Upload `web/` to `ivr.top/dialer/windows` (HTTPS, access_log off on /dialer/windows) + `windows-app-web-link` with the real packageFamilyName + installers in /downloads.
- 🔴 Real tests against Asterisk 22 (see TESTING.md): registration, two-way audio, DTMF, transfer, BLF, MWI, forking.

## Important
- 🟠 IVRTOP PBX provider (`IPbxIntegrationProvider`) only if a server is added in the future: voicemail list and playback, CDR sync, BLF extension list, DND/blocking on the server.
- ✅ Weekly DND schedule editor on Windows (Settings > Do not disturb: day, from, to, remove; add up to 50; overnight hint), as on the
  Mac (2026-12-18). Built and unit tests 143/143 locally; to check by hand in the app (layout in Hebrew/RTL, the TimePickers).
- ✅ Hotkey editor UI (Settings > Keyboard shortcuts: record, on/off, restore defaults; settings.json is cleaned on load).
  🟠 To check by hand: recording a combination, Alt combinations, a combination another app holds (e.g. one taken by
  a screen recorder), and the layout in Hebrew.
- ✅ Contact photos (Windows): pick in the contact editor, automatic centred square crop (256 px PNG), shown in
  contacts, favorites, the call panel and Recent calls. 🟠 To check by hand (a portrait phone photo with EXIF
  rotation, a large file, the history layout). 🟢 A manual crop frame.
  ✅ Mac app: the same (contact editor, contacts list, Recent calls, call screen; ImageIO; shared rules in
  `contracts/test-vectors/contact-photo.json`). 🟠 To try on a real Mac.
- 🟠 Outlook / Microsoft 365 contacts through Microsoft Graph (OAuth device code, read-only).
- ✅ Caller ID selection from the allowed list (`AllowedCallerIds`) via a P-Preferred-Identity header (Windows app;
  both engines send it, engine test [23]).
  🟠 To check against Asterisk with `trust_id_inbound=yes` (the callee sees the chosen number) and without it (ignored).
  ✅ Mac app: the same choice (Edit account: caller IDs; dialer: "Caller ID shown"), shared cases in
  `contracts/test-vectors/caller-id.json`. 🟠 To try on a real Mac.
  🟢 A setup-link parameter for the allowed numbers, if the owner wants one (contracts first).
- 🟠 Measure performance (memory/CPU at idle, startup time) and document them in TESTING.md.
- 🟠 UI Automation tests (WinAppDriver/FlaUI) and 72-hour stability tests.

## Improvements
- 🟢 WebRTC AEC3 (`PJMEDIA_HAS_WEBRTC_AEC3=1`) after verifying the build on ARM64.
- 🟢 Evaluate a WASAPI backend for PJMEDIA (lower latency).
- 🟢 Optional vendor SDKs (Jabra/Poly) behind `HidHeadsetService`.
- ✅ App lock (Windows Hello): Settings > Privacy & security. 🟠 To check by hand: switching it on (Hello prompt over
  the window), the lock after 5 minutes away, unlocking with PIN / face / fingerprint, a call during the lock
  (main window: the call panel stays; compact window: no lock during a call).
- 🟢 Voicemail transcription (requires a server).

## macOS (plan: `docs/MACOS_PLAN.md`)
- ✅ Engine: owner chose baresip/libre (2026-12-06). Spike engine builds on Windows; loopback call with Opus + SRTP + hold works.
- 🟠 Owner: approve the App Store licence permission + CLA, Bundle ID.
- 🔴 Owner: a restricted test extension, to test REGISTER (incl. one wrong-password run for the Fail2Ban stop), calls, transfer, BLF against the PBX.
- ✅ Spike: DTMF RFC 4733 works (loopback); end codes match pjsua (200 / 603 / 487, CANCEL Reason kept).
- ✅ Spike: BLF (presence/PIDF, like Windows) and audio device list/rescan/selection work against the mock PBX; Fail2Ban stop verified (mock 401).
- ✅ Spike: EC on the Mac: webrtc_aec (owner's choice over VPIO), passed in Codemagic run 30.
- ✅ Mac: call recording (engine "ivrrec" filter, call screen button, Show in Finder; Codemagic run 32, engine test [20]).
  Still to try in the app on a Mac. Later: choose the folder (security-scoped bookmark), as Windows' Documents folder.
- ✅ Mac: in-band DTMF ("ivrdtmf" filter, account DTMF mode; Codemagic run 33, engine test [21]).
- ✅ Mac: conference ("ivrconf" filter, "Merge" in the second-call bar; Codemagic run 34, engine test [22]).
  On loudspeakers the other party can leak back through the room (each call's AEC knows only its own far end).
- ✅ Codemagic run 1 (2026-12-07): the engine builds on the Mac, universal arm64 + x86_64. It stopped on a false symbol-check failure (fixed).
- ✅ Codemagic run 2: symbol check passed; engine tests on the Mac 22/23 (the DTMF failure was test timing, fixed and checked on Windows).
- ✅ Codemagic run 3 (2026-12-07): engine tests 23/23 on the Mac.
- ✅ Codemagic workflow `macos`, first run (2026-12-07, commit 5a1a0cd): every step finished, including Core tests (`swift test`,
  IVRTOPCore + shared vectors) and the app build; artifact `IVRTOPDialer-unsigned.zip` (5.62 MB). The Swift code compiled on the first try.
- 🟠 Mac app: never launched yet. First check: open the unsigned build on a Mac (menu bar icon, window in Hebrew/RTL, setup link
  pasted with fake details → confirmation card, no REGISTER until confirmed).
- 🟠 Mac app: manual test on a Mac (setup link → confirm → REGISTER → call) once a PBX test extension exists.
- ✅ Mac app, Codemagic run 2 of `macos` (commit 36a6499): app icon, Windows ringtones (`ToneSynth` + tests), incoming / missed
  call notifications compiled and the app built (6.15 MB). Not launched on a Mac yet.
- ✅ Mac app, Codemagic run 6 of `macos` (commit b2444a1): transport auto-detection when a setup link has no transport
  (port of SipAutoDetector: SRV via dns_sd, TLS / TCP / UDP OPTIONS probes, at most 2 test REGISTERs, stop on 401/403/407,
  a rejected password is not saved). `AutoDetect` rules in IVRTOPCore with tests; `SipAccount.registrar` for SRV targets.
  To verify on a Mac against the PBX: SRV for sip.ivr.top, TLS certificate check, the REGISTER count (Fail2Ban).
- ✅ Mac app, Codemagic run 5 of `macos` (commit 9d5c3b9): Recent calls (history.json, filter, search, call back on the call's
  account, copy, delete, clear in Settings, missed count on the tab and the Dock) and post-dial DTMF ("100,,5": 2 s per ",",
  as on Windows). `CallHistory` / `PostDial` in IVRTOPCore with tests. Compiled, tests passed (run 4 had one test fixed).
- ✅ Mac app, Codemagic run 3 of `macos` (commit 0596c1d): the Settings window Microphone / speaker / ringer device (CoreAudio, by
  UID; the engine gets the name), ringtone + volume + test, keypad tones, open at login (SMAppService), default app for
  tel:/callto:/sip:/sips:. `AppSettings` (IVRTOPCore) with lenient decoding + tests. Compiled, tests passed.
- 🟠 Mac app, to verify on a real Mac: baresip's coreaudio device names match the CoreAudio names (else the default device is
  used, with a log line); `NSWorkspace.setDefaultApplication` from the sandbox; the ringer on a second device.
- ✅ Mac app, Codemagic run 7 of `macos` (commit 38e320f): in-app Do Not Disturb (switch with 1 h / 3 h / until off, silence or
  reject, repeat caller, weekly schedule) and number blocking (exact / prefix / allow rules, allow-list only, anonymous), a port
  of IncomingCallPolicy. Shared vectors `incoming-policy.json` (35 cases) pass on Windows; Swift side runs in `swift test`.
- ✅ Mac engine, Codemagic run 8 of `macos` (commit 2fcc1f0): P-Asserted-Identity / Remote-Party-ID, Alert-Info and the PBX call id
  from the INVITE (baresip `ua_add_xhdr_filter`), with engine test [6] against `mock_pbx.py --invite`. Passed on the local
  Windows engine build. To check against Asterisk: the PAI format the PBX sends for internal and external callers.
- ✅ Mac app, Codemagic run 9 of `macos` (commit 8cb77ff): local contacts (contacts.json): Contacts page, editor, favourites,
  caller-ID names in calls and Recent calls, "Create contact" from Recent calls, DND "allow calls from favourites".
- ✅ Mac app, Codemagic run 11 of `macos` (commit 97f3b8c): contacts import / export (vCard, CSV) and history CSV export, a port
  of Windows `ContactInterchange`; shared vectors `interchange.json` pass on Windows. New sandbox entitlement
  `files.user-selected.read-write` (open / save panels only).
- ✅ Mac app, Codemagic run 12 of `macos` (commit a948364): T9 in the dialer (contact and recent-call suggestions while typing,
  letters on the keys), a port of Windows `T9` / `DialerViewModel`; shared vectors `t9.json` pass on Windows.
- ✅ Mac app, Codemagic run 13 of `macos` (commit 79d9597): blind transfer (REFER) from a call; engine test [7] against the
  mock PBX (accepted / refused) passed on the Mac. Next: attended transfer (needs a second call).
- ✅ Mac app, Codemagic run 14 of `macos` (commit e812050): BLF Extensions page (monitored extensions, their state, call
  button) and monitored extensions as quick targets in the transfer panel. To check against Asterisk: hints for the extensions.
- ✅ Mac, Codemagic run 15 of `macos` (commit d45c9da): voicemail (MWI) count per account and a notification, and Fail2Ban
  for SUBSCRIBE (libre patch `mac/patches/re-sipsub-auth.patch`, one failed attempt after a password change on the PBX, no
  un-SUBSCRIBE at quit / account removal). Engine tests [8] [9] [10] passed on the Mac.
- ✅ Mac engine, Codemagic run 23 (commit 0cbfb82): unsolicited MWI NOTIFYs (no SUBSCRIBE) are taken for the account's
  Contact (libre patch `re-sipevent-unsolicited.patch`, engine test [14] passed on the Mac). Check how the PBX sends MWI.
- ✅ Mac app, Codemagic run 16 of `macos` (commit 5ac277c): account editor (name, phone number, voicemail number, dial
  format) and "Call voicemail". Connection details still come only from setup links.
- ✅ Mac, Codemagic run 19 of `macos` (commit a2c0a61): call redirect (302) in the engine, DND "Send to voicemail" /
  "Forward elsewhere" and "Send to voicemail" on a ringing call; engine test [11] passed on the Mac.
  To check against Asterisk: the PBX follows the 302 (`Dial` without the `i` option; the endpoint's `redirect_method`).
- ✅ Mac app, Codemagic run 20 of `macos` (commit 5861235): call waiting (hold and answer / end and answer / decline),
  switching between two calls, at most two calls. Engine tests 58/58 on the Mac, [12] (three engines) included.
- ✅ Mac app, Codemagic run 21 of `macos` (commit d91025c): attended transfer ("Consult first", "Complete transfer",
  cancel); engine test [13] passed on the Mac (64/64). To check against Asterisk.
- ✅ Both: the voicemail number is filled from the NOTIFY's `Message-Account` when empty (C ABI 5; shared vectors;
  windows-ci 48313951246, Codemagic run 37: engine 116/116, Core 106/106). To check against Asterisk: `voicemail_extension`.
- ✅ Mac engine, Codemagic run 23 (commit 0cbfb82): a manual REGISTER on a registered account no longer sends an
  un-REGISTER first (libre patch `re-sipreg-keep-binding.patch`): 1 rejected attempt after a password change, not 2.
  Engine tests [10] (new check) and [15] passed on the Mac (72/72).
- ✅ Mac, Codemagic run 24 of `macos` (commit 23f6594): DTMF by SIP INFO (per-account choice in the account editor,
  RFC 4733 by default); engine test [16] passed on the Mac (77/77), Core tests 95/95. To check against Asterisk: `dtmf_mode=info` on the endpoint.
- ✅ Windows: BLF / MWI after the password changes on the PBX: no SUBSCRIBE while rejected, and both subscribe again once
  after the next successful REGISTER (bug fixed 2026-12-18: they never came back; engine test [24], both engines).
- ✅ Mac, Codemagic run 25 of `macos` (commit d1ff3c4): a received REFER (the PBX transfers us, e.g. Asterisk `Transfer()`)
  is shown as "Transfer to X was requested" with Transfer / Stay; nothing is dialed before the user chooses (ABI 4,
  `baresip-refer-ask.patch`). Engine test [17] passed on the Mac (88/88), Core tests 96/96.
- ✅ CI: windows-ci passes again, x64 and ARM64 (2026-12-09, run 48300362477: 142/142 tests; solution filter,
  `vc-toolset.ps1`, the v143 ARM64 tools installed on the runner since its v145 ARM64 compiler crashed in pjsua_lib). To check against Asterisk: `Transfer()` and ARI redirect to a Mac endpoint.
- ✅ Windows engine run against the Mac engine test suite (mock PBX, local, 2026-12-10): 88/88 after fixing the stale-nonce
  retries (`PJSIP_MAX_STALE_COUNT 1`), subscription Fail2Ban (stop all on a rejection, wait for REGISTER, 750 ms gap),
  unsolicited MWI filtering, hold waiting for DTMF, INFO Duration 250, native log lines reaching the app, `sip_port`.
- 🟠 Windows: check the native log in the app's log file (now delivered; level 4 includes SIP messages, redacted), and
  the Fail2Ban subscription stop against Asterisk (password changed on the PBX while BLF + MWI are subscribed).
- ✅ Engine tests in windows-ci (x64): `build-engine-test.ps1` + `test-engine.sh`, audio checks included through the test
  sound device (`windows/tests/engine-test/ivr_test_audio.c`; local 116/116 on 127.0.0.1).
- 🟠 Windows app: check by hand the microphone meter (now dBov scale, as on the Mac), mute during a recording (no
  microphone in the file) and the echo test button during a call (does nothing).
- 🟠 Windows: a received REFER waits for the user (Transfer / Stay banner), as on the Mac. Checked locally against the
  mock PBX (test [17] cases on the Windows engine); windows-ci 48482991744 passed; to check against Asterisk `Transfer()` and in the app.
- 🟠 Mac app: caller names from macOS Contacts (Settings, off by default; read-only, in memory). Built and Core-tested in
  Codemagic run 26 (commit 75c4693); still to check on a Mac: the access prompt, a denied access (Settings shows how to allow it), names in calls and Recent.
- 🟠 Mac app: macOS Focus / Time Sensitive incoming-call notifications are blocked until the App Store provisioning profile
  exists: the Communication Notifications / Time Sensitive entitlements need it (an ad-hoc build with them does not launch).
- 🟠 Mac app: echo test and microphone level in Settings > Audio (engine `ivr_audio_echo_test` /
  `ivr_audio_capture_level`, engine test [18]). Passed in Codemagic run 27 (commit 25c2a42; engine 94/94, Core 98/98);
  still to check on a Mac with a real microphone and speakers.
- 🟠 Mac app: "Also ring on the headset" (Settings > Audio, off by default; RingPlan + two players). Passed in Codemagic
  run 28 (commit 5d920a6; Core 100/100); still to check on a Mac with a headset and speakers.
- 🟠 Mac app: echo cancellation (WebRTC AEC3, Settings > Audio, on by default; engine test [19]). Passed locally on
  Windows (about 61 dB of a simulated echo removed) and in Codemagic run 30 (commit edbe230; engine 98/98, about
  64 dB removed; Core 101/101); still to hear on a Mac with speakers.
- ✅ Mac app: Settings > About with the BSD and Apache-2.0 notices (THIRD-PARTY-NOTICES.txt assembled by
  build-engine.sh from the sources' licence files; Codemagic run 31, commit 43ced91). Still to look at on a Mac.
- 🟢 Mac app next: macOS Focus (the ringtone still plays under Focus), Time Sensitive notifications (both need the
  entitlement in the App Store profile).
- ✅ Engine: a hold waits for queued RFC 4733 / in-band digits (commit b6f6bb4; engine test [1] holds at once after
  the digits; Codemagic run 35, 115/115). Swift compiler warnings fixed in the same run.
- ✅ `/dialer/mac` in `contracts/deep-links.md`, accepted by both parsers; shared vectors in `contracts/test-vectors/`.
- 🟠 `web1/dialer/mac/index.html` written (uses the Windows page's setup.js; checked with a DOM stub: lists the accounts,
  forwards the same parameters, clears the address bar). Owner approved the upload (2026-12-09); not uploaded yet (no server access from the dev session): upload it to ivr.top/dialer/mac (with the
  nginx no-log block in web1/README.md); add the App Store link when the app is published. Later: the AASA file.
