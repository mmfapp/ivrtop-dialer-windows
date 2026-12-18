/*
 * ivrtop_sip_baresip.c - the IVRTOP flat C ABI (ivrtop_sip.h) implemented over baresip/libre (BSD-3-Clause).
 *
 * SPIKE STATUS (2026-12-06): engine prototype for the macOS app (docs/MACOS_PLAN.md). Built and run on Windows first,
 * because SIP behaviour is the same on every platform. Not yet tested against the PBX.
 *
 * Threading
 *  - One engine thread runs libre's re_main(). Every baresip object lives on that thread.
 *  - API functions called from other threads take the loop lock with re_thread_enter()/re_thread_leave().
 *  - Callbacks run on the engine thread while that lock is held. The caller must only ENQUEUE inside a callback and
 *    never call back into this API synchronously (same rule as the PJSIP wrapper; re_thread_enter would deadlock).
 *
 * Fail2Ban (CLAUDE.md rule 6)
 *  - libre's sipreg retries a failed REGISTER on its own (30 s .. 30 min backoff). We stop that: after every
 *    REGISTER failure the account's registration client is destroyed (ua_stop_register). The destructor cancels the
 *    retry timer and, because the account is not registered, sends nothing. RegistrationManager owns all retries,
 *    exactly like reg_retry_interval = 0 in the PJSIP build.
 *  - Successful registrations still refresh on their own (as PJSIP does).
 *  - SUBSCRIBE (BLF, MWI) authenticates with the same password: see "subscriptions" below and
 *    mac/patches/re-sipsub-auth.patch. A rejected REGISTER or SUBSCRIBE stops all of the account's subscriptions.
 *  - Unsolicited MWI (a NOTIFY without SUBSCRIBE) is taken through mac/patches/re-sipevent-unsolicited.patch; it sends
 *    no request.
 *  - A manual REGISTER on a registered account sends no un-REGISTER first (mac/patches/re-sipreg-keep-binding.patch).
 *  - A received REFER is not followed until the user chooses (ivr_call_answer_transfer; mac/patches/baresip-refer-ask.patch
 *    keeps the call established meanwhile). Its target must be a SIP URI and never weakens the account's transport.
 *
 * Secrets: the password never goes into the AOR string or any log. It is passed with account_set_auth_pass().
 */
#define IVRTOP_SIP_EXPORTS 1
#include "ivrtop_sip.h"

#include <string.h>
#include <stdio.h>
#include <stdlib.h>
#include <ctype.h>
#include <math.h>
#include <re.h>
#include <rem.h>
#define DEBUG_MODULE "ivr"
#define DEBUG_LEVEL 4
#include <re_dbg.h>
#include <baresip.h>

#define IVR_MAX_ACCOUNTS 16
#define IVR_MAX_CALLS    16
#define IVR_AOR_MAX      2048
#define IVR_MAX_BUDDIES  128
#define IVR_MAX_DEVS     64

#if defined(_WIN32)
#  define IVR_AUDIO_DRIVER "wasapi"
#else
#  define IVR_AUDIO_DRIVER "coreaudio"
#endif

/* error codes (positive errno values, like libre; 0 = success) */
#define IVR_E_NOT_INIT   ENODEV
#define IVR_E_NOTSUP     ENOSYS

/* implemented per platform: ivr_sysroots_win.c / ivr_sysroots_apple.c */
int ivr_load_system_roots(struct tls *tls);

/* added to libre by mac/patches/re-sipsub-auth.patch: releasing the subscription afterwards sends no un-SUBSCRIBE */
void sipsub_ivr_forget(struct sipsub *sub);
/* mac/patches/re-sipevent-unsolicited.patch: out-of-dialog NOTIFY hook */
/* mac/patches/re-sipreg-keep-binding.patch: replace a registered client without un-REGISTER */
extern bool sipreg_ivr_keep_binding;
extern bool (*sipevent_ivr_notify_h)(struct sip *sip, const struct sip_msg *msg, const struct sipevent_event *event);
static bool unsolicited_notify_handler(struct sip *sip, const struct sip_msg *msg, const struct sipevent_event *event);

typedef struct ivr_acc {
    int        used;
    struct ua *ua;
    int        regint;
    int        unregistering;
    struct tmr stop_tmr;
    int            subs_blocked;    /* the PBX rejected the credentials: no SUBSCRIBE until a REGISTER succeeds */
    struct sipsub *mwi_sub;         /* "message-summary" subscription (RFC 3842) */
    struct tmr     mwi_tmr;
    int            mwi_failc;
    int            mwi_queued;      /* waiting for its SUBSCRIBE slot */
    int            mwi_unsupported; /* 404 / 405 / 489: the PBX has no mailbox for us; not asked again */
} ivr_acc;

typedef struct ivr_call {
    int          used;
    struct call *call;
    int          acc_id;
    int          state;        /* last reported pjsip_inv_state-compatible value */
    int          local_hold;
    int          muted;
    int          early_media;  /* 183 seen */
    int          hangup_code;  /* status we sent on a local hang-up, 0 = none */
    int          xfer_rx;      /* a REFER was received: transfer failures on this call are not ours to report */
    int          xfer_pending; /* waiting for the user (ivr_call_answer_transfer) */
    char         xfer_target[300]; /* "<sip:...>" as it will be dialed */
    struct tmr   hold_tmr;     /* a hold waits for queued DTMF digits (ivr_call_set_hold) */
    int          hold_pending;
    int          hold_wait;    /* polls so far */
} ivr_call;

/* BLF over the SIP "presence" event package (PIDF), like the PJSIP build (Asterisk res_pjsip_exten_state). */
typedef struct ivr_buddy {
    int            used;
    char           uri[256];
    struct sipsub *sub;
    struct tmr     tmr;          /* resubscribe timer */
    int            failc;
    int            auth_failed;  /* 401/403/407: no retry until the next successful REGISTER (Fail2Ban) */
    int            state;        /* last reported ivr_blf */
    int            acc;          /* account of the current subscription, -1 = none */
    int            queued;       /* waiting for its SUBSCRIBE slot */
} ivr_buddy;

/* one entry per input or output device of the platform driver (a snapshot; see ivr_audio_refresh) */
typedef struct ivr_dev {
    char name[128];              /* driver device name: what the driver module expects (wasapi: endpoint id) */
    int  input;                  /* 1 = capture, 0 = playback */
    int  channels;
} ivr_dev;

/* call states, same numbers as pjsip_inv_state (the managed side maps them) */
enum { ST_NULL = 0, ST_CALLING = 1, ST_INCOMING = 2, ST_EARLY = 3, ST_CONNECTING = 4, ST_CONFIRMED = 5, ST_DISCONNECTED = 6 };

static ivr_callbacks g_cb;
static ivr_transfer_request_cb g_xfer_cb;   /* ABI 4: a received REFER waits for the user */
static ivr_acc       g_acc[IVR_MAX_ACCOUNTS];
static ivr_call      g_call[IVR_MAX_CALLS];
static ivr_buddy     g_buddy[IVR_MAX_BUDDIES];
static ivr_dev       g_dev[IVR_MAX_DEVS];
static int           g_dev_count;
static int           g_audio_flags;          /* ivr_audio_flags: IVR_AUDIO_EC turns the echo canceller on */
static void          audio_processing_apply(void);
#ifdef IVR_SPIKE_TRACE
static void          test_echo_register(int on);
#endif
static void          buddies_kick(void);
static void          mwi_kick(int a);
static void          subs_block(int a);
static void          buddy_queue(ivr_buddy *b);
static struct sipsub *subs_drop(struct sipsub *sub);
static thrd_t        g_thread;
static mtx_t         g_start_mtx;
static mtx_t         g_rec_mtx;     /* call recording (below): the audio threads and the API */
static mtx_t         g_dtmf_mtx;    /* in-band DTMF (below): the same */
static mtx_t         g_conf_mtx;    /* conference (below): the same */
static cnd_t         g_start_cnd;
static int           g_started;     /* 0 = starting, 1 = running, -1 = failed */
static int           g_start_err;
static volatile int  g_running;
static char          g_conf[2048];
static char          g_ua_name[128];
static struct log    g_log;
static struct mqueue *g_wake;       /* wakes the engine loop after an API thread started a timer */

/* The engine loop sleeps until its next timer or socket event: a timer started from an API thread (under
   re_thread_enter) would wait for that. Call after such a tmr_start. */
static void engine_wake(void)
{
    if (g_wake) (void)mqueue_push(g_wake, 0, NULL);
}

static void wake_handler(int id, void *data, void *arg)
{
    (void)id; (void)data; (void)arg;   /* waking up is all it is for: due timers run next */
}

/* ------------------------------------------------------------------ helpers */

static void echo_stop(void);             /* microphone level and echo test, below */
static void level_filter_register(int on);
static void rec_filter_register(int on); /* call recording, below */
static void rec_close(int call_id);
static void inband_filter_register(int on); /* in-band DTMF, below */
static void inband_clear(int call_id);
static void conf_filter_register(int on); /* conference, below */
static void conf_leave(int call_id);
static int  inband_busy(int call_id);      /* in-band digits still queued */

static void emit_log(int level, const char *msg)
{
    if (g_cb.on_log && msg) g_cb.on_log(level, msg);
}

static void log_handler(uint32_t level, const char *msg)
{
    /* baresip: 0 debug, 1 info, 2 warn, 3 error  ->  our 0..6 scale (1 error .. 5 trace) */
    int lv = level >= 3 ? 1 : level == 2 ? 2 : level == 1 ? 4 : 5;
    emit_log(lv, msg);
}

static void dbg_handler(int level, const char *p, size_t len, void *arg)
{
    char buf[1024];
    (void)arg;
    if (len >= sizeof(buf)) len = sizeof(buf) - 1;
    memcpy(buf, p, len);
    buf[len] = 0;
    emit_log(level <= DBG_WARNING ? 2 : 5, buf);
}

static int acc_index(const struct ua *ua)
{
    for (int i = 0; i < IVR_MAX_ACCOUNTS; i++)
        if (g_acc[i].used && g_acc[i].ua == ua) return i;
    return -1;
}

static int call_index(const struct call *call)
{
    for (int i = 0; i < IVR_MAX_CALLS; i++)
        if (g_call[i].used && g_call[i].call == call) return i;
    return -1;
}

/* The target of a received REFER, as it will be dialed ("<sip:...>"), from the Refer-To value. A SIP URI only (no
   password, nothing that could end the header); a transport parameter must be the account's, and the account's is
   added when the target has none, so the new call never uses a weaker transport than the account (TLS stays TLS). */
static int refer_target(struct call *call, const char *val, char *out, size_t outsz)
{
    struct sip_addr addr;
    struct pl pl, tp, atp = PL_INIT;
    const struct pl tname = PL("transport");
    const struct uri *luri = account_luri(ua_account(call_get_ua(call)));
    size_t base;
    const char *q;
    int add, n;

    if (!val || !*val) return EINVAL;
    pl_set_str(&pl, val);
    if (sip_addr_decode(&addr, &pl)) return EINVAL;
    if (pl_strcasecmp(&addr.uri.scheme, "sip") && pl_strcasecmp(&addr.uri.scheme, "sips")) return EINVAL;
    if (!pl_isset(&addr.uri.host) || addr.auri.l > 256) return EINVAL;
    if (pl_isset(&addr.uri.user) && memchr(addr.uri.user.p, ':', addr.uri.user.l)) return EINVAL;   /* user:password */
    for (size_t i = 0; i < addr.auri.l; i++) {
        unsigned char ch = (unsigned char)addr.auri.p[i];
        if (ch <= 0x20 || ch == 0x7f || ch == '<' || ch == '>' || ch == '"') return EINVAL;
    }
    if (luri) (void)uri_param_get(&luri->params, &tname, &atp);
    if (0 == uri_param_get(&addr.uri.params, &tname, &tp)) {
        if (pl_isset(&atp) && pl_casecmp(&tp, &atp)) return EPROTO;   /* e.g. ;transport=udp on a TLS account */
        add = 0;
    }
    else add = pl_isset(&atp);
    q = memchr(addr.auri.p, '?', addr.auri.l);          /* URI headers (Replaces) come after the parameters */
    base = q ? (size_t)(q - addr.auri.p) : addr.auri.l;
    n = snprintf(out, outsz, "<%.*s%s%.*s%.*s>", (int)base, addr.auri.p, add ? ";transport=" : "",
                 add ? (int)atp.l : 0, add ? atp.p : "", (int)(addr.auri.l - base), addr.auri.p + base);
    return (n < 0 || (size_t)n >= outsz) ? EINVAL : 0;
}

static int call_slot_new(struct call *call, int acc_id)
{
    echo_stop();   /* a call takes the audio devices: the echo test ends */
    for (int i = 0; i < IVR_MAX_CALLS; i++) {
        if (!g_call[i].used) {
            memset(&g_call[i], 0, sizeof(g_call[i]));
            g_call[i].used = 1;
            g_call[i].call = call;
            g_call[i].acc_id = acc_id;
            return i;
        }
    }
    return -1;
}

static struct call *call_get(int call_id)
{
    if (call_id < 0 || call_id >= IVR_MAX_CALLS || !g_call[call_id].used) return NULL;
    return g_call[call_id].call;
}

/* "401 Unauthorized" -> 401; error text without a number -> 408 (transport failure, like PJSIP) */
static int code_from_text(const char *txt)
{
    int code = 0;
    if (txt && sscanf(txt, "%d", &code) == 1 && code >= 100 && code <= 699) return code;
    return 408;
}

static const char *reason_from_text(const char *txt)
{
    if (!txt) return "";
    while (*txt >= '0' && *txt <= '9') txt++;
    while (*txt == ' ') txt++;
    return txt;
}

static int engine_ready(void)
{
    return g_running && g_started == 1;
}

/* ------------------------------------------------------------------ registration */

static void stop_reg_handler(void *arg)
{
    ivr_acc *a = arg;
    if (a->used && a->ua) ua_stop_register(a->ua);
}

static void report_call_state(int id, int state, int code, const char *reason)
{
    struct call *c = g_call[id].call;
    char remote[512] = "";
    const char *peer = c ? call_peeruri(c) : NULL;
    const char *name = c ? call_peername(c) : NULL;

    g_call[id].state = state;
    if (name && *name) snprintf(remote, sizeof(remote), "\"%s\" <%s>", name, peer ? peer : "");
    else if (peer) snprintf(remote, sizeof(remote), "<%s>", peer);

    if (g_cb.on_call_state)
        g_cb.on_call_state(id, state, code, reason ? reason : "", g_call[id].early_media,
                           c && call_id(c) ? call_id(c) : "", remote);
}

/*
 * Status code + reason for DISCONNECTED, the way pjsua reports them (CallStateMachine maps 486/600 busy, 408/480 no answer,
 * 603 rejected, 487 cancelled). baresip's CALL_CLOSED text is "486 Busy Here" for a final SIP response, or an errno text:
 * libre reports a BYE from the peer as ECONNRESET ("connection reset"), which is a normal end of the call.
 */
