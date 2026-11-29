# Cross-platform compatibility (Windows · Android · iOS)

## What is shared
| Layer | Shared | Notes |
|---|---|---|
| Deep links | `contracts/deep-links.md` | `https://ivr.top/dialer/windows?user=…&pass=…` and `ivrtop-dialer://setup` on every platform (Android App Links + intent-filter, iOS universal link + custom scheme) |
| SIP engine | **PJSIP recommended on every platform** (pjsua2 on Android/iOS) | Identical registration, NAT and DTMF behaviour. Android engine not verified yet |
| Device identity | Random `instanceId` + `+sip.instance` | Enables call forking without device conflicts |
| Phone number normalisation | `PhoneNumberNormalizer` rules (Israeli format, bidi marks, `*#+,`) | Port to Kotlin/Swift with the same test cases (PhoneTests.cs) |
| T9 | Israeli keypad layout (2=דהו 3=אבג 4=מנ 5=יכל 6=זחט 7=רשת 8=צק 9=סעפ) | Same table |
| Colours and brand | Tokens in DESIGN_SYSTEM.md | |

## Multiple devices on one account
Asterisk `max_contacts ≥ 3`, `remove_existing=no`. Every device registers its own contact. Answering on one cancels the others
("Call completed elsewhere"). The app records this as `AnsweredElsewhere`. See ASTERISK_INTEGRATION.md.

## Secure storage per platform
Windows DPAPI · Android Keystore (EncryptedSharedPreferences) · iOS Keychain (kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly).

## Open questions
- Which SIP engine does the existing Android app use? (No access to its code.)
- Does Android already accept the `ivr.top/dialer/windows` link? Align the parameter names (`user`, `pass`, `domain`, suffix 2…10) on both sides.
- Push for mobile (FCM/APNs) to wake the app for incoming calls: server side, outside the Windows scope.
