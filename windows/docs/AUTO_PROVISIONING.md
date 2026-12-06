# Account setup with a link

No server and no database. The link itself carries the details:

```
https://ivr.top/dialer/windows?user=101&pass=SECRET
```

## Customer flow
```
Customer clicks the link
   │
   ├─ App installed as MSIX ──► Windows opens the app directly (App URI Handler for ivr.top)
   │
   └─ Otherwise ──► the browser opens the static page ivr.top/dialer/windows (web/dialer/windows)
         │  shows "these accounts will be added", removes the details from the address bar,
         │  and passes the same parameters to the app: ivrtop-dialer://setup?user=…&pass=…
         │  (the browser asks "Open IVRTOP Dialer?" and the customer approves)
         │  not installed yet? "Download for Windows" button → install → click again
         ▼
App: ActivationParser + SetupLink validate every field
   → setup screen with a confirmation card: "Add these accounts to this computer?" (name + user@domain)
   → Confirm: password → DPAPI, account → SQLite
   → when no transport is given: auto-detection (TLS → TCP → UDP, at most 2 REGISTERs)
   → registration → "Account connected and ready" → dialer
```
The customer can also paste the link into the setup screen ("Setup link" field). The https link, the `ivrtop-dialer://` link
and a bare `user=…&pass=…` string all work.

## Automatic setup after a Microsoft Store install (MSIX only)
The Windows counterpart of Google Play's Install Referrer. The only server call in the setup flow; approved by the owner
(2026-12-06) as an exception to CLAUDE.md rule 9 for this feature only.
```
Setup page sends the customer to the Store with &cid=<code>   (24 chars [A-Za-z0-9], single-use, valid 48 h, not a password)
   → Store installs the MSIX → customer opens the app (normal launch = OpenMain)
   → StoreInstallSetup (App/Services), after the window is shown, only when:
        PACKAGED build · AppSettings.StoreInstallCodeHandled == false · no accounts
        (accounts already exist → the flag is set to true and nothing else happens)
   → campaign ID: StoreContext.GetDefault() + InitializeWithWindow
        → GetStoreProductForCurrentAppAsync → SKU with IsInUserCollection → CollectionData.CampaignId
        → otherwise GetAppLicenseAsync → ExtendedJsonData → "customPolicyField1"
   → code must match ^[A-Za-z0-9]{24}$ (StoreInstallCode.IsValidCode), otherwise stop
   → POST https://ivr.top/pbx/api/dialer-install/redeem  {"code":"…"}   (own HttpClient, 15 s timeout, 64 KB max answer)
        200 → {"ok":true,"setup":"u=..&p=..&name=.."}     404 → invalid, already used or expired
   → any HTTP answer: StoreInstallCodeHandled = true · network failure/timeout: unchanged, retried on the next launch
   → setup → SetupLink.ReadParameters + TryParse → ActivationRouter.HandleAsync(Setup, source "store")
   → the usual confirmation card: nothing is saved until the user confirms
```
- The code and the server's answer are never logged (only "redeemed" / "not redeemed" / exception type names).
  `LogRedactor` also scrubs `cid=` from URLs.
- Pure logic (code check, request body, license JSON, answer parsing) is in `Core/Activation/StoreInstallCode.cs`
  with unit tests (`StoreInstallCodeTests`).
- If the Store gives no code (sideloaded MSIX, Store link without `cid`), nothing happens and the flag stays false;
  the Store is asked again on each launch until an account exists.

## Parameters
| Parameter | Required | Notes |
|---|---|---|
| `user` (`u`) | ✅ | Username / extension |
| `pass` (`p`) | ✅ | Password |
| `domain` (`d`) | — | Default `sip.ivr.top` (`SetupLink.DefaultDomain`). `host:port` is accepted |
| `name` (`n`) | — | Display name of the account |
| `auth` (`a`) | — | Authentication username, when it differs from user |
| `transport` (`t`) | — | `auto` (default: auto-detection) / `tls` / `tcp` / `udp` |
| `port`, `proxy` | — | |

## Several accounts on the same computer
- **Every link adds** its accounts to the ones already there. Sending a customer a second link adds a second account.
- A link for a **user@domain that already exists** updates that account (for example after a password change) instead of creating a duplicate.
  The confirmation card marks it with "Updates existing account".
- Several accounts in **one link**: suffix 2…10 → `?user=101&pass=A&user2=102&pass2=B`.
  Extra accounts without `domainN` inherit the first account's `domain`. The same account twice in one link is counted once.
- The first account on the computer becomes the default. Everything else (default account, colour, enable/disable) is in the Accounts screen.

## Security (by the owner's decision: credentials in the URL)
The password appears in the link, so it can be seen in browser history and anywhere the link was sent (SMS/WhatsApp/email). Mitigations:
- The page removes the parameters from the address bar on load (`history.replaceState`), and the app clears the field after a paste.
- `Referrer-Policy: no-referrer`, `noindex`, a strict CSP, and the page makes no network requests.
- Recommended: turn off access logging for `/dialer/windows` on the web server (web/README.md), or use `#` instead of `?`
  (`/dialer/windows#user=…&pass=…`). Both are supported, and the fragment never reaches the server.
- Every field is validated strictly (host, user without `<>"@:;`, password ≤128 with no control characters, port 1–65535).
- **Nothing is saved without the user's confirmation**, so a malicious link can't add an account silently.
- `LogRedactor` removes `pass=` / `p=` from any log line.
- Known limitation: in the EXE route the password also appears briefly on the process command line (`--uri "ivrtop-dialer://…"`).
