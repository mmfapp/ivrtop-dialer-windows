/*
 * ivrtop_sip.h - Flat C ABI over PJSUA (PJSIP) for the IVRTOP Dialer.
 *
 * Design rules (see windows/docs/NATIVE_INTEROP.md):
 *  - Plain C ABI only (no C++ types cross the boundary) -> stable for P/Invoke on x64 and ARM64.
 *  - All strings are UTF-8, NUL terminated. Strings passed INTO callbacks are only valid for the
 *    duration of the callback: the managed side copies them immediately.
 *  - Callbacks are invoked on PJSIP worker threads, possibly while PJSUA internal locks are held.
 *    The managed side MUST NOT call back into this API synchronously from inside a callback;
 *    it enqueues the event and returns (see SipEventPump in IVRTOP.Dialer.Sip).
 *  - Every exported function registers the calling thread with PJLIB on first use.
 *  - Functions return 0 (PJ_SUCCESS) or a pj_status_t error code; use ivr_strerror() for text.
 *  - Passwords are copied into PJSUA's own pool by pjsua_acc_add/modify; the caller zeroes its copy.
 */
#ifndef IVRTOP_SIP_H
#define IVRTOP_SIP_H

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  ifdef IVRTOP_SIP_EXPORTS
#    define IVR_API __declspec(dllexport)
#  else
#    define IVR_API __declspec(dllimport)
#  endif
#  define IVR_CALL __cdecl
#else
#  define IVR_API
#  define IVR_CALL
#endif

#define IVR_ABI_VERSION 5

/* ---- enums (mirrored in NativeMethods.cs) ---- */
enum ivr_transport { IVR_TP_AUTO = 0, IVR_TP_UDP = 1, IVR_TP_TCP = 2, IVR_TP_TLS = 3 };
enum ivr_srtp      { IVR_SRTP_DISABLED = 0, IVR_SRTP_OPTIONAL = 1, IVR_SRTP_MANDATORY = 2 };
enum ivr_dtmf      { IVR_DTMF_RFC4733 = 0, IVR_DTMF_SIP_INFO = 1, IVR_DTMF_INBAND = 2 };
enum ivr_audio_flags { IVR_AUDIO_EC = 1, IVR_AUDIO_NS = 2, IVR_AUDIO_AGC = 4, IVR_AUDIO_VAD = 8 };
enum ivr_ipver     { IVR_IP_AUTO = 0, IVR_IP_V4 = 1, IVR_IP_V6_PREFERRED = 2, IVR_IP_V6 = 3 };
enum ivr_blf       { IVR_BLF_UNKNOWN = 0, IVR_BLF_AVAILABLE = 1, IVR_BLF_BUSY = 2, IVR_BLF_RINGING = 3, IVR_BLF_OFFLINE = 4, IVR_BLF_HOLD = 5 };

typedef struct ivr_init_config {
    const char *user_agent;
    int         log_level;          /* 0..6 */
    const char *log_file;           /* optional, NULL = callback only */
    int         enable_ipv6;
    int         sip_port;           /* 0 = random (recommended for clients) */
    const char *nameservers;        /* comma separated, optional; enables SRV/NAPTR via PJSIP resolver */
    const char *stun_servers;       /* comma separated, optional */
    int         audio_flags;        /* ivr_audio_flags */
    int         ec_tail_ms;
    int         clock_rate;         /* 0 = 16000 conference bridge */
    int         max_calls;          /* <= PJSUA_MAX_CALLS */
} ivr_init_config;

typedef struct ivr_account_config {
    const char *id_uri;             /* "Display" <sip:user@domain> */
    const char *registrar_uri;      /* sip:domain;transport=tls */
    const char *proxy_uri;          /* optional, sip:proxy;lr */
    const char *auth_username;
    const char *realm;              /* "*" for any */
    const char *password;
    int         transport;          /* ivr_transport: binds account to that transport */
    int         reg_expires;
    int         keep_alive;         /* seconds, 0 = off */
    int         srtp;               /* ivr_srtp */
    int         srtp_secure_signaling; /* 1 = require sips/TLS for SRTP */
    int         ice;
    int         rtcp_mux;
    int         ip_version;         /* ivr_ipver */
    const char *turn_server;        /* host:port, optional */
    const char *turn_username;
    const char *turn_password;
    int         use_stun;
    int         register_on_add;
    int         mwi;
    const char *reg_contact_params; /* optional extra Contact params (e.g. +sip.instance) */
} ivr_account_config;

typedef struct ivr_call_stats {
    char               codec[32];
    int                clock_rate;
    double             rtt_ms;
    double             jitter_ms;
    unsigned           rx_packets;
    unsigned           rx_lost;
    unsigned long long tx_bytes;
    unsigned long long rx_bytes;
    int                srtp_active;
    int                valid;
} ivr_call_stats;

typedef struct ivr_audio_device {
    int  index;
    char name[128];
    char driver[32];
    int  input_count;
    int  output_count;
} ivr_audio_device;

