# UI/UX specification

## Display modes
| Mode | Window | Contents |
|---|---|---|
| Full | `MainWindow` (1120×760 default, min 420×560) | Custom title bar (logo, connection status, DND, compact switch) · NavigationView: Dialer, Contacts, Favorites, Recent calls (missed badge), Voicemail (badge), Extensions, Accounts; footer: Diagnostics, Settings · call panel 380px on the side |
| Compact | `CompactWindow` (380×640, optionally always on top) | Status, account picker, DND, pin, expand · number field + call · suggestions · keypad · active call panel |
| Tray | `TrayIconService` | State icon, left click = open/hide, menu: open dialer, new call, recent calls, contacts, accounts, DND, reconnect, settings, exit |
| Incoming popup | `IncomingCallWindow` (380×190) | Picture/initials, name, number (LTR), account + colour; silence / voicemail / decline / answer. **Shown without activation, so it never steals focus.** Position configurable; multiple popups stack |

## Dialer screen
- Real TextBox (typing, selection, paste, Narrator) + a large keypad with Latin and Hebrew letters; long-press 0 → `+`.
- Enter = call; Esc = clear; Backspace or long-press backspace = clear all; Ctrl+V = normalised paste; Ctrl+Shift+C = copy.
- Empty field + Call → fills in the last number dialled (the user presses again: no automatic dialing).
- Live suggestions: T9 contacts (Hebrew/English) + numbers from history (debounce 120 ms). Clicking a suggestion fills it in only.
- Emergency note: "Do not rely on this app for emergency calls".

## Active call panel
Picture, name, number, account, duration, state (live region), SRTP lock, 4 quality bars (tooltip: codec, RTT, jitter, loss, bitrate, MOS).
Actions: mute, hold, keypad (DTMF + sent digits), transfer (blind / consult / complete), add call, merge (when there are 2+ calls), record (when allowed), hang up.
Multiple calls: a list at the top; clicking one swaps to it (the others go on hold automatically).
Actions the PBX doesn't support (feature flags) are hidden.

## Setup (first run)
Brand background, logo, "Welcome", a "Setup link" field + Continue → a confirmation card listing the accounts to add ("Updates existing account" badge), Confirm/Cancel, progress and status messages, and a link to manual setup.

## Settings (Windows 11 style)
SettingsCard/Expander grouped: General · Calls (DND, blocking, hotkeys) · Audio (devices, ringer, AEC/NS/AGC, tests, live mic meter) · Integrations (Click-to-Call, CRM, Local API, headsets) · Privacy · About (version, updates, beta channel, logs, licenses, ivr.top).
Every change is saved immediately.

## States and messages
- Error messages are in plain language ("The account is not connected yet"). Technical detail lives on the Diagnostics page.
- Empty states have an icon and short text on every list.
