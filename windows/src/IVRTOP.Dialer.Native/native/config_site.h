/*
 * pjproject config_site.h for IVRTOP Dialer (Windows, x64 / ARM64).
 * Copied to <pjproject>/pjlib/include/pj/config_site.h by scripts/build-pjsip.ps1.
 */
#define PJ_CONFIG_WIN32_WMME_DIRECT 0

/* Capacity */
#define PJSUA_MAX_CALLS              8
#define PJSUA_MAX_ACC                16
#define PJSUA_MAX_BUDDIES            256
#define PJSUA_MAX_CONF_PORTS         (PJSUA_MAX_CALLS * 4)
#define PJ_IOQUEUE_MAX_HANDLES       256

/* TLS via Windows Schannel: certificates are validated against the Windows trust store,
   no OpenSSL to ship/patch, and corporate root CAs work automatically. */
#define PJ_HAS_SSL_SOCK              1
#define PJ_SSL_SOCK_IMP              PJ_SSL_SOCK_IMP_SCHANNEL

/* Media */
#define PJMEDIA_HAS_VIDEO            0
#define PJMEDIA_HAS_SRTP             1
#define PJMEDIA_SRTP_HAS_DTLS        0
#define PJMEDIA_HAS_OPUS_CODEC       1   /* requires libopus (BSD) - built by build-pjsip.ps1 */
#define PJMEDIA_HAS_G722_CODEC       1
#define PJMEDIA_HAS_G711_CODEC       1
#define PJMEDIA_HAS_GSM_CODEC        0
#define PJMEDIA_HAS_ILBC_CODEC       0
#define PJMEDIA_HAS_SPEEX_CODEC      0
#define PJMEDIA_HAS_L16_CODEC        0
#define PJMEDIA_HAS_G7221_CODEC      0
/* G.729: NOT enabled. Only link a licensed implementation (see docs/LICENSING.md). */

/* Echo cancellation: WebRTC AEC (bundled in pjproject third_party). Set PJMEDIA_HAS_WEBRTC_AEC3 to 1
   when building third_party/webrtc_aec3 (pjproject >= 2.13) for best quality. */
#define PJMEDIA_HAS_WEBRTC_AEC       1
#define PJMEDIA_HAS_WEBRTC_AEC3      0
#define PJMEDIA_HAS_SPEEX_AEC        1

/* Audio devices: WMME is the battle-tested default on desktop. WASAPI backend can be evaluated
   with PJMEDIA_AUDIO_DEV_HAS_WASAPI=1 (see docs/AUDIO_MANAGEMENT.md). */
#define PJMEDIA_AUDIO_DEV_HAS_WMME   1
#define PJMEDIA_AUDIO_DEV_HAS_WASAPI 0
#define PJMEDIA_AUDIO_DEV_HAS_DSOUND 0

/* Adaptive jitter buffer & PLC are on by default in pjmedia. */
#define PJMEDIA_HAS_PASSTHROUGH_CODECS 0

/* Fail2Ban: PJSIP takes a 401 whose nonce differs from the one it answered as "stale" and retries up to
   PJSIP_MAX_STALE_COUNT times (default 3), so a wrong password sent 4 REGISTERs (and 4 SUBSCRIBEs). With 1, a request
   that was challenged, answered and challenged again fails at once: 2 requests, as on the Mac. Safe because each request
   starts unauthenticated (PJSIP_AUTH_HEADER_CACHING and PJSIP_AUTH_AUTO_SEND_NEXT are 0, and the counter is reset per
   request), so it always answers a fresh challenge and a genuinely stale nonce cannot occur. */
#define PJSIP_MAX_STALE_COUNT        1

/* Release hardening */
#ifndef PJ_LOG_MAX_LEVEL
#  define PJ_LOG_MAX_LEVEL           5
#endif
#define PJ_ENABLE_EXTRA_CHECK        1
