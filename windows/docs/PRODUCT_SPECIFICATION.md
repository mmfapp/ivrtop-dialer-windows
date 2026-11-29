# Product specification – IVRTOP Dialer for Windows

## Goal
A native Windows business SIP softphone, branded for Ahavat Israel. A customer gets one link, installs the app, approves
account setup and starts calling, with no technical knowledge needed. It suits private users, offices, contact centres and CRM integrations.

## Audience
1. Small business owners (one account, simple use, receiving calls while working in other apps).
2. Office workers on IVRTOP PBXs (extensions, transfers, BLF, voicemail).
3. Contact centres / CRM users (click-to-call, screen-pop, webhooks, headsets).

## Platforms
Windows 11 and Windows 10 1809+ (Windows App SDK requirement), on x64 and ARM64. No admin rights needed for daily use.

## Features (implemented in code; see PROJECT_STATUS for verification status)
- Calls: outgoing and incoming, multiple accounts, multiple calls, call waiting, hold, mute, DTMF, blind and attended transfer, conference, local recording, early media.
- Accounts: setup from a link (`ivr.top/dialer/windows?user=&pass=`, several accounts per link and per computer) or manual setup, auto-detection, colours, default account.
- Contacts: CRUD, multiple phones, SIP, groups, tags, favorites, T9, CSV/vCard.
- History: filters, search, call back, delete, multi-select, block, details, CSV export, CDR merge.
- DND: manual, timed, weekly schedule, favorites, repeat callers, silence/reject/voicemail/forward actions.
- Blocking: number, prefix, anonymous, allow-list, block log.
- Audio: device selection, separate ringer, ring on both devices, AEC/NS/AGC, tests, device-loss fallback.
- Background: tray, start with Windows, close-to-tray, recovery from network change and sleep.
- Integrations: tel/sip/callto, ivrtop-dialer://, hotkeys, Local API (pipe), CRM URL + webhooks, HID headsets.
- Notifications: incoming (with actions), missed, voicemail, disconnected, update.
- Updates: Velopack (EXE) / App Installer (MSIX), stable/beta channels.

## Explicitly out of scope
- Guaranteed emergency calling (stated in the UI).
- Receiving calls while the PC is off or asleep (handled by PBX forking, voicemail and the mobile app).
- Hidden recording; bypassing the Windows lock screen; silently becoming the default dialer.

## Release criteria
As specified in section 41 of the requirements. Tracked in PROJECT_STATUS.md. **Not met yet** (no build or real tests).
