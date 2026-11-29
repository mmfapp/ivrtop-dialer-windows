# Asterisk 22 / chan_pjsip integration

> None of the scenarios below have been tested yet. TESTING.md has the checklist. **Do not change production settings without explicit approval.**

## Recommended endpoint configuration (pjsip.conf / Realtime)
```ini
[101]
type=endpoint
context=from-internal
disallow=all
allow=opus,g722,alaw,ulaw
transport=transport-tls            ; or transport-udp/tcp
media_encryption=sdes              ; SRTP (SDES) – the app supports optional/mandatory
media_encryption_optimistic=yes    ; when TLS is optional
dtmf_mode=rfc4733
direct_media=no
rtp_symmetric=yes
force_rport=yes
rewrite_contact=yes                ; NAT
ice_support=yes                    ; when ICE is enabled in the profile
send_pai=yes                       ; P-Asserted-Identity → caller ID shown in the app
trust_id_outbound=yes
allow_subscribe=yes                ; BLF / presence
mailboxes=101@default              ; MWI
aors=101
auth=101-auth

[101]
type=aor
max_contacts=5                     ; Windows + Android + iPhone together (call forking)
remove_existing=no
qualify_frequency=30

[101-auth]
type=auth
auth_type=userpass
username=101
password=********
```

## Feature mapping
| Feature | Asterisk mechanism | In the app |
|---|---|---|
| Registration + digest 401/407 | `auth` | PJSIP handles the challenge; Fail2Ban-safe (2 failures, then stop) |
| Several devices on one account | `max_contacts>1`, Dial with `PJSIP_DIAL_CONTACTS(101)` | Every device registers with a distinct `+sip.instance` |
| Answered on another device | Asterisk sends CANCEL with `Reason: SIP;cause=200;text="Call completed elsewhere"` | Recorded as `AnsweredElsewhere` (not "missed") |
| 180 / 183 early media | Progress / Ringing | States `RemoteRinging` / `EarlyMedia`; early-media audio plays |
| Hold / Resume | re-INVITE sendonly / sendrecv | `pjsua_call_set_hold` / `reinvite(UNHOLD)` |
| Blind transfer | REFER | `pjsua_call_xfer` |
| Attended transfer | REFER + Replaces | `pjsua_call_xfer_replaces` |
| BLF | `exten => 101,hint,PJSIP/101` + SUBSCRIBE presence (PIDF) | PresenceManager; notes Ready/On the phone/Ringing/On hold/Unavailable |
| MWI | `mailboxes=` + unsolicited/subscribed NOTIFY | `on_mwi_info` → badge + notification |
| Voicemail | `VoiceMailMain` (e.g. *97) | "Call voicemail"; redirect (302) to the voicemail number on DND or decline-to-voicemail |
| Call pickup / park | feature codes (`*8`, `700`) | `PickupCode`/`ParkCode` in the profile (feature flags) |
| DTMF | RFC 4733 (recommended) / INFO / in-band | Per account |
| Call ID for the CRM | `X-IVRTOP-CallId` or `X-Asterisk-Linkedid` header (via `PJSIP_HEADER(add,…)` in the dialplan) | Stored as `PbxCallId`, used for CDR de-duplication |
| CDR | CEL/CDR → IVRTOP backend | `UpsertFromCdrAsync` merges by Call-ID / unique id |
| ARI / AMI | Not called from the client | Planned through the IVRTOP backend (the PBX provider). The client never holds AMI/ARI credentials |

## Call forking and multiple devices
1. The dialplan rings `${PJSIP_DIAL_CONTACTS(101)}`, so every registered device (Windows, Android, iOS) rings.
2. The first to answer wins. Asterisk sends CANCEL with Reason cause=200 to the rest.
3. The app removes its incoming popup and notification, and records "answered on another device".
4. On exit, the app sends an un-REGISTER (`expires=0`) so the PBX stops forking to it at once.

## NAT
- `rewrite_contact=yes`, `rtp_symmetric=yes`, `force_rport=yes` on the PBX.
- In the app: `allow_contact_rewrite`, keep-alive 15 s (UDP), STUN/ICE/TURN per profile.
- Prefer TLS/TCP: fewer NAT-timeout problems than UDP.
