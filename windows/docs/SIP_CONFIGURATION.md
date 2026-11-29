# SIP configuration

## Account fields (`SipAccount`)
| Field | Default | Notes |
|---|---|---|
| DisplayName / PhoneNumber | — | Display |
| Username / AuthUsername | — | AuthUsername falls back to Username when empty |
| Domain / Registrar / OutboundProxy / Realm / Port | — / domain / — / `*` / default | Registrar without `sip:` is accepted. The proxy gets `;lr` automatically |
| Transport | Auto | Auto / UDP / TCP / TLS (WS/WSS reserved for later) |
| RequireTls | false | When true, the account is bound to the TLS transport only. Never downgraded |
| RegistrationExpirySeconds | 300 | Clamped to 60–3600 |
| KeepAliveSeconds | 15 | UDP keep-alive (CRLF); 0 = off |
| Srtp | Optional | Disabled / Optional / Mandatory (with TLS → secure signaling) |
| Nat / IceEnabled / Stun / Turn | Auto / true / — / — | TURN password lives in DPAPI |
| IpVersion | Auto | IPv4 only / IPv6 preferred / IPv6 only |
| Dtmf | RFC 4733 | INFO / in-band (tonegen in the conference bridge) |
| Codecs | opus > G722 > PCMA > PCMU | G.729 off (licensing) |
| DialFormat | AsTyped | `IsraeliLocal` (+972→0) / `E164` (0→+972) |
| VoicemailNumber / PickupCode / ParkCode | — | Each hides its feature when empty |
| AcceptIncoming / AllowOutgoing / Dnd / IsDefault / ColorHex / RingtoneId | | |

## Auto-detection (simple mode)
`SipAutoDetector`:
1. DNS: A/AAAA + SRV `_sips._tcp`, `_sip._tcp`, `_sip._udp` (DnsQuery_W through the Windows resolver, including VPN split-DNS).
2. Candidates: SRV results first, then defaults 5061/TLS and 5060/TCP, UDP. When `RequireTls` is set, TLS only.
3. Probes: TCP connect (4 s), TLS handshake **with full certificate validation** (6 s), UDP `OPTIONS` (3 s).
4. A **controlled** REGISTER through the real engine, in order TLS → TCP → UDP. **At most 2 attempts.** 401/403 stops at once ("invalid sign-in details").
5. Saves whatever worked (transport, registrar host:port, SRTP).

UI messages: "Locating the PBX…" → "Checking connection settings…" → "Signing in…" → "Account connected and ready" / "Cannot connect" / "Invalid sign-in details".
Technical details are shown in the "Technical details" expander and on the Diagnostics page.

## NAPTR
Windows' DnsQuery doesn't decode NAPTR. Full NAPTR→SRV resolution needs a nameserver passed to PJSIP (`SipEngineOptions.NameServers`), which enables PJSIP's own resolver.
The default is to use SRV through Windows. That covers Asterisk deployments in practice.

## Registration state messages
| Code | State | Behaviour |
|---|---|---|
| 2xx + expires>0 | Registered | Backoff reset |
| 401/407/403 | AuthFailed | Retry once after 30 s, then stop until the user acts |
| 404 | Failed | Stop (user not found) |
| 408/5xx/transport errors | Unreachable | Exponential backoff 2 s → 5 min with jitter |
| Network change / wake from sleep | — | `pjsua_handle_ip_change` + reconnect failed accounts |