static void closed_status(int id, const char *txt, int *code, const char **reason)
{
    int n = 0;
    ivr_call *k = &g_call[id];

    if (txt && sscanf(txt, "%d", &n) == 1 && n >= 300 && n <= 699) {   /* final SIP failure response */
        *code = n;
        *reason = reason_from_text(txt);
    }
    else if (k->hangup_code) {                                          /* we hung up */
        *code = k->hangup_code;
        *reason = k->hangup_code == 200 ? "Normal call clearing" : k->hangup_code == 487 ? "Request Terminated"
                : (txt && *txt ? txt : "");
    }
    else if (k->call && !call_is_outgoing(k->call) && k->state != ST_CONFIRMED && k->state != ST_CONNECTING) {
        /* unanswered incoming call ended by the caller's CANCEL (libre: ECONNRESET). baresip appends the CANCEL's
           Reason header after a comma; keep it, CallStateMachine looks for "completed elsewhere" / "cause=200". */
        const char *rh = txt ? strchr(txt, ',') : NULL;
        *code = 487;
        *reason = rh && rh[1] ? rh + 1 : "Request Terminated";
    }
    else if (k->state == ST_CONFIRMED || k->state == ST_CONNECTING) {    /* peer sent BYE (ECONNRESET) */
        *code = 200;
        *reason = "Normal call clearing";
    }
    else {                                                              /* timeout / transport error before answer */
        *code = 408;
        *reason = txt && *txt ? txt : "Request Timeout";
    }
}

/* INVITE headers the app needs (the same ones the Windows layer reads). baresip copies the headers named by
   ua_add_xhdr_filter() from an incoming INVITE into the call (ua_accept -> call_set_custom_hdrs); they are only read
   back by us and are never sent in our responses (call.c reads custom_hdrs only for an outgoing INVITE). */
static const char *const k_incoming_hdrs[] = {
    "P-Asserted-Identity", "Remote-Party-ID", "Alert-Info", "X-IVRTOP-CallId", "X-Asterisk-Linkedid"
};

/* The value of one copied INVITE header, or "" (truncated to the buffer). */
static void incoming_hdr(const struct call *call, const char *name, char *buf, size_t size)
{
    const struct list *hdrs = call_get_custom_hdrs(call);
    struct le *le;
    buf[0] = '\0';
    if (!hdrs) return;
    LIST_FOREACH(hdrs, le) {
        const struct sip_hdr *h = le->data;
        if (h && !pl_strcasecmp(&h->name, name)) {
            (void)pl_strcpy(&h->val, buf, size);
            return;
        }
    }
}

static void event_handler(enum bevent_ev ev, struct bevent *event, void *arg)
{
    struct ua   *ua   = bevent_get_ua(event);
    struct call *call = bevent_get_call(event);
    const char  *txt  = bevent_get_text(event);
    int a, id;
    (void)arg;

    if (!ua && call) ua = call_get_ua(call);
    a = acc_index(ua);

    switch (ev) {

    case BEVENT_REGISTER_OK:
        if (a < 0) break;
        if (g_acc[a].unregistering || !ua_isregistered(ua)) {
            g_acc[a].unregistering = 0;
            if (g_cb.on_reg_state) g_cb.on_reg_state(a, code_from_text(txt), reason_from_text(txt), 0, 0);
        }
        else {
            if (g_cb.on_reg_state) g_cb.on_reg_state(a, code_from_text(txt), reason_from_text(txt), g_acc[a].regint, 1);
            g_acc[a].subs_blocked = 0;   /* the PBX accepted the credentials */
            buddies_kick();   /* registered: start BLF subscriptions that are waiting (and clear auth stops) */
            mwi_kick(a);
        }
        break;

    case BEVENT_REGISTER_FAIL:
        if (a < 0) break;
        g_acc[a].unregistering = 0;
        if (g_cb.on_reg_state) g_cb.on_reg_state(a, code_from_text(txt), reason_from_text(txt), 0, 0);
        {
            int code = code_from_text(txt);
            if (code == 401 || code == 403 || code == 407) subs_block(a);   /* stop its subscriptions too */
        }
        /* Fail2Ban: no automatic retry. Stop after this handler returns (we are inside sipreg's response handler). */
        tmr_start(&g_acc[a].stop_tmr, 0, stop_reg_handler, &g_acc[a]);
        break;

    case BEVENT_CALL_INCOMING:
        if (!call) break;
        id = call_slot_new(call, a);
        if (id < 0) {               /* no free slot: busy */
            ua_hangup(ua, call, 486, "Busy Here");
            break;
        }
        g_call[id].state = ST_INCOMING;
        if (g_cb.on_incoming_call) {
            char remote[512], pai[256], alert[256], pbx[128];
            const char *peer = call_peeruri(call), *name = call_peername(call);
            if (name && *name) snprintf(remote, sizeof(remote), "\"%s\" <%s>", name, peer ? peer : "");
            else snprintf(remote, sizeof(remote), "<%s>", peer ? peer : "");
            /* as ivrtop_sip.c on Windows: PAI, else Remote-Party-ID; Alert-Info; our PBX call id, else Asterisk's linkedid */
            incoming_hdr(call, "P-Asserted-Identity", pai, sizeof(pai));
            if (!pai[0]) incoming_hdr(call, "Remote-Party-ID", pai, sizeof(pai));
            incoming_hdr(call, "Alert-Info", alert, sizeof(alert));
            incoming_hdr(call, "X-IVRTOP-CallId", pbx, sizeof(pbx));
            if (!pbx[0]) incoming_hdr(call, "X-Asterisk-Linkedid", pbx, sizeof(pbx));
            g_cb.on_incoming_call(a, id, remote, call_id(call) ? call_id(call) : "", pai, alert, pbx);
        }
        break;

    case BEVENT_CALL_OUTGOING:
        id = call_index(call);
        if (id >= 0) report_call_state(id, ST_CALLING, 0, "");
        break;

    case BEVENT_CALL_RINGING:
        id = call_index(call);
        if (id >= 0) report_call_state(id, ST_EARLY, 180, "Ringing");
        break;

    case BEVENT_CALL_PROGRESS:
        id = call_index(call);
        if (id >= 0) { g_call[id].early_media = 1; report_call_state(id, ST_EARLY, 183, "Session Progress"); }
        break;

    case BEVENT_CALL_ANSWERED:
        /* baresip also emits this for the 2xx of a re-INVITE while a call is not "established" (the hold sent when
           following a received REFER): an answered call does not go back to connecting */
        id = call_index(call);
        if (id >= 0 && g_call[id].state != ST_CONFIRMED) report_call_state(id, ST_CONNECTING, 200, "OK");
        break;

    case BEVENT_CALL_ESTABLISHED:
        id = call_index(call);
        if (id >= 0) {
            report_call_state(id, ST_CONFIRMED, 200, "OK");
            if (g_cb.on_call_media_state) g_cb.on_call_media_state(id, 1, g_call[id].local_hold, 0);
        }
        break;

    case BEVENT_CALL_HOLD:
    case BEVENT_CALL_RESUME:
        id = call_index(call);
        if (id >= 0 && g_cb.on_call_media_state)
            g_cb.on_call_media_state(id, 1, g_call[id].local_hold, ev == BEVENT_CALL_HOLD);
        break;

    case BEVENT_CALL_DTMF_START:
        id = call_index(call);
        if (id >= 0 && g_cb.on_dtmf && txt && *txt) g_cb.on_dtmf(id, (unsigned char)txt[0]);
        break;

    case BEVENT_CALL_TRANSFER:
        /* A REFER was received (baresip answered 202 and NOTIFY 100). Nothing is dialed here: the app asks the user
           and answers with ivr_call_answer_transfer. */
        id = call_index(call);
        if (id < 0) break;
        g_call[id].xfer_rx = 1;
        g_call[id].xfer_pending = 0;
        {
            int e = refer_target(call, txt, g_call[id].xfer_target, sizeof(g_call[id].xfer_target));
            if (e || !g_xfer_cb) {
                emit_log(2, e ? "received REFER refused: the target is not a usable SIP URI for this account\n"
                              : "received REFER refused: no handler\n");
                (void)call_notify_sipfrag(call, 603, "Declined");
                break;
            }
            g_call[id].xfer_pending = 1;
            {
                char shown[300];   /* without the angle brackets */
                size_t l = strlen(g_call[id].xfer_target);
                snprintf(shown, sizeof(shown), "%.*s", (int)(l - 2), g_call[id].xfer_target + 1);
                g_xfer_cb(id, shown);
            }
        }
        break;

    case BEVENT_CALL_TRANSFER_FAILED:
        id = call_index(call);
        if (id < 0) break;
        if (g_call[id].xfer_rx) {
            /* about a REFER we received: the transferor gave up (or the request expired) before the user chose, or
               the call we made for it failed (that call reports its own end; this one stays, on hold) */
            if (g_call[id].xfer_pending) {
                g_call[id].xfer_pending = 0;
                if (g_xfer_cb) g_xfer_cb(id, "");   /* withdrawn */
            }
            break;
        }
        if (g_cb.on_transfer_status) g_cb.on_transfer_status(id, code_from_text(txt), 1);
        break;

    case BEVENT_CALL_CLOSED:
        id = call_index(call);
        if (id >= 0) {
            int code;
            const char *reason;
            /* A blind transfer we sent was accepted (NOTIFY with a 2xx sipfrag): baresip closes the call itself, with
               this text (call.c sipsub_notify_handler). Report the final 2xx first, as pjsua's on_call_transfer_status
               does on Windows, so the app records the call as transferred. */
            if (txt && strcmp(txt, "Call transfered") == 0 && g_cb.on_transfer_status)
                g_cb.on_transfer_status(id, 200, 1);
            closed_status(id, txt, &code, &reason);
            tmr_cancel(&g_call[id].hold_tmr);
            g_call[id].hold_pending = 0;
            rec_close(id);          /* the WAV gets its sizes now */
            inband_clear(id);
            conf_leave(id);
            report_call_state(id, ST_DISCONNECTED, code, reason);
            g_call[id].used = 0;    /* baresip frees the call right after this event */
            g_call[id].call = NULL;
        }
        break;

    default:
        break;
    }
}

/* ------------------------------------------------------------------ engine thread */

static int engine_thread(void *arg)
{
    struct config *cfg;
    int err;
    (void)arg;

    err = libre_init();
    if (err) goto out;

    err = mqueue_alloc(&g_wake, wake_handler, NULL);
    if (err) goto out;
    sipevent_ivr_notify_h = unsolicited_notify_handler;

    dbg_init(DBG_WARNING, DBG_NONE);
    dbg_handler_set(dbg_handler, NULL);
    g_log.h = log_handler;
    log_register_handler(&g_log);
    log_enable_stdout(false);

    err = conf_configure_buf((const uint8_t *)g_conf, strlen(g_conf));
    if (err) goto out;

    cfg = conf_config();
    err = baresip_init(cfg);
    if (err) goto out;
    level_filter_register(1);
#ifdef IVR_SPIKE_TRACE
    /* before the echo canceller (conf_modules): filters run in the order they were registered */
    if (getenv("IVR_TEST_ECHO")) test_echo_register(1);
#endif

    err = ua_init(g_ua_name, true, true, true);
    if (err) goto out;

    if (uag_tls()) {
        err = ivr_load_system_roots(uag_tls());
        if (err) { emit_log(1, "ivr: could not load the system root certificates; TLS would fail verification"); goto out; }
    }

#ifdef IVR_SPIKE_TRACE
    /* spike only: raw SIP to stdout (contains digest Authorization headers, never the password itself) */
    if (getenv("IVR_SIP_TRACE")) uag_enable_sip_trace(true);
#endif

    err = bevent_register(event_handler, NULL);
    if (err) goto out;

    err = conf_modules();
    if (err) goto out;
    audio_processing_apply();
    conf_filter_register(1);   /* after the echo canceller: the other calls' voices are not echo */
    inband_filter_register(1); /* after the echo canceller (it would cancel the tones), before the recorder */
    rec_filter_register(1);   /* after the echo canceller: records the microphone as the far end hears it */

 out:
    if (!err) g_running = 1;   /* set before ivr_init returns, or API calls race with startup */
    mtx_lock(&g_start_mtx);
    g_start_err = err;
    g_started = err ? -1 : 1;
    cnd_signal(&g_start_cnd);
    mtx_unlock(&g_start_mtx);

    if (!err) {
        re_main(NULL);
        g_running = 0;
    }

    /* teardown, on the engine thread */
    for (int i = 0; i < IVR_MAX_ACCOUNTS; i++) {
        tmr_cancel(&g_acc[i].stop_tmr);
        tmr_cancel(&g_acc[i].mwi_tmr);
        g_acc[i].mwi_sub = subs_drop(g_acc[i].mwi_sub);
        g_acc[i].used = 0;
        g_acc[i].ua = NULL;
    }
    for (int i = 0; i < IVR_MAX_CALLS; i++) tmr_cancel(&g_call[i].hold_tmr);
    memset(g_call, 0, sizeof(g_call));
    for (int i = 0; i < IVR_MAX_BUDDIES; i++) {
        tmr_cancel(&g_buddy[i].tmr);
        g_buddy[i].sub = subs_drop(g_buddy[i].sub);
        g_buddy[i].used = 0;
    }
    bevent_unregister(event_handler);
    echo_stop();
    level_filter_register(0);
    rec_filter_register(0);   /* closes open recordings */
    inband_filter_register(0);
    conf_filter_register(0);
#ifdef IVR_SPIKE_TRACE
    test_echo_register(0);
#endif
    ua_close();
    module_app_unload();
    conf_close();
    baresip_close();
    mod_close();
    log_unregister_handler(&g_log);
    sipevent_ivr_notify_h = NULL;
    g_wake = mem_deref(g_wake);
    libre_close();
    return err;
}

/* ------------------------------------------------------------------ lifecycle */

IVR_API int IVR_CALL ivr_abi_version(void) { return IVR_ABI_VERSION; }

IVR_API const char* IVR_CALL ivr_engine_version(void) { return "baresip " BARESIP_VERSION; }

