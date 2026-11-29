# Security

## Threat model (summary)
| Asset | Threat | Mitigation |
|---|---|---|
| SIP / TURN passwords | Theft from disk, logs or support bundles | DPAPI (CurrentUser + entropy); never in SQLite or JSON; `LogRedactor` on every log line and support bundle; zeroed after use (`Utf8Arena`, `CryptographicOperations.ZeroMemory`) |
| Setup link (credentials in the URL, by owner decision) | History, logs, forwarding | Page removes the parameters from the address bar; no-referrer; recommend access_log off or `#`; **confirmation before saving**; strict validation; `LogRedactor` removes `pass=`. See AUTO_PROVISIONING.md |
| URI handler | Malicious links | `ActivationParser`/`SetupLink`: length limit, strict validation, password allowed only on setup, https only from `ivr.top/dialer/windows`, **never dials and never saves an account without the user** |
| SIP URI from a link | Header injection | `PhoneNumberNormalizer.ParseSipUri` rejects whitespace, control chars and `<>"\`, and strips `?headers`. The native layer only allows `X-` headers without CR/LF |
| Local API | Malicious local process, browser, CSRF, DNS rebinding | Named pipe, not HTTP. ACL for the current user only, `CurrentUserOnly`, NETWORK deny. Every client needs user approval (dialog shows the process path). Token stored only as a hash. Auto-dial off by default. Rate limit 20/s. 64 KB messages |
| CRM / webhooks | Leaks to untrusted servers | https only, host allow-list, no secrets in templates (only listed variables), HMAC-SHA256 signature (`X-IVRTOP-Signature`) + timestamp against replay |
| TLS | MITM | Schannel with `verify_server = true` (native); default .NET validation in the auto-detector; never "trust all"; no silent downgrade when TLS is required |
| Updates | Malicious updates | Authenticode on every binary + MSIX; feed pinned by an ECDSA signature (`feed-manifest.signed.json`); SHA-256 for every package (Velopack); `AuthenticodeVerifier` pins the publisher CN |
| PBX | Fail2Ban / account lockout | At most 2 auth failures, then stop; at most 2 REGISTERs per auto-detection; native auto-retry disabled |
| Support bundle | Information leak | `LogRedactor` (Authorization, a=crypto, tokens, passwords, Bearer) + size limit |
| CSV export | Formula injection | `CsvEscape` neutralises `= + - @` (except phone numbers) |

## Privileges
- The app runs `asInvoker`. It needs no admin for install (Velopack per-user), registration (HKCU) or daily use.
- MSIX capabilities: `internetClient`, `privateNetworkClientServer`, `microphone`, `runFullTrust`, HID Telephony only.

## Privacy
- `instance.id` is a random UUID. No hardware identifiers.
- No background clipboard or keyboard monitoring. The clipboard is read only on the explicit hotkey.
- Local recording only when the user starts it, with a visible indicator (red icon). Server-side recording is preferred.
- "Delete all my data" (Settings → Privacy) deletes secrets, DB, settings and logs. The uninstaller asks whether to keep data.

## Secrets in development and CI
- No keys in Git (`.gitignore`). Signing uses Azure Trusted Signing via OIDC (no secret) or a PFX in GitHub Secrets.
- `SignatureVerifier.TrustedKeys` holds only **public** keys. The placeholder fails closed until a real key is set.

## Still open
- Penetration test of the Local API.
- Network fuzzing of SIP parsing is mostly delegated to PJSIP. Track its advisories (GitHub Security Advisories for pjproject).
