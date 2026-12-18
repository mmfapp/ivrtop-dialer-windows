# Project status – IVRTOP Dialer for Windows

**Updated:** 2026-12-06 · **Version:** 1.0.0-beta.3 · **Stage:** **builds and runs** on Windows x64. Not yet tested against a real PBX

## Summary
- The first build ran on 2026-11-26 on a Windows 11 x64 machine (VS Build Tools 2022 v143, .NET SDK 10).
- **PJSIP 2.15.1 + Opus 1.5.2 built**, as did `ivrtop_sip.dll` (Debug and Release) and the whole solution: **0 errors**.
- **111/111 unit tests passed** (`dotnet test`).
- **The app launches:** the SIP engine comes up ("SIP engine started: pjsip 2.15.1"), and the main window and setup screen render correctly in Hebrew/RTL.
  A setup link sent to a second instance is redirected to the running one (single instance), and the confirmation card shows both accounts.
- **Not yet tested:** a real REGISTER to the PBX, calls and audio. The test used fake details and never confirmed, to avoid a Fail2Ban block on the live PBX `sip.ivr.top`.

## 2026-12-18 – Mac app: contact photos (as Windows)
- Contact editor: "Choose photo…" / "Remove photo". ImageIO reads only the header first (20 MB, 100 megapixels and the
  8:1 strip limit are checked before decoding), then decodes straight to the scaled size with the EXIF rotation applied,
  cuts the centred square and writes a 256 x 256 PNG without metadata, with a random name, under
  Application Support/IVRTOP Dialer/photos (inside the sandbox container). The original is not copied.
- A contact keeps only the file name (`photo` in contacts.json). A name that is not 32 lowercase hex digits + `.png` is
  dropped when the file is read or a contact is saved, so the file cannot make the app read or delete anything else;
  imported contacts never carry one.
- Shown in Contacts, Recent calls (photo or initials with the call direction as a badge) and on the call screen.
  Clean-up as Windows: a replaced photo is deleted on save, photos picked in a cancelled editor are deleted, and
  deleting a contact deletes its photo.
- Shared cases `contracts/test-vectors/contact-photo.json` (limits, scaling, the square, stored names), run by both
  test suites; Windows got `ContactPhotoRules.IsStoredFileName` for them. 4 Mac strings (Mac 318, reused from Windows).
  Windows unit tests 205/205 locally. Swift: Codemagic.

## 2026-12-18 – Engine: BLF and voicemail subscribe again after a rejected password is fixed
- Bug (Windows engine): after the PBX rejected the credentials (401/403/407 to a REGISTER or SUBSCRIBE) the
  subscriptions were stopped as designed, but they never came back after the user fixed the password and registered
  again: the extensions stayed on their last state and the voicemail count was not updated until the app restarted.
  Cause: the stop used `pjsip_evsub_terminate(sub, PJ_FALSE)`, which skips pjsua's state callback, so pjsua kept its
  pointers to the destroyed subscriptions and thought they were still running.
- Fix: terminate with `PJ_TRUE` (pjsua clears its pointers; its resubscribe timer is still cancelled, nothing is sent)
  and report the extensions UNKNOWN while stopped. No ABI change.
- New engine test [24] (mock PBX `--auth-ok-after`): no request while rejected, then exactly one MWI and one BLF
  SUBSCRIBE after the successful REGISTER, states and counts arrive again. Windows engine locally 129/129 (a first run
  had 128: [22] "carol hears bob" at -24.9 dBFS against a -24 limit, a level margin unrelated to this change;
  the rerun measured -19.6);
  windows-ci 50268037802 (commit 2a8378e): 204/204, engine 129/129. The Mac engine already handled this (it drops and
  re-creates its subscriptions): Codemagic run 43, engine 129/129, all steps passed. To check against Asterisk.

## 2026-12-18 – Windows: analyzer warnings 232 → 0
- Fixed in code: culture-invariant formatting and ordinal string comparisons (CA1305/CA1310, including the phone
  number normalizer, setup link parser, CSV/vCard and the database layer), the `Guid.TryParse` and `StrError`
  results are checked (CA1806), explicit `CancellationToken`/`TaskScheduler` in the Local API (CA2016), P/Invoke
  class `NativeMethods` made internal (CA1401; visible to `IVRTOP.Dialer.Sip` only), parameter names that clashed
  with keywords renamed (CA1716), static members and concrete return types where it is free (CA1822/CA1859/CA1826).
- Turned off with the reason written in `windows/.editorconfig`: CA1848/CA1873 (LoggerMessage source generator;
  logging is not on a hot path and every line goes through `LogRedactor`), CA1725 (interface parameter names),
  CA1001 (view models disposed by the container), CA1822 in XAML code-behind, CA1707 in tests (xUnit sentence names).
- No behaviour change. App build 0 warnings, 0 errors; unit tests 204/204 locally.
  windows-ci 50259639781 (commit 7d9974b): x64 + ARM64, 204/204, engine 121/121, no CA warnings.

## 2026-12-18 – Windows: app lock with Windows Hello
- Settings > Privacy & security > "Lock with Windows Hello" (off by default). Switching it on or off first asks
  Windows Hello (on: to be sure the user can unlock; off: so someone at an unlocked app cannot remove it). A failed
  check puts the switch back.
- When on, the pages of the main window and the compact window are covered by a lock screen at app start and
  after 5 minutes without any app window in the foreground (`AppLockPolicy`, unit tested). "Unlock" shows the
  Windows Hello prompt for that window (`UserConsentVerifierInterop.RequestVerificationForWindowAsync`).
- Calls are not blocked: incoming calls ring and are answered from the popup or the notification; in the main
  window the live call panel stays usable; the compact window does not lock during a call (it has no other call
  controls).
- If Windows Hello is no longer available (PIN removed, policy), "Unlock" opens the app and a tray message says the
  lock is not active: a dialer that cannot be opened is worse than one protected by the Windows sign-in alone.
- 9 new strings (Windows 506). Unit tests 204/204 locally (5 new in `AppLockPolicyTests`); app build 0 errors.
  windows-ci 50256430222 (commit 23c028d): x64 + ARM64, 204/204, engine 121/121. Not yet tried by hand.

## 2026-12-18 – Windows: contact photos
- Contact editor: "Choose photo…" (JPG, PNG, BMP, GIF, HEIC, WebP) and "Remove photo". The picture is decoded with
  the EXIF rotation applied, scaled so its shorter side is 256 px, cut to the centred square and saved as a new PNG
  under `%LOCALAPPDATA%\IVRTOP\Dialer\photos` with a random name (no metadata kept, the original is not copied).
- Shown in Contacts, Favorites, the active call panel and Recent calls (36 px picture with the call outcome badge;
  the photo comes from the call's contact).
- Safety (`ContactPhotoRules`): files over 20 MB, over 100 megapixels or thinner than 8:1 are refused before the
  pixels are decoded; only files directly in the photos folder with the generated name are shown or deleted, so a
  path in the database cannot make the app read or delete any other file.
- Clean-up: a replaced photo is deleted when the contact is saved; a photo picked in an editor that is cancelled is
  deleted; deleting the contact deletes its photo.
- 4 new strings (Windows 498). Unit tests 199/199 locally (15 new in `ContactPhotoRulesTests`); app build 0 errors.
  windows-ci 50252882902 (commit 812ab30): x64 + ARM64, 199/199, engine 121/121. Not yet tried by hand.

## 2026-12-18 – Mac app: outgoing caller ID choice, shared test cases
- The Mac app gets the same choice as Windows: Edit account > "Caller IDs to choose from"; the dialer shows
  "Caller ID shown" (PBX default or a number) for the account the Call button uses (the first connected one).
  Saved on the account, no engine change (no REGISTER). A setup link that updates the account keeps the choice.
- Calls send `P-Preferred-Identity` through the engine's `headers` (the baresip engine supports it since the step
  below). `CallerIdRules` in IVRTOPCore mirrors the Windows one; both run the new shared cases
  `contracts/test-vectors/caller-id.json` (normalize, list parsing, header value).
- 6 new Mac strings (314). Windows unit tests 184/184 locally (shared vectors included).
- Commit 29cc51b: windows-ci 50251200913 x64 + ARM64, 184/184, engine 121/121; Codemagic run 42: Swift tests
  111/111 (shared caller-id vectors and 4 new editor tests included), engine tests and app build passed.

## 2026-12-18 – Outgoing caller ID choice (P-Preferred-Identity), both engines
- Accounts > edit: "Caller IDs to choose from" (comma separated, up to 20 numbers, validated). When the account has
  some, the dialer shows "Caller ID shown" with "PBX default" and the numbers; the choice is saved on the account
  without a new REGISTER (`SetOutgoingCallerIdAsync`, `UpdatedAt` unchanged, as for the learned voicemail number).
- Every call from that account (dialer, history, contacts, Local API) carries `P-Preferred-Identity:
  <sip:NUMBER@domain>` while the number is still in the list (`CallerIdRules.PreferredIdentity`). The PBX decides:
  Asterisk honours it only with `trust_id_inbound=yes` on the endpoint, and may refuse a number it does not own.
- Native: both engines accept that header next to `X-` headers with strict checks (`header_allowed`, see
  NATIVE_INTEROP). The Mac engine sent no custom headers before; now it does, through baresip's account headers set
  only for the one INVITE. No ABI change (same signature), ABI version stays 5.
- Engine test [23] (mock PBX): the chosen caller ID and an X- header reach the PBX, a second identity, other headers
  and malformed values are dropped, nothing leaks into later calls. Windows engine locally **121/121**;
  windows-ci 50246662682 (commit c5e44ef) x64 + ARM64, 183/183, engine **121/121**; Codemagic run 41 (Mac engine,
  baresip) **121/121**, app build passed.
- Unit tests 183/183 (20 new in `CallerIdRulesTests`); app build 0 errors. Not yet tried against Asterisk or by hand.

## 2026-12-18 – Windows: keyboard shortcut editor
- Before: the six global hotkeys could only be changed in settings.json; Settings showed a fixed text.
- Settings > Keyboard shortcuts now lists each action (open the dialer, dial the copied number, answer, hang up,
  mute, Do not disturb) with its combination and an on/off switch. Clicking the combination records a new one
  (Esc cancels); "Restore defaults" brings back the original set. Every change is saved and registered at once.
- While recording, the app releases its own hotkeys (`ISystemTrayService.SuspendHotkeys`), otherwise Windows would
  deliver a combination the app already holds as WM_HOTKEY instead of a key press; they come back when the
  recording ends, including when the page is left.
- `RegisterHotkeys` now returns the actions another application already holds; the row shows "used by another
  application". A combination used by another action of the app is refused with its name.
- `Core/Input/HotkeyRules`: a hotkey needs Ctrl or Alt and a letter, digit, F1-F24, keypad digit or navigation key;
  formatting ("Ctrl+Shift+D"); `Sanitize` cleans the list read from settings.json (unknown actions, repeats,
  invalid or clashing combinations, missing actions). Defaults now live in one place (`HotkeyBinding.Defaults`).
- 15 new strings (he + en, Windows 488). Unit tests: 163/163 locally (20 new in `HotkeyRulesTests`).
  App build: 0 errors. windows-ci 50242767434 (commit cb6c578): x64 and ARM64 passed, 163/163, engine tests 116/116.
  Not yet tried by hand in the running app.

## 2026-12-18 – Windows: weekly Do not disturb schedule editor (as on the Mac)
- Before: the weekly schedule could only be switched on; its time ranges existed only in settings.json.
- Settings > Do not disturb: under "Weekly schedule" a list of ranges (day, from, to as 24-hour TimePickers shown LTR, a
  remove button with a Narrator name), "Add a time range" (Sunday 22:00-07:00, at most 50, as on the Mac) and the hint that
  an end time earlier than the start runs into the next day (`IncomingCallPolicy.IsInSchedule`, shared vectors with the Mac).
  Every change is saved at once (`DndWindowItem`, `SettingsViewModel.SaveDndWindows`).