IVR_API int IVR_CALL ivr_init(const ivr_init_config *cfg, const ivr_callbacks *cb)
{
    int n;

    if (g_running) return EALREADY;
    if (!cfg || !cb) return EINVAL;

    g_cb = *cb;
    memset(g_acc, 0, sizeof(g_acc));
    memset(g_call, 0, sizeof(g_call));
    memset(g_buddy, 0, sizeof(g_buddy));
    for (int i = 0; i < IVR_MAX_BUDDIES; i++) tmr_init(&g_buddy[i].tmr);
    g_dev_count = 0;
    g_audio_flags = cfg->audio_flags;
    snprintf(g_ua_name, sizeof(g_ua_name), "%s", cfg->user_agent ? cfg->user_agent : "IVRTOP Dialer");

    /* audio modules: the platform driver; spike only: IVR_TEST_AUDIO=1 -> 440 Hz tone instead of the microphone and
       playback into a WAV file instead of the speakers (loopback tests without touching the user's audio devices) */
    /* device "default", never empty: wasapi treats "" as a device id, GetDevice("") fails and the capture thread exits,
       so no RTP (and no DTMF) is ever sent. coreaudio accepts both. */
    const char *drv = IVR_AUDIO_DRIVER;
    char src[64], play[64], alert[64], extra[96] = "";
    snprintf(src, sizeof(src), "%s,default", drv);
    snprintf(play, sizeof(play), "%s,default", drv);
    snprintf(alert, sizeof(alert), "%s,default", drv);
#ifdef IVR_SPIKE_TRACE
    if (getenv("IVR_TEST_AUDIO")) {
        const char *tone = getenv("IVR_TEST_TONE");   /* engine test [19]: each side its own frequency */
        snprintf(src, sizeof(src), "ausine,%d", tone && atoi(tone) >= 10 && atoi(tone) <= 20000 ? atoi(tone) : 440);
        snprintf(play, sizeof(play), "aufile,ivr_test_rx.wav");
        snprintf(alert, sizeof(alert), "aufile,ivr_test_alert.wav");
        snprintf(extra, sizeof(extra), "module\tausine\nmodule\taufile\n");
    }
#endif

#ifdef IVR_HAVE_WEBRTC_AEC
#  define IVR_AEC_MODULE "module\twebrtc_aec\n"   /* audio filter: WebRTC AEC3 echo canceller (+ adaptive digital gain) */
#else
#  define IVR_AEC_MODULE ""
#endif
    /* baresip config: no config files on disk, no stdin UI, verified TLS, audio only. */
    n = snprintf(g_conf, sizeof(g_conf),
        "sip_listen\t0.0.0.0:%d\n"
        "sip_verify_server\tyes\n"
        "call_accept\tyes\n"       /* create the call on INVITE; CallManager decides answer/reject */
        "audio_player\t%s\n"
        "audio_source\t%s\n"
        "audio_alert\t%s\n"
        "audio_level\tno\n"
        "rtp_stats\tyes\n"
        /* mono Opus: a phone call needs no stereo, and the echo canceller handles one channel */
        "opus_stereo\tno\n"
        "opus_sprop_stereo\tno\n"
        "module\tg711\n"
        "module\topus\n"
        IVR_AEC_MODULE
        "module\tsrtp\n"
        "module\tstun\n"
        "module\tturn\n"
        "module\tice\n"
        "module\t%s\n"
        "%s",
        cfg->sip_port > 0 ? cfg->sip_port : 0, play, src, alert, drv, extra);
    if (n <= 0 || n >= (int)sizeof(g_conf)) return EINVAL;
    /* TODO(spike): nameservers -> dns_server, stun_servers, ipv6, audio_flags/EC */

    mtx_init(&g_start_mtx, mtx_plain);
    mtx_init(&g_rec_mtx, mtx_plain);
    mtx_init(&g_dtmf_mtx, mtx_plain);
    mtx_init(&g_conf_mtx, mtx_plain);
    cnd_init(&g_start_cnd);
    g_started = 0;

    if (thread_create_name(&g_thread, "ivr-sip", engine_thread, NULL) != thrd_success)
        return ENOMEM;

    mtx_lock(&g_start_mtx);
    while (g_started == 0) cnd_wait(&g_start_cnd, &g_start_mtx);
    mtx_unlock(&g_start_mtx);

    if (g_started < 0) {
        thrd_join(g_thread, NULL);
        return g_start_err ? g_start_err : EINVAL;
    }
    return 0;
}

IVR_API int IVR_CALL ivr_shutdown(void)
{
    if (!g_running) return 0;
    re_thread_enter();
    for (int i = 0; i < IVR_MAX_BUDDIES; i++) {        /* dropped silently: see subs_drop() */
        tmr_cancel(&g_buddy[i].tmr);
        g_buddy[i].sub = subs_drop(g_buddy[i].sub);
        g_buddy[i].used = 0;
    }
    for (int i = 0; i < IVR_MAX_ACCOUNTS; i++) {
        tmr_cancel(&g_acc[i].mwi_tmr);
        g_acc[i].mwi_sub = subs_drop(g_acc[i].mwi_sub);
    }
    ua_stop_all(false);   /* hangs up calls and unregisters; re_main exits when done */
    re_thread_leave();
    /* re_main returns after ua_stop_all finishes (it calls re_cancel); force it after a short grace period */
    for (int i = 0; i < 50 && g_running; i++)
        sys_msleep(100);
    if (g_running) {
        re_thread_enter();
        re_cancel();
        re_thread_leave();
    }
    thrd_join(g_thread, NULL);
    memset(&g_cb, 0, sizeof(g_cb));
    return 0;
}

IVR_API int IVR_CALL ivr_strerror(int status, char *buf, int buf_len)
{
    if (!buf || buf_len <= 0) return EINVAL;
    re_snprintf(buf, (size_t)buf_len, "%m", status);
    return 0;
}

IVR_API int IVR_CALL ivr_handle_ip_change(void)
{
    int err;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    /* rebind transports and re-INVITE calls; do NOT re-REGISTER here: RegistrationManager decides (Fail2Ban) */
    err = uag_reset_transp(false, true);
    re_thread_leave();
    return err;
}

/* ------------------------------------------------------------------ accounts */

static int build_aor(const ivr_account_config *c, char *aor, size_t sz)
{
    const char *tp = c->transport == IVR_TP_TLS ? "tls" : c->transport == IVR_TP_TCP ? "tcp"
                   : c->transport == IVR_TP_UDP ? "udp" : NULL;
    const char *menc = c->srtp == IVR_SRTP_MANDATORY ? "srtp-mand" : c->srtp == IVR_SRTP_OPTIONAL ? "srtp" : NULL;
    int n;
    char uri[512];
    const char *id = c->id_uri;
    const char *lt, *gt;

    /* id_uri is  "Display" <sip:user@domain>  or  sip:user@domain. Insert ;transport= into the URI. */
    lt = strchr(id, '<');
    gt = lt ? strchr(lt, '>') : NULL;
    if (lt && gt) {
        n = snprintf(uri, sizeof(uri), "%.*s%s%s>", (int)(gt - id), id, tp ? ";transport=" : "", tp ? tp : "");
    }
    else {
        n = snprintf(uri, sizeof(uri), "<%s%s%s>", id, tp ? ";transport=" : "", tp ? tp : "");
    }
    if (n <= 0 || n >= (int)sizeof(uri)) return EINVAL;

    /* opus/48000/1: baresip's codec with opus_stereo no (mono inside); SDP still says opus/48000/2 (RFC 7587) */
    const char *codecs = "opus/48000/1,PCMU,PCMA";
#ifdef IVR_SPIKE_TRACE
    /* engine test [22] only: a G.711 leg in a conference with an Opus leg (8 <-> 48 kHz) */
    if (getenv("IVR_TEST_CODECS")) codecs = getenv("IVR_TEST_CODECS");
#endif
    n = snprintf(aor, sz, "%s;regint=%d;answermode=manual;dtmfmode=rtpevent;audio_codecs=%s",
                 uri, c->reg_expires > 0 ? c->reg_expires : 300, codecs);
    if (n <= 0 || n >= (int)sz) return EINVAL;

#define APPEND(...) do { int k = snprintf(aor + n, sz - (size_t)n, __VA_ARGS__); \
                         if (k < 0 || k >= (int)(sz - (size_t)n)) return EINVAL; n += k; } while (0)
    if (c->auth_username && *c->auth_username) APPEND(";auth_user=%s", c->auth_username);
    if (c->proxy_uri && *c->proxy_uri) APPEND(";outbound=\"%s\"", c->proxy_uri);
    if (menc) APPEND(";mediaenc=%s", menc);
    if (c->ice) APPEND(";medianat=ice");
    if (c->rtcp_mux) APPEND(";rtcp_mux=yes");
    if (c->mwi) APPEND(";mwi=yes"); else APPEND(";mwi=no");
    if (c->turn_server && *c->turn_server) {
        APPEND(";medianat=turn;stunserver=\"turn:%s\"", c->turn_server);
        if (c->turn_username && *c->turn_username) APPEND(";stunuser=%s", c->turn_username);
        /* TODO(spike): TURN password via account API, never in the AOR (it is logged by baresip) */
    }
#undef APPEND
    return 0;
}

IVR_API int IVR_CALL ivr_account_add(const ivr_account_config *cfg, int *out_acc_id)
{
    char *aor;
    int slot = -1, err;
    struct ua *ua = NULL;

    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (!cfg || !cfg->id_uri || !out_acc_id) return EINVAL;

    aor = malloc(IVR_AOR_MAX);
    if (!aor) return ENOMEM;
    err = build_aor(cfg, aor, IVR_AOR_MAX);
    if (err) { free(aor); return err; }

    re_thread_enter();
    for (int i = 0; i < IVR_MAX_ACCOUNTS; i++) if (!g_acc[i].used) { slot = i; break; }
    if (slot < 0) { err = ENOSPC; goto out; }

    err = ua_alloc(&ua, aor);
    if (err) goto out;
    for (size_t i = 0; i < sizeof(k_incoming_hdrs) / sizeof(k_incoming_hdrs[0]); i++) {
        err = ua_add_xhdr_filter(ua, k_incoming_hdrs[i]);
        if (err) { mem_deref(ua); goto out; }
    }
    if (cfg->password) {
        err = account_set_auth_pass(ua_account(ua), cfg->password);
        if (err) { mem_deref(ua); goto out; }
    }

    memset(&g_acc[slot], 0, sizeof(g_acc[slot]));
    tmr_init(&g_acc[slot].stop_tmr);
    tmr_init(&g_acc[slot].mwi_tmr);
    g_acc[slot].used = 1;
    g_acc[slot].ua = ua;
    g_acc[slot].regint = cfg->reg_expires > 0 ? cfg->reg_expires : 300;
    *out_acc_id = slot;

    if (cfg->register_on_add) err = ua_register(ua);

 out:
    re_thread_leave();
    memset(aor, 0, IVR_AOR_MAX);
    free(aor);
    return err;
}

IVR_API int IVR_CALL ivr_account_modify(int acc_id, const ivr_account_config *cfg)
{
    (void)acc_id; (void)cfg;
    return IVR_E_NOTSUP;   /* TODO(spike): remove + add, or account_set_* */
}

IVR_API int IVR_CALL ivr_account_remove(int acc_id)
{
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (acc_id < 0 || acc_id >= IVR_MAX_ACCOUNTS || !g_acc[acc_id].used) return EINVAL;
    re_thread_enter();
    tmr_cancel(&g_acc[acc_id].stop_tmr);
    tmr_cancel(&g_acc[acc_id].mwi_tmr);
    g_acc[acc_id].mwi_sub = subs_drop(g_acc[acc_id].mwi_sub);   /* silently: the password may be the old one */
    for (int i = 0; i < IVR_MAX_BUDDIES; i++) {                  /* BLF moves to another registered account */
        ivr_buddy *b = &g_buddy[i];
        if (!b->used || b->acc != acc_id) continue;
        b->sub = subs_drop(b->sub);
        b->acc = -1;
        buddy_queue(b);
    }
    engine_wake();
    mem_deref(g_acc[acc_id].ua);   /* destructor un-REGISTERs if registered */
    g_acc[acc_id].used = 0;
    g_acc[acc_id].ua = NULL;
    re_thread_leave();
    return 0;
}

IVR_API int IVR_CALL ivr_account_set_registration(int acc_id, int renew)
{
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (acc_id < 0 || acc_id >= IVR_MAX_ACCOUNTS || !g_acc[acc_id].used) return EINVAL;
    re_thread_enter();
    tmr_cancel(&g_acc[acc_id].stop_tmr);
    if (renew) {
        g_acc[acc_id].unregistering = 0;
        /* ua_register replaces the registration client. On a registered account the old one would send an
           un-REGISTER first: with a password changed on the PBX that is a second rejected attempt (Fail2Ban). The new
           REGISTER has the same Contact and replaces the binding, so the un-REGISTER is skipped. */
        sipreg_ivr_keep_binding = ua_isregistered(g_acc[acc_id].ua);
        err = ua_register(g_acc[acc_id].ua);      /* one REGISTER (+ one auth retry on 401) */
        sipreg_ivr_keep_binding = false;
    }
    else if (ua_isregistered(g_acc[acc_id].ua)) {
        g_acc[acc_id].unregistering = 1;
        ua_unregister(g_acc[acc_id].ua);
    }
    else {
        ua_stop_register(g_acc[acc_id].ua);
    }
    re_thread_leave();
    return err;
}

/* ------------------------------------------------------------------ calls */

/* A header the app may add to an outgoing INVITE (ivr_call_make): see ivrtop_sip.h. The same rules are in
   windows/src/IVRTOP.Dialer.Native/native/ivrtop_sip.c. Returns 1 for an X- header, 2 for P-Preferred-Identity,
   0 to drop it. */
static int ascii_ieq(const char *a, const char *b, size_t n)   /* the first n bytes, ASCII case ignored */
{
    size_t i;
    for (i = 0; i < n; i++) {
        char x = a[i], y = b[i];
        if (x >= 'A' && x <= 'Z') x = (char)(x + 32);
        if (y >= 'A' && y <= 'Z') y = (char)(y + 32);
        if (x != y || !x) return 0;
    }
    return 1;
}

static int header_allowed(const char *name, size_t nlen, const char *val, size_t vlen)
{
    size_t i;
    if (nlen == 0 || nlen >= 255 || vlen >= 255) return 0;
    for (i = 0; i < nlen; i++)
        if (!((name[i] >= 'A' && name[i] <= 'Z') || (name[i] >= 'a' && name[i] <= 'z') || (name[i] >= '0' && name[i] <= '9') || name[i] == '-'))
            return 0;
    for (i = 0; i < vlen; i++)
        if ((unsigned char)val[i] < 0x20 || val[i] == 0x7f) return 0;
    if (nlen > 2 && (name[0] == 'X' || name[0] == 'x') && name[1] == '-') return 1;
    if (nlen == 20 && ascii_ieq(name, "P-Preferred-Identity", 20)) {
        if (vlen < 8 || val[0] != '<' || val[vlen - 1] != '>') return 0;
        if (!ascii_ieq(val + 1, "sip:", 4) && !ascii_ieq(val + 1, "sips:", 5)) return 0;
        for (i = 1; i + 1 < vlen; i++)
            if (val[i] == '<' || val[i] == '>' || val[i] == ' ' || val[i] == '"' || val[i] == ',') return 0;
        return 2;
    }
    return 0;
}

/* Parses the "Name: value\n" lines into a baresip header list (at most 8, one P-Preferred-Identity). */
static int parse_call_headers(const char *headers, struct list *out)
{
    const char *p = headers;
    unsigned n = 0;
    int have_ppi = 0, err = 0;
    char name[256], val[256];
    while (p && *p && n < 8 && !err) {
        const char *eol = strchr(p, '\n');
        size_t len = eol ? (size_t)(eol - p) : strlen(p);
        const char *colon = memchr(p, ':', len);
        if (colon && len < 500) {
            size_t nlen = (size_t)(colon - p), vlen = len - nlen - 1;
            const char *v = colon + 1;
            int kind;
            while (vlen && *v == ' ') { v++; vlen--; }
            kind = header_allowed(p, nlen, v, vlen);
            if (kind == 2 && have_ppi) kind = 0;
            if (kind) {
                if (kind == 2) have_ppi = 1;
                memcpy(name, p, nlen); name[nlen] = '\0';
                memcpy(val, v, vlen); val[vlen] = '\0';
                err = custom_hdrs_add(out, name, "%s", val);
                n++;
            }
        }
        if (!eol) break;
        p = eol + 1;
    }
    return err;
}

