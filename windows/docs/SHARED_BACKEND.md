# Server side

By the owner's decision there is **no backend** (no Node, MongoDB or API). All that's needed is static files on the existing site `ivr.top`, under `/dialer/windows/`:

| Path | Contents | Source |
|---|---|---|
| `/dialer/windows` | Branded setup page (HTML + JS on the client only) | `web/dialer/windows/` |
| `/dialer/windows/logo-on-white.png`, `setup.js` | Logo and page script | `web/dialer/windows/` |
| `/.well-known/windows-app-web-link` (domain root) | Opens the https link directly in the MSIX version | `web/.well-known/` |
| `/dialer/windows/downloads/` | `IVRTOP-Dialer-Setup-x64.exe`, `-arm64.exe` | `windows/artifacts` from the release |
| `/dialer/windows/releases/<stable\|beta>/` | Velopack update feed + `feed-manifest.signed.json` | `windows/artifacts/feed` |

Recommended web server settings: `access_log off` on `/dialer/windows` (the password travels in the query), `Cache-Control: no-store`,
`Referrer-Policy: no-referrer`, HTTPS + HSTS.

## What this means
- Accounts are set up only from a link or by hand. There is no remote revocation or update. A password change means sending a new link,
  which updates the existing account.
- The features that would need a server (contact and history sync across devices, server-side DND/blocking, voicemail list and playback in the app, CDR)
  are not active. The app still works with any SIP PBX: MWI, dialing the voicemail number, BLF through SUBSCRIBE.
- To add a server later: implement `IPbxIntegrationProvider` (already in Core). Nothing else in the app needs to change.
