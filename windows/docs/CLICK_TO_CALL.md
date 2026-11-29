# Click to Call

## Supported links
`tel:0501234567` · `tel:+972-3-1234567;ext=55` · `sip:100@sip.ivr.top` · `sips:` · `callto:0501234567` · `ivrtop-dialer://call?number=0501234567`

The number is normalised by `PhoneNumberNormalizer`, which strips spaces, dashes, parentheses and Hebrew bidi marks and keeps `* # +`, `,` pauses and extensions.
The link **fills in** the dialer and brings the window to the front. **Dialing happens only when the user presses the button** (no silent dialing).

## Default handler
Windows doesn't let apps make themselves the default handler for `tel:` (the UserChoice hash is protected). The app:
1. registers as a capable handler (`RegisteredApplications` + `Capabilities\URLAssociations`; in MSIX through the manifest), and
2. under Settings → Integrations → Click-to-Call, opens `ms-settings:defaultapps?registeredAppUser=IVRTOP Dialer` so the **user** chooses.

## Hotkeys
| Default | Action |
|---|---|
| Ctrl+Shift+D | Open the dialer from anywhere |
| Ctrl+Shift+C | **Dial the copied number**: reads the clipboard only now, normalises it and fills it in |
| (optional) Ctrl+Shift+A / H / M / N | Answer / hang up / mute / DND |

Clipboard flow: select a number in any app → Ctrl+C → Ctrl+Shift+C → the dialer opens with the number → Enter.
There is no continuous clipboard or keyboard monitoring.

## Paste inside the app
Ctrl+V on the dialer screen runs a normalised paste. Invalid text shows "The pasted text is not a valid phone number".
