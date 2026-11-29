# SIP engine research

> Note: the research is based on the professional knowledge of the development team and on the projects' public
> documentation up to 2026. No performance or quality measurements have been made yet (see TESTING.md).

## Candidates
| Criterion | **PJSIP (pjsua)** | Linphone SDK (liblinphone) | SIPSorcery (C#) | Commercial (Abto / PortSIP) |
|---|---|---|---|---|
| Language | C (+ PJSUA2 C++) | C/C++ | pure .NET | closed DLL/COM |
| Audio quality | Excellent: Opus, G.722, adaptive JB, PLC, WebRTC AEC/AEC3, NS, AGC | Excellent (AEC, Opus) | Fair; no built-in AEC (needs a separate WebRTC APM) | Good |
| Stability and maturity | Very high (20+ years, MicroSIP, many Android apps) | High | Medium | Varies |
| Asterisk compatibility | Excellent (Asterisk's own SIP stack is built on PJSIP) | Very good | Good | Good |
| TLS / SRTP | TLS (OpenSSL / **Schannel**), SDES-SRTP, DTLS-SRTP | Yes | Yes (DTLS-SRTP mainly for WebRTC) | Yes |
| Multiple calls and accounts | Yes (conference bridge) | Yes | Yes (manual) | Yes |
| Android / iOS | **Yes: same engine on every platform** | Yes | Limited (Xamarin/MAUI) | Partial |
| CPU / memory | Very low | Medium | Medium–high (GC, managed media) | Unknown |
| ARM64 Windows | Yes (MSVC builds) | Yes | Yes | Varies |
| License | **GPLv2 or commercial (Teluu)** | GPLv3 or commercial (Belledonne) | **BSD-3** | Commercial |
| Closed-source distribution | Commercial license required | Commercial license required | Allowed | Allowed with a license |
| Maintenance | C wrapper (~800 lines), our own build | Large SDK | Pure C#, easy | Vendor dependency |

## Existing Windows dialers reviewed
- **MicroSIP:** built on PJSIP (GPL). Proves PJSIP on Windows is stable and lightweight, but its UI is dated (Win32/MFC).
- **Linphone Desktop:** Qt + liblinphone (GPLv3). Rich feature set, but not native WinUI.
- **Zoiper:** proprietary, closed.

## Decision: **PJSIP (pjproject 2.15.x) behind a C wrapper**
1. Best audio quality and stability for business calls, and the closest match to Asterisk (whose SIP stack, chan_pjsip, is PJSIP).
2. **Cross-platform consistency:** the same engine is commonly used on Android and iOS (pjsua2), so registration, NAT and DTMF behaviour stays identical.
   *We could not confirm what the Android app actually uses, because its code was not available. This needs checking.*
3. Lowest CPU and memory use, which matters for an app that runs in the background for days.
4. **Licensing condition:** closed-source distribution requires a **commercial license from Teluu**. Without it, the app must be distributed under GPLv2 (with source code).

### Fallback alternative
If no PJSIP commercial license is obtained: **SIPSorcery** (BSD) behind the same `ISipEngine` interface.
That would require:
- adding acoustic echo cancellation (WebRTC APM through a native wrapper);
- WASAPI audio capture and playback;
- solving Opus (Concentus/managed, or libopus).

The `ISipEngine` abstraction exists to keep the rest of the app engine-independent.

## Codecs
| Codec | Status | License |
|---|---|---|
| Opus | ✅ (libopus 1.5.x) | BSD |
| G.722 | ✅ (pjmedia) | free to use |
| G.711 A/µ | ✅ | free |
| G.729 | ❌ not included | patents expired in 2017, but the common open implementation (bcg729) is GPLv3. Include only with a suitable license or implementation |
