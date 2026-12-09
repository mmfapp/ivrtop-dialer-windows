# web/ – setup page (static, no server)

Upload the contents of `dialer/windows/` to the existing site `ivr.top` under the path `/dialer/windows/`.
Static files only: no Node, database or API.

| Path on ivr.top | Source in the repository |
|---|---|
| `/dialer/windows` (and `/dialer/windows/`) | `dialer/windows/index.html`: the page the customer reaches from `https://ivr.top/dialer/windows?user=XXX&pass=YYY` |
| `/dialer/windows/setup.js` | `dialer/windows/setup.js` |
| `/dialer/windows/landing.css`, `/dialer/windows/favicon.png` | Same design as the Android page (`/dialer/android`); Windows additions at the end of the CSS |
| `/dialer/windows/logo-on-white.png` | `dialer/windows/logo-on-white.png` (original logo) |
| `/dialer/mac` (and `/dialer/mac/`) | `dialer/mac/index.html`: the Mac setup page (`https://ivr.top/dialer/mac?user=XXX&pass=YYY`). It uses the Windows page's `setup.js`, `landing.css`, favicon and logo (upload `dialer/windows/` too). No App Store link yet: add it when the app is published |
| `/dialer/privacy` | `dialer/privacy/index.html`: privacy policy (Microsoft Store "Privacy policy URL"). Replace `SUPPORT_EMAIL` before uploading |
| `/dialer/windows/downloads/` | Installers `IVRTOP-Dialer-Setup-x64.exe` (and later `-arm64.exe`) from `windows/artifacts` |
| `/dialer/windows/releases/<stable\|beta>/` | Velopack update feed from `windows/artifacts/feed/<channel>` |
| `/.well-known/windows-app-web-link` (domain root) | `.well-known/windows-app-web-link`. Holds the Microsoft Store PFN. Upload **after** the Store release (it only affects the Store-installed app) |

All paths in the page are absolute under `/dialer/windows/`, so they work with or without a trailing slash.

## Link format
```
https://ivr.top/dialer/windows?user=101&pass=SECRET
https://ivr.top/dialer/windows?user=101&pass=A&user2=102&pass2=B     several accounts (up to 10)
optional: &domain=HOST  &name=Office  &transport=tls|tcp|udp  &port=5061  &auth=AUTHUSER  &proxy=HOST
(the same with a 2/3/… suffix for extra accounts)
```
Without `domain`, the account connects to **`sip.ivr.top`** (`SetupLink.DefaultDomain` in the app, and also in `setup.js` for display).

## Server log settings (recommended)
The password travels in the query string, so turn off logging on this path. In nginx:
`location /dialer/windows { access_log off; add_header Cache-Control "no-store"; add_header Referrer-Policy "no-referrer"; }`
and the same block for `location /dialer/mac`.
Alternatively, `#` instead of `?` (`/dialer/windows#user=…&pass=…`). The page and the app support both, and the fragment never reaches the server.
