# Automatic updates

## EXE channel (Velopack)
- Feed: `https://ivr.top/dialer/windows/releases/<stable|beta>/` (static files on the website, see web/README.md).
- Channels: `win-x64-stable`, `win-arm64-stable`, `win-x64-beta`, `win-arm64-beta`. Settings → About → "Beta channel".
- Checked every 6 hours by `BackgroundSync` + "Check for updates" button. A toast appears when an update is available.
- **Integrity:**
  1. `feed-manifest.signed.json`: an ECDSA envelope over the list of files and their SHA-256 hashes, signed in CI with a key that never leaves GitHub Secrets.
     The app checks it with the embedded public key **before** trusting the feed. An invalid signature means the update is ignored.
  2. Velopack checks the SHA-256 of each package against the feed.
  3. Every exe/dll is Authenticode-signed. `AuthenticodeVerifier` (WinVerifyTrust + publisher CN pinning) is available for extra checks.
- Install: after user approval, or automatically when "Install updates automatically" is on. **Never during an active call** (`ApplyAndRestartAsync` returns false).
- Failure: Velopack keeps the previous version; a failed update doesn't leave the app broken. The next run retries.
- Settings and accounts are kept (user data lives outside the install folder).

## MSIX channel
`.appinstaller` (template in `installer/`) with `OnLaunch HoursBetweenUpdateChecks=12` + `AutomaticBackgroundTask`. Windows checks the package signature.
For the Microsoft Store, the Store handles updates.

## Changelog
Velopack `NotesMarkdown` comes from `CHANGELOG.md` (pass `--releaseNotes` in release.ps1 when needed) and is shown in the update notification and dialog.