IVR_API int IVR_CALL ivr_call_make(int acc_id, const char *dest_uri, const char *headers, int *out_call_id)
{
    struct call *call = NULL;
    struct list hdrs = LIST_INIT;
    int err, id;

    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (acc_id < 0 || acc_id >= IVR_MAX_ACCOUNTS || !g_acc[acc_id].used || !dest_uri || !out_call_id) return EINVAL;

    re_thread_enter();
    /* baresip copies the account's custom headers into a new call (ua_call_alloc), so they are set only around
       ua_connect and cleared again: they never reach a later call or a REGISTER. */
    err = headers && *headers ? parse_call_headers(headers, &hdrs) : 0;
    if (!err && !list_isempty(&hdrs)) err = ua_set_custom_hdrs(g_acc[acc_id].ua, &hdrs);
    if (!err) err = ua_connect(g_acc[acc_id].ua, &call, NULL, dest_uri, VIDMODE_OFF);
    if (!list_isempty(&hdrs)) {
        struct list none = LIST_INIT;
        (void)ua_set_custom_hdrs(g_acc[acc_id].ua, &none);
        list_flush(&hdrs);
    }
    if (!err) {
        id = call_slot_new(call, acc_id);
        if (id < 0) { ua_hangup(g_acc[acc_id].ua, call, 0, NULL); err = ENOSPC; }
        else {
            /* BEVENT_CALL_OUTGOING fired inside ua_connect, before the slot existed: report CALLING here */
            *out_call_id = id;
            report_call_state(id, ST_CALLING, 0, "");
        }
    }
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_call_answer(int call_id, int code)
{
    struct call *c;
    int err;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    c = call_get(call_id);
    if (!c) err = EINVAL;
    else if (code == 180 || code == 183) err = call_progress(c);
    else err = ua_answer(call_get_ua(c), c, VIDMODE_OFF);
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_call_hangup(int call_id, int code, const char *reason)
{
    struct call *c;
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    c = call_get(call_id);
    if (!c) err = EINVAL;
    else {
        /* status codes as pjsua: answered -> BYE (200), unanswered outgoing -> CANCEL (487),
           unanswered incoming -> reject with the given code, 603 Decline by default (baresip's own default is 486) */
        int st = g_call[call_id].state;
        int sc;
        if (st == ST_CONFIRMED || st == ST_CONNECTING) sc = 200;
        else if (!call_is_outgoing(c))
            sc = code >= 300 ? code : 603;
        else sc = 487;
        g_call[call_id].hangup_code = sc;
        if (sc >= 300 && sc != 487)
            ua_hangup(call_get_ua(c), c, (uint16_t)sc, reason ? reason : (sc == 603 ? "Decline" : NULL));
        else
            ua_hangup(call_get_ua(c), c, 0, reason);   /* BYE or CANCEL */
        /* ua_hangup emits CALL_CLOSED synchronously and frees the call */
    }
    re_thread_leave();
    return err;
}

/* 302 Moved Temporarily with Contact: <target_uri>, for an incoming call that was not answered (as pjsua on Windows:
   DND "send to voicemail" / "forward"). The PBX follows the redirect, if it allows it. */
IVR_API int IVR_CALL ivr_call_redirect(int call_id, const char *target_uri)
{
    struct call *c;
    size_t len;
    int err = 0;

    if (!target_uri) return EINVAL;
    len = strlen(target_uri);
    /* a SIP URI only, with nothing that could end the header or add another one */
    if (len < 5 || len > 256 || (strncmp(target_uri, "sip:", 4) && strncmp(target_uri, "sips:", 5))
        || strpbrk(target_uri, "<>\"\r\n \t"))
        return EINVAL;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    c = call_get(call_id);
    if (!c || call_is_outgoing(c) || g_call[call_id].state == ST_CONFIRMED || g_call[call_id].state == ST_CONNECTING)
        err = EINVAL;
    else {
        g_call[call_id].hangup_code = 302;
        ua_hangupf(call_get_ua(c), c, 302, "Moved Temporarily", "Contact: <%s>\r\nContent-Length: 0\r\n\r\n", target_uri);
        /* like ua_hangup: CALL_CLOSED is emitted now and the call is freed */
    }
    re_thread_leave();
    return err;
}

/* A hold right after digits would cut off the ones still queued (the re-INVITE stops the stream): it waits until
 * the RFC 4733 events and the in-band tones are out, polling every IVR_HOLD_POLL_MS, at most IVR_HOLD_WAIT_MAX polls.
 * A resume before that cancels it. On the engine thread or under re_thread_enter. */
#define IVR_HOLD_POLL_MS  20
#define IVR_HOLD_WAIT_MAX 150   /* 3 s */

static int dtmf_busy(int call_id, struct call *c)
{
    return !audio_txtelev_empty(call_audio(c)) || inband_busy(call_id);
}

static int hold_now(int call_id, struct call *c, int hold)
{
    int err = call_hold(c, hold != 0);
    if (!err) {
        g_call[call_id].local_hold = hold != 0;
        if (g_cb.on_call_media_state) g_cb.on_call_media_state(call_id, 1, g_call[call_id].local_hold, 0);
    }
    return err;
}

static void hold_tmr_handler(void *arg)
{
    int id = (int)(intptr_t)arg;
    struct call *c = call_get(id);
    int err;
    if (!c || !g_call[id].hold_pending) return;
    if (dtmf_busy(id, c) && ++g_call[id].hold_wait < IVR_HOLD_WAIT_MAX) {
        tmr_start(&g_call[id].hold_tmr, IVR_HOLD_POLL_MS, hold_tmr_handler, arg);
        return;
    }
    g_call[id].hold_pending = 0;
    err = hold_now(id, c, 1);
    if (err) emit_log(2, "ivr: hold after the DTMF digits failed");
}

IVR_API int IVR_CALL ivr_call_set_hold(int call_id, int hold)
{
    struct call *c;
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    c = call_get(call_id);
    if (!c) err = EINVAL;
    else {
        int was_pending = g_call[call_id].hold_pending;
        tmr_cancel(&g_call[call_id].hold_tmr);
        g_call[call_id].hold_pending = 0;
        if (hold && dtmf_busy(call_id, c)) {
            g_call[call_id].hold_pending = 1;
            g_call[call_id].hold_wait = 0;
            tmr_start(&g_call[call_id].hold_tmr, IVR_HOLD_POLL_MS, hold_tmr_handler, (void *)(intptr_t)call_id);
            engine_wake();
        }
        else if (!hold && was_pending) {
            /* the hold never went out: nothing to resume */
        }
        else err = hold_now(call_id, c, hold);
    }
    re_thread_leave();
    return err;
}

/* ------------------------------------------------------------------ conference
 *
 * Like pjsua's conference bridge on Windows (ivr_call_conference connects each call's audio to the others): the
 * "ivrconf" audio filter adds what every other call of the same conference says (decoder side, as received) to what a
 * call sends (encoder side, after the echo canceller, before in-band DTMF and the recorder). The microphone already
 * goes to every call that is not on hold, and every call plays its own far end, so the user hears and is heard by all.
 * A far end's frames wait in a buffer per (from, to) pair, resampled with libre's resampler when the two calls' codec
 * rates differ (integer ratios: 8, 16, 32 and 48 kHz; otherwise that pair stays silent). Mono only. A call leaves its
 * conference when it closes or with join = 0. Under g_conf_mtx: the filter runs on the audio threads.
 * Known limit, as any softphone conference without a common echo canceller: on loudspeakers, one far end's voice also
 * reaches the other calls through the room (each call's canceller knows only its own far end); a headset avoids it.
 */
#define IVR_CONF_MAX_SAMPC (48000 / 1000 * 60)   /* one mono frame: up to 60 ms at 48 kHz */

typedef struct ivr_conf_link {
    struct aubuf   *ab;              /* from's audio, at to's rate */
    struct auresamp rs;
    uint32_t        irate, orate;    /* what rs is set up for; 0 = not yet */
    int             bad;             /* the rates cannot be converted */
} ivr_conf_link;

static int                g_conf_grp[IVR_MAX_CALLS];   /* 0 = not in a conference */
static const struct audio *g_conf_au[IVR_MAX_CALLS];
static uint32_t           g_conf_rate[IVR_MAX_CALLS];  /* the call's sending rate, from its encoder */
static ivr_conf_link      g_conf_link[IVR_MAX_CALLS][IVR_MAX_CALLS];   /* [from][to] */
static int                g_conf_next = 1;
static int16_t            g_conf_tmp[IVR_CONF_MAX_SAMPC * 6];          /* resampled (8 -> 48 kHz: x6) */
static int16_t            g_conf_in[IVR_CONF_MAX_SAMPC];

/* under g_conf_mtx */
static void conf_unlink_locked(int id)
{
    for (int j = 0; j < IVR_MAX_CALLS; j++) {
        g_conf_link[id][j].ab = mem_deref(g_conf_link[id][j].ab);
        memset(&g_conf_link[id][j], 0, sizeof(g_conf_link[id][j]));
        g_conf_link[j][id].ab = mem_deref(g_conf_link[j][id].ab);
        memset(&g_conf_link[j][id], 0, sizeof(g_conf_link[j][id]));
    }
    g_conf_grp[id] = 0;
    g_conf_au[id] = NULL;
    g_conf_rate[id] = 0;
}

static void conf_leave(int call_id)
{
    if (call_id < 0 || call_id >= IVR_MAX_CALLS) return;
    mtx_lock(&g_conf_mtx);
    if (g_conf_grp[call_id]) conf_unlink_locked(call_id);
    mtx_unlock(&g_conf_mtx);
}

/* under g_conf_mtx: the call id of a conference member's audio, or -1 */
static int conf_member(const struct audio *au)
{
    if (!au) return -1;
    for (int i = 0; i < IVR_MAX_CALLS; i++)
        if (g_conf_grp[i] && g_conf_au[i] == au) return i;
    return -1;
}

struct conf_enc { struct aufilt_enc_st af; const struct audio *au; };
struct conf_dec { struct aufilt_dec_st af; const struct audio *au; };

static void conf_enc_destructor(void *arg) { list_unlink(&((struct conf_enc *)arg)->af.le); }
static void conf_dec_destructor(void *arg) { list_unlink(&((struct conf_dec *)arg)->af.le); }

static int conf_encupd(struct aufilt_enc_st **stp, void **ctx, const struct aufilt *af,
                       struct aufilt_prm *prm, const struct audio *au)
{
    struct conf_enc *st;
    (void)ctx;
    if (!stp || !af || !prm) return EINVAL;
    if (*stp) return 0;
    if (prm->fmt != AUFMT_S16LE) return ENOTSUP;
    st = mem_zalloc(sizeof(*st), conf_enc_destructor);
    if (!st) return ENOMEM;
    st->au = au;
    *stp = (struct aufilt_enc_st *)st;
    return 0;
}

static int conf_decupd(struct aufilt_dec_st **stp, void **ctx, const struct aufilt *af,
                       struct aufilt_prm *prm, const struct audio *au)
{
    struct conf_dec *st;
    (void)ctx;
    if (!stp || !af || !prm) return EINVAL;
    if (*stp) return 0;
    if (prm->fmt != AUFMT_S16LE) return ENOTSUP;
    st = mem_zalloc(sizeof(*st), conf_dec_destructor);
    if (!st) return ENOMEM;
    st->au = au;
    *stp = (struct aufilt_dec_st *)st;
    return 0;
}

/* a member's far end: queued for each other member, at that member's rate */
static int conf_decode(struct aufilt_dec_st *st, struct auframe *af)
{
    int from;
    if (af->fmt != AUFMT_S16LE || af->ch != 1 || !af->sampc || af->sampc > IVR_CONF_MAX_SAMPC) return 0;
    mtx_lock(&g_conf_mtx);
    from = conf_member(((struct conf_dec *)st)->au);
    if (from < 0) goto out;
    for (int to = 0; to < IVR_MAX_CALLS; to++) {
        ivr_conf_link *l = &g_conf_link[from][to];
        const int16_t *v = af->sampv;
        size_t n = af->sampc;
        uint32_t orate = g_conf_rate[to];
        if (to == from || g_conf_grp[to] != g_conf_grp[from] || !orate) continue;
        if (af->srate != orate) {
            if (l->irate != af->srate || l->orate != orate) {
                auresamp_init(&l->rs);
                l->bad = auresamp_setup(&l->rs, af->srate, 1, orate, 1) != 0;
                l->irate = af->srate;
                l->orate = orate;
                l->ab = mem_deref(l->ab);   /* the queued audio was at the old rate */
            }
            if (l->bad) continue;
            memcpy(g_conf_in, af->sampv, n * 2);
            {
                size_t outc = sizeof(g_conf_tmp) / sizeof(g_conf_tmp[0]);
                if (auresamp(&l->rs, g_conf_tmp, &outc, g_conf_in, n)) continue;
                v = g_conf_tmp;
                n = outc;
            }
        }
        if (!l->ab) {
            size_t ms20 = (size_t)orate * 2 / 50;   /* bytes in 20 ms, mono */
            if (aubuf_alloc(&l->ab, ms20 * 2, ms20 * 15)) continue;   /* starts after 40 ms, drops beyond 300 ms */
        }
        {
            struct auframe out;
            auframe_init(&out, AUFMT_S16LE, (int16_t *)v, n, orate, 1);
            (void)aubuf_write_auframe(l->ab, &out);
        }
    }
 out:
    mtx_unlock(&g_conf_mtx);
    return 0;
}

/* what a member sends: its microphone plus every other member's far end */
static int conf_encode(struct aufilt_enc_st *st, struct auframe *af)
{
    int to;
    int16_t *s = af->sampv;
    if (af->fmt != AUFMT_S16LE || af->ch != 1 || !af->sampc || af->sampc > IVR_CONF_MAX_SAMPC) return 0;
    mtx_lock(&g_conf_mtx);
    to = conf_member(((struct conf_enc *)st)->au);
    if (to < 0) goto out;
    g_conf_rate[to] = af->srate;
    for (int from = 0; from < IVR_MAX_CALLS; from++) {
        ivr_conf_link *l = &g_conf_link[from][to];
        struct auframe in;
        if (from == to || !l->ab) continue;
        auframe_init(&in, AUFMT_S16LE, g_conf_in, af->sampc, af->srate, 1);
        aubuf_read_auframe(l->ab, &in);   /* silence when nothing is waiting */
        for (size_t i = 0; i < af->sampc; i++) {
            int x = s[i] + g_conf_in[i];
            s[i] = (int16_t)(x > 32767 ? 32767 : x < -32768 ? -32768 : x);
        }
    }
 out:
    mtx_unlock(&g_conf_mtx);
    return 0;
}

static struct aufilt g_conf_filt = {
    .name = "ivrconf", .encupdh = conf_encupd, .ench = conf_encode, .decupdh = conf_decupd, .dech = conf_decode
};

static void conf_filter_register(int on)
{
    if (on) aufilt_register(baresip_aufiltl(), &g_conf_filt);
    else {
        aufilt_unregister(&g_conf_filt);
        for (int i = 0; i < IVR_MAX_CALLS; i++) conf_leave(i);
    }
}

IVR_API int IVR_CALL ivr_call_conference(const int *call_ids, int count, int join)
{
    struct audio *au[IVR_MAX_CALLS];
    int err = 0, grp = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (!call_ids || count < (join ? 2 : 1) || count > IVR_MAX_CALLS) return EINVAL;
    re_thread_enter();
    for (int i = 0; i < count && !err; i++) {
        struct call *c = call_get(call_ids[i]);
        au[i] = c ? call_audio(c) : NULL;
        if (!au[i]) err = EINVAL;
        for (int j = 0; j < i && !err; j++)
            if (call_ids[j] == call_ids[i]) err = EINVAL;
    }
    if (!err) {
        mtx_lock(&g_conf_mtx);
        if (!join) {
            for (int i = 0; i < count; i++) conf_unlink_locked(call_ids[i]);
        }
        else {
            /* one conference: a listed call's conference (adding a call to it), else a new one */
            for (int i = 0; i < count && !grp; i++) grp = g_conf_grp[call_ids[i]];
            if (!grp) grp = g_conf_next++;
            for (int i = 0; i < count; i++) {
                int old = g_conf_grp[call_ids[i]];
                if (old && old != grp)   /* another conference joins this one whole */
                    for (int k = 0; k < IVR_MAX_CALLS; k++) if (g_conf_grp[k] == old) g_conf_grp[k] = grp;
                g_conf_grp[call_ids[i]] = grp;
                g_conf_au[call_ids[i]] = au[i];
            }
        }
        mtx_unlock(&g_conf_mtx);
    }
    re_thread_leave();
    return err;
}

/* ------------------------------------------------------------------ in-band DTMF
 *
 * IVR_DTMF_INBAND, as pjmedia's tone generator on Windows: each digit is its two DTMF sine tones for 120 ms, then
 * 80 ms of nothing, added to what the microphone sends (also while muted, as on Windows). The "ivrdtmf" audio filter
 * runs after the echo canceller (which would treat the tones as echo otherwise) and before the recorder. Digits wait in
 * a small queue per call; it empties when the call closes. Under g_dtmf_mtx: the filter runs on the audio thread.
 */
#define IVR_INBAND_ON_MS   120
#define IVR_INBAND_OFF_MS  80
#define IVR_INBAND_AMP     (32767.0 * 0.25)   /* each tone at -12 dBFS */
#define IVR_INBAND_QUEUE   64
#define IVR_TWO_PI         6.283185307179586

typedef struct ivr_inband {
    const struct audio *au;            /* NULL = nothing queued */
    char      q[IVR_INBAND_QUEUE + 1];
    int       qlen, qpos;
    uint32_t  t;                       /* samples into the current digit (on + off) */
    double    ph1, ph2;
} ivr_inband;

static ivr_inband g_inband[IVR_MAX_CALLS];   /* index = call id */

static int dtmf_freqs(char d, double *lo, double *hi)
{
    static const char keys[] = "123A456B789C*0#D";
    static const double row[] = { 697, 770, 852, 941 }, col[] = { 1209, 1336, 1477, 1633 };
    const char *p = strchr(keys, toupper((unsigned char)d));
    if (!p || !d) return 0;
    *lo = row[(p - keys) / 4];
    *hi = col[(p - keys) % 4];
    return 1;
}

static int inband_busy(int call_id)
{
    int busy;
    if (call_id < 0 || call_id >= IVR_MAX_CALLS) return 0;
    mtx_lock(&g_dtmf_mtx);
    busy = g_inband[call_id].au != NULL;
    mtx_unlock(&g_dtmf_mtx);
    return busy;
}

static void inband_clear(int call_id)
{
    if (call_id < 0 || call_id >= IVR_MAX_CALLS) return;
    mtx_lock(&g_dtmf_mtx);
    memset(&g_inband[call_id], 0, sizeof(g_inband[call_id]));
    mtx_unlock(&g_dtmf_mtx);
}

struct inband_enc { struct aufilt_enc_st af; const struct audio *au; };

static void inband_enc_destructor(void *arg) { list_unlink(&((struct inband_enc *)arg)->af.le); }

static int inband_encupd(struct aufilt_enc_st **stp, void **ctx, const struct aufilt *af,
                         struct aufilt_prm *prm, const struct audio *au)
{
    struct inband_enc *st;
    (void)ctx;
    if (!stp || !af || !prm) return EINVAL;
    if (*stp) return 0;
    if (prm->fmt != AUFMT_S16LE) return ENOTSUP;
    st = mem_zalloc(sizeof(*st), inband_enc_destructor);
    if (!st) return ENOMEM;
    st->au = au;
    *stp = (struct aufilt_enc_st *)st;
    return 0;
}

static int inband_encode(struct aufilt_enc_st *st, struct auframe *af)
{
    ivr_inband *b = NULL;
    int16_t *s = af->sampv;
    uint32_t on, total;
    if (af->fmt != AUFMT_S16LE || !af->sampc || !af->srate || !af->ch) return 0;
    mtx_lock(&g_dtmf_mtx);
    for (int i = 0; i < IVR_MAX_CALLS; i++)
        if (g_inband[i].au && g_inband[i].au == ((struct inband_enc *)st)->au) { b = &g_inband[i]; break; }
    if (!b) goto out;
    on = af->srate * IVR_INBAND_ON_MS / 1000;
    total = on + af->srate * IVR_INBAND_OFF_MS / 1000;
    for (size_t i = 0; i + af->ch <= af->sampc && b->qpos < b->qlen; i += af->ch) {
        double lo, hi, v = 0;
        if (b->t < on && dtmf_freqs(b->q[b->qpos], &lo, &hi)) {
            v = IVR_INBAND_AMP * (sin(b->ph1) + sin(b->ph2));
            b->ph1 = fmod(b->ph1 + IVR_TWO_PI * lo / af->srate, IVR_TWO_PI);
            b->ph2 = fmod(b->ph2 + IVR_TWO_PI * hi / af->srate, IVR_TWO_PI);
        }
        for (unsigned c = 0; c < af->ch; c++) {
            int x = s[i + c] + (int)v;
            s[i + c] = (int16_t)(x > 32767 ? 32767 : x < -32768 ? -32768 : x);
        }
        if (++b->t >= total) { b->t = 0; b->ph1 = b->ph2 = 0; b->qpos++; }
    }
    if (b->qpos >= b->qlen) memset(b, 0, sizeof(*b));   /* all sent */
 out:
    mtx_unlock(&g_dtmf_mtx);
    return 0;
}

static struct aufilt g_inband_filt = {
    .name = "ivrdtmf", .encupdh = inband_encupd, .ench = inband_encode
};

static void inband_filter_register(int on)
{
    if (on) aufilt_register(baresip_aufiltl(), &g_inband_filt);
    else {
        aufilt_unregister(&g_inband_filt);
        for (int i = 0; i < IVR_MAX_CALLS; i++) inband_clear(i);
    }
}

/* queues digits (already checked) for the call's audio; ENOSPC when the queue is full */
static int inband_queue(int call_id, struct audio *au, const char *digits)
{
    ivr_inband *b;
    size_t n = strlen(digits);
    int err = 0;
    mtx_lock(&g_dtmf_mtx);
    b = &g_inband[call_id];
    if (b->au != au) memset(b, 0, sizeof(*b));
    if (b->qpos > 0) {   /* drop what was sent */
        memmove(b->q, b->q + b->qpos, (size_t)(b->qlen - b->qpos));
        b->qlen -= b->qpos;
        b->qpos = 0;
    }
    if ((size_t)b->qlen + n > IVR_INBAND_QUEUE) err = ENOSPC;
    else {
        memcpy(b->q + b->qlen, digits, n);
        b->qlen += (int)n;
        b->q[b->qlen] = '\0';
        b->au = au;
    }
    mtx_unlock(&g_dtmf_mtx);
    return err;
}

IVR_API int IVR_CALL ivr_call_send_dtmf(int call_id, const char *digits, int method)
{
    struct call *c;
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (!digits) return EINVAL;
    if (method != IVR_DTMF_RFC4733 && method != IVR_DTMF_SIP_INFO && method != IVR_DTMF_INBAND) return IVR_E_NOTSUP;
    for (const char *p = digits; *p; p++)   /* 0-9 * # A-D only: nothing else may reach an INFO body */
        if (!strchr("0123456789*#ABCDabcd", *p)) return EINVAL;
    re_thread_enter();
    c = call_get(call_id);
    if (!c) err = EINVAL;
    else if (method == IVR_DTMF_INBAND) {
        struct audio *au = call_audio(c);
        err = au ? inband_queue(call_id, au, digits) : EINVAL;
    }
    else if (method == IVR_DTMF_SIP_INFO) {
        /* baresip sends INFO (application/dtmf-relay, Signal= / Duration=250) when the account's DTMF mode says so:
           set it for this send only, then put it back. All of this runs under the loop lock. */
        struct account *acc = ua_account(call_get_ua(c));
        enum dtmfmode prev = account_dtmfmode(acc);
        (void)account_set_dtmfmode(acc, DTMFMODE_SIP_INFO);
        for (const char *p = digits; *p && !err; p++)
            err = call_send_digit(c, *p);
        (void)account_set_dtmfmode(acc, prev);
    }
    else {
        for (const char *p = digits; *p && !err; p++) {
            err = call_send_digit(c, *p);
            if (!err) err = call_send_digit(c, KEYCODE_REL);
        }
    }
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_call_transfer(int call_id, const char *dest_uri)
{
    struct call *c;
    int err;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (!dest_uri) return EINVAL;
    re_thread_enter();
    c = call_get(call_id);
    if (c) g_call[call_id].xfer_rx = g_call[call_id].xfer_pending = 0;   /* our own transfer now: report it */
    err = c ? call_transfer(c, dest_uri) : EINVAL;
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_call_transfer_replaces(int call_id, int dest_call_id)
{
    struct call *c, *d;
    int err;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    c = call_get(call_id);
    d = call_get(dest_call_id);
    if (c) g_call[call_id].xfer_rx = g_call[call_id].xfer_pending = 0;   /* our own transfer now: report it */
    err = (c && d) ? call_replace_transfer(c, d) : EINVAL;
    re_thread_leave();
    return err;
}

/* ABI 4: received transfers (REFER). The handler is called on the engine thread, like the other callbacks. */
IVR_API int IVR_CALL ivr_set_transfer_request_handler(ivr_transfer_request_cb cb)
{
    g_xfer_cb = cb;
    return 0;
}

IVR_API int IVR_CALL ivr_call_answer_transfer(int call_id, int accept, int *new_call_id)
{
    struct call *c, *c2 = NULL;
    struct ua *ua;
    struct pl pl;
    int err = 0, id;

    if (new_call_id) *new_call_id = -1;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (accept && !new_call_id) return EINVAL;
    re_thread_enter();
    c = call_get(call_id);
    if (!c || !g_call[call_id].xfer_pending) err = EINVAL;
    else if (!accept) {
        g_call[call_id].xfer_pending = 0;                  /* xfer_rx stays: a late failure is not ours to report */
        (void)call_notify_sipfrag(c, 603, "Declined");    /* ends the REFER's subscription; the call goes on */
    }
    else {
        g_call[call_id].xfer_pending = 0;
        ua = call_get_ua(c);
        if (!g_call[call_id].local_hold && !call_hold(c, true)) {
            g_call[call_id].local_hold = 1;
            if (g_cb.on_call_media_state) g_cb.on_call_media_state(call_id, 1, 1, 0);
        }
        (void)call_ivr_set_transferring(c, true);   /* a failed new call puts it back (baresip xfer_cleanup) */
        /* as baresip's menu module: a call that inherits the REFER's subscription, so its progress goes to the
           transferor as NOTIFY sipfrag */
        err = ua_call_alloc(&c2, ua, VIDMODE_OFF, NULL, c, call_localuri(c), true);
        if (!err) {
            pl_set_str(&pl, g_call[call_id].xfer_target);
            err = call_connect(c2, &pl);
            if (err) c2 = mem_deref(c2);
        }
        if (err) {
            (void)call_ivr_set_transferring(c, false);
            (void)call_notify_sipfrag(c, 500, "Call Error");
        }
        else {
            id = call_slot_new(c2, g_call[call_id].acc_id);
            if (id < 0) { ua_hangup(ua, c2, 0, NULL); err = ENOSPC; }
            else {
                *new_call_id = id;
                report_call_state(id, ST_CALLING, 0, "");
            }
        }
    }
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_call_set_mute(int call_id, int mute)
{
    struct call *c;
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    c = call_get(call_id);
    if (!c || !call_audio(c)) err = EINVAL;
    else { audio_mute(call_audio(c), mute != 0); g_call[call_id].muted = mute != 0; }
    re_thread_leave();
    return err;
}


IVR_API int IVR_CALL ivr_call_get_stats(int call_id, ivr_call_stats *out)
{
    struct call *c;
    int err = 0;
    if (!out) return EINVAL;
    memset(out, 0, sizeof(*out));
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    c = call_get(call_id);
    if (!c) err = EINVAL;
    else {
        const struct stream *s = audio_strm(call_audio(c));
        const struct rtcp_stats *rs = s ? stream_rtcp_stats(s) : NULL;
        const struct aucodec *ac = audio_codec(call_audio(c), true);
        if (ac) { snprintf(out->codec, sizeof(out->codec), "%s", ac->name); out->clock_rate = (int)ac->srate; }
        if (rs) {
            out->rtt_ms = rs->rtt / 1000.0;
            out->jitter_ms = rs->rx.jit / 1000.0;
            out->rx_packets = rs->rx.sent;
            out->rx_lost = rs->rx.lost > 0 ? (unsigned)rs->rx.lost : 0;
        }
        if (s) {
            out->tx_bytes = stream_metric_get_tx_n_bytes(s);
            out->rx_bytes = stream_metric_get_rx_n_bytes(s);
            out->srtp_active = stream_is_secure(s);
        }
        out->valid = 1;
    }
    re_thread_leave();
    return err;
}

/* ------------------------------------------------------------------ call recording
 *
 * Like pjsua's recorder on Windows: one WAV file (16-bit PCM, the call's codec rate, mono) with both sides mixed.
 * The "ivrrec" audio filter, registered after the echo canceller, sees the microphone after echo cancellation
 * (encoder side, also silence while muted) and the far end as decoded (decoder side). The microphone's frames set the
 * pace: each one is mixed with the same amount of far-end audio from a small buffer (silence if none came, e.g. on
 * hold) and written. Recording ends with ivr_call_record_stop or when the call closes; the WAV header gets its sizes
 * then. The filter runs on the audio threads: everything here is under g_rec_mtx, and does no work for calls that are
 * not being recorded. If the codec's rate or channels change mid-call, writing stops (the file stays valid).
 */
#define IVR_REC_MAX_SAMPC  (48000 / 1000 * 60 * 2)   /* one frame: up to 60 ms at 48 kHz, stereo */
#define IVR_REC_DATA_MAX   0x7FFFFF00u                /* WAV limit (sizes are 32-bit); about 6 h at 48 kHz */

typedef struct ivr_rec {
    const struct audio *au;          /* the recorded call's audio; NULL = not recording */
    FILE          *f;
    uint32_t       srate;            /* set by the first microphone frame */
    uint8_t        ch;
    uint32_t       data_bytes;
    int            stopped;          /* rate changed, write failed or too long: keep the file, write no more */
    struct aubuf  *farbuf;           /* far-end frames waiting to be mixed in ("far" is a Windows macro) */
} ivr_rec;

static ivr_rec  g_rec[IVR_MAX_CALLS];   /* index = call id */
static int16_t  g_rec_far[IVR_REC_MAX_SAMPC];
static int16_t  g_rec_mix[IVR_REC_MAX_SAMPC];

static void put_le32(uint8_t *p, uint32_t v) { p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); p[2] = (uint8_t)(v >> 16); p[3] = (uint8_t)(v >> 24); }
static void put_le16(uint8_t *p, uint16_t v) { p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); }

static int wav_header_write(FILE *f, uint32_t srate, uint8_t ch, uint32_t data_bytes)
{
    uint8_t h[44];
    memcpy(h, "RIFF", 4); put_le32(h + 4, 36 + data_bytes); memcpy(h + 8, "WAVEfmt ", 8);
    put_le32(h + 16, 16); put_le16(h + 20, 1); put_le16(h + 22, ch);
    put_le32(h + 24, srate); put_le32(h + 28, srate * ch * 2); put_le16(h + 32, (uint16_t)(ch * 2)); put_le16(h + 34, 16);
    memcpy(h + 36, "data", 4); put_le32(h + 40, data_bytes);
    if (fseek(f, 0, SEEK_SET) != 0) return EIO;
    return fwrite(h, 1, sizeof(h), f) == sizeof(h) ? 0 : EIO;
}

/* under g_rec_mtx */
static void rec_close_locked(ivr_rec *r)
{
    if (r->f) {
        /* no microphone frame came: an empty but valid file */
        (void)wav_header_write(r->f, r->srate ? r->srate : 8000, r->ch ? r->ch : 1, r->data_bytes);
        fclose(r->f);
    }
    r->farbuf = mem_deref(r->farbuf);
    memset(r, 0, sizeof(*r));
}

static void rec_close(int call_id)
{
    if (call_id < 0 || call_id >= IVR_MAX_CALLS) return;
    mtx_lock(&g_rec_mtx);
    if (g_rec[call_id].au) rec_close_locked(&g_rec[call_id]);
    mtx_unlock(&g_rec_mtx);
}

/* under g_rec_mtx */
static ivr_rec *rec_find(const struct audio *au)
{
    if (!au) return NULL;
    for (int i = 0; i < IVR_MAX_CALLS; i++)
        if (g_rec[i].au == au && !g_rec[i].stopped) return &g_rec[i];
    return NULL;
}

struct rec_enc { struct aufilt_enc_st af; const struct audio *au; };
struct rec_dec { struct aufilt_dec_st af; const struct audio *au; };

static void rec_enc_destructor(void *arg) { list_unlink(&((struct rec_enc *)arg)->af.le); }
static void rec_dec_destructor(void *arg) { list_unlink(&((struct rec_dec *)arg)->af.le); }

static int rec_encupd(struct aufilt_enc_st **stp, void **ctx, const struct aufilt *af,
                      struct aufilt_prm *prm, const struct audio *au)
{
    struct rec_enc *st;
    (void)ctx;
    if (!stp || !af || !prm) return EINVAL;
    if (*stp) return 0;
    if (prm->fmt != AUFMT_S16LE) return ENOTSUP;   /* skipped (baresip-webrtc-aec.patch): no recording */
    st = mem_zalloc(sizeof(*st), rec_enc_destructor);
    if (!st) return ENOMEM;
    st->au = au;
    *stp = (struct aufilt_enc_st *)st;
    return 0;
}

static int rec_decupd(struct aufilt_dec_st **stp, void **ctx, const struct aufilt *af,
                      struct aufilt_prm *prm, const struct audio *au)
{
    struct rec_dec *st;
    (void)ctx;
    if (!stp || !af || !prm) return EINVAL;
    if (*stp) return 0;
    if (prm->fmt != AUFMT_S16LE) return ENOTSUP;
    st = mem_zalloc(sizeof(*st), rec_dec_destructor);
    if (!st) return ENOMEM;
    st->au = au;
    *stp = (struct aufilt_dec_st *)st;
    return 0;
}

/* the far end: kept until the microphone's next frame takes it */
static int rec_decode(struct aufilt_dec_st *st, struct auframe *af)
{
    ivr_rec *r;
    if (af->fmt != AUFMT_S16LE || !af->sampc) return 0;
    mtx_lock(&g_rec_mtx);
    r = rec_find(((struct rec_dec *)st)->au);
    if (r && r->srate == af->srate && r->ch == af->ch) {
        if (!r->farbuf) {
            size_t ms20 = (size_t)af->srate * af->ch * 2 / 50;   /* bytes in 20 ms */
            (void)aubuf_alloc(&r->farbuf, ms20 * 2, ms20 * 15);  /* starts after 40 ms, drops beyond 300 ms */
        }
        if (r->farbuf) (void)aubuf_write_auframe(r->farbuf, af);
    }
    mtx_unlock(&g_rec_mtx);
    return 0;
}

/* the microphone (after the echo canceller): mixed with the far end and written */
static int rec_encode(struct aufilt_enc_st *st, struct auframe *af)
{
    ivr_rec *r;
    const int16_t *mic = af->sampv;
    size_t bytes;
    if (af->fmt != AUFMT_S16LE || !af->sampc) return 0;
    mtx_lock(&g_rec_mtx);
    r = rec_find(((struct rec_enc *)st)->au);
    if (!r) goto out;
    if (!r->srate) { r->srate = af->srate; r->ch = af->ch; }
    bytes = af->sampc * 2;
    if (r->srate != af->srate || r->ch != af->ch || af->sampc > IVR_REC_MAX_SAMPC
        || r->data_bytes + bytes > IVR_REC_DATA_MAX) {
        r->stopped = 1;
        goto out;
    }
    memset(g_rec_far, 0, bytes);
    if (r->farbuf) {
        struct auframe fa;
        auframe_init(&fa, AUFMT_S16LE, g_rec_far, af->sampc, af->srate, af->ch);
        aubuf_read_auframe(r->farbuf, &fa);   /* silence when nothing is waiting */
    }
    for (size_t i = 0; i < af->sampc; i++) {
        int v = mic[i] + g_rec_far[i];
        g_rec_mix[i] = (int16_t)(v > 32767 ? 32767 : v < -32768 ? -32768 : v);
    }
    if (fwrite(g_rec_mix, 1, bytes, r->f) != bytes) r->stopped = 1;
    else r->data_bytes += (uint32_t)bytes;
 out:
    mtx_unlock(&g_rec_mtx);
    return 0;
}

static struct aufilt g_rec_filt = {
    .name = "ivrrec", .encupdh = rec_encupd, .ench = rec_encode, .decupdh = rec_decupd, .dech = rec_decode
};

static void rec_filter_register(int on)
{
    if (on) aufilt_register(baresip_aufiltl(), &g_rec_filt);
    else {
        aufilt_unregister(&g_rec_filt);
        for (int i = 0; i < IVR_MAX_CALLS; i++) rec_close(i);
    }
}

IVR_API int IVR_CALL ivr_call_record_start(int call_id, const char *wav_path)
{
    struct call *c;
    struct audio *au;
    FILE *f = NULL;
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (!wav_path || !*wav_path) return EINVAL;
    re_thread_enter();
    c = call_get(call_id);
    au = c ? call_audio(c) : NULL;
    if (!au) { err = EINVAL; goto out; }
    mtx_lock(&g_rec_mtx);
    if (g_rec[call_id].au) err = EALREADY;
    else if (!(f = fopen(wav_path, "wb"))) err = errno ? errno : EIO;
    else if ((err = wav_header_write(f, 8000, 1, 0)) != 0) { fclose(f); remove(wav_path); }   /* sizes at the end */
    else { g_rec[call_id].au = au; g_rec[call_id].f = f; }
    mtx_unlock(&g_rec_mtx);
 out:
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_call_record_stop(int call_id)
{
    if (!engine_ready()) return IVR_E_NOT_INIT;
    if (call_id < 0 || call_id >= IVR_MAX_CALLS) return EINVAL;
    rec_close(call_id);   /* not recording: nothing to do, as on Windows */
    return 0;
}

/* ------------------------------------------------------------------ audio devices
 *
 * The driver module (wasapi / coreaudio) lists its devices in ausrc->dev_list and auplay->dev_list when it loads.
 * We keep one snapshot table: capture devices first, then playback devices; an index is a position in it
 * (like a pjmedia device index; each entry has input_count or output_count, not both).
 * Choosing devices only stores them in the config: nothing opens the microphone while idle (same rule as the
 * PJSIP build's PJSUA_SND_DEV_NO_IMMEDIATE_OPEN). Active calls switch at once.
 */

static int any_call_active(void)
{
    for (int i = 0; i < IVR_MAX_CALLS; i++) if (g_call[i].used) return 1;
    return 0;
}

static void dev_snapshot(void)
{
    struct le *le, *de;
    g_dev_count = 0;

    for (le = list_head(baresip_ausrcl()); le; le = le->next) {
        const struct ausrc *as = le->data;
        if (!as->name || strcmp(as->name, IVR_AUDIO_DRIVER)) continue;
        for (de = list_head(&as->dev_list); de && g_dev_count < IVR_MAX_DEVS; de = de->next) {
            const struct mediadev *md = de->data;
            ivr_dev *d = &g_dev[g_dev_count++];
            snprintf(d->name, sizeof(d->name), "%s", md->name ? md->name : "");
            d->input = 1;
            d->channels = md->src.channels ? (int)md->src.channels : 1;
        }
    }
    for (le = list_head(baresip_auplayl()); le; le = le->next) {
        const struct auplay *ap = le->data;
        if (!ap->name || strcmp(ap->name, IVR_AUDIO_DRIVER)) continue;
        for (de = list_head(&ap->dev_list); de && g_dev_count < IVR_MAX_DEVS; de = de->next) {
            const struct mediadev *md = de->data;
            ivr_dev *d = &g_dev[g_dev_count++];
            snprintf(d->name, sizeof(d->name), "%s", md->name ? md->name : "");
            d->input = 0;
            d->channels = md->play.channels ? (int)md->play.channels : 2;
        }
    }
}

IVR_API int IVR_CALL ivr_audio_refresh(void)
{
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    /* the driver enumerates devices only when it loads: reload it to see plugged/unplugged devices.
       Never while a call is active (its streams use the driver); then only the snapshot is rebuilt. */
    if (!any_call_active()) {
        module_unload(IVR_AUDIO_DRIVER);
        err = module_load(".", IVR_AUDIO_DRIVER);
    }
    dev_snapshot();
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_audio_dev_count(void)
{
    int n;
    if (!engine_ready()) return 0;
    re_thread_enter();
    if (g_dev_count == 0) dev_snapshot();
    n = g_dev_count;
    re_thread_leave();
    return n;
}

IVR_API int IVR_CALL ivr_audio_dev_info(int index, ivr_audio_device *out)
{
    int err = 0;
    if (!out) return EINVAL;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    if (g_dev_count == 0) dev_snapshot();
    if (index < 0 || index >= g_dev_count) err = ENOENT;
    else {
        memset(out, 0, sizeof(*out));
        out->index = index;
        snprintf(out->name, sizeof(out->name), "%s", g_dev[index].name);
        snprintf(out->driver, sizeof(out->driver), "%s", IVR_AUDIO_DRIVER);
        out->input_count = g_dev[index].input ? g_dev[index].channels : 0;
        out->output_count = g_dev[index].input ? 0 : g_dev[index].channels;
    }
    re_thread_leave();
    return err;
}

/* -1 (capture) / -2 (playback), or any negative index = the system default device */
IVR_API int IVR_CALL ivr_audio_set_devices(int capture_index, int playback_index)
{
    struct config *cfg;
    char cap[128], play[128];
    int err = 0;

    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    if (g_dev_count == 0) dev_snapshot();

    if (capture_index < 0) snprintf(cap, sizeof(cap), "default");
    else if (capture_index < g_dev_count && g_dev[capture_index].input) snprintf(cap, sizeof(cap), "%s", g_dev[capture_index].name);
    else err = EINVAL;

    if (playback_index < 0) snprintf(play, sizeof(play), "default");
    else if (playback_index < g_dev_count && !g_dev[playback_index].input) snprintf(play, sizeof(play), "%s", g_dev[playback_index].name);
    else err = EINVAL;

    cfg = conf_config();
    if (!err && cfg) {
        /* new calls use these (audio_alloc reads the config) */
        snprintf(cfg->audio.src_mod, sizeof(cfg->audio.src_mod), "%s", IVR_AUDIO_DRIVER);
        snprintf(cfg->audio.src_dev, sizeof(cfg->audio.src_dev), "%s", cap);
        snprintf(cfg->audio.play_mod, sizeof(cfg->audio.play_mod), "%s", IVR_AUDIO_DRIVER);
        snprintf(cfg->audio.play_dev, sizeof(cfg->audio.play_dev), "%s", play);
        snprintf(cfg->audio.alert_mod, sizeof(cfg->audio.alert_mod), "%s", IVR_AUDIO_DRIVER);
        snprintf(cfg->audio.alert_dev, sizeof(cfg->audio.alert_dev), "%s", play);

        /* active calls switch now (device change mid-call, e.g. a headset was plugged in) */
        for (int i = 0; i < IVR_MAX_CALLS; i++) {
            struct audio *au;
            if (!g_call[i].used || !(au = call_audio(g_call[i].call))) continue;
            if (g_call[i].state != ST_CONFIRMED && g_call[i].state != ST_CONNECTING) continue;
            int e1 = audio_set_source(au, IVR_AUDIO_DRIVER, cap);
            int e2 = audio_set_player(au, IVR_AUDIO_DRIVER, play);
            if (!err) err = e1 ? e1 : e2;
        }
    }
    re_thread_leave();
    return err;
}

/* ------------------------------------------------------------------ echo cancellation
 *
 * WebRTC AEC3 through baresip's webrtc_aec audio filter (webrtc-audio-processing 1.3, built by build-engine.sh): the
 * microphone frames (encoder side) are cleaned with the far end's frames (decoder side) as the reference. The module
 * also turns on WebRTC's adaptive digital gain. IVR_AUDIO_EC switches the filter on or off for the calls that start
 * after it (a call keeps the filters it started with); NS / AGC / VAD have no separate switch here, and the echo tail
 * is not used (AEC3 finds the echo delay itself). A build without the library: EC is refused (IVR_E_NOTSUP).
 * The echo test (ivr_audio_echo_test) is not filtered: it plays the raw microphone.
 */
static void audio_processing_apply(void)
{
#ifdef IVR_HAVE_WEBRTC_AEC
    aufilt_enable(baresip_aufiltl(), "webrtc_aec", (g_audio_flags & IVR_AUDIO_EC) != 0);
#endif
}

IVR_API int IVR_CALL ivr_audio_set_processing(int audio_flags, int ec_tail_ms)
{
    (void)ec_tail_ms;
    if (!engine_ready()) return IVR_E_NOT_INIT;
#ifndef IVR_HAVE_WEBRTC_AEC
    if (audio_flags & IVR_AUDIO_EC) return IVR_E_NOTSUP;
#endif
    re_thread_enter();
    g_audio_flags = audio_flags;
    audio_processing_apply();
    re_thread_leave();
    return 0;
}

#ifdef IVR_SPIKE_TRACE
/* Engine test [19] only (IVR_TEST_ECHO): a simulated acoustic echo. The far end's audio (decoder side) comes back into
 * the microphone (encoder side) IVR_TEST_ECHO_MS later at half level, as from a speaker next to the microphone.
 * This filter runs before the echo canceller, so with IVR_AUDIO_EC the far end should hardly hear itself. */
#define IVR_TEST_ECHO_MS 60
struct test_echo_enc { struct aufilt_enc_st af; };
struct test_echo_dec { struct aufilt_dec_st af; };
static struct aubuf *g_test_echo_buf;
static int16_t g_test_echo_tmp[48000 / 50 * 2];   /* one 20 ms frame, 48 kHz, up to stereo */

static void test_echo_enc_destructor(void *arg) { list_unlink(&((struct test_echo_enc *)arg)->af.le); }
static void test_echo_dec_destructor(void *arg) { list_unlink(&((struct test_echo_dec *)arg)->af.le); }

static int test_echo_encupd(struct aufilt_enc_st **stp, void **ctx, const struct aufilt *af,
                            struct aufilt_prm *prm, const struct audio *au)
{
    size_t delay;
    (void)ctx; (void)au;
    if (!stp || !af || !prm) return EINVAL;
    if (*stp) return 0;
    if (prm->fmt != AUFMT_S16LE) return ENOTSUP;
    delay = (size_t)prm->srate * prm->ch * 2 * IVR_TEST_ECHO_MS / 1000;
    if (!g_test_echo_buf && aubuf_alloc(&g_test_echo_buf, delay, delay * 20)) return ENOMEM;
    *stp = mem_zalloc(sizeof(struct test_echo_enc), test_echo_enc_destructor);
    return *stp ? 0 : ENOMEM;
}

static int test_echo_decupd(struct aufilt_dec_st **stp, void **ctx, const struct aufilt *af,
                            struct aufilt_prm *prm, const struct audio *au)
{
    (void)ctx; (void)au;
    if (!stp || !af || !prm) return EINVAL;
    if (*stp) return 0;
    if (prm->fmt != AUFMT_S16LE) return ENOTSUP;
    *stp = mem_zalloc(sizeof(struct test_echo_dec), test_echo_dec_destructor);
    return *stp ? 0 : ENOMEM;
}

static int test_echo_decode(struct aufilt_dec_st *st, struct auframe *af)   /* the far end, heard by the "room" */
{
    (void)st;
    if (g_test_echo_buf && af->fmt == AUFMT_S16LE) (void)aubuf_write_auframe(g_test_echo_buf, af);
    return 0;
}

static int test_echo_encode(struct aufilt_enc_st *st, struct auframe *af)   /* the microphone picks it up */
{
    struct auframe echo;
    int16_t *mic = af->sampv;
    (void)st;
    if (!g_test_echo_buf || af->fmt != AUFMT_S16LE || af->sampc > sizeof(g_test_echo_tmp) / sizeof(int16_t)) return 0;
    auframe_init(&echo, AUFMT_S16LE, g_test_echo_tmp, af->sampc, af->srate, af->ch);
    aubuf_read_auframe(g_test_echo_buf, &echo);      /* silence until IVR_TEST_ECHO_MS have arrived */
    for (size_t i = 0; i < af->sampc; i++) {
        int v = mic[i] / 2 + g_test_echo_tmp[i] / 2;   /* near end and echo, each at half level */
        mic[i] = (int16_t)v;
    }
    return 0;
}

static struct aufilt g_test_echo_filt = {
    .name = "ivrtestecho", .encupdh = test_echo_encupd, .ench = test_echo_encode,
    .decupdh = test_echo_decupd, .dech = test_echo_decode
};

static void test_echo_register(int on)
{
    if (on) aufilt_register(baresip_aufiltl(), &g_test_echo_filt);
    else {
        aufilt_unregister(&g_test_echo_filt);
        g_test_echo_buf = mem_deref(g_test_echo_buf);
    }
}
#endif

/* ------------------------------------------------------------------ microphone level and echo test
 *
 * The level (0..255, like pjsua's conference level on Windows) is taken from the frames the microphone delivers:
 * in a call through the "ivrlevel" audio filter (it only reads the frames), during the echo test from the test's
 * own source. With no frame for IVR_LEVEL_STALE_MS the level is 0: nothing opens the microphone just to measure it.
 *
 * The echo test (Settings > Audio) plays the microphone back on the call speaker, through a small buffer, with the
 * devices chosen for calls. It is refused while a call exists (the caller would hear the loop), and a new call
 * stops it. The read and write handlers run on the audio driver's threads: they only touch the buffer (which has
 * its own lock) and the level.
 */
#define IVR_ECHO_SRATE     16000
#define IVR_ECHO_PTIME     20
#define IVR_LEVEL_STALE_MS 500

static volatile int g_mic_level;
static volatile uint64_t g_mic_ts;

static struct {
    struct ausrc_st *src;
    struct auplay_st *play;
    struct aubuf *buf;
} g_echo;

static void mic_level_put(const struct auframe *af)
{
    double db;
    int lvl;
    if (!af || !af->sampv || !af->sampc) return;
    if (af->fmt != AUFMT_S16LE && af->fmt != AUFMT_FLOAT) return;
    db = aulevel_calc_dbov(af->fmt, af->sampv, af->sampc);   /* -96 (silence) .. 0 dBov */
    lvl = (int)((db + 60.0) * 255.0 / 60.0 + 0.5);            /* -60 dBov and below = 0 */
    if (lvl < 0) lvl = 0;
    if (lvl > 255) lvl = 255;
    g_mic_level = lvl;
    g_mic_ts = tmr_jiffies();
}

struct level_enc {
    struct aufilt_enc_st af;   /* base, first */
};

static void level_enc_destructor(void *arg)
{
    struct level_enc *st = arg;
    list_unlink(&st->af.le);
}

static int level_encode_update(struct aufilt_enc_st **stp, void **ctx, const struct aufilt *af,
                               struct aufilt_prm *prm, const struct audio *au)
{
    struct level_enc *st;
    (void)ctx; (void)prm; (void)au;
    if (!stp || !af) return EINVAL;
    if (*stp) return 0;
    st = mem_zalloc(sizeof(*st), level_enc_destructor);
    if (!st) return ENOMEM;
    *stp = (struct aufilt_enc_st *)st;
    return 0;
}

static int level_encode(struct aufilt_enc_st *st, struct auframe *af)
{
    (void)st;
    mic_level_put(af);
    return 0;
}

static struct aufilt g_level_filt = {
    .name = "ivrlevel", .encupdh = level_encode_update, .ench = level_encode
};

static void level_filter_register(int on)
{
    if (on) aufilt_register(baresip_aufiltl(), &g_level_filt);
    else aufilt_unregister(&g_level_filt);
}

static void echo_src_read(struct auframe *af, void *arg)
{
    mic_level_put(af);
    (void)aubuf_write_auframe(arg, af);
}

static void echo_src_error(int err, const char *str, void *arg)
{
    (void)err; (void)str; (void)arg;   /* the app stops the test after a few seconds; the level shows 0 */
}

static void echo_play_write(struct auframe *af, void *arg)
{
    aubuf_read_auframe(arg, af);       /* silence while the buffer fills */
}

static void echo_stop(void)
{
    /* the source and the player first: freeing them stops their threads, then nothing uses the buffer */
    g_echo.src = mem_deref(g_echo.src);
    g_echo.play = mem_deref(g_echo.play);
    g_echo.buf = mem_deref(g_echo.buf);
}

static int echo_start(const struct config *cfg)
{
    struct ausrc_prm sp;
    struct auplay_prm pp;
    const size_t frame = IVR_ECHO_SRATE * 2 * IVR_ECHO_PTIME / 1000;   /* bytes of one 20 ms mono S16 frame */
    int err;

    memset(&sp, 0, sizeof(sp));
    sp.srate = IVR_ECHO_SRATE; sp.ch = 1; sp.ptime = IVR_ECHO_PTIME; sp.fmt = AUFMT_S16LE;
    memset(&pp, 0, sizeof(pp));
    pp.srate = IVR_ECHO_SRATE; pp.ch = 1; pp.ptime = IVR_ECHO_PTIME; pp.fmt = AUFMT_S16LE;

    err = aubuf_alloc(&g_echo.buf, frame * 2, frame * 15);    /* 40 ms before playing, at most 300 ms behind */
    if (!err) err = auplay_alloc(&g_echo.play, baresip_auplayl(), cfg->audio.play_mod, &pp, cfg->audio.play_dev,
                                 echo_play_write, g_echo.buf);
    if (!err) err = ausrc_alloc(&g_echo.src, baresip_ausrcl(), cfg->audio.src_mod, &sp, cfg->audio.src_dev,
                                echo_src_read, echo_src_error, g_echo.buf);
    if (err) echo_stop();
    return err;
}

IVR_API int IVR_CALL ivr_audio_capture_level(void)
{
    int lvl = g_mic_level;
    if (!engine_ready()) return 0;
    if (tmr_jiffies() - g_mic_ts > IVR_LEVEL_STALE_MS) return 0;
    return lvl;
}

IVR_API int IVR_CALL ivr_audio_echo_test(int enable)
{
    struct config *cfg;
    int err = 0;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    if (!enable) echo_stop();
    else if (g_echo.src) err = 0;                  /* already on */
    else if (any_call_active()) err = EBUSY;
    else if (!(cfg = conf_config())) err = EINVAL;
    else err = echo_start(cfg);
    re_thread_leave();
    return err;
}
IVR_API int IVR_CALL ivr_codec_set_priority(const char *codec_id, int priority) { (void)codec_id; (void)priority; return IVR_E_NOTSUP; }

/* ------------------------------------------------------------------ subscriptions (BLF, MWI) and Fail2Ban
 *
 * A SUBSCRIBE authenticates with the account password, like a REGISTER, and libre asks for the password only once
 * per subscription. When the password changes on the PBX, every refresh would fail, and stock libre retries a failed
 * refresh every minute, 7 times. So:
 *  - mac/patches/re-sipsub-auth.patch: a subscription whose credentials are rejected ends at once, with no retry and
 *    no un-SUBSCRIBE;
 *  - a rejection (of a SUBSCRIBE or of a REGISTER) stops every subscription of that account at once and silently
 *    (sipsub_ivr_forget), until the account registers again;
 *  - new SUBSCRIBEs go out at least IVR_SUB_GAP_MS apart (checked when one is about to be sent), so their refreshes
 *    stay apart too: the first rejected refresh stops the others before they are sent (two round trips must fit in
 *    the gap). One failed attempt, not one per extension;
 *  - an un-SUBSCRIBE goes out only when the app removes one extension. At shutdown and when an account is removed
 *    (a new setup link usually brings a new password) subscriptions are dropped silently: un-SUBSCRIBEs with a
 *    password that changed on the PBX would all fail at once. The PBX ends them itself when they expire or a
 *    NOTIFY is not answered.
 */
#define IVR_SUB_GAP_MS 750

static uint64_t g_sub_last;   /* tmr_jiffies() of the last new SUBSCRIBE */

/* Takes the SUBSCRIBE slot: 0 = send now, else the milliseconds to wait. Checked right before sending, because
   timers started from an API thread can all fire at once when the engine loop wakes up. */
static uint64_t sub_slot_wait(void)
{
    uint64_t now = tmr_jiffies();
    if (g_sub_last && now < g_sub_last + IVR_SUB_GAP_MS) return g_sub_last + IVR_SUB_GAP_MS - now;
    g_sub_last = now;
    return 0;
}

/* Releases a subscription without an un-SUBSCRIBE. Returns NULL. */
static struct sipsub *subs_drop(struct sipsub *sub)
{
    if (sub) sipsub_ivr_forget(sub);
    return mem_deref(sub);
}

static int sub_auth_rejected(const struct sip_msg *msg)
{
    return msg && (msg->scode == 401 || msg->scode == 403 || msg->scode == 407);
}

/* The first registered account whose credentials were not rejected since, or -1. */
static int sub_account(void)
{
    for (int i = 0; i < IVR_MAX_ACCOUNTS; i++)
        if (g_acc[i].used && !g_acc[i].subs_blocked && ua_isregistered(g_acc[i].ua)) return i;
    return -1;
}

static int sub_auth_handler(char **username, char **password, const char *realm, void *arg)
{
    return account_auth(arg, username, password, realm);
}

static uint32_t sub_backoff(int *failc)
{
    uint32_t f = (uint32_t)(*failc < 5 ? *failc : 5);
    uint32_t wait = 60u << f;                              /* 1, 2, 4 .. 30 min */
    (*failc)++;
    return wait > 1800 ? 1800 : wait;
}

/* case-insensitive: does the n-character text p start with prefix? */
static int starts_ci(const char *p, size_t n, const char *prefix)
{
    size_t k = strlen(prefix);
    if (n < k) return 0;
    for (size_t i = 0; i < k; i++)
        if (tolower((unsigned char)p[i]) != tolower((unsigned char)prefix[i])) return 0;
    return 1;
}

/* ------------------------------------------------------------------ presence / BLF
 *
 * SUBSCRIBE to the "presence" event package (PIDF) with the first registered account, like pjsua buddies in the
 * Windows build. Asterisk (res_pjsip_exten_state) notes: Ready / On the phone / Ringing / On hold / Unavailable.
 * Fail2Ban: a SUBSCRIBE authenticates with the account password too. After 401/403/407 a buddy is not retried
 * until the account registers again; other failures retry with backoff (1 min .. 30 min).
 */

static void buddy_report(int id, int state, const char *note)
{
    g_buddy[id].state = state;
    if (g_cb.on_buddy_state) g_cb.on_buddy_state(id, state, note ? note : "");
}

/* same rules as map_blf() in the PJSIP wrapper */
static int pidf_to_blf(const char *body, char *note, size_t cap)
{
    const char *p, *q;
    int open = 0;

    note[0] = 0;
    if ((p = strstr(body, "<note")) && (p = strchr(p, '>')) && (q = strstr(p + 1, "</"))) {
        size_t n = (size_t)(q - (p + 1));
        if (n >= cap) n = cap - 1;
        memcpy(note, p + 1, n);
        note[n] = 0;
    }
    if ((p = strstr(body, "<basic")) && (p = strchr(p, '>'))) {
        while (*++p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') {}
        open = strncmp(p, "open", 4) == 0;
    }

    if (strstr(note, "Ringing") || strstr(note, "ringing")) return IVR_BLF_RINGING;
    if (strstr(note, "hold") || strstr(note, "Hold")) return IVR_BLF_HOLD;
    if (strstr(body, "on-the-phone") || strstr(body, ":busy") || strstr(note, "phone") || strstr(note, "Busy")
        || strstr(note, "In use"))
        return IVR_BLF_BUSY;
    if (p) return open ? IVR_BLF_AVAILABLE : IVR_BLF_OFFLINE;
    return IVR_BLF_UNKNOWN;
}

static void buddy_notify_handler(struct sip *sip, const struct sip_msg *msg, void *arg)
{
    ivr_buddy *b = arg;
    int id = (int)(b - g_buddy);
    const struct sip_hdr *ct = sip_msg_hdr(msg, SIP_HDR_CONTENT_TYPE);
    char body[8192], note[128];
    size_t n = mbuf_get_left(msg->mb);

    if (ct && pl_strcasecmp(&ct->val, "application/pidf+xml")) {
        sip_treplyf(NULL, NULL, sip, msg, false, 415, "Unsupported Media Type",
                    "Accept: application/pidf+xml\r\nContent-Length: 0\r\n\r\n");
        return;
    }
    (void)sip_treply(NULL, sip, msg, 200, "OK");
    b->failc = 0;

    if (!ct || n == 0) { buddy_report(id, IVR_BLF_UNKNOWN, ""); return; }   /* empty NOTIFY (pending) */
    if (n >= sizeof(body)) n = sizeof(body) - 1;
    memcpy(body, mbuf_buf(msg->mb), n);
    body[n] = 0;
    buddy_report(id, pidf_to_blf(body, note, sizeof(note)), note);
}

static void buddy_tmr_handler(void *arg);
static void buddy_close_handler(int err, const struct sip_msg *msg, const struct sipevent_substate *substate, void *arg);

static int buddy_subscribe(ivr_buddy *b)
{
    int a = sub_account();
    struct ua *ua;
    const char *routev[1];
    int err;

    if (a < 0) return ENOENT;   /* waits; buddies_kick() runs on the next successful REGISTER */
    ua = g_acc[a].ua;
    routev[0] = ua_outbound(ua);
    err = sipevent_subscribe(&b->sub, uag_sipevent_sock(), b->uri, NULL, account_aor(ua_account(ua)),
                             "presence", NULL, 600, ua_cuser(ua), routev, routev[0] ? 1 : 0,
                             sub_auth_handler, ua_account(ua), true, NULL,
                             buddy_notify_handler, buddy_close_handler, b, "Accept: application/pidf+xml\r\n");
    if (!err) b->acc = a;
    return err;
}

static void buddy_close_handler(int err, const struct sip_msg *msg, const struct sipevent_substate *substate, void *arg)
{
    ivr_buddy *b = arg;
    int id = (int)(b - g_buddy);
    int a = b->acc;
    uint32_t wait;

    b->sub = mem_deref(b->sub);
    b->acc = -1;

    if (sub_auth_rejected(msg)) {
        b->auth_failed = 1;   /* Fail2Ban: stop; buddies_kick() clears it after the next successful REGISTER */
        buddy_report(id, IVR_BLF_UNKNOWN, "");
        subs_block(a);        /* and every other subscription that uses these credentials */
        return;
    }
    if (substate && substate->reason == SIPEVENT_DEACTIVATED) wait = 5;          /* resubscribe soon (RFC 6665) */
    else if (substate && substate->reason == SIPEVENT_TIMEOUT) wait = 5;
    else if (substate && pl_isset(&substate->retry_after)) wait = pl_u32(&substate->retry_after);
    else wait = sub_backoff(&b->failc);
    (void)err;
    buddy_report(id, IVR_BLF_UNKNOWN, "");
    tmr_start(&b->tmr, (uint64_t)wait * 1000, buddy_tmr_handler, b);
}

static void buddy_tmr_handler(void *arg)
{
    ivr_buddy *b = arg;
    uint64_t wait;
    int err;
    b->queued = 0;
    if (!b->used || b->sub || b->auth_failed) return;
    if (sub_account() < 0) return;   /* no registered account: wait for buddies_kick() */
    if ((wait = sub_slot_wait()) != 0) {
        b->queued = 1;
        tmr_start(&b->tmr, wait, buddy_tmr_handler, b);
        return;
    }
    err = buddy_subscribe(b);
    /* ENOENT = no registered account: wait for buddies_kick(); other errors: back off */
    if (err && err != ENOENT) tmr_start(&b->tmr, (uint64_t)sub_backoff(&b->failc) * 1000, buddy_tmr_handler, b);
}

/* SUBSCRIBE as soon as a slot is free (sub_slot_wait) */
static void buddy_queue(ivr_buddy *b)
{
    tmr_cancel(&b->tmr);
    b->queued = 1;
    tmr_start(&b->tmr, 0, buddy_tmr_handler, b);
}

/* engine thread, after a successful REGISTER */
static void buddies_kick(void)
{
    for (int i = 0; i < IVR_MAX_BUDDIES; i++) {
        ivr_buddy *b = &g_buddy[i];
        if (!b->used || b->sub || b->queued) continue;
        b->auth_failed = 0;
        b->failc = 0;
        buddy_queue(b);
    }
}

IVR_API int IVR_CALL ivr_buddy_add(const char *uri, int *out_buddy_id)
{
    int slot = -1, err = 0;
    size_t len;

    if (!uri || !out_buddy_id) return EINVAL;
    len = strlen(uri);
    if (len < 5 || len >= sizeof(g_buddy[0].uri) || (strncmp(uri, "sip:", 4) && strncmp(uri, "sips:", 5))
        || strpbrk(uri, "<>\"\r\n "))
        return EINVAL;
    if (!engine_ready()) return IVR_E_NOT_INIT;

    re_thread_enter();
    for (int i = 0; i < IVR_MAX_BUDDIES; i++) if (!g_buddy[i].used) { slot = i; break; }
    if (slot < 0) err = ENOSPC;
    else {
        ivr_buddy *b = &g_buddy[slot];
        tmr_cancel(&b->tmr);
        memset(b, 0, sizeof(*b));
        tmr_init(&b->tmr);
        b->used = 1;
        b->acc = -1;
        snprintf(b->uri, sizeof(b->uri), "%s", uri);
        *out_buddy_id = slot;
        buddy_queue(b);   /* spaced out; without a registered account it waits for buddies_kick() */
        engine_wake();
    }
    re_thread_leave();
    return err;
}

IVR_API int IVR_CALL ivr_buddy_remove(int buddy_id)
{
    if (buddy_id < 0 || buddy_id >= IVR_MAX_BUDDIES) return EINVAL;
    if (!engine_ready()) return IVR_E_NOT_INIT;
    re_thread_enter();
    if (!g_buddy[buddy_id].used) { re_thread_leave(); return ENOENT; }
    tmr_cancel(&g_buddy[buddy_id].tmr);
    g_buddy[buddy_id].sub = mem_deref(g_buddy[buddy_id].sub);   /* sends SUBSCRIBE Expires: 0 */
    g_buddy[buddy_id].used = 0;
    re_thread_leave();
    return 0;
}

/* ------------------------------------------------------------------ MWI (RFC 3842)
 *
 * One "message-summary" SUBSCRIBE per account with mwi on, once the account registered (pjsua does the same on
 * Windows). Not handled yet: unsolicited MWI NOTIFYs (no SUBSCRIBE); libre answers them 481 before an application
 * listener sees them.
 */

/* "Voice-Message: 2/8 (0/2)" = 2 new, 8 old (urgent in brackets); only "Messages-Waiting: yes" = 1 new. account gets
   the "Message-Account:" value, trimmed (at most cap - 1 bytes; "" if none). The same results as on_mwi_info() /
   mwi_account() in the PJSIP wrapper. Header names in any case. */
static void mwi_parse(const char *body, int *nw, int *old, char *account, size_t cap)
{
    int voice = 0, waiting = 0;
    const char *p = body;

    *nw = 0;
    *old = 0;
    account[0] = 0;
    while (*p) {
        size_t n = strcspn(p, "\r\n");
        if (starts_ci(p, n, "Voice-Message:")) {
            const char *v = p + 14;
            char *e;
            long a, b = 0;
            while (*v == ' ' || *v == '\t') v++;
            a = strtol(v, &e, 10);
            if (e != v) {
                if (*e == '/') b = strtol(e + 1, NULL, 10);
                *nw  = a < 0 ? 0 : a > 9999 ? 9999 : (int)a;
                *old = b < 0 ? 0 : b > 9999 ? 9999 : (int)b;
                voice = 1;
            }
        }
        else if (starts_ci(p, n, "Messages-Waiting:")) {
            const char *v = p + 17;
            while (*v == ' ' || *v == '\t') v++;
            waiting = starts_ci(v, n - (size_t)(v - p), "yes");
        }
        else if (starts_ci(p, n, "Message-Account:") && !account[0]) {
            const char *v = p + 16, *e = p + n;
            size_t len;
            while (v < e && (*v == ' ' || *v == '\t')) v++;
            while (e > v && (e[-1] == ' ' || e[-1] == '\t')) e--;
            len = (size_t)(e - v) < cap - 1 ? (size_t)(e - v) : cap - 1;
            memcpy(account, v, len);
            account[len] = 0;
        }
        p += n;
        while (*p == '\r' || *p == '\n') p++;
    }
    if (!voice && waiting) *nw = 1;
}

static void mwi_tmr_handler(void *arg);

/* Answers a message-summary NOTIFY (415 for another body type, else 200) and reports its counts for account a.
   Returns 0 when it was answered with 200. */
static int mwi_deliver(struct sip *sip, const struct sip_msg *msg, int a)
{
    const struct sip_hdr *ct = sip_msg_hdr(msg, SIP_HDR_CONTENT_TYPE);
    char body[2048], account[256];
    size_t n = mbuf_get_left(msg->mb);
    int nw, old;

    if (ct && !starts_ci(ct->val.p, ct->val.l, "application/simple-message-summary")) {
        sip_treplyf(NULL, NULL, sip, msg, false, 415, "Unsupported Media Type",
                    "Accept: application/simple-message-summary\r\nContent-Length: 0\r\n\r\n");
        return EPROTO;
    }
    (void)sip_treply(NULL, sip, msg, 200, "OK");

    if (!ct || n == 0) return 0;   /* empty NOTIFY (pending) */
    if (n >= sizeof(body)) n = sizeof(body) - 1;
    memcpy(body, mbuf_buf(msg->mb), n);
    body[n] = 0;
    mwi_parse(body, &nw, &old, account, sizeof(account));
    if (g_cb.on_mwi) g_cb.on_mwi(a, nw, old, account);
    return 0;
}

static void mwi_notify_handler(struct sip *sip, const struct sip_msg *msg, void *arg)
{
    ivr_acc *acc = arg;
    if (!mwi_deliver(sip, msg, (int)(acc - g_acc))) acc->mwi_failc = 0;
}

/* Unsolicited MWI (Asterisk: "mailboxes" on the endpoint): a NOTIFY outside any dialog, without a SUBSCRIBE. libre
   would answer 481. Taken only when its Request-URI is the Contact of a registered account (the contact user that
   only the registrar was given), that account wants MWI and its subscriptions are not stopped (Fail2Ban). Sends no
   request; at worst a forged NOTIFY changes the count shown. Anything else goes back to libre (400 / 481). */
static bool unsolicited_notify_handler(struct sip *sip, const struct sip_msg *msg, const struct sipevent_event *event)
{
    struct ua *ua;
    int a;

    if (!event || pl_strcasecmp(&event->event, "message-summary")) return false;
    ua = uag_find_msg(msg);
    a = ua ? acc_index(ua) : -1;
    if (a < 0 || !ua_local_cuser(ua) || pl_strcasecmp(&msg->uri.user, ua_local_cuser(ua)) || !ua_isregistered(ua)
        || g_acc[a].subs_blocked || !account_mwi(ua_account(ua))) {
        emit_log(4, "MWI: unsolicited NOTIFY not for a registered account with voicemail, not taken\n");
        return false;
    }
    (void)mwi_deliver(sip, msg, a);
    return true;
}

static void mwi_close_handler(int err, const struct sip_msg *msg, const struct sipevent_substate *substate, void *arg)
{
    ivr_acc *acc = arg;
    int a = (int)(acc - g_acc);
    uint32_t wait;
    (void)err;

    acc->mwi_sub = mem_deref(acc->mwi_sub);

    if (sub_auth_rejected(msg)) {
        subs_block(a);   /* Fail2Ban: this account's subscriptions wait for the next successful REGISTER */
        return;
    }
    if (msg && (msg->scode == 404 || msg->scode == 405 || msg->scode == 489)) {
        acc->mwi_unsupported = 1;   /* no mailbox on the PBX for this account: do not ask on every REGISTER */
        emit_log(3, "MWI: the PBX has no voicemail subscription for this account\n");
        return;
    }
    if (substate && substate->reason == SIPEVENT_DEACTIVATED) wait = 5;
    else if (substate && substate->reason == SIPEVENT_TIMEOUT) wait = 5;
    else if (substate && pl_isset(&substate->retry_after)) wait = pl_u32(&substate->retry_after);
    else wait = sub_backoff(&acc->mwi_failc);
    tmr_start(&acc->mwi_tmr, (uint64_t)wait * 1000, mwi_tmr_handler, acc);
}

static int mwi_subscribe(int a)
{
    struct ua *ua = g_acc[a].ua;
    struct account *acc = ua_account(ua);
    const char *routev[1];
    char uri[512];

    if (g_acc[a].subs_blocked || !ua_isregistered(ua)) return ENOENT;
    /* the account's own URI with its parameters: ;transport=tls stays, never a weaker transport than REGISTER */
    if (re_snprintf(uri, sizeof(uri), "%H", uri_encode, account_luri(acc)) <= 0) return EINVAL;
    routev[0] = ua_outbound(ua);
    return sipevent_subscribe(&g_acc[a].mwi_sub, uag_sipevent_sock(), uri, NULL, account_aor(acc),
                              "message-summary", NULL, 600, ua_cuser(ua), routev, routev[0] ? 1 : 0,
                              sub_auth_handler, acc, true, NULL, mwi_notify_handler, mwi_close_handler, &g_acc[a],
                              "Accept: application/simple-message-summary\r\n");
}

static void mwi_tmr_handler(void *arg)
{
    ivr_acc *acc = arg;
    uint64_t wait;
    int err;
    acc->mwi_queued = 0;
    if (!acc->used || acc->mwi_sub || acc->mwi_unsupported) return;
    if (acc->subs_blocked || !ua_isregistered(acc->ua)) return;   /* waits for mwi_kick() */
    if ((wait = sub_slot_wait()) != 0) {
        acc->mwi_queued = 1;
        tmr_start(&acc->mwi_tmr, wait, mwi_tmr_handler, acc);
        return;
    }
    err = mwi_subscribe((int)(acc - g_acc));
    /* ENOENT = not registered (or blocked): wait for mwi_kick(); other errors: back off */
    if (err && err != ENOENT) tmr_start(&acc->mwi_tmr, (uint64_t)sub_backoff(&acc->mwi_failc) * 1000, mwi_tmr_handler, acc);
}

/* engine thread, after account a registered */
static void mwi_kick(int a)
{
    ivr_acc *acc = &g_acc[a];
    if (!acc->used || acc->mwi_sub || acc->mwi_queued || acc->mwi_unsupported) return;
    if (!account_mwi(ua_account(acc->ua))) return;
    acc->mwi_failc = 0;
    tmr_cancel(&acc->mwi_tmr);
    acc->mwi_queued = 1;
    tmr_start(&acc->mwi_tmr, 0, mwi_tmr_handler, acc);
}

/* The PBX rejected account a's credentials (a REGISTER or a SUBSCRIBE): stop all its subscriptions now, without
   un-SUBSCRIBE, until it registers again (Fail2Ban). */
static void subs_block(int a)
{
    if (a < 0 || a >= IVR_MAX_ACCOUNTS || !g_acc[a].used) return;
    if (!g_acc[a].subs_blocked)
        emit_log(2, "subscriptions stopped: the PBX rejected the credentials (until the next successful REGISTER)\n");
    g_acc[a].subs_blocked = 1;
    tmr_cancel(&g_acc[a].mwi_tmr);
    g_acc[a].mwi_queued = 0;
    g_acc[a].mwi_sub = subs_drop(g_acc[a].mwi_sub);
    for (int i = 0; i < IVR_MAX_BUDDIES; i++) {
        ivr_buddy *b = &g_buddy[i];
        if (!b->used || b->acc != a) continue;
        tmr_cancel(&b->tmr);
        b->queued = 0;
        b->sub = subs_drop(b->sub);
        b->acc = -1;
        b->auth_failed = 1;
        buddy_report(i, IVR_BLF_UNKNOWN, "");
    }
}