typedef struct ivr_callbacks {
    void (IVR_CALL *on_reg_state)(int acc_id, int code, const char *reason, int expires, int active);
    void (IVR_CALL *on_incoming_call)(int acc_id, int call_id, const char *remote_info, const char *sip_call_id,
                                      const char *asserted_identity, const char *alert_info, const char *pbx_call_id);
    void (IVR_CALL *on_call_state)(int call_id, int state, int last_status, const char *reason,
                                   int has_early_media, const char *sip_call_id, const char *remote_info);
    void (IVR_CALL *on_call_media_state)(int call_id, int media_active, int local_hold, int remote_hold);
    void (IVR_CALL *on_dtmf)(int call_id, int digit);
    /* msg_account: the NOTIFY body's Message-Account value as sent (trimmed, at most 255 bytes), or "" (ABI 5). */
    void (IVR_CALL *on_mwi)(int acc_id, int new_msgs, int old_msgs, const char *msg_account);
    void (IVR_CALL *on_buddy_state)(int buddy_id, int blf_state, const char *note);
    void (IVR_CALL *on_transfer_status)(int call_id, int code, int is_final);
    void (IVR_CALL *on_log)(int level, const char *msg);
} ivr_callbacks;

/* ---- lifecycle ---- */
IVR_API int  IVR_CALL ivr_abi_version(void);
IVR_API const char* IVR_CALL ivr_engine_version(void);
IVR_API int  IVR_CALL ivr_init(const ivr_init_config *cfg, const ivr_callbacks *cb);
IVR_API int  IVR_CALL ivr_shutdown(void);
IVR_API int  IVR_CALL ivr_strerror(int status, char *buf, int buf_len);
IVR_API int  IVR_CALL ivr_handle_ip_change(void);

/* ---- accounts ---- */
IVR_API int  IVR_CALL ivr_account_add(const ivr_account_config *cfg, int *out_acc_id);
IVR_API int  IVR_CALL ivr_account_modify(int acc_id, const ivr_account_config *cfg);
IVR_API int  IVR_CALL ivr_account_remove(int acc_id);
IVR_API int  IVR_CALL ivr_account_set_registration(int acc_id, int renew);

/* ---- calls ---- */
/* headers: optional "Name: value\n" lines. Accepted: X- headers, and one P-Preferred-Identity whose value is
   <sip:...> or <sips:...> (the caller ID the user picked; the PBX uses it only if it trusts the endpoint, Asterisk
   trust_id_inbound=yes). Other lines, control characters and malformed values are dropped. */
IVR_API int  IVR_CALL ivr_call_make(int acc_id, const char *dest_uri, const char *headers, int *out_call_id);
IVR_API int  IVR_CALL ivr_call_answer(int call_id, int code);
IVR_API int  IVR_CALL ivr_call_hangup(int call_id, int code, const char *reason);
IVR_API int  IVR_CALL ivr_call_redirect(int call_id, const char *target_uri);
IVR_API int  IVR_CALL ivr_call_set_hold(int call_id, int hold);
IVR_API int  IVR_CALL ivr_call_send_dtmf(int call_id, const char *digits, int method);
IVR_API int  IVR_CALL ivr_call_transfer(int call_id, const char *dest_uri);
IVR_API int  IVR_CALL ivr_call_transfer_replaces(int call_id, int dest_call_id);
IVR_API int  IVR_CALL ivr_call_set_mute(int call_id, int mute);
IVR_API int  IVR_CALL ivr_call_conference(const int *call_ids, int count, int join);
IVR_API int  IVR_CALL ivr_call_get_stats(int call_id, ivr_call_stats *out);
IVR_API int  IVR_CALL ivr_call_record_start(int call_id, const char *wav_path);
IVR_API int  IVR_CALL ivr_call_record_stop(int call_id);

/* ---- received transfer (REFER), ABI 4 ---- */
/* A REFER received on a call: the PBX or the other side asks us to call target_uri (a SIP URI) instead. Called like
   the other callbacks (enqueue only). The REFER has 202 Accepted and NOTIFY 100 Trying; nothing is dialed until the
   app answers with ivr_call_answer_transfer, after the user chose. */
typedef void (IVR_CALL *ivr_transfer_request_cb)(int call_id, const char *target_uri);
IVR_API int  IVR_CALL ivr_set_transfer_request_handler(ivr_transfer_request_cb cb);
/* accept != 0: put the call on hold and call the target (a new outgoing call, id in *new_call_id, reported as for
   ivr_call_make); its progress goes to the transferor as NOTIFY sipfrag and the transferor ends the first call when
   the target answers. If the new call fails, the first call stays on hold. accept == 0: NOTIFY 603, the call goes on.
   EINVAL when the call has no pending request. */
IVR_API int  IVR_CALL ivr_call_answer_transfer(int call_id, int accept, int *new_call_id);

/* ---- audio ---- */
IVR_API int  IVR_CALL ivr_audio_refresh(void);
IVR_API int  IVR_CALL ivr_audio_dev_count(void);
IVR_API int  IVR_CALL ivr_audio_dev_info(int index, ivr_audio_device *out);
IVR_API int  IVR_CALL ivr_audio_set_devices(int capture_index, int playback_index); /* -1 / -2 = default */
IVR_API int  IVR_CALL ivr_audio_set_processing(int audio_flags, int ec_tail_ms);
IVR_API int  IVR_CALL ivr_audio_capture_level(void); /* 0..255 */
IVR_API int  IVR_CALL ivr_audio_echo_test(int enable);
IVR_API int  IVR_CALL ivr_codec_set_priority(const char *codec_id, int priority); /* 0 = disable */

/* ---- presence / BLF ---- */
IVR_API int  IVR_CALL ivr_buddy_add(const char *uri, int *out_buddy_id);
IVR_API int  IVR_CALL ivr_buddy_remove(int buddy_id);

#ifdef __cplusplus
}
#endif
#endif /* IVRTOP_SIP_H */