- Strings: 15 Windows strings (473); the Mac's schedule strings now come from them (same text, still 308).
- Checked locally: the app builds (Debug x64, no new warnings), unit tests 143/143. Not yet looked at in the running app.
- windows-ci 50232844164 (commit 8eab237): build and 143/143 passed, the engine tests failed 112/116 ([4] BLF). Not the
  change: Python took about 4 s to start the mock PBX on the runner, the script waited a fixed 1 s, the first REGISTER was
  lost and [4] unsubscribed before the PBX's states came. Fix: `test-engine.sh` waits for the mock's first line
  (`mock_ready`, up to 10 s) instead of `sleep 1`; `mock_pbx.py` goes on after Windows' ConnectionResetError (an ICMP
  port unreachable from an engine that had quit; it ended the mock in that run). Local 116/116.
- After the fix (commit 3640aa3): windows-ci 50235801196 x64 and ARM64 passed, 143/143, engine tests **116/116**;
  Codemagic run 40 (Mac) **116/116**.

## 2026-12-10 – Windows engine: audio tests [18]-[22] too (test sound device); meter, mute and recording fixes
- `windows/tests/engine-test/ivr_test_audio.c` (engine test program only, never in `ivrtop_sip.dll`): a pjmedia audio
  device with the Mac test build's behaviour: a sine tone (`IVR_TEST_TONE`) instead of the microphone, playback into
  `ivr_test_rx.wav` (trailing silence left out, as baresip's player closes with the call), `IVR_TEST_ECHO` a simulated
  room (playback back into the microphone 60 ms later, both at half level), `IVR_TEST_CODECS` one codec only. Used when
  `IVR_TEST_AUDIO=1` in `IVR_TEST_NULL_AUDIO` builds; else the null sound device as before.
- First run: 104/116. Real Windows bugs found and fixed in `ivrtop_sip.c`:
  - **Microphone meter never went past half:** pjsua's level is a complemented u-law byte (0..127). `ivr_audio_capture_level`
    now gives the Mac's scale (RMS dBov, -60..0 -> 0..255): the test tone reads 190 (the Mac test expects over 150).
  - **Mute did not keep the microphone out of a recording** (the recorder took the microphone directly). Now the
    recording is what is sent: no microphone while muted.
  - **In-band DTMF digits we send were missing from the recording.** The tone generator now feeds the recorder too.
  - **The echo test started during a call** (it connected the microphone to the speaker mix). Refused with PJ_EBUSY, as
    on the Mac; the Settings button then does nothing (logged) instead of throwing.
- Test script, engine-neutral where both are right: recording rate 48 kHz (baresip) or 16 kHz (pjsua's conference rate),
  pjsua's error codes (PJ_ETOOMANY / PJ_EINVAL), carol's G.711 leg from the call stats when the WAV runs at 16 kHz; carol
  answers once the call has arrived (`I 1`, the 8 s wait was too short on Windows).
- Echo cancellation measured on Windows (pjsua's WebRTC AEC, not AEC3): the simulated echo goes from -18 to -109 dBFS
  at the far end, alice's voice stays (-18.3 -> -18.6).
- Result (local, Windows engine, 127.0.0.1, test sound device): **116/116**. windows-ci now runs the audio checks too.
- CI (commit bbd5a7d): windows-ci 48501449737 x64 and ARM64 passed, engine tests on the runner **116/116** (echo -18.2 ->
  -100.7 dBFS); Codemagic run 39 (Mac engine) **116/116**, the script changes break nothing there.

## 2026-12-10 – Windows engine against the Mac engine tests: Fail2Ban, MWI, DTMF and logging fixes
- The engine test suite (`mac/scripts/test-engine.sh`, mock PBX) was run locally against the Windows engine: the spike
  built with `ivrtop_sip.c` and pjproject 2.15.1 (`IVR_TEST_NULL_AUDIO`, silent). First run: 79 passed, 37 failed
  (the 5 audio tests need the Mac's test-audio files). Real Windows bugs found and fixed in `ivrtop_sip.c` / `config_site.h`:
  - **Fail2Ban, wrong password: 4 REGISTERs (and 4 SUBSCRIBEs), not 2.** PJSIP took the second 401's new nonce as
    "stale" and retried up to 3 times. `PJSIP_MAX_STALE_COUNT 1` (safe: no header caching, every request answers a fresh
    challenge). Needs the pjproject rebuild (config_site change, new CI cache key).
  - **Fail2Ban, subscriptions:** a BLF SUBSCRIBE went out on an account that had failed to register; after a password
    change on the PBX each subscription failed on its own (9 rejected SUBSCRIBEs). Now as on the Mac: BLF subscriptions
    wait for a successful REGISTER; a rejection (REGISTER, BLF or MWI SUBSCRIBE: 401/403/407) stops all of that account's
    subscriptions at once, locally, without un-SUBSCRIBE, until its next successful REGISTER; new SUBSCRIBEs go out
    750 ms apart so their refreshes stay apart (the first rejected refresh stops the others before they are sent).
  - **Unsolicited MWI** was taken for any user (pjsua's default account) and with MWI off. A module before pjsua's answers
    481 unless the Request-URI user is a registered account's Contact user with MWI on and subscriptions not stopped.
  - **A hold right after DTMF digits cut them off.** As on the Mac, the hold waits (at most 3 s) until the RFC 4733
    digits (time estimated from what was queued) and in-band tones are out; a resume before that cancels it.
  - SIP INFO DTMF `Duration` 250 ms (was 160), as the Mac sends.
  - **No native log line ever reached the app:** pjsua passes lines to the log callback only up to `console_level`,
    which the wrapper set to 0. Now `console_level = level` (lines are redacted by `LogRedactor` as before).
  - `ivr_init_config.sip_port` was ignored (random port); now used, with a random-port fallback if it is taken.
- Test script: checks where both engines are right but differ are engine-neutral now (`603 Decline`/`Declined`,
  `?Require=replaces&Replaces=`, the REFER refused with 603 directly, pjsua's CONNECTING on answer, no `;transport=udp`
  in the target URI); `IVR_NO_TEST_AUDIO=1` skips [18]-[22]. The spike sets `log_level` 3 and Opus first (both ignored
  by the baresip engine).
- Result after the fixes (local, Windows engine, silent): **88/88 passed**, [18]-[22] skipped. Not yet against Asterisk.
- CI: windows-ci run 48490487062 (commit 4c109f4, pjproject rebuilt for the new config_site): x64 and ARM64 passed.
  Codemagic run 38 (same commit, Mac engine): 116/116, the script changes break nothing there.
- windows-ci now runs the suite on the Windows engine (x64): `windows/scripts/build-engine-test.ps1` builds
  `windows/build/engine-test/win_spike.exe` (null sound device, `/WX`), then Git Bash runs `test-engine.sh` with
  `TEST_IP=127.0.0.1 PYTHON=python IVR_NO_TEST_AUDIO=1`; logs as the `engine-test-logs` artifact. The workflow also runs
  on changes to `mac/spike/**` and `test-engine.sh`. Checked locally on 127.0.0.1: 88/88. First CI run:
  windows-ci 48493205249 (commit f98e2b3): x64 and ARM64 passed, engine tests on the runner **88/88** (about 6.5 min).

## 2026-12-10 – Windows: a received transfer (REFER) waits for the user, as on the Mac
- Before: pjsua followed a REFER from the PBX by itself and dialed the target at once (against "no silent actions").
- Native (`ivrtop_sip.c`, ABI 4 functions, no ABI change): pjsua calls the app's `on_call_tsx_state` before its own REFER
  handling, which runs only while the transaction is still TRYING. The wrapper answers there: 202 + NOTIFY 100 and the app
  is told (`ivr_set_transfer_request_handler`), or 603 for a target that is not a usable sip:/sips: URI (user:password, a
  `;transport=` other than the account's: never a TLS downgrade), 491 while one request is waiting. `ivr_call_answer_transfer`:
  accept = hold the call, call the target with Referred-By, its progress goes to the transferor as NOTIFY sipfrag through
  pjsua's own `xfer_sub`; decline = NOTIFY 603. A request still waiting when the call ends gets NOTIFY 487; one the
  transferor withdraws is reported with an empty target.
- App: `TransferRequestEvent`, `ICallManager.AnswerTransferRequestAsync`, a banner on the call ("Transfer of this call to
  X was requested", Transfer / Stay on this call). 3 Windows strings (458; the Mac's 3 now come from them, still 308).
- Checked locally: `cl /Zs /W4` clean; Windows tests 143/143; and the spike (`mac/spike/ivr_spike.c`) built with
  `ivrtop_sip.c` and pjproject 2.15.1 (`IVR_TEST_NULL_AUDIO`: null sound device) against the mock PBX, as engine test [17]:
  follow (held, target dialed, sipfrag 100 then 200, the PBX ends the first call), decline (sipfrag 603, the call goes on,
  DTMF after it), busy target (486, sipfrag 486, first call stays held and resumes), `;transport=tcp` on a UDP account
  (603, not shown, nothing dialed). Not yet against Asterisk (`Transfer()`) or in the app by hand.
- GitHub windows-ci run 48482991744 (commit f8087cf): x64 and ARM64 built (the XAML included), 143/143 tests.

## 2026-12-09 – Voicemail number from the PBX's Message-Account (both platforms, C ABI 5)
- C ABI 5: `on_mwi` gets the NOTIFY body's `Message-Account` value (trimmed, at most 255 bytes, "" if none), in the
  PJSIP wrapper (Windows) and the baresip wrapper (Mac). `IVR_ABI_VERSION` and `NativeMethods.ExpectedAbiVersion` = 5.
- Rule (`MessageAccount.VoicemailNumber` in C# Core, `MessageAccount.voicemailNumber` in IVRTOPCore): the dialable user
  part of a sip:/sips: URI (optional leading +, digits, * and #, 1-32 characters), never the account's own user (Asterisk
  sends the subscriber's own URI when the endpoint has no `voicemail_extension`). Shared vectors
  `contracts/test-vectors/message-account.json` (22 cases), run by both test suites.
- Apps: an account without a voicemail number takes it from the first MWI NOTIFY that carries one; a number the user
  typed is never replaced. Saved only: on Windows a new `ISipAccountManager.FillVoicemailNumberAsync` keeps `UpdatedAt`
  (part of the registration fingerprint), so it never causes a new REGISTER; on the Mac the account store is saved.
- Checked locally: the spike reports `account=sip:*97@…` from the mock PBX's NOTIFYs (engine test [8] has the new check),
  `ivrtop_sip.c` passes `cl /Zs /W4`, Windows tests 143/143. Not yet against Asterisk (`voicemail_extension`).
- CI: GitHub windows-ci run 48313951246 (x64 + ARM64, 143/143). Codemagic run 36 stopped on engine test [12] (call
  waiting): on a slow machine bob's INVITE came after alice's fixed 3.5 s wait, so the answer failed (EINVAL), not an
  engine fault. The spike got `I <n>` (wait for the n-th incoming call) and test [12] answers each call once it has
  arrived (commit 2e9ff15). Codemagic run 37: engine tests 116/116 ([8] reports `account=sip:*97@…`, [12] passes),
  Core 106/106 (shared vectors `message-account.json`), app build with no `warning:` lines.

## 2026-12-09 – macOS: a hold waits for queued DTMF; no Swift warnings (Codemagic run 35)
- Engine: a hold right after keypad digits used to cut the RFC 4733 / in-band digits still queued. The hold now waits
  for them (polls every 20 ms, at most 3 s); a resume while it waits cancels it; the timers stop when the call ends.
  Engine test [1] now holds at once after "159#" and still checks that all four digits arrive (commit b6f6bb4).
- App: the Swift compiler warnings in the earlier logs are fixed (`[weak self]` in the outer closures of the call and
  echo-test paths, `import Combine` for the microphone level timer; commit 350dc31).
- Codemagic run 35 (commit f56cf8c): engine tests 115/115, Core 105/105, app build with no `warning:` lines in its log.

## 2026-12-09 – windows-ci passes again (x64 and ARM64)
- The last 40+ windows-ci runs had failed. Two causes: `build.ps1` ran `dotnet build` on the whole solution, which
  reached `ivrtop_sip.vcxproj` (MSB4278: the dotnet CLI cannot build C++ projects), and `build-pjsip.ps1` forced
  `PlatformToolset=v143`, which the runner (Visual Studio 2026) has for x64 only (MSB8020 on ARM64).
- Fixed: `IVRTOP.Dialer.Managed.slnf` (the C# projects; MSBuild builds the DLL first), `scripts/vc-toolset.ps1`
  (v143 when installed for the architecture, else the newest toolset; both native builds use it), the vulnerable-package
  check runs per csproj.
- GitHub run 48298812681 (commit 752f658): **x64 built and 142/142 tests passed**. ARM64: with v145 the compiler
  crashed (0xC0000005) in pjsua_lib, twice. The workflow now installs the v143 ARM64 tools matching the runner's v143 x64
  component (`Microsoft.VisualStudio.Component.VC.14.44.17.14.ARM64`).
- GitHub run 48300362477: **both jobs passed**: x64 built, 142/142 tests; ARM64 built (PJSIP + ivrtop_sip.dll +
  solution; tests run on x64 only). No vulnerable NuGet packages.

## 2026-12-09 – macOS: conference (passed in Codemagic run 34)
- Engine: `ivr_call_conference(ids, count, join)` (no ABI change) through a new "ivrconf" audio filter: each call in a
  group gets the other calls' far-end audio added to what it sends, and each call's far end is passed on to the others
  (resampled when the codecs' rates differ, e.g. Opus 48 kHz with G.711 8 kHz). Joining needs at least two distinct calls
  (EINVAL); joining groups merges them; a call leaves its group when it ends or with join = 0.
- App: "Merge" in the second-call bar (as Windows), the call screen shows the conference; hold and mute apply to all
  conference members; auto-hold skips them. 4 new strings (Mac 308, Windows still 455).
- Engine test [22] (spike `J` / `j`): alice calls bob (Opus 48 kHz, 440 Hz) and carol (G.711 8 kHz, 600 Hz). Before the
  merge they do not hear each other; merged, bob hears carol at −12.9 dBFS and carol hears bob at −13.3 (48 → 8 kHz),
  both still hear alice; when bob hangs up, carol's call goes on without him. Locally on Windows and in Codemagic run 34
  (commit 23f7928): engine tests 115/115, Core 105/105, app build passed. Not yet tried against Asterisk.
- Known limit: on loudspeakers, each call's echo canceller knows only its own far end, so the other party can leak back
  through the room. A headset avoids it.

## 2026-12-09 – macOS: in-band DTMF (passed in Codemagic run 33)
- Engine: `IVR_DTMF_INBAND` in `ivr_call_send_dtmf` through a new "ivrdtmf" audio filter, after the echo canceller
  (it would cancel the tones) and before the recorder. As pjmedia's tone generator on Windows: each digit is its two
  DTMF tones (each −12 dBFS) for 120 ms, then 80 ms of nothing, added to what the microphone sends, also while muted.
  A 64-digit queue per call (more: ENOSPC), emptied when the call closes; digits other than 0-9 * # A-D: EINVAL.
- App: "Tones in the audio (in-band)" in the account's DTMF mode (`DtmfMode.inBand` = "InBand", stored as Windows
  stores it); the keypad and post-dial digits use it. Core test `testInBandDtmfLikeWindows`. 1 new string (Mac 304,
  Windows still 455).
- Engine test [21] (spike `D <digits>`, `wav_tones.py --dtmf`, a DTMF decoder): alice (a 300 Hz "voice") sends
  "15" + "9#" (queued while the first plays), then "*0D7" while muted. Locally on Windows and in Codemagic run 33
  (commit 3f59438): bob's received audio decodes as "159#*0D7", alice's recording too, no RFC 4733 event at bob,
  65 digits and "x" refused. Engine tests 108/108, Core 105/105, app build passed. Not yet tried against Asterisk.

## 2026-12-09 – macOS: call recording (passed in Codemagic run 32)
- Engine: `ivr_call_record_start` / `ivr_call_record_stop` (they existed and returned NOTSUP: no ABI change) through a
  new "ivrrec" audio filter, registered after the echo canceller. Like pjsua's recorder on Windows: one WAV, 16-bit PCM,
  the codec's rate, mono, both sides mixed. The microphone is taken as the far end hears it (after echo cancellation;
  silence while muted; Windows records the microphone even when muted), the far end as decoded; the microphone's frames
  set the pace and the far end waits in a small buffer (silence if none came). The WAV header gets its sizes on stop or
  when the call closes. A second start returns EALREADY; no call returns EINVAL. A mid-call change of codec rate stops
  writing (the file stays valid). If the microphone stops sending frames (e.g. during a hold), the file does not grow
  for that time.
- App: Record / Stop recording on the call screen (next to Mute and Hold) and a red "Recording" line under the timer.
  Files go to "IVRTOP Recordings" in the app's Documents (inside the sandbox container), named like Windows
  (`RecordingName`: date_in|out_number.wav, ASCII letters and digits of the number only, never overwritten); Settings >
  General > Privacy has "Show in Finder". Core tests `RecordingTests` (3). 7 new strings (Mac 303, Windows still 455).
- Engine test [20] (spike `W <wav>` / `Z`, `wav_tones.py --info`): bob 440 Hz, alice's microphone 1000 Hz. Locally on
  Windows and in Codemagic run 32 (commit e1f342f): stopped by the user 4.00 s, complete header, far end −12.1 and
  microphone −12.0 dBFS; muted: far end −12.1, microphone −116.3; ended by the hang-up: complete; refused without a call
  and when already recording. Engine tests 104/104, Core 104/104, app build passed. Not yet tried in the app on a Mac.

## 2026-12-09 – macOS: Settings > About and the third-party licence notices (passed in Codemagic run 31)
- `build-engine.sh` writes `mac/build/dist/THIRD-PARTY-NOTICES.txt` verbatim from the licence files of the exact
  sources it builds: libre and baresip (BSD-3), Opus (BSD-3 + patent licences), webrtc-audio-processing (BSD-3 + the
  WebRTC patent grant; kept with the cached library in `mac/build/deps`), OpenSSL (its copyright lines + Apache-2.0),
  Abseil (Apache-2.0, same text), then the app's GPL-3.0 text; `mac/notices/header.txt` opens it (GPL statement, source
  link, list, brand assets not licensed). The script fails if a notice is missing. project.yml bundles the file;
  `build-app.sh` fails if the app's copy differs from the engine's.
- App: Settings > About tab (as Windows' Settings > About): app name, version and build, "free software,
  GPL-3.0-or-later", source code link, ivr.top, and "Third-party licenses" (a read-only, selectable, left-to-right text
  view in a sheet). 9 new strings (Mac 296, Windows still 455).
- Checked locally: the notices section of the script run on Windows with the real licence files (1078 lines).
  Codemagic run 31 (commit 43ced91): notices written (1078 lines), engine tests 98/98, Core 101/101, app build passed
  with the notices check. Not yet looked at on a Mac.

## 2026-12-09 – macOS: echo cancellation (WebRTC AEC3) (passed in Codemagic run 30)
- Owner's choice: WebRTC's echo canceller (not Apple's VoiceProcessingIO, which baresip uses only on iOS and which
  could not be tested without a Mac). baresip's `webrtc_aec` audio filter with webrtc-audio-processing 1.3
  (PulseAudio's packaging, BSD-3; abseil Apache-2.0 built in), pinned by SHA-256 and built static per arch with Meson by
  `build-engine.sh` (cached in `mac/build/deps`). The module also turns on WebRTC's adaptive digital gain.
- Engine: `IVR_AUDIO_EC` in `ivr_init_config.audio_flags` and `ivr_audio_set_processing` (applies to calls that start
  after it); a build without the library refuses EC. Opus is now mono inside (`opus_stereo no`; the SDP still says
  `opus/48000/2` as RFC 7587 requires): the canceller handles one channel. New `baresip-webrtc-aec.patch`: a filter that
  refuses a stream (ENOTSUP) is skipped instead of stopping the call's audio; the module's gcc-only flags are kept off
  MSVC/Apple.
- App: Settings > Audio > "Echo cancellation", on by default (as Windows), passed at engine start and applied from the
  next call. Core test `testEchoCancellationDefaultsOnAndDecodes`. 2 new strings (Mac 287, Windows still 455).
- Engine test [19] (spike `P`, `IVR_TEST_ECHO`, `IVR_TEST_TONE`, `mac/scripts/wav_tones.py`): bob sends 440 Hz, which
  comes back into alice's microphone 60 ms later at half level (a simulated room), alice's own voice is 1000 Hz; bob's
  recording is measured. Locally on Windows (MSVC build of the library and the module, with a local-only workaround for
  `struct log` vs `<cmath>`): echo −18.1 dBFS without EC, −79.3 dBFS with EC (about 61 dB removed); alice's voice
  −18.0 → −12.4 dBFS (kept; the gain control raised it). Not heard yet on a Mac with real speakers and microphone.
- Codemagic run 29 (commit 8109d54) stopped in "Build engine" on a false check: baresip prints `MODULES_DETECTED` to
  stderr, which the configure log did not capture (fixed in edbe230). Run 30 (commit edbe230) passed: the library and
  the module built universal with clang, the symbol checks found `webrtc_aec` and the canceller; engine tests 98/98 on
  the Mac with [19] echo −18.1 → −82.1 dBFS (about 64 dB removed), alice's voice −18.1 → −12.4 dBFS; Core 101/101;
  app build passed.
- Licences: LICENSING.md lists the Mac engine's libraries; their notices are in Settings > About (Codemagic run 31).

## 2026-12-09 – macOS: "Also ring on the headset" (passed in Codemagic run 28)
- Codemagic run 28 of `macos` (commit 5d920a6) passed every step: Core tests 100/100 (the two new ones included),
  engine tests 94/94, app build. Not heard yet on a real Mac with a headset and speakers.
- New setting in Settings > Audio (ringing section), off by default, as Windows' `RingOnBothDevices`: an incoming call
  rings on the ringer device and also on the device chosen for calls, at 60% of the ringer volume (Windows uses the same
  factor). Only when a call device is chosen, connected, and not the device that rings anyway (directly or as the
  system default); a ringer that is unplugged falls back to the system default. Call waiting still plays only its short
  tone on the call device.
- `RingPlan` (Core) decides the devices; `Ringer` starts both players together (`play(atTime:)`) and stops both.
- Core tests: `testRingPlan`, `testRingOnBothDevicesDecodes`. 2 new strings (Mac 285, Windows still 455). No engine change.

## 2026-12-09 – macOS: echo test and microphone level (passed in Codemagic run 27)
- Codemagic run 27 of `macos` (commit 25c2a42) passed every step: engine tests 94/94 (the 6 checks of [18] included),
  Core tests 98/98, app build. Not tried yet with a real microphone and speakers on a Mac (CI uses the test tone).
- Engine (`ivrtop_sip_baresip.c`): `ivr_audio_capture_level` and `ivr_audio_echo_test` are no longer stubs (no ABI change).
  The level (0..255, as pjsua's on Windows) comes from the microphone frames: in a call through an audio filter that only
  reads them ("ivrlevel"), during the echo test from the test's own source; 0 when no frame came for 500 ms, so the
  microphone is never opened just to measure it. The echo test opens the call devices' source and player with a small
  buffer between them (40 ms before playing, at most 300 ms behind); refused while a call exists (EBUSY), ended when
  a call starts and at shutdown.
- App: Settings > Audio shows the microphone level (sampled 10 times a second while the tab is open) and an echo test
  button: 10 seconds, can be stopped, disabled during a call, stopped when the window closes. It asks for the
  microphone like a call; refused, Settings explains where to allow it, with a button to the Privacy & Security pane.
  6 new strings through `generate-resw.py` (Mac 283, Windows still 455).
- Engine test [18] (spike commands `e` and `L`): the test tone's level while the test runs and 0 before and after, the
  source played back (WAV), level during a call, echo test refused during a call. Passed locally on Windows (spike build).
  Not tried yet with a real microphone and speakers on a Mac.

## 2026-12-09 – macOS: caller names from macOS Contacts (passed in Codemagic run 26)
- Codemagic run 26 of `macos` (commit 75c4693) passed every step: Core tests 98/98 (the two new ones included), engine
  tests 88/88, app build with the Contacts entitlement. The access prompt and the names were not seen on a real Mac yet.
- New setting "Names from macOS Contacts" (General), off by default. Turning it on asks macOS for access (the system
  prompt, `NSContactsUsageDescription`); refused, it goes back off and Settings explains where to allow it, with a button
  to the Privacy & Security pane. Sandbox entitlement `com.apple.security.personal-information.addressbook`.
- `MacContacts.swift` reads given name, family name, organization and phone numbers on a background queue (at most
  20,000 contacts), again on `CNContactStoreDidChange`. Each one goes through `ContactBook.fromSystem` (the checks of an
  imported contact; kept only with a usable number). Kept in memory for caller ID only: never written to contacts.json,
  history, logs or anywhere else, and nothing is sent. Turning the setting off forgets them.
- Order of names: a saved contact (which alone counts as a DND favourite), then macOS Contacts, then the caller's own
  display name. Used for incoming and outgoing calls, a received transfer's target, Recent calls and Extensions.
  "Add to contacts" still shows for numbers not saved in the dialer.
- Core tests: `testFromSystemContacts`, `testMacContactsSettingDecodes`. Strings through `generate-resw.py` (Mac 277,
  Windows still 455). Windows has no system-contacts lookup; nothing changes there.
- Not done: Focus / Time Sensitive notifications. They need the Communication Notifications / Time Sensitive
  entitlements, which only an App Store provisioning profile allows (an ad-hoc build with them does not launch).

## 2026-12-08 – macOS: received transfer (REFER) asks the user (passed in Codemagic run 25)
- Codemagic run 25 of `macos` (commit d1ff3c4) passed every step: the baresip patch applied, engine tests 88/88 on the
  Mac ([17] included), Core tests 96/96, app build (36 exported ivr_* functions).
- Windows: `ivrtop_sip.c` with the ABI 4 stubs checked locally with `cl /Zs` (no errors). The GitHub windows-ci run
  cannot check it: it has not passed in its last 40 runs; now it stops at the PJSIP build because the runner has
  Visual Studio 2026 without the v143 toolset (MSB8020). Unrelated to this change; to fix in the workflow.
- Owner decision: when the PBX or the other side sends a REFER during a call, the Mac asks the user ("Transfer of this call
  to X was requested" with Transfer / Stay on this call). Nothing is dialed before the user acts (rule 4).
- **C ABI 4** (`IVR_ABI_VERSION` and `NativeMethods.ExpectedAbiVersion` bumped): `ivr_set_transfer_request_handler` (the
  REFER's target, or "" when the request was withdrawn) and `ivr_call_answer_transfer(call, accept, &new_call)`. On Windows
  both are stubs (`PJ_ENOTSUP`); pjsua there still follows a received REFER by itself (TODO).
- New baresip patch `mac/patches/baresip-refer-ask.patch` (applied by `build-engine.sh` like the libre ones): a received
  REFER no longer puts the call in the TRANSFER state before anyone chose (DTMF and hold keep working);
  `call_ivr_set_transferring()` marks it only when the engine follows the REFER; the call destructor clears its transfer
  partner's pointer (a failed connect freed the new call without clearing it).
- Engine: the Refer-To must be a sip:/sips: URI without a password or characters that could end a header; a
  `transport=` other than the account's is refused (never weaker than TLS), and the account's transport is added when
  there is none. A refused target gets NOTIFY 603 at once and the app is not asked. Accept: the call is held, a new call
  inherits the REFER's subscription (progress to the PBX as NOTIFY sipfrag, as baresip's menu module), the PBX ends the
  first call when the target answers; if the new call fails the first call stays on hold. Decline: NOTIFY 603, the call
  goes on. A 2xx to the hold re-INVITE no longer reports the call as "connecting" again.
- App: `TransferRequestBar` in the call screen; declined at once when another call is in progress or the call is not
  talking / held by us; the new call is shown in front and the first call is recorded as transferred when the target
  answers (hung up after 5 s if the PBX did not end it). Starting one's own transfer declines a pending request. Target
  label: `SipUri.transferTargetLabel` (user part, decoded, no invisible or control characters, at most 64), Core test
  added. Strings through `generate-resw.py` (Mac 273, Windows still 455).
- Spike commands `y` / `n`; `mock_pbx.py --send-refer TARGET` (REFER after the answer, logs the engine's sipfrags, BYE
  after a 2xx, user 486 is busy, re-INVITEs answered with SDP). Engine test [17]: follow (held, target dialed with
  ;transport=udp, sipfrag 100 then 200, first call ended, no transfer status reported), decline (sipfrag 603, nothing
  dialed, DTMF still works), busy target (486 to the PBX, first call resumed), a `transport=tcp` target on a UDP account
  refused without asking. Passed on Windows (11/11, [13] still passes) and on the Mac (run 25).
- To check against Asterisk: `Transfer()` / ARI redirect toward a Mac endpoint.

## 2026-12-08 – macOS: DTMF by SIP INFO (passed in Codemagic run 24)
- Codemagic run 24 of `macos` (commit 23f6594) passed every step: engine tests 77/77 on the Mac ([16] included),
  Core tests 95/95 (the two new DTMF tests included), app build.
- Some PBXs (Asterisk endpoints with `dtmf_mode=info`) do not detect RFC 4733 key presses. The Mac engine now sends
  `ivr_call_send_dtmf(..., IVR_DTMF_SIP_INFO)` as one INFO per digit (`application/dtmf-relay`, `Signal=` /
  `Duration=250`, baresip's own format): it sets the account's baresip DTMF mode for that send only and puts it back,
  under the loop lock. Digits are checked first (0-9 * # A-D, else `EINVAL` and nothing is sent). In-band is still
  `IVR_E_NOTSUP`. No C ABI change.
- Mac app: a DTMF choice per account in the account editor (RFC 4733, the default, or SIP INFO; Windows' `DtmfMode`
  names). Keypad and post-dial digits use the call's account. Kept when a setup link updates the account; accounts saved
  before it, and Windows-only values (InBand, Auto), read as RFC 4733. Strings through `generate-resw.py` (Mac 270,
  Windows still 455). Core tests added (`AccountEditTests`).
- Spike command `i <digits>`; `mock_pbx.py` logs each INFO. Engine test [16]: INFO for 1, 5, # in order with the
  dtmf-relay body, a bad digit refused with nothing sent, and two engines: the peer received '7' by INFO and '8' by
  RFC 4733 right after. Passed on Windows and on the Mac (run 24).
- To check against Asterisk: `dtmf_mode=info` on the endpoint.

## 2026-12-08 – macOS engine: manual re-REGISTER without un-REGISTER (Fail2Ban) (passed in Codemagic run 23)
- Codemagic run 23 of `macos` (commit 0cbfb82; run 22 was cancelled while queued, this run covers both steps) passed
  every step: the three libre patches applied, engine tests 72/72 on the Mac ([10] new check, [14], [15]), app build.
- Found with engine test [10] on Windows: a manual REGISTER on a registered account (the app's Connect / Reconnect)
  made baresip replace its registration client, and the old client sent an un-REGISTER first. After a password change
  on the PBX that was 2 rejected attempts with credentials per click (un-REGISTER + REGISTER).
- New libre patch `mac/patches/re-sipreg-keep-binding.patch`: a flag `sipreg_ivr_keep_binding`; while it is set the
  sipreg destructor sends no un-REGISTER. The engine sets it only around `ua_register` on a registered account. The new
  REGISTER has the same Contact, so it replaces the binding on the PBX. Disconnect still sends un-REGISTER.
- Measured on Windows against the mock: before, `late: {'REGISTER': 2, 'REGISTER with auth': 2}`; after,
  `{'REGISTER': 1, 'REGISTER with auth': 1}`. Engine test [10] got a check for it (it fails on the old build), and test
  [15]: re-REGISTER with the right password (registered twice, 3 REGISTERs in all) and disconnect (expires 0). Passed
  on Windows; not yet run on the Mac.

## 2026-12-08 – macOS: unsolicited MWI (passed in Codemagic run 23)
- Asterisk with `mailboxes` on the endpoint sends MWI as a NOTIFY outside any dialog, without a SUBSCRIBE. libre answered
  it 481 (or 400 without Subscription-State), so the Mac never showed those counts.
- New libre patch `mac/patches/re-sipevent-unsolicited.patch`: a hook in the sipevent NOTIFY handler, called only for a
  NOTIFY without a To tag, before the Subscription-State check. Applies to a clean v4.13.0 with the other patch.
- Mac engine: `unsolicited_notify_handler` takes a `message-summary` NOTIFY only when its Request-URI user is the contact
  user of a registered account, that account has MWI on and its subscriptions are not stopped (Fail2Ban); the body goes
  through the same parser as solicited MWI (`mwi_deliver`). Anything else goes back to libre. No request is sent; a
  forged NOTIFY can at most change the count shown. No C ABI change.
- `mock_pbx.py --unsolicited-mwi`; engine test [14]: NOTIFY to the Contact answered 200 and reported (3 new / 4 old), a
  NOTIFY to another user and one to an account without MWI not taken. **Run on Windows** with the local build: passed.
- To check against Asterisk: which way the PBX sends MWI for our endpoints (unsolicited or by subscription).

## 2026-12-08 – macOS: attended transfer (passed in Codemagic run 21)
- Codemagic run 21 of `macos` (commit d91025c, started and read through the API; it waited ~24 min for a machine)
  passed every step: Swift core tests 93/93, engine tests 64/64 on the Mac ([13] included), app build.
- Codemagic run 20 of `macos` (commit 5861235) passed every step: the call waiting step below compiled, its tests passed
  and engine tests 58/58 passed on the Mac, [12] included. From this run on the builds are started and read through the
  Codemagic API (the owner's token in a user environment variable, never in the repo or a log).
- Mac engine: no change. `ivr_call_transfer_replaces` (baresip `call_replace_transfer`) was untested until now: Refer-To is
  `<target?Replaces=call-id%3Bto-tag%3D..%3Bfrom-tag%3D..>`, to-tag = the other side's tag, from-tag = ours (RFC 3891).
- `mock_pbx.py`: answers an INVITE from the engine with 200 OK (PCMU), no longer answers ACK, and on a REFER with Replaces
  checks the dialog against the calls it answered, then (with `--refer 200`) ends the replaced call with BYE, as Asterisk.
  The spike got `T <id>` (attended transfer of the selected call, replacing call `id`).
- Engine test [13]: the mock's call is answered and held, a consultation call to 200 is made, then REFER with Replaces.
  Checks: consultation answered, Refer-To with Replaces, Replaces matches the consultation dialog, transfer reported 200,
  both calls ended. **Run on Windows** with the local engine build: all 6 passed; [7] and [11] re-run with the changed
  mock: unchanged.
- Mac app (as Windows StartConsultationAsync / CompleteAttendedTransferAsync): "Consult first" in the transfer panel holds
  the call and dials the target on the same account; a bar offers "Complete transfer" (once the consultation call is
  answered) and Cancel (ends the consultation call; the original stays on hold). The original call is recorded as
  transferred. If the PBX has not ended the consultation call 5 s after a successful transfer, the app ends it.
- Not compiled yet (no Swift toolchain on the Windows dev box). To check against Asterisk: REFER with Replaces between
  two calls on the PBX (attended transfer in `res_pjsip_refer`).

## 2026-12-08 – macOS: call waiting, hold and switch between two calls (passed in Codemagic run 20)
- Codemagic run 19 of `macos` (commit a2c0a61) passed every step: the redirect step below compiled, its tests passed and
  engine tests [1]-[11] passed on the Mac.
- Mac engine: no change. baresip already allows several calls (`call_max_calls` 4) and a held call sends no audio
  (`stream_send` drops packets while `hold` is set). The spike got `k <id>` (select a call) and `o 1` / `o 0`, and its
  stats line names the call.
- Engine test [12] with three engines: bob calls alice, carol calls during the call; alice holds bob, answers carol,
  hangs up, resumes bob. Checks: the second call rang, bob saw hold then resume, carol answered and got audio, both calls
  ended with 200. **Run on Windows** with the local engine build: all 7 checks passed. Not yet run on the Mac.
- IVRTOPCore: `CallFocus` (the call in front and the second one, at most two; tests `CallFocusTests`);
  `AppSettings.callWaiting` (on by default, as Windows).
- Mac app: a call during a call rings with the short call-waiting tone in the call's own output device (the ringtone on
  the ringer device when no call is in progress), with a window bar and the menu bar: Hold and answer / End and answer /
  Decline. Two answered calls: "Switch to this call" holds the front one and resumes the other. Answering or resuming a
  call holds any other talking call first, so only one call has the microphone. When the front call ends, the other comes
  to the front and stays on hold until the user resumes it. A third call, or a second one with call waiting off, gets
  486 Busy. Notification Answer / Decline act on the call they belong to. Setting: Settings > Audio > Call waiting.
- Not compiled yet (no Swift toolchain on the Windows dev box).

## 2026-12-08 – macOS: call redirect (302), DND voicemail / forward (passed in Codemagic run 19)
- Codemagic run 16 of `macos` (commit 5ac277c) passed every step: the account editor step below compiled and its tests
  passed.
- Mac engine: `ivr_call_redirect` (it returned "not supported") sends 302 Moved Temporarily with `Contact: <target>` for
  an incoming call that was not answered, as pjsua does on Windows. The target must be a `sip:` / `sips:` URI without
  `< > " CR LF space tab`, so it cannot end the header or add another one. An answered or outgoing call is refused.
  No C ABI change (the function was already in `ivrtop_sip.h`).
- Engine test [11] against `mock_pbx.py --invite` (the mock now logs the Contact of a 3xx): an unsafe URI is refused with
  nothing sent, then 302 with `Contact: <sip:*97@…>`, exactly one final response, and the call reported closed with 302.
  **Run on Windows** with the local engine build: passed. Codemagic run 17 (commit 8512c2a): 50/51 on the Mac; the one
  failure was the test itself ("exactly one final response" also counted the provisional 180), fixed to count 2xx-6xx.
- Mac app: DND has the Windows actions "Send to voicemail" (the account's voicemail number) and "Forward elsewhere" (a
  number typed in Settings, checked with `PhoneNumberNormalizer`: no post-dial part, at most 64 characters). The call is
  not shown and goes to Recent calls as declined (302). Without a target, or if the engine refuses, it rings silently;
  during another call it gets 486 Busy, as without DND. Settings files with voicemail / forward are no longer turned
  into "silence". A ringing call has "Send to voicemail" (window and menu bar) when its account has a voicemail number.
- Tests: `IncomingPolicyTests` (actions kept on decode, a forward target with CR LF dropped, the policy needs a target,
  forward target validation).
- Not compiled yet (no Swift toolchain on the Windows dev box). To check against Asterisk: that the PBX follows the 302
  (`Dial` follows it unless the `i` option is set; the endpoint's `redirect_method` decides how the target is dialled).

## 2026-12-08 – macOS: account editor and "Call voicemail" (passed in Codemagic run 16)
- Codemagic run 15 of `macos` (commit d45c9da) passed every step: the MWI step below compiled, its tests passed and
  engine tests [8] [9] [10] passed on the Mac.
- IVRTOPCore: `SipAccount.voicemailNumber` (optional: older accounts.json files decode); `AccountEdit`, the editable
  fields of Windows' AccountEditorViewModel (display name, phone number, voicemail number, dial format). Typed numbers
  are checked with `PhoneNumberNormalizer` and stored normalized; an empty name becomes user@domain (as Windows); control
  characters are removed and the name is cut at 64. `AccountEdit.keepingLocalFields`: a setup link that updates an
  account keeps the voicemail number, the dial format and the user's name (unless the link has a name). Tests:
  `AccountEditTests`.
- Mac app: a pencil button per account opens the editor (server and user read-only: connection details come from setup
  links). With a voicemail number, "Call voicemail" under the account dials it on that account (a user click). The SIP
  display name follows on the next connection; saving does not re-register.
- New strings: dial format names (Windows shows the enum names) and two validation messages; the rest reuse Windows.
- Not compiled yet (no Swift toolchain on the Windows dev box).

## 2026-12-08 – macOS: voicemail (MWI) and SUBSCRIBE Fail2Ban (passed in Codemagic run 15)
- Codemagic run 14 of `macos` (commit e812050) passed every step: the BLF step below compiled and its tests passed.
- Found while adding MWI: libre asks for the password once per subscription, and retries a refresh whose credentials
  are rejected every minute, 7 times. After a password change on the PBX, 10 BLF extensions would have made about 70
  failed attempts (a sure Fail2Ban ban). Also, quitting or removing the account sent an un-SUBSCRIBE per subscription,
  each with the old password.
- libre patch `mac/patches/re-sipsub-auth.patch` (applied by `build-engine.sh`, once): a SUBSCRIBE whose credentials are
  rejected (401/407 after authenticating, or 403) ends at once, with no retry and no un-SUBSCRIBE;
  `sipsub_ivr_forget()` lets the wrapper release a subscription without an un-SUBSCRIBE.
- Wrapper (`ivrtop_sip_baresip.c`, C ABI unchanged): a rejected REGISTER or SUBSCRIBE stops all of the account's
  subscriptions silently until it registers again; new SUBSCRIBEs go out at least 750 ms apart (checked at send time), so
  refreshes stay apart and the first rejected one stops the rest; at quit and on account removal subscriptions are
  dropped without un-SUBSCRIBE (the PBX ends them); an `mqueue` wakes the engine loop when an API call starts a timer.
- MWI: one `message-summary` SUBSCRIBE per account after it registers (the account's own URI with its transport, never
  weaker than the REGISTER); `Voice-Message: new/old` (or `Messages-Waiting: yes` = 1) goes to `on_mwi`, as in the PJSIP
  wrapper. 404/405/489 = no mailbox: not asked again in this session. Unsolicited MWI NOTIFYs are not handled yet (TODO).
- `mock_pbx.py`: MWI NOTIFYs, `--sub-expires`, `--auth-fail-after`; NOTIFYs only for a new subscription. Engine tests
  [8] MWI counts, [9] password changed while subscribed (MWI + 2 BLF: exactly one challenged SUBSCRIBE, then nothing),
  [10] re-REGISTER rejected while subscribed (no SUBSCRIBE after it). **Run on Windows** with the local engine build:
  [4] [5] [8] [9] [10] behaved as described. Not yet run on the Mac.
- IVRTOPCore `VoicemailStatus` (notify only when new messages go up, as Windows); `VoicemailTests`.
- Mac app: new messages per account under its status ("2 new messages") and a notification "New voicemail" (one per
  account, replaced). There is no voicemail number on the Mac yet (no account editor), so no "Call voicemail" button.
- BLF in the app now changes only the difference when the list changes (before, every extension was re-subscribed).
- Not compiled yet (no Swift toolchain on the Windows dev box).

## 2026-12-08 – macOS: BLF Extensions page (passed in Codemagic run 14)
- Codemagic run 13 of `macos` (commit 79d9597) passed every step: the blind transfer step below compiled, its tests passed
  and engine test [7] (transfer accepted / refused against the mock PBX) passed on the Mac.
- The native layer already had BLF (`ivr_buddy_add` / `ivr_buddy_remove`, `on_buddy_state`; engine test [4]). The C ABI is
  unchanged.
- IVRTOPCore `Blf.swift`: `BlfState` (the engine's `ivr_blf` values) and `BlfExtensions`: parse a typed list ("101, 102";
  commas, semicolons, spaces or new lines), keep ASCII letters, digits and `*#-_.`, up to 32 characters, drop duplicates,
  128 at most; `uri()` builds `sip:<ext>@<PBX host:port>` with the account's transport. `AppSettings.blfExtensions` is
  saved in settings.json (a bad entry in the file is dropped, not the whole list). Tests: `BlfTests`.
- Mac app: a new "Extensions" tab with the list field, each extension's state (dot colour and text), its contact name
  and a call button (a user click, as everywhere). The transfer panel in a call shows the monitored extensions as buttons:
  one click transfers there. `AppModel.syncBuddies` re-subscribes when the list or the accounts change (only the
  difference since the MWI step). The engine sends SUBSCRIBE only after an account registered and stops after 401/403/407 until
  the next REGISTER (Fail2Ban).
- Differences from Windows: the list keeps the user's order (Windows sorts it); 128 extensions at most, the engine's slot
  count (Windows takes 200); the URI's host comes from the first enabled account, and the engine subscribes through the
  first registered account.
- New strings: the Windows `Nav_Extensions`, `Extensions_*` and `Blf_*` texts, plus `Extensions_Skipped` (234 Mac strings).
- Not compiled yet (no Swift toolchain on the Windows dev box). Not tested against Asterisk hints yet.

## 2026-12-08 – macOS: blind transfer (passed in Codemagic run 13)
- Codemagic run 12 of `macos` (commit a948364) passed every step: the T9 step below compiled and its tests passed.
- Native (`ivrtop_sip_baresip.c`): when a REFER we sent is accepted (NOTIFY with a 2xx sipfrag), baresip closes the call
  itself with "Call transfered" (`call.c` `sipsub_notify_handler`). The wrapper now reports `on_transfer_status(id, 200, 1)`
  just before the DISCONNECTED state, as pjsua does on Windows. Failures (3xx-6xx sipfrag) were already reported as final.
  The C ABI is unchanged.
- `mock_pbx.py --refer CODE` answers the engine's REFER with 202 and a NOTIFY (`message/sipfrag`, `Event: refer;id=<CSeq>`,
  `Subscription-State: terminated`), and now ACKs a 2xx to its INVITE. Engine test [7] in `test-engine.sh` (8 checks): an
  accepted transfer reports 200 final, ends the call and sends BYE; a refused one (486) reports 486 and the call stays up
  until the user hangs up. **Run on Windows** with the local engine build against the mock: both cases behaved as described
  (BYE right after the 200 NOTIFY; with 486 the call kept sending RTP until the hangup). Not yet run on the Mac.
- IVRTOPCore: `CallStateMachine.markTransferred` (Windows sets `Outcome = Transferred`); `testBlindTransfer`.
- Mac app: a "Transfer" button in the call (active or on hold) opens a field for the number or extension and "Blind
  transfer". On success the call is recorded as transferred; on failure a message is shown and the call goes on. One
  difference from Windows: the state machine puts a failed transfer on hold (as Windows); the Mac returns a call that was
  talking before the transfer straight to active, since no hold re-INVITE was sent. Attended transfer is not done yet.
- Not compiled yet (no Swift toolchain on the Windows dev box).

## 2026-12-08 – macOS: T9 in the dialer (passed in Codemagic run 12)
- New shared vectors `contracts/test-vectors/t9.json` (Latin and Hebrew letters, final forms, word separators, dropped
  characters, word-start and whole-name matches). **Run on Windows:** `SharedVectorsTests.T9_search` passed against the
  existing `T9` class (7/7 shared-vector tests, no Windows code changed).
- IVRTOPCore `T9.swift`: `T9.encode` / `T9.matches` / `T9.keyLetters` (a port of `T9.cs`, on Unicode scalars) and
  `DialSuggestions.build`, the Windows `DialerViewModel` rules: from 2 digits, contacts whose name matches by T9 or whose
  number contains the digits (favourites first; the number that contains the digits is offered), then up to 6 recent calls
  with the digits that are not already listed, 8 in all. One difference: contacts are ordered by name after favourites
  (Windows keeps the database order). Tests: the vectors and `DialSuggestionsTests`.
- Mac app: suggestions appear under the number field 120 ms after the last key (as Windows); a click dials (a user
  action). The dial pad shows the Latin and Hebrew letters under the digits (not the in-call keypad).
- Not compiled yet (no Swift toolchain on the Windows dev box).

## 2026-12-07 – macOS: contact import / export and history CSV (passed in Codemagic run 11)
- Codemagic run 9 of `macos` (commit 8cb77ff) passed every step: the contacts step below compiled and `ContactsTests` passed.
- New shared vectors `contracts/test-vectors/interchange.json`: CSV escaping (formula injection), CSV parsing, CSV and vCard
  import (English / Outlook / Hebrew headers, folded lines, `tel:` URIs, escapes, dropped empty rows) and the exact CSV / vCard
  export text. **Run on Windows:** the new `SharedVectorsTests.Interchange` passed against the existing
  `ContactInterchange` (6/6 shared-vector tests, no Windows code changed).
- IVRTOPCore `ContactInterchange.swift`: a port of the Windows class (same columns, aliases, escaping, BOM / CRLF rules). It
  works on Unicode scalars, not Swift Characters ("\r\n" is one Character), to split and trim as .NET does. Reads UTF-8 and
  UTF-16 / UTF-32 files with a BOM. `ContactBook.importable` validates each imported contact, skips ones already saved (same
  number by the caller-ID rule, or the same name without a number) and keeps the 5000 limit. Tests: the vectors,
  `InterchangeTests` (round trips, encodings, garbage input, history CSV in a fixed time zone).
- Mac app: Contacts has an import / export menu (vCard or CSV), Recent calls an "Export CSV" button. Files go through
  NSOpenPanel / NSSavePanel only; the sandbox gets `com.apple.security.files.user-selected.read-write`. Files over 10 MB are
  refused; the file is read and parsed off the main thread.
- Codemagic run 10 (commit 522c9a5): everything compiled; 65 of 66 Swift tests passed, including the shared `interchange.json`
  vectors. `testVcfRoundTrip` failed because the test expected the favourite mark to survive a vCard round trip; vCard has no
  such field (Windows does not write one either). Fixed the test's expectation; the code is unchanged. Codemagic run 11 (commit 97f3b8c) passed every step, all 66 Swift tests included.

## 2026-12-07 – macOS: contacts (passed in Codemagic run 9)
- Codemagic run 8 of `macos` (commit 2fcc1f0) passed every step, including the new engine test [6]: on the Mac, the INVITE's
  P-Asserted-Identity, Alert-Info and X-Asterisk-Linkedid reach the app and a decline is 603.
- Local contacts in `contacts.json` (no secrets; a file that cannot be read is moved to `contacts.unreadable.json` instead of
  being overwritten). IVRTOPCore `Contacts.swift`: `Contact` / `ContactPhone` / `PhoneLabel` (C# names), the Windows
  caller-ID rule (same match key, else the same last 9 digits; the first contact wins), search by name / company / email /
  2+ digits, favourites first, validation (trimmed fields, no control characters, numbers must have digits, no duplicate
  numbers, at most 20 numbers and 5000 contacts), lenient decoding, and `ContactIndex` so lookups do not scan the list.
  Tests: `ContactsTests` (also checks that the index answers like the list scan).
- Mac app: a Contacts page (search, favourites, call, edit, delete with confirmation, new contact), an editor sheet
  (first / last name, company, numbers with labels, email, notes, favourite). Incoming and outgoing calls take the contact's
  name; Recent calls show the contact's current name and offer "Create contact". DND "allow calls from favourites" is now
  in Settings and is passed to the incoming-call policy. Not yet: vCard / CSV import and export, macOS Contacts, T9 in the
  dialer.
- Not compiled yet (no Swift toolchain on the Windows dev box).

## 2026-12-07 – macOS engine: caller identity from the INVITE (passed in Codemagic run 8)
- Codemagic run 7 of `macos` (commit 38e320f) passed every step: DND / number blocking compiled and the new Swift tests
  (shared `incoming-policy.json` vectors, `IncomingPolicyTests`) passed.
- `ivrtop_sip_baresip.c` now reports P-Asserted-Identity (else Remote-Party-ID), Alert-Info and the PBX call id
  (X-IVRTOP-CallId, else X-Asterisk-Linkedid) to `on_incoming_call`, like the Windows layer. It uses baresip's
  `ua_add_xhdr_filter` (per account) and `call_get_custom_hdrs`. Checked in the baresip / re 4.13.0 sources: these headers are
  only copied into the call; baresip does not send them back in 180 / 200 (call.c reads `custom_hdrs` only for an outgoing
  INVITE). The C ABI is unchanged. The app already prefers PAI over From, so blocking and DND now use the PBX's caller id.
- `mock_pbx.py --invite` sends an Asterisk-style INVITE with these headers; engine test [6] in `test-engine.sh` checks that they
  reach the app and that a decline is 603. **Run on Windows** with the local engine build (`mac/build`, baresip 4.13.0): all
  three values arrived and the INVITE got 180 then 603. (On that Windows build `ivr_spike` does not exit after `q`, with or
  without this change; the Mac tests run it under a time limit.) Not yet run on the Mac (next Codemagic run).

## 2026-12-07 – macOS: Do Not Disturb and number blocking (compiled in Codemagic run 7)
- Codemagic run 6 of `macos` (commit b2444a1) passed every step: transport auto-detection compiled and `AutoDetectTests` passed.
- New shared vectors `contracts/test-vectors/incoming-policy.json` (35 cases: account off, exact / prefix / allow rules,
  allow-list mode, anonymous callers, manual DND with an end time, the DND actions, favourites, repeat callers, weekly and
  overnight schedules in the local time zone, busy). The Windows test `SharedVectorsTests.Incoming_policy` runs them against the
  existing C# `IncomingCallPolicy`: **passed on Windows** (5/5 shared-vector tests). One expectation needed the test to set
  `AppSettings.CallWaitingEnabled` (the policy reads it from the settings, not the context); Windows code unchanged.
- IVRTOPCore: `IncomingCallPolicy.swift`, a port of the C# policy (same order: account → block list → DND → busy),
  `DndSettings` / `DndSchedule` / `DndWindow` / `BlockRule`, lenient decoding (a bad rule or window is dropped alone; an empty
  prefix, which would block every number, is refused). `AppSettings` gained `dnd`, `blockMode`, `blockAnonymous`, `blockRules`.
  Tests: the shared vectors in `SharedVectorsTests` and `IncomingPolicyTests`.
- Mac app: every incoming call goes through the policy. Blocked → 603 Decline, logged as "Blocked"; DND "reject" → 603, busy
  → 486, logged as "Rejected"; DND "silence" → the call shows in the app and in Recent calls, with no ring, window, notification or
  missed-call notification. Repeat callers come from the history (last 30 minutes). P-Asserted-Identity is preferred over From
  as on Windows, but the native layer does not report it yet (`TODO(spike)` in `ivrtop_sip_baresip.c`).
- UI: Settings tabs "Do not disturb" (switch, silence / reject, repeat caller, weekly schedule) and "Number blocking"
  (anonymous, allow-list only, rules with add / delete); a DND submenu in the menu bar (1 hour, 3 hours, until turned off);
  a DND line in the main window; Block / Unblock number in the Recent calls menu. Voicemail / forward were Windows only at
  first (added on the Mac with call redirect, 2026-12-08); favourites wait for contacts.
- Not compiled yet (no Swift toolchain on the Windows dev box). Not tested with real calls.

## 2026-12-07 – macOS: transport auto-detection at setup (compiled in Codemagic run 6)
- Codemagic run 5 of `macos` (commit 9d5c3b9) passed every step: the Recent calls / post-dial code compiled and all core tests passed.
- A confirmed setup link without a transport now runs auto-detection before the account is saved, like the Windows SetupViewModel:
  1. DNS: SRV `_sips._tcp`, `_sip._tcp`, `_sip._udp` through the system resolver (`dns_sd`, 3 s each), and the host name itself.
  2. Probes, best first: TLS handshake with the system's certificate validation (never bypassed), TCP connect, UDP OPTIONS.
  3. Test REGISTERs through the engine on a temporary account (120 s), one per transport, **at most 2**; a 401/403/407 stops at
     once and the account is **not saved** ("Invalid sign-in details"). Removing the probe account un-REGISTERs it.
  The working transport, SRTP (optional on TLS) and, for an SRV target, the registrar are saved. If nothing works, the account
  is saved with "auto", as on Windows. Progress ("Locating the PBX…", "Signing in…") shows in the main window.
- IVRTOPCore: `AutoDetect` (host:port parsing, candidate order, REGISTER plan, probe account, SRV RDATA parsing and
  host-name check, so a DNS answer cannot inject SIP headers) with `AutoDetectTests`; `SipAccount.registrar` used by
  `SipUri.engineConfig` (Windows `Registrar`).
- Not compiled yet. Not run against a real PBX: the REGISTER count and the SRV / TLS behaviour of sip.ivr.top need a Mac and the
  test extension.

## 2026-12-07 – macOS: Recent calls and post-dial DTMF (compiled in Codemagic run 5)
- Codemagic run 3 of `macos` (commit 0596c1d) passed every step: the Settings window and `AppSettingsTests` compiled and passed.
- Recent calls: every ended call is saved to `history.json` (newest first, at most 1000; no secrets). The main window has
  "Dialer" / "Recent calls" tabs; the list has All / Missed / Incoming / Outgoing, search by name or number (digits match
  formatted numbers), call back (dials at once on the call's account if connected, as on Windows), copy, delete. Unseen
  missed calls show on the tab and as a Dock badge; Settings > General can clear the history (with confirmation).
- Post-dial DTMF: "100,,5" dials 100 and, after the call is answered, sends DTMF with 2 s per "," (Windows
  `SendPausedDtmfAsync`). The number in the call screen and history is without that part. Non-DTMF characters are skipped.
- IVRTOPCore: `CallRecord`, `CallHistory` (add/cap, filter/search, lenient file reading that drops bad records one by one),
  `PostDial`; new XCTest `CallHistoryTests`.
- Codemagic run 4 (commit ef22249): IVRTOPCore compiled; **33 of 34 tests passed**. ❌ → fixed: `testFilterAndSearch` expected
  "*72" to find only the *72 call, but the search compared digits only ("72") and also found +972-3-555-1234. The rule now:
  digits are compared only when the query is digits and formatting (space - ( ) . + /); a query with * or # matches as typed.
  The expected results were checked with a Python copy of the rule. The later steps (engine, app) did not run, so the app code
  of this step is still not compiled.

## 2026-12-07 – macOS: Settings window (compiled in Codemagic run 3)
- Codemagic run 2 of `macos` (commit 36a6499) passed every step: the icon, `ToneSynth` and its tests, and the notifications compiled;
  the app zip grew to 6.15 MB (icon). `build-app.sh` checks `AppIcon.icns`, so the icon is in the app. Not launched on a Mac yet.
- New Settings window (app menu > Settings…, ⌘, and "Settings" in the menu bar):
  - General: open at login (`SMAppService.mainApp`, with a hint when System Settings must approve it); make the dialer the
    default for tel:, callto:, sip:, sips: (`NSWorkspace.setDefaultApplication`). A link still only fills in the number.
  - Audio: microphone, speaker and ringer device (CoreAudio list, kept by UID, updated when devices are plugged in or out),
    ringtone (the 4 Windows tones), ringer volume, test button, keypad tones (dialer and DTMF).
- Call devices go to the engine by name (`ivr_audio_set_devices`, after `ivr_audio_refresh` when the device list changes). A chosen
  device that is unplugged stays chosen and the system default plays until it is back.
- `AppSettings` (IVRTOPCore) in `settings.json` (no secrets). Decoding is lenient: each bad, unknown or out-of-range value falls back
  to its default. New XCTest `AppSettingsTests`.
- Not verified yet: that baresip's coreaudio device names equal the CoreAudio names, and that `setDefaultApplication` works from
  the sandbox. Both need a real Mac.

## 2026-12-07 – macOS: app icon, ringtone, call notifications (compiled in Codemagic run 2)
- App icon: `mac/scripts/generate-icon.py` (Pillow) makes `mac/App/Assets.xcassets/AppIcon.appiconset` from the original
  `monitor-on-gradient.png` (the Windows icon art): resized to 824 px, corners rounded like the system icons, centred on 1024 px.
  Not redrawn. `build-app.sh` now checks that the app has `AppIcon.icns`.
- `ToneSynth` ported to Swift (IVRTOPCore): the same 4 ringtones and keypad tones as Windows, generated in code. New XCTest
  `ToneSynthTests`: WAV header, the lengths the C# code gives, no clipping, starts and ends silent. The expected peaks were checked
  with a Python copy of the formula here, not on a Mac.
- App: the ringtone loops while an incoming call rings (it replaced the system "Ping" placeholder). Incoming calls show a notification
  with Answer / Decline, and the window opens without taking the keyboard. Without notification permission the window comes to the
  front, as before. Unanswered incoming calls get a "Missed call" notification; Call back fills in the number only (rule 4, like
  Windows). Answer / Decline are in the menu bar too. Permission is asked once the first account exists.
- New Mac strings (from existing Windows entries): `Call_CallBack`, `Notify_MissedCall`. The `.resw` output is unchanged (455).
- Not compiled yet; the next Codemagic run is the first build of these files.

## 2026-12-07 – macOS: first full Codemagic run (workflow `macos`)
- Commit 5a1a0cd, Mac mini M2, 8m 15s. The build page shows every step finished: build tools, **Core tests** (Swift package incl.
  the shared vectors, 30 s), engine build (2 m, deps from cache), engine tests (4 m), **app build** (universal, ad-hoc signed, 21 s).
  Artifacts: `IVRTOPSip.xcframework.zip` (8.63 MB), `IVRTOPDialer-unsigned.zip` (5.62 MB). So the Swift code compiled on its first run.
- Taken from the build page summary; the step logs were not reviewed here. The app has **not been launched** yet, on any Mac.

## 2026-12-07 – macOS: Swift skeleton, shared test vectors, redaction fix
- Codemagic run 3: engine build + **engine tests 23/23 on a Mac** (Mac mini M2).
- `contracts/test-vectors/*.json`: setup links (16 valid + 16 error cases), activation links, phone numbers, log redaction.
  Windows runs them in `SharedVectorsTests.cs`: **139/139 tests passed** (`dotnet test`, x64), so the expected values match the C# code.
- **Fix (Windows too):** `LogRedactor` did not redact `pass2=`…`pass10=` / `p2=` of multi-account setup links. Now it does (vector added).
- Setup links on `/dialer/mac` are accepted by both apps (`SetupLink.WebPaths`), so the same link works on Windows and Mac.
- `mac/Packages/IVRTOPCore` (Swift): SetupLink, ActivationParser, PhoneNumberNormalizer, LogRedactor, CallStateMachine,
  RegistrationPolicy (Fail2Ban, from RegistrationManager), SipUri; XCTest suite incl. the shared vectors.
- `mac/App` (SwiftUI): setup link → confirmation → Keychain → REGISTER, dialer + keypad, outgoing/incoming calls (answer, decline,
  hang up, mute, hold, DTMF), menu bar, links via the "get URL" Apple Event (ivrtop-dialer, tel, sip, sips, callto), sandbox
  entitlements. Strings generated by `generate-resw.py` (new macOS section → `.xcstrings`; the `.resw` output is unchanged).
- **Not compiled yet**: there is no Swift toolchain on the Windows dev box. The Codemagic workflow (renamed `macos`) runs the
  Swift tests and builds the app (`mac/scripts/build-app.sh`). Nothing was run against a real PBX.

## 2026-12-07 – macOS engine tests on Codemagic
- Run 2: the symbol check passed, and `test-engine.sh` ran on a Mac for the first time: **22 of 23 checks passed**. Answered call
  (Opus + SRTP, RTP, hold, codes 200), reject 603, cancel 487, BLF 5 states + un-SUBSCRIBE, Fail2Ban (exactly 2 REGISTERs, no SUBSCRIBE).
- ❌ → fixed: "DTMF 1 5 9 # received" failed because `#` was missing. Reproduced on Windows with the same script: the test put the hold
  500 ms after `d 159#`, and 4 RFC 4733 digits take ~1 s, so the hold re-INVITE cut off the last queued digit. With 2.5 s, 9/9 call checks
  pass on Windows. Not re-run on the Mac yet.

## 2026-12-07 – First Codemagic run of the macOS engine
- ✅ On Codemagic (Mac mini M2): OpenSSL 3.5.10, Opus 1.5.2, libre and baresip 4.13.0 and the IVRTOP engine **built** for arm64 + x86_64;
  `libivrtop_sip.a` is universal (lipo: x86_64 arm64) and the xcframework was packed.
- ❌ The run stopped at the final symbol check with a false "missing symbol": `nm | grep -q` under `set -o pipefail` (grep exits early,
  nm gets SIGPIPE). Fixed: symbols go to a file per architecture first. Needs a new run; the engine tests (`test-engine.sh`) have not run yet.

## 2026-12-06 – macOS engine CI on Codemagic (written, not run yet)
- `codemagic.yaml` (workflow `macos-engine`, Mac mini M2), `mac/scripts/build-engine.sh` (OpenSSL 3.5.10, Opus 1.5.2, libre + baresip
  4.13.0, universal arm64 + x86_64, packs `IVRTOPSip.xcframework`) and `mac/scripts/test-engine.sh` (loopback calls, BLF and the Fail2Ban
  check against the mock PBX, with pass/fail checks). Only checked locally for syntax and that the Windows build still works: **never run
  on a Mac yet**. Needs the repo connected in Codemagic.

## 2026-12-06 – macOS engine: BLF, audio devices, Fail2Ban check
- BLF over the presence package (PIDF), the same as the Windows build, plus audio device list/rescan/selection in `mac/native/ivrtop_sip_baresip.c`.
- New `mac/spike/mock_pbx.py` (registrar + presence notifier). Against it: all 5 Asterisk BLF notes map correctly; with `--auth-fail`
  the engine sent exactly one REGISTER pair and then nothing for 75 s (Fail2Ban stop works).
- Microphone root cause: an empty device name made wasapi skip the default endpoint. Now `default`; real-microphone RTP confirmed,
  and a mid-call device switch kept sending. Still not tested against Asterisk.

## 2026-12-06 – macOS engine spike (baresip)
- Owner chose baresip/libre. Built libre + baresip 4.13.0 static on Windows x64 and `mac/native/ivrtop_sip_baresip.c` (the same
  `ivrtop_sip.h` ABI) plus the `mac/spike/ivr_spike` CLI. Loopback call between two instances: answered, Opus 48 kHz, SRTP on,
  hold/resume OK. Later the same day: DTMF works (`1 5 9 #` received), and the end codes match pjsua
  (answered 200, reject 603, cancel 487 on both sides). The first DTMF failure was WASAPI capture delivering no audio, so no RTP went out.
  Not tested against the PBX (needs a test extension). Details: docs/MACOS_PLAN.md.

## 2026-12-06 – macOS plan (no code)
- Wrote `docs/MACOS_PLAN.md`: native SwiftUI app for the Mac App Store, same deep links (`/dialer/mac`, `ivrtop-dialer://`, `tel:`/`sip:`),
  Universal Links via `apple-app-site-association` (live site, needs approval). PJSIP (GPL, Teluu) cannot ship on the App Store without
  a commercial licence, so the plan proposes baresip/libre (BSD-3) behind the same `ivrtop_sip.h` ABI, pending an engine spike.
  Nothing built or tested.

## 2026-12-06 – Automatic setup after a Microsoft Store install
- Owner approved the redeem server for this feature only (exception to CLAUDE.md rule 9). Flow and rules: AUTO_PROVISIONING.md.
- New: `Core/Activation/StoreInstallCode.cs` (code check `^[A-Za-z0-9]{24}$`, request JSON, `customPolicyField1` from the
  license JSON, parsing `{"ok":true,"setup":…}` through `SetupLink.ReadParameters`/`TryParse`), `App/Services/StoreInstallSetup.cs`
  (StoreContext + InitializeWithWindow, product SKU `CollectionData.CampaignId` → license fallback, POST to
  `https://ivr.top/pbx/api/dialer-install/redeem`, own `HttpClient` "store-install" with a 15 s timeout, then
  `ActivationRouter.HandleAsync(Setup, "store")`), `AppSettings.StoreInstallCodeHandled`, `WindowManager.Compact`.
  Called from `App.OnLaunched` under `#if PACKAGED` for `OpenMain` launches only, after the window is shown.
- Flag: true after any HTTP answer or when accounts already exist; unchanged after a network failure (retried next launch).
  The code and the answer are never logged; `LogRedactor` also scrubs `cid=`.
- Unit tests added (`StoreInstallCodeTests`: 8 tests, 24 cases incl. theory rows).
- **Store package built 2026-12-06 (owner request):** `store-package.ps1 -Version 1.0.1 -Arch x64` → exit 0 (analyzer warnings only) →
  `windows/artifacts/store/IVRTOP-Dialer-Store-1.0.1-x64.msix` (unsigned, SHA-256 `b94ef70f…de135e7`). Inspected: Identity
  `mmfApps.2865553CD0DDE` 1.0.1.0 x64; `StoreInstallSetup` and the redeem URL are in the packaged DLLs. **Not installed or run.**
- **Pending:** unit tests (not run), and an end-to-end test with a real Store install carrying a `cid`
  (campaign ID retrieval cannot be tested from a sideloaded MSIX).

## 2026-11-29 – Microsoft Store preparation
- Product reserved in Partner Center as an **MSIX or PWA app** (the Store re-signs MSIX, so no own certificate is needed for the Store channel).
- Added the privacy policy page `web1/dialer/privacy/index.html` (he + en, not uploaded yet, `SUPPORT_EMAIL` placeholder) and the Store listing text
  `windows/docs/STORE_LISTING.md`. No build, package or submission was made.
- **License decision:** the project is open source under **GPL-3.0-or-later** (owner approved). Added `LICENSE` (official GNU text),
  updated LICENSING.md, THIRD-PARTY-NOTICES and README; `release.ps1` now ships `LICENSE.txt`. `.gitignore` also ignores `*.crt`, `*.cer`,
  `*password*.txt`. Secret scan of non-ignored files: only placeholders (`pass=SECRET`, test data) found.
- **Store packaging:** `scripts/store-package.ps1` generates a Store manifest (identity `mmfApps.2865553CD0DDE`, publisher
  `CN=FAC4F342-…`, display publisher `mmfApps`, version `X.Y.Z.0`, VCLibs UWPDesktop dependency) and builds an unsigned MSIX through
  `-p:IvrAppxManifest`. Only the manifest step was run (output checked); the package build itself has not run yet.
  LICENSE.txt and THIRD-PARTY-NOTICES.txt are now Content of the App project (in every build). Store PFN: `mmfApps.2865553CD0DDE_add6z9g3pthbw`.
- **Fix (owner report: the app keeps using the microphone):** `ivr_audio_set_devices` called `pjsua_set_snd_dev`, which opens the mic
  immediately; `AudioDeviceManager` called it on every DeviceWatcher event (Updated fires often). Now `pjsua_set_snd_dev2` with
  `PJSUA_SND_DEV_NO_IMMEDIATE_OPEN` (stores the choice while idle, reopens at once during a call; checked in pjsua_aud.c), and the
  managed side skips re-selection when the device list is unchanged. No ABI change. Built 2026-11-29; **not yet verified by hand** (mic indicator).
- **Build 2026-11-29 (x64 Release, below-normal priority, max 2 nodes):** `ivrtop_sip.dll` ✅, App ✅ (analyzer warnings only), tests **111/111** ✅.
  `build.ps1` itself still fails on the solution build (known MSB4278 issue); building the App and Tests projects separately works.
- **Store package built:** `artifacts/store/IVRTOP-Dialer-Store-1.0.0-x64.msix` (63 MB, unsigned). Inspected: identity `mmfApps.2865553CD0DDE`
  1.0.0.0 x64, PublisherDisplayName `mmfApps`, dependencies VCLibs UWPDesktop + WindowsAppRuntime 1.8, contains ivrtop_sip.dll, LICENSE.txt,
  THIRD-PARTY-NOTICES.txt. Two packaging bugs fixed on the way (also in release.ps1): `GenerateAppxPackageOnBuild` passed globally broke the
  DesignSystem library, and a trailing `\` in `AppxPackageDir` broke the command line. The MSIX was **not installed or run** locally.
- Repository published: https://github.com/mmfapp/ivrtop-dialer-windows (public, GPL-3.0-or-later).

## 2026-11-27 – owner fixes (1.0.0-beta.3)
| Fix | Change | Verified |
|---|---|---|
| Two notifications for one incoming call | `IncomingCallCoordinator`: only the Windows toast (Answer/Decline); the branded popup window is now a fallback only when toasts are off in settings or Focus Assist/DND is on | ✅ builds · ❌ not yet seen on a real incoming call |
| App icon | `generate-assets.ps1`: exe/window/tray/MSIX icons = original `monitor-on-gradient.png` AS IS (full square, resized only). Tray icons keep the small status dot | ✅ assets regenerated, icon checked visually |
| In-app logo | `Assets/BrandLogo.png` = byte-identical copy of `logo-on-white.png` (no background removal/cropping). Shown on Setup, Accounts and at the bottom of the expanded side menu (white 12px card; the frame trims only the file's white margin) | ✅ builds · ⚠️ not yet seen running |
| Tray left-click did not open the app | With NOTIFYICON_VERSION_4 one click sends both `WM_LBUTTONUP` and `NIN_SELECT` → `ToggleMain` ran twice (open + close). Now debounced to one "open" and "open" always shows the window | ✅ builds · ❌ not yet clicked by hand |

Build: `release.ps1 -Version 1.0.0-beta.3 -Channel beta -SkipMsix`, **unsigned** (owner: no signing until a real certificate) →
`windows/artifacts/IVRTOP-Dialer-Setup-x64.exe` (114.5 MB, `Get-AuthenticodeSignature` = NotSigned, SHA-256 `0663e121…a96144`) + delta from beta.2.
Unit tests 111/111 passed. Note: `build.ps1` fails under the `dotnet` CLI on the native `.vcxproj` in the solution (MSB4278); the C# projects compile and `release.ps1` (MSBuild for native) works.
`IVRTOP-Dialer-Setup-x64_signed.exe` in artifacts is the old beta.2 build.

## Findings from the initial investigation
| Item | Finding |
|---|---|
| Existing Android app | **Not present in the folder.** No access to its code |
| Shared backend | Did not exist. **By owner decision (2026-11-26) there is no backend**: setup through `ivr.top/dialer/windows?user=&pass=` + a static page |
| Logo / branding | 5 original files. Copied to `windows/assets/brand/`. Icons are derived by resizing only |
| Colour palette | Sampled from the logo: `#10B2B4` → `#0A78A6` → `#5762A8` → `#A1418F` |

## Status by area
| Area | Code | Verified | Notes |
|---|---|---|---|
| Solution build (all projects) | ✅ | ✅ 0 errors (x64) | ARM64: no C++ ARM64 tools on the build machine |
| PJSIP 2.15.1 + Opus (x64) | ✅ | ✅ built | `scripts/build-pjsip.ps1` |
| Native SIP wrapper `ivrtop_sip.dll` | ✅ | ✅ built + loads (ABI check passed, engine initialises) | |
| C# unit tests | ✅ 111 | ✅ 111/111 passed | |
| App startup, DI, single instance, link redirection | ✅ | ✅ manual run | |
| UI: main window, nav, keypad, setup screen, confirmation card (Hebrew/RTL) | ✅ | ✅ screenshots | Compact window: letters fixed, check again visually |
| Setup link, several accounts, confirmation before saving | ✅ | ✅ parsing + card. ❌ real save/registration | SIP domain `sip.ivr.top` (confirmed), page `ivr.top/dialer/windows` |
| Registration, backoff, Fail2Ban protection | ✅ | ❌ | Needs a test extension on the PBX |
| Incoming/outgoing calls, audio, DTMF, transfer, conference | ✅ | ❌ | |
| Audio devices / ringer | ✅ | ❌ | |
| Tray + hotkeys | ✅ | ⚠️ starts without errors; not exercised by hand | |
| Contacts, history, DND, blocking | ✅ | ⚠️ unit tests only | |
| Local API, CRM, HID headsets, notifications | ✅ | ❌ | |
| Installer (Velopack, unsigned beta) | ✅ | ✅ built: `windows/artifacts/IVRTOP-Dialer-Setup-x64.exe` (108.8 MB, 1.0.0-beta.2, update feed `ivr.top/dialer/windows/releases`) + feed + portable ZIP. Rebuilt unsigned 2026-11-27 (`release.ps1 -Version 1.0.0-beta.2 -Channel beta -SkipMsix`, no signing env vars; `Get-AuthenticodeSignature` = NotSigned for Setup.exe, IVRTOP.Dialer.exe, ivrtop_sip.dll; SHA-256 `e8bdf6d2…318c1`). This replaces an earlier copy that had been signed by hand with a self-signed `CN=www.ivr.top` certificate. ❌ not yet installed/tested | VC++ runtime included app-local |
| CI GitHub Actions | ✅ | ❌ has not run | |

## Fixes made during the first build (lessons)
| Problem | Fix |
|---|---|
| `vswhere` doesn't find Build Tools | `-products *` + `-requires …VC.Tools.x86.x64` in the scripts |
| Windows PowerShell 5.1 stops on git/cmake stderr | `Invoke-Native` in `build-pjsip.ps1`, judging by exit code only |
| pjmedia looks for `<opus/opus.h>` and `libopus.a` | Headers copied into `pjmedia/include/opus`, `libopus.a` = copy of `opus.lib`, build only `/t:libpjproject` |
| pjproject is built `/MD` | `ivrtop_sip` with `MultiThreadedDLL` (the release CRT in both configurations). **The VC++ runtime (vcruntime140) must ship in the installer**, see TODO |
| `/ZI` conflicts with `/guard:cf` | `DebugInformationFormat=ProgramDatabase` |
| Field name `rtcp_mux` | `enable_rtcp_mux` in pjsua 2.15 |
| `unsafe class` + `async` | `unsafe { }` blocks only around pointers |
| `[ObservableProperty]` partial properties are not generated | `LangVersion=preview` (CommunityToolkit.Mvvm 8.4) |
| `x:Bind` with `Converter` inside a `Window` | Static functions `conv:…BrushFor(...)` instead of a converter |
| `x:Bind` to static helper functions / bool→Visibility | Instance functions, returning `Visibility` directly |
| `Incoming_Header` both a resource and a scope (PRI) | Plain key removed |
| **T9 static initialisation order (would crash the app)** | `Lazy<>`. Found by the unit tests |
| The exe path was parsed as a URI (`c:`) | `IsFileSystemPath` + test |
| The dialer opened instead of setup when there was no account | Removed the hard-coded `IsSelected` from the menu |
| Hebrew title in `release.ps1` garbled under PowerShell 5.1 | Scripts are ASCII-only; the title is read from `installer/pack-title.txt` (UTF-8) |
| `$PSScriptRoot` empty in `param` defaults (PS 5.1 `-File`) | Defaults computed in the script body |
| `vpk` 0.0.1298 requires .NET 9 | `DOTNET_ROLL_FORWARD=Major` (runs on .NET 10) |
| **SQLitePCLRaw 2.1.11: high vulnerability GHSA-2m69-gcr7-jv3q** | Explicit pin to 2.1.14. `dotnet list package --vulnerable`: clean |
| Setup link and SIP domain (owner correction) | `ivr.top/dialer/windows` + default domain `sip.ivr.top` |

## Known blockers
1. **PJSIP commercial license** (Teluu) before any closed-source distribution. See LICENSING.md.
2. **Code-signing certificate**. Until then the installers are unsigned (SmartScreen will warn).
   2026-11-26: a self-signed test certificate was created (`certs/`, Subject `CN=Ahavat Israel, O=Ahavat Israel, L=Zefat, C=IL`)
   and MSIX `Publisher` was updated to match it. No build has been signed with it yet.
   2026-11-27: on the owner's request the installer was rebuilt **without any signature**. `windows/artifacts/` has no signed files.
   2026-11-27 (later): `IVRTOP-Dialer-Setup-x64.exe` and `IVRTOP-Dialer-Setup-x64_signed.exe` in `windows/artifacts/` were then signed by hand
   with a self-signed `CN=MyAppCertificate` (`Get-AuthenticodeSignature`: "root certificate which is not trusted"). SmartScreen still blocks
   them, and no self-signed certificate can change that. The Setup.exe SHA-256 is now `ddda0771…b8b675`, so `SHA256SUMS.txt` is stale.
   The root-level `certificate.crt`/`.pfx` (self-signed, CA:TRUE, no codeSigning EKU) can't be used for release either.
   2026-11-27: an Azure Artifact Signing identity validation for the Israeli organisation was accepted by the portal and is In Progress
   (Microsoft's docs still list only USA/Canada/EU/UK). If it's rejected, the fallback is an OV certificate from a CA.
3. **Test extension on sip.ivr.top** (separate from production) to check registration, calls and audio without risking a Fail2Ban block.
4. **ARM64 build:** requires the VS component "MSVC ARM64 build tools".

## Next steps
1. Test extension → first real registration → outgoing/incoming call with two-way audio.
2. Upload `web/` to ivr.top/dialer/windows → full flow from link to call.
3. Signing, install/update/uninstall tests.
4. Performance measurements (memory and CPU at idle, over time). First reading: ~110 MB private memory after 15 s, Debug build.
