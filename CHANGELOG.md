# Changelog

The format follows [Keep a Changelog](https://keepachangelog.com/). Versioning follows SemVer.

## [Next] – not built yet
### Fixed
- The microphone was opened briefly (mic-in-use indicator) on every Windows audio-device event, even with no call.
  The engine now opens the sound device only when a call needs it.
### Changed
- The app is open source under GPL-3.0-or-later. LICENSE.txt and THIRD-PARTY-NOTICES.txt ship in every package.

## [1.0.0-beta.3] – 2026-11-27
### Changed
- Incoming call shows a single Windows notification; the custom popup is only a fallback (toasts off / Focus Assist).
- App icon is the original "monitor on gradient" brand image; the original Ahavat Israel logo appears in the app as is.
### Fixed
- Left-clicking the tray icon now opens the dialer (it was opening and immediately hiding it).

## [Unreleased] – 1.0.0 (pre-release, not built yet)

### Added
- WinUI 3 app (.NET 10, Windows App SDK 1.8) with Hebrew by default, full RTL, English, Light/Dark/System themes and Mica.
- Native SIP layer over PJSIP: `ivrtop_sip.dll` (flat C ABI v3) + P/Invoke with `[UnmanagedCallersOnly]` callbacks.
- Multiple SIP accounts; UDP/TCP/TLS; SRTP; ICE/STUN/TURN; IPv6; Opus/G.722/G.711; RFC 4733, SIP INFO and in-band DTMF.
- Registration manager with exponential backoff and Fail2Ban protection; refresh on network change and sleep.
- Call state machine; incoming and outgoing calls; hold; mute; DTMF; blind and attended transfer; conference; call waiting; local recording.
- Auto-detection of SIP settings (DNS, SRV, TCP/TLS/UDP probing, controlled REGISTER).
- Setup from a link: `https://ivr.top/dialer/windows?user=…&pass=…` (or `ivrtop-dialer://setup`), confirmation before saving; several accounts per link and per device; existing account updated instead of duplicated.
- System tray with state icons, menu, global hotkeys, and close-to-tray.
- Full, compact (always on top) and incoming-call popup windows; window placement remembered across monitors.
- Contacts (T9 Hebrew/English, CSV/vCard), call history (filters, CSV export, de-duplicated CDR merge), favorites.
- Advanced DND (manual, timed, weekly schedule, favorites, repeat callers), blocking (number, prefix, anonymous, allow-list).
- Separate ringer device, ringtones and keypad tones synthesized in code, audio test, live call quality metrics (E-model MOS).
- Windows App Notifications with Answer/Decline/Call back actions.
- Click-to-Call: `tel:`, `sip:`, `callto:`, `ivrtop-dialer://`; Local API over a Named Pipe with per-client approval.
- CRM screen-pop (URL templates + host allow-list) and HMAC-signed webhooks.
- HID Telephony headset support (answer, hang up, mute, LEDs).
- Static branded setup page `web/dialer/windows` (client-side only; no backend).
- Velopack EXE installer + MSIX + optional Inno Setup; GitHub Actions CI/Release with signing.
