# Business headsets

## Approach: vendor-neutral HID Telephony
Jabra, Poly (Plantronics), EPOS, Yealink, Logitech Zone and most UC-certified headsets expose a standard **USB HID Telephony** collection
(Usage Page 0x0B, Usage 0x05 Headset). `HidHeadsetService` uses it through `Windows.Devices.HumanInterfaceDevice`, with no vendor SDK:

| Direction | Usage | Action |
|---|---|---|
| Input | 0x0B/0x20 Hook Switch | Off-hook → answer the ringing call; on-hook → hang up |
| Input | 0x0B/0x2F Phone Mute | Toggle mute |
| Output | 0x08/0x17 Off-Hook LED | Call active |
| Output | 0x08/0x18 Ring LED | Ringing |
| Output | 0x08/0x09 Mute LED | Synced with the app's mute state |

## Limitations
- If the vendor's app (Jabra Direct / Poly Lens) holds the device exclusively, `FromIdAsync` returns null and the integration stays off (non-fatal).
- Some models report hook as a toggle and others as an absolute state. The current logic handles the absolute form. **Must be verified with real devices.**
- MSIX: needs the `humaninterfacedevice` capability with `usage:000B 0005` (already in the manifest).
- Bluetooth headsets through a USB dongle usually expose HID. A direct BT connection (HFP) generally does not.

## Optional extensions
Vendor SDKs (Jabra SDK, Poly/HP SDK) can be added later behind the same service, as **optional** plug-ins, never as a required dependency.

Setting: Settings → Integrations → "Headset call control".
