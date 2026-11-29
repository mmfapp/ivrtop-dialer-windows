# Troubleshooting

## Where to look
- Logs: `%LOCALAPPDATA%\IVRTOP\Dialer\logs\dialer-YYYYMMDD.log` (redacted; includes SIP messages at level 4).
- Diagnostics page in the app: engine state, accounts, registration codes, audio devices. "Create support report" (redacted).

## Common problems
| Symptom | Likely cause | Fix |
|---|---|---|
| "Calling engine not started" | `ivrtop_sip.dll` missing or wrong architecture / ABI mismatch | Reinstall; in development, build `ivrtop_sip.vcxproj` for the same platform |
| "Invalid sign-in details" | Wrong password / auth username / realm | Fix in account editing → "Reconnect" (resets the Fail2Ban lockout) |
| "PBX unreachable – retrying" | DNS, firewall, the PBX's Fail2Ban blocked the IP | Diagnostics; ask the PBX admin to check `fail2ban-client status asterisk` |
| Registered but no incoming calls | NAT: the Contact isn't reachable | Prefer TLS/TCP; `rewrite_contact=yes` on the PBX; keep-alive 15 s |
| One-way audio | NAT/RTP | `rtp_symmetric=yes`, `direct_media=no`; enable ICE/STUN; TURN on strict networks |
| Echo | AEC off / speakers + microphone close together | Turn on echo cancellation; use a headset |
| Hear nothing / not heard | Wrong device, or microphone privacy blocked | Settings → Audio (mic meter); Windows: Privacy → Microphone → desktop apps |
| No ring on speakers | Ringer device not set | Settings → Audio → Ringing device → "Test ringer" |
| tel: links don't open the dialer | Not selected as default | Settings → Integrations → "Open default apps" |
| Setup link won't open the app | The browser blocked the prompt / app not installed | Install, then click again; or paste the link into the setup screen |
| "The link was already used" | Someone or something redeemed it | Ask for a new link; check the AuditLog on the server |
| Hotkey doesn't work | Another app took it | The log says "Hotkey … already used"; change it in settings.json |
| Headset buttons do nothing | The vendor app holds the device | Close Jabra Direct / Poly Lens, or turn off the integration |

## Collecting information for Ahavat Israel support
1. Diagnostics → "Create support report" (the file opens in Explorer). Contents are redacted.
2. Time of the problem + number / account.
3. If needed: `asterisk -rx "pjsip set logger on"` on the PBX side at the same time.
