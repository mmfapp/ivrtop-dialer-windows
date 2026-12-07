# IVRTOP Dialer for macOS

Native macOS app (SwiftUI + AppKit, macOS 13+, arm64 + x86_64) over the baresip SIP engine. The plan, the engine and
licence reasoning, and the phases are in `docs/MACOS_PLAN.md`. CI: Codemagic, `codemagic.yaml` (workflow `macos`).

## Build on a Mac
```
brew install cmake ninja xcodegen
bash mac/scripts/build-engine.sh             # SIP engine → mac/build/dist/IVRTOPSip.xcframework (first run ~10 min)
bash mac/scripts/test-engine.sh              # engine tests: loopback calls, BLF, Fail2Ban (mock PBX, no real PBX)
(cd mac/Packages/IVRTOPCore && swift test)   # core tests, including contracts/test-vectors
bash mac/scripts/build-app.sh                # app → mac/build/dist/IVRTOPDialer-unsigned.zip (ad-hoc signed, testing only)
```
The app icon (`App/Assets.xcassets`) is generated from the original brand file and committed: after the brand file changes, run
`python mac/scripts/generate-icon.py` (needs Pillow, any OS) and commit the result.
To work in Xcode: `cd mac && xcodegen generate && open IVRTOPDialer.xcodeproj`, then choose your team under Signing.
The project, `mac/Support/Info.plist` and the entitlements file are generated from `mac/project.yml`: edit that file, not them.

## Layout
- `App/`: the app. `AppModel.swift` (state and actions), `Views/`, `Engine/SipEngine.swift` (the `ivrtop_sip.h` C ABI; engine
  commands on one serial queue, callbacks only copy and post to the main queue), `Infrastructure/Storage.swift` (Keychain for
  passwords, accounts JSON without passwords, redacted logging).
- `Packages/IVRTOPCore/`: platform-independent logic ported from `windows/src/IVRTOP.Dialer.Core`, with tests that run the shared
  vectors in `contracts/test-vectors` (the Windows tests run the same files).
- `native/`, `spike/`, `scripts/`: the engine, its test CLI and mock PBX, and the build scripts.

## Rules (from CLAUDE.md, same as Windows)
- Passwords only in the Keychain. Never in the accounts file, logs, URLs or command lines. Every log line goes through `LogRedactor`.
- A link never dials by itself: `tel:` / `ivrtop-dialer://call` only fill in the number. Setup links are saved only after the user confirms.
- Fail2Ban: the engine never retries REGISTER on its own; `RegistrationPolicy` stops after 2 authentication failures until the user acts.
- UI text only from `windows/scripts/generate-resw.py` (Hebrew default). Numbers, domains and SIP URIs are shown left to right.
