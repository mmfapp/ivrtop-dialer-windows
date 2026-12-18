/*
 * ivrtop_sip.c - Flat C wrapper over PJSUA for the IVRTOP Dialer.
 * See ivrtop_sip.h for the threading / lifetime contract.
 *
 * Built against pjproject 2.15.x (see scripts/build-pjsip.ps1 and native/config_site.h).
 * License note: pjproject is GPLv2 OR commercial (Teluu). Closed-source distribution requires
 * the commercial license - see windows/docs/LICENSING.md.
 */
#define IVRTOP_SIP_EXPORTS 1
#include "ivrtop_sip.h"

#include <pjsua-lib/pjsua.h>
#include <pjsua-lib/pjsua_internal.h>   /* pjsua_var.calls[].xfer_sub: progress NOTIFYs for a REFER we follow */
#include <pjmedia/tonegen.h>
#include <pjmedia/alaw_ulaw.h>
#include <math.h>
#include <pjmedia/transport_srtp.h>
#include <stdio.h>
#include <string.h>

#define THIS_FILE "ivrtop_sip.c"

#ifdef IVR_TEST_NULL_AUDIO
/* windows/tests/engine-test/ivr_test_audio.c, linked into the engine test program only */
pj_status_t ivr_test_audio_start(void);
#endif

#ifndef PJ_VERSION_NUM
#  define PJ_VERSION_NUM 0
#endif
/* PJSIP >= 2.13 has the WebRTC AEC3 / AGC echo flags. */
#if PJ_VERSION_NUM >= 0x020d0000
#  define IVR_HAS_AEC_AGC 1
#else
#  define IVR_HAS_AEC_AGC 0
#endif

#define IVR_MAX_HEADERS 8

/* ---------------- global state ---------------- */
static volatile int  g_running = 0;
static ivr_callbacks g_cb;
static unsigned      g_clock_rate = 16000;
static pjsua_transport_id g_tp_udp = PJSUA_INVALID_ID, g_tp_tcp = PJSUA_INVALID_ID, g_tp_tls = PJSUA_INVALID_ID;
static pjsua_transport_id g_tp_udp6 = PJSUA_INVALID_ID, g_tp_tcp6 = PJSUA_INVALID_ID, g_tp_tls6 = PJSUA_INVALID_ID;

typedef struct call_extra {
    volatile int        muted;
    pjsua_recorder_id   recorder;
    pj_pool_t          *tone_pool;
    pjmedia_port       *tone_port;
    pjsua_conf_port_id  tone_slot;
    pj_uint64_t         dtmf_until_ms; /* when the queued RFC 4733 digits should be out (estimate) */
    int                 hold_pending;  /* ivr_call_set_hold waits for them (under PJSUA_LOCK) */
    int                 hold_wait;     /* polls so far */
    unsigned            hold_seq;      /* which request the pending timer belongs to */
} call_extra;

static call_extra g_calls[PJSUA_MAX_CALLS];
static unsigned   g_hold_seq = 0;

/* Fail2Ban for subscriptions, as on the Mac: when the PBX rejects an account's credentials (a REGISTER, a BLF or an
   MWI SUBSCRIBE), all of that account's subscriptions stop at once, without un-SUBSCRIBE, until its next successful
   REGISTER. BLF subscriptions also wait for that REGISTER when they are added. Under PJSUA_LOCK. */
static int g_subs_blocked[PJSUA_MAX_ACC];
static int g_mwi_wanted[PJSUA_MAX_ACC];        /* the app's MWI setting (cfg.mwi_enabled is off while blocked) */
static int g_registered[PJSUA_MAX_ACC];        /* last REGISTER answer was 2xx with expires > 0 */
static int g_buddy_waiting[PJSUA_MAX_BUDDIES]; /* 1: held back until its account is registered; 2: on the gap timer */
static unsigned g_buddy_gen[PJSUA_MAX_BUDDIES]; /* changes when the id is added or removed (stale gap timers) */
/* New SUBSCRIBEs go out at least IVR_SUB_GAP_MS apart, so their refreshes stay apart too: when the password changes on
   the PBX, the first rejected refresh stops the others before they are sent (one failed attempt, as on the Mac). */
#define IVR_SUB_GAP_MS 750
static pj_uint64_t g_sub_last_ms;

/* A received REFER waiting for the user (ABI 4). Read and written under the call's dialog lock: the PJSIP callbacks
   (on_call_tsx_state, the subscription's state) run with it, the API takes it with lock_call_dialog(). */
typedef struct xfer_request {
    int          pending;
    pjsip_evsub *sub;              /* the REFER's subscription (NOTIFY sipfrag to the transferor) */
    char         target[300];      /* Refer-To URI, without < > */
    char         referred_by[300]; /* Referred-By, copied to the new INVITE; "" if none */
} xfer_request;

static xfer_request g_xfer[PJSUA_MAX_CALLS];
static volatile ivr_transfer_request_cb g_xfer_cb = NULL;
static void xfer_notify(pjsip_evsub *sub, pjsip_evsub_state state, int code);

/* ---------------- helpers ---------------- */
static void register_thread(void)
{
    if (!pj_thread_is_registered()) {
        static __declspec(thread) pj_thread_desc desc;
        static __declspec(thread) pj_thread_t   *thread;
        pj_bzero(desc, sizeof(desc));
        pj_thread_register("ivr-ext", desc, &thread);
    }
}

#define ENTER() do { if (!g_running) return PJ_EINVALIDOP; register_thread(); } while (0)
#define VALID_CALL(id) ((id) >= 0 && (id) < (int)PJSUA_MAX_CALLS)

static pj_str_t S(const char *s) { pj_str_t r; r.ptr = (char *)(s ? s : ""); r.slen = s ? (pj_ssize_t)strlen(s) : 0; return r; }

static void copy_pjstr(char *dst, size_t cap, const pj_str_t *src)
{
    size_t n;
    if (!dst || cap == 0) return;
    n = (src && src->slen > 0) ? (size_t)src->slen : 0;
    if (n >= cap) n = cap - 1;
    if (n) memcpy(dst, src->ptr, n);
    dst[n] = '\0';
}

static int has_text(const char *s) { return s && *s; }

/* A header the app may add to an outgoing INVITE (ivr_call_make): see ivrtop_sip.h. The same rules are in
   mac/native/ivrtop_sip_baresip.c. Returns 1 for an X- header, 2 for P-Preferred-Identity, 0 to drop it. */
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
    if (nlen == 20 && pj_ansi_strnicmp(name, "P-Preferred-Identity", 20) == 0) {
        if (vlen < 8 || val[0] != '<' || val[vlen - 1] != '>') return 0;
        if (pj_ansi_strnicmp(val + 1, "sip:", 4) != 0 && pj_ansi_strnicmp(val + 1, "sips:", 5) != 0) return 0;
        for (i = 1; i + 1 < vlen; i++)
            if (val[i] == '<' || val[i] == '>' || val[i] == ' ' || val[i] == '"' || val[i] == ',') return 0;
        return 2;
    }
    return 0;
}

/* Prints the value of a header (any type) into buf. Returns 1 when found. */
static int find_header_value(pjsip_msg *msg, const char *name, char *buf, size_t cap)
{
    pj_str_t hname = S(name);
    pjsip_hdr *h;
    char tmp[512];
    int len;
    const char *colon;

    buf[0] = '\0';
    if (!msg) return 0;
    h = (pjsip_hdr *)pjsip_msg_find_hdr_by_name(msg, &hname, NULL);
    if (!h) return 0;
    len = pjsip_hdr_print_on(h, tmp, sizeof(tmp) - 1);
    if (len <= 0) return 0;
    tmp[len] = '\0';
    colon = strchr(tmp, ':');
    colon = colon ? colon + 1 : tmp;
    while (*colon == ' ') colon++;
    strncpy(buf, colon, cap - 1);
    buf[cap - 1] = '\0';
    return 1;
}

static unsigned build_ec_options(int flags)
{
    unsigned o;
    if (!(flags & IVR_AUDIO_EC)) return 0;
#if defined(PJMEDIA_HAS_WEBRTC_AEC3) && PJMEDIA_HAS_WEBRTC_AEC3
    o = PJMEDIA_ECHO_WEBRTC_AEC3;
#elif defined(PJMEDIA_HAS_WEBRTC_AEC) && PJMEDIA_HAS_WEBRTC_AEC
    o = PJMEDIA_ECHO_WEBRTC;
#else
    o = PJMEDIA_ECHO_DEFAULT;
#endif
    if (flags & IVR_AUDIO_NS) o |= PJMEDIA_ECHO_USE_NOISE_SUPPRESSOR;
#if IVR_HAS_AEC_AGC
    if (flags & IVR_AUDIO_AGC) o |= PJMEDIA_ECHO_USE_GAIN_CONTROLLER;
#endif
    return o;
}

static void reset_call_extra(int call_id)
{
    call_extra *x;
    if (!VALID_CALL(call_id)) return;
    x = &g_calls[call_id];
    PJSUA_LOCK();
    if (x->recorder != PJSUA_INVALID_ID) { pjsua_recorder_destroy(x->recorder); x->recorder = PJSUA_INVALID_ID; }
    if (x->tone_slot != PJSUA_INVALID_ID) { pjsua_conf_remove_port(x->tone_slot); x->tone_slot = PJSUA_INVALID_ID; }
    if (x->tone_port) { pjmedia_port_destroy(x->tone_port); x->tone_port = NULL; }
    if (x->tone_pool) { pj_pool_release(x->tone_pool); x->tone_pool = NULL; }
    x->muted = 0;
    x->dtmf_until_ms = 0;
    x->hold_pending = 0;
    PJSUA_UNLOCK();
}

static pj_uint64_t now_ms(void)
{
    pj_time_val t;
    pj_gettickcount(&t);
    return (pj_uint64_t)t.sec * 1000 + (pj_uint64_t)t.msec;
}

/* ---------------- Fail2Ban: subscriptions ---------------- */
/* Takes the PJSUA lock, then the lock of the dialog *field points to (if any), as pjsua's lock_buddy() does: try-locks,
   because PJSIP callbacks take them the other way round. Returns the dialog locked (or NULL); 0 on time-out. */
static int lock_pjsua_and_dialog(pjsip_dialog *const *field, pjsip_dialog **locked)
{
    unsigned retry;
    *locked = NULL;
    for (retry = 0; retry < 50; ++retry) {
        if (PJSUA_TRY_LOCK() != PJ_SUCCESS) { pj_thread_sleep(retry / 10); continue; }
        if (!*field) return 1;
        if (pjsip_dlg_try_inc_lock(*field) == PJ_SUCCESS) { *locked = *field; return 1; }
        PJSUA_UNLOCK();
        pj_thread_sleep(retry / 10);
    }
    return 0;
}

static void unlock_pjsua_and_dialog(pjsip_dialog *dlg)
{
    if (dlg) pjsip_dlg_dec_lock(dlg);
    PJSUA_UNLOCK();
}

/* The account a BLF subscription goes out on (pjsua picks it from the URI each time it subscribes). */
static pjsua_acc_id buddy_account(int buddy_id)
{
    pjsua_buddy_info bi;
    if (pjsua_buddy_get_info(buddy_id, &bi) != PJ_SUCCESS) return PJSUA_INVALID_ID;
    return pjsua_acc_find_for_outgoing(&bi.uri);
}

/* Registered (its last REGISTER answer was 2xx with expires > 0) and its subscriptions not stopped. */
static int acc_ready(pjsua_acc_id a)
{
    if (a < 0 || a >= (int)PJSUA_MAX_ACC || !pjsua_acc_is_valid(a)) return 0;
    return g_registered[a] && !g_subs_blocked[a];
}

/* Timer (no PJSIP lock held): drops account a's subscriptions locally, without sending anything. */
static void subs_block_cb(void *user_data)
{
    pjsua_acc_id a = (pjsua_acc_id)(pj_ssize_t)user_data;
    pjsip_dialog *dlg;
    unsigned i;

    if (!g_running || !pjsua_acc_is_valid(a) || !g_subs_blocked[a]) return;
    PJ_LOG(2, (THIS_FILE, "subscriptions stopped: the PBX rejected the credentials (until the next successful REGISTER)"));

    if (lock_pjsua_and_dialog(&pjsua_var.acc[a].mwi_dlg, &dlg)) {
        pjsua_acc *acc = &pjsua_var.acc[a];
        acc->cfg.mwi_enabled = PJ_FALSE;   /* no MWI SUBSCRIBE from pjsua (registration, presence timer) */
        /* notify=PJ_TRUE: pjsua's state callback clears acc->mwi_sub, else it keeps pointing at the destroyed
           subscription and pjsua_start_mwi() after the next successful REGISTER sends nothing (engine test [24]).
           A local terminate sends no request; on_mwi_state sees no rejection reason. */
        if (acc->mwi_sub && pjsip_evsub_get_state(acc->mwi_sub) != PJSIP_EVSUB_STATE_TERMINATED)
            pjsip_evsub_terminate(acc->mwi_sub, PJ_TRUE);
        unlock_pjsua_and_dialog(dlg);
    }

    for (i = 0; i < PJSUA_MAX_BUDDIES; ++i) {
        pjsua_buddy *b;
        int ended = 0;
        if (!pjsua_buddy_is_valid((int)i) || buddy_account((int)i) != a) continue;
        if (!lock_pjsua_and_dialog(&pjsua_var.buddy[i].dlg, &dlg)) continue;
        b = &pjsua_var.buddy[i];
        if (b->monitor || b->sub || g_buddy_waiting[i] == 2) g_buddy_waiting[i] = 1;   /* a gap timer finds it not due */
        b->monitor = PJ_FALSE;
        /* notify=PJ_TRUE: pjsua clears b->sub, so the buddy can subscribe again (engine test [24]); the timer it
           schedules is cancelled below, and on_buddy_evsub_state sees term_code 200 (no new block). */
        if (b->sub && pjsip_evsub_get_state(b->sub) != PJSIP_EVSUB_STATE_TERMINATED) {
            pjsip_evsub_terminate(b->sub, PJ_TRUE);
            ended = 1;
        }
        if (b->timer.id) { pjsua_cancel_timer(&b->timer); b->timer.id = PJ_FALSE; }   /* pjsua's resubscribe */
        unlock_pjsua_and_dialog(dlg);
        /* pjsua reported the state it had before clearing it: the extension's state is unknown now */
        if (ended && g_cb.on_buddy_state) g_cb.on_buddy_state((int)i, IVR_BLF_UNKNOWN, "");
    }
}

/* From a PJSIP callback (locks held): stop account a's subscriptions, later on a timer. */
static void subs_block(pjsua_acc_id a)
{
    int first;
    if (a < 0 || a >= (int)PJSUA_MAX_ACC) return;
    PJSUA_LOCK();
    first = !g_subs_blocked[a];
    g_subs_blocked[a] = 1;
    PJSUA_UNLOCK();
    if (first) pjsua_schedule_timer2(&subs_block_cb, (void *)(pj_ssize_t)a, 0);
}

static void buddy_gap_cb(void *user_data)
{
    pj_size_t v = (pj_size_t)user_data;
    int i = (int)(v & 0x3ff), due;
    unsigned gen = (unsigned)(v >> 10);

    if (!g_running || !pjsua_buddy_is_valid(i)) return;
    PJSUA_LOCK();
    due = g_buddy_gen[i] == gen && g_buddy_waiting[i] == 2;
    if (due) g_buddy_waiting[i] = 0;
    PJSUA_UNLOCK();
    if (!due) return;
    if (acc_ready(buddy_account(i))) pjsua_buddy_subscribe_pres(i, PJ_TRUE);
    else g_buddy_waiting[i] = 1;
}

/* Subscribes buddy i now, or IVR_SUB_GAP_MS after the last new SUBSCRIBE. */
static pj_status_t buddy_subscribe_spaced(int i)
{
    pj_uint64_t now = now_ms(), at;
    unsigned gen;
    PJSUA_LOCK();
    at = g_sub_last_ms + IVR_SUB_GAP_MS > now ? g_sub_last_ms + IVR_SUB_GAP_MS : now;
    g_sub_last_ms = at;
    g_buddy_waiting[i] = at > now ? 2 : 0;
    gen = g_buddy_gen[i];
    PJSUA_UNLOCK();
    if (at == now) return pjsua_buddy_subscribe_pres(i, PJ_TRUE);
    return pjsua_schedule_timer2(&buddy_gap_cb, (void *)(((pj_size_t)gen << 10) | (pj_size_t)i), (unsigned)(at - now));
}

/* Timer: account a registered. Its MWI and the BLF subscriptions that wait for it start. */
static void subs_kick_cb(void *user_data)
{
    pjsua_acc_id a = (pjsua_acc_id)(pj_ssize_t)user_data;
    unsigned i;
    int start_mwi = 0;

    if (!g_running || !pjsua_acc_is_valid(a)) return;
    PJSUA_LOCK();
    g_subs_blocked[a] = 0;
    if (g_mwi_wanted[a] && !pjsua_var.acc[a].cfg.mwi_enabled) {
        pjsua_var.acc[a].cfg.mwi_enabled = PJ_TRUE;
        start_mwi = 1;
    }
    PJSUA_UNLOCK();
    if (start_mwi) pjsua_start_mwi(a, PJ_FALSE);

    for (i = 0; i < PJSUA_MAX_BUDDIES; ++i) {
        if (g_buddy_waiting[i] != 1 || !pjsua_buddy_is_valid((int)i) || !acc_ready(buddy_account((int)i))) continue;
        buddy_subscribe_spaced((int)i);
    }
}

/* ---------------- unsolicited MWI ----------------
 * pjsua's mod-unsolicited-mwi answers 200 to any out-of-dialog message-summary NOTIFY and reports it for whichever
 * account pjsua_acc_find_for_incoming() picks (the default one for an unknown user), MWI on or off. This module runs
 * just before it and answers 481 to those it must not take, as the Mac does: taken only when the Request-URI user is
 * a registered account's Contact user, that account wants MWI and its subscriptions are not stopped. */
static int unsolicited_mwi_ok(pjsip_rx_data *rdata)
{
    pjsip_uri *uri = rdata->msg_info.msg->line.req.uri;
    pjsip_sip_uri *su;
    pjsua_acc_id a;
    int ok;

    if (!PJSIP_URI_SCHEME_IS_SIP(uri) && !PJSIP_URI_SCHEME_IS_SIPS(uri)) return 0;
    su = (pjsip_sip_uri *)pjsip_uri_get_uri(uri);
    a = pjsua_acc_find_for_incoming(rdata);
    if (!acc_ready(a)) return 0;
    PJSUA_LOCK();
    ok = pjsua_var.acc[a].cfg.mwi_enabled && su->user.slen > 0 && pj_strcmp(&su->user, &pjsua_var.acc[a].user_part) == 0;
    PJSUA_UNLOCK();
    return ok;
}

static pj_bool_t unsolicited_mwi_filter(pjsip_rx_data *rdata)
{
    static const pj_str_t EVENT = { "Event", 5 }, MWI = { "message-summary", 15 };
    pjsip_msg *msg = rdata->msg_info.msg;
    pjsip_event_hdr *eh;

    if (pjsip_method_cmp(&msg->line.req.method, pjsip_get_notify_method()) != 0) return PJ_FALSE;
    eh = (pjsip_event_hdr *)pjsip_msg_find_hdr_by_name(msg, &EVENT, NULL);
    if (!eh || pj_stricmp(&eh->event_type, &MWI) != 0) return PJ_FALSE;
    if (unsolicited_mwi_ok(rdata)) return PJ_FALSE;   /* pjsua's module answers 200 and reports it */
    PJ_LOG(4, (THIS_FILE, "MWI: unsolicited NOTIFY not for a registered account with voicemail, not taken"));
    pjsip_endpt_respond_stateless(pjsua_get_pjsip_endpt(), rdata, PJSIP_SC_CALL_TSX_DOES_NOT_EXIST, NULL, NULL, NULL);
    return PJ_TRUE;
}

static pjsip_module g_umwi_mod = {
    NULL, NULL, { "mod-ivr-mwi-filter", 18 }, -1, PJSIP_MOD_PRIORITY_APPLICATION - 1,
    NULL, NULL, NULL, NULL, &unsolicited_mwi_filter, NULL, NULL, NULL, NULL
};

static pjsua_conf_port_id call_audio_slot(int call_id)
{
    pjsua_call_info ci;
    unsigned i;
    if (pjsua_call_get_info(call_id, &ci) != PJ_SUCCESS) return PJSUA_INVALID_ID;
    for (i = 0; i < ci.media_cnt; ++i) {
        if (ci.media[i].type == PJMEDIA_TYPE_AUDIO &&
            (ci.media[i].status == PJSUA_CALL_MEDIA_ACTIVE || ci.media[i].status == PJSUA_CALL_MEDIA_REMOTE_HOLD))
            return ci.media[i].stream.aud.conf_slot;
    }
    return PJSUA_INVALID_ID;
}

static int first_audio_media_index(int call_id)
{
    pjsua_call_info ci;
    unsigned i;
    if (pjsua_call_get_info(call_id, &ci) != PJ_SUCCESS) return -1;
    for (i = 0; i < ci.media_cnt; ++i)
        if (ci.media[i].type == PJMEDIA_TYPE_AUDIO && ci.media[i].status != PJSUA_CALL_MEDIA_NONE) return (int)i;
    return -1;
}

/* ---------------- PJSUA callbacks ---------------- */
static void on_log(int level, const char *data, int len)
{
    char buf[4096];
    if (!g_cb.on_log || !data) return;
    if (len >= (int)sizeof(buf)) len = (int)sizeof(buf) - 1;
    memcpy(buf, data, (size_t)len);
    buf[len] = '\0';
    g_cb.on_log(level, buf);
}

static void on_reg_state2(pjsua_acc_id acc_id, pjsua_reg_info *info)
{
    char reason[128];
    int code = 0, expires = 0;
    reason[0] = '\0';
    if (info && info->cbparam) {
        code = info->cbparam->code;
        expires = info->cbparam->expiration;
        copy_pjstr(reason, sizeof(reason), &info->cbparam->reason);
    }
    if (acc_id >= 0 && acc_id < (int)PJSUA_MAX_ACC) {
        PJSUA_LOCK();
        g_registered[acc_id] = code / 100 == 2 && expires > 0;
        if (g_registered[acc_id] && pjsua_var.acc[acc_id].cfg.mwi_enabled)
            g_sub_last_ms = now_ms();   /* pjsua (re)sends the MWI SUBSCRIBE now: the BLF ones keep the gap from it */
        PJSUA_UNLOCK();
    }
    if (code / 100 == 2 && expires > 0)
        pjsua_schedule_timer2(&subs_kick_cb, (void *)(pj_ssize_t)acc_id, 0);
    else if (code == 401 || code == 403 || code == 407)
        subs_block(acc_id);   /* the credentials were rejected: no SUBSCRIBE with them either */
    if (g_cb.on_reg_state) g_cb.on_reg_state(acc_id, code, reason, expires, (code / 100 == 2 && expires > 0) ? 1 : 0);
}

static void on_incoming_call(pjsua_acc_id acc_id, pjsua_call_id call_id, pjsip_rx_data *rdata)
{
    pjsua_call_info ci;
    char remote[256], cid[160], pai[256], alert[256], pbx[128];
    pjsip_msg *msg = rdata ? rdata->msg_info.msg : NULL;

    reset_call_extra(call_id);
    pjsua_call_get_info(call_id, &ci);
    copy_pjstr(remote, sizeof(remote), &ci.remote_info);
    copy_pjstr(cid, sizeof(cid), &ci.call_id);
    find_header_value(msg, "P-Asserted-Identity", pai, sizeof(pai));
    if (!pai[0]) find_header_value(msg, "Remote-Party-ID", pai, sizeof(pai));
    find_header_value(msg, "Alert-Info", alert, sizeof(alert));
    find_header_value(msg, "X-IVRTOP-CallId", pbx, sizeof(pbx));
    if (!pbx[0]) find_header_value(msg, "X-Asterisk-Linkedid", pbx, sizeof(pbx));

    /* Send 180 immediately so the PBX/caller hears ringback; the managed side decides the rest. */
    pjsua_call_answer(call_id, 180, NULL, NULL);

    if (g_cb.on_incoming_call)
        g_cb.on_incoming_call(acc_id, call_id, remote, cid, pai, alert, pbx);
}

static void on_call_state(pjsua_call_id call_id, pjsip_event *e)
{
    pjsua_call_info ci;
    char reason[256], cid[160], remote[256];
    int early_media = 0;

    if (pjsua_call_get_info(call_id, &ci) != PJ_SUCCESS) return;
    copy_pjstr(reason, sizeof(reason), &ci.last_status_text);
    copy_pjstr(cid, sizeof(cid), &ci.call_id);
    copy_pjstr(remote, sizeof(remote), &ci.remote_info);

    if (ci.state == PJSIP_INV_STATE_EARLY && ci.last_status == 183) early_media = 1;

    /* Asterisk/other forks send CANCEL with "Reason: SIP;cause=200;text="Call completed elsewhere"". */
    if (ci.state == PJSIP_INV_STATE_DISCONNECTED && e && e->type == PJSIP_EVENT_TSX_STATE &&
        e->body.tsx_state.type == PJSIP_EVENT_RX_MSG && e->body.tsx_state.src.rdata) {
        char r[200];
        if (find_header_value(e->body.tsx_state.src.rdata->msg_info.msg, "Reason", r, sizeof(r))) {
            size_t used = strlen(reason);
            if (used + 3 < sizeof(reason)) {
                strncat(reason, " | ", sizeof(reason) - used - 1);
                strncat(reason, r, sizeof(reason) - strlen(reason) - 1);
            }
        }
    }

    if (ci.state == PJSIP_INV_STATE_DISCONNECTED && VALID_CALL(call_id) && g_xfer[call_id].sub) {
        pjsip_evsub *sub = g_xfer[call_id].sub;   /* a REFER still waiting for the user: the call is gone */
        g_xfer[call_id].sub = NULL;
        g_xfer[call_id].pending = 0;
        xfer_notify(sub, PJSIP_EVSUB_STATE_TERMINATED, 487);
    }

    if (g_cb.on_call_state)
        g_cb.on_call_state(call_id, (int)ci.state, (int)ci.last_status, reason, early_media, cid, remote);

    if (ci.state == PJSIP_INV_STATE_DISCONNECTED) reset_call_extra(call_id);
}

static void on_call_media_state(pjsua_call_id call_id)
{
    pjsua_call_info ci;
    unsigned i;
    int active = 0, lhold = 0, rhold = 0;

    if (pjsua_call_get_info(call_id, &ci) != PJ_SUCCESS) return;
    for (i = 0; i < ci.media_cnt; ++i) {
        if (ci.media[i].type != PJMEDIA_TYPE_AUDIO) continue;
        switch (ci.media[i].status) {
        case PJSUA_CALL_MEDIA_ACTIVE:
        case PJSUA_CALL_MEDIA_REMOTE_HOLD: {
            pjsua_conf_port_id slot = ci.media[i].stream.aud.conf_slot;
            active = 1;
            if (ci.media[i].status == PJSUA_CALL_MEDIA_REMOTE_HOLD) rhold = 1;
            pjsua_conf_connect(slot, 0);                       /* remote -> speaker */
            if (!VALID_CALL(call_id) || !g_calls[call_id].muted)
                pjsua_conf_connect(0, slot);                   /* mic -> remote */
            if (VALID_CALL(call_id) && g_calls[call_id].recorder != PJSUA_INVALID_ID) {
                pjsua_conf_port_id rs = pjsua_recorder_get_conf_port(g_calls[call_id].recorder);
                pjsua_conf_connect(slot, rs);
            }
            break;
        }
        case PJSUA_CALL_MEDIA_LOCAL_HOLD:
            lhold = 1;
            break;
        default:
            break;
        }
    }
    if (g_cb.on_call_media_state) g_cb.on_call_media_state(call_id, active, lhold, rhold);
}

static void on_dtmf_digit2(pjsua_call_id call_id, const pjsua_dtmf_info *info)
{
    if (g_cb.on_dtmf && info) g_cb.on_dtmf(call_id, (int)info->digit);
}

/* The value of the body's "Message-Account:" line (any case), trimmed, into out (at most cap - 1 bytes); "" if none.
   Same result as mwi_parse() in the baresip wrapper (mac/native). */
static void mwi_account(const char *body, char *out, size_t cap)
{
    const char *p = body;

    out[0] = '\0';
    while (*p) {
        size_t n = strcspn(p, "\r\n");
        if (n >= 16 && _strnicmp(p, "Message-Account:", 16) == 0) {
            const char *v = p + 16, *e = p + n;
            size_t len;
            while (v < e && (*v == ' ' || *v == '\t')) v++;
            while (e > v && (e[-1] == ' ' || e[-1] == '\t')) e--;
            len = (size_t)(e - v) < cap - 1 ? (size_t)(e - v) : cap - 1;
            memcpy(out, v, len);
            out[len] = '\0';
            return;
        }
        p += n;
        while (*p == '\r' || *p == '\n') p++;
    }
}

static void on_mwi_info(pjsua_acc_id acc_id, pjsua_mwi_info *mwi)
{
    char account[256];
    char body[1024];
    const char *p;
    int nw = 0, old = 0;
    pjsip_msg_body *b;

    if (!g_cb.on_mwi || !mwi || !mwi->rdata || !mwi->rdata->msg_info.msg) return;
    b = mwi->rdata->msg_info.msg->body;
    if (!b || !b->data || b->len == 0) return;
    {
        unsigned n = b->len < sizeof(body) - 1 ? b->len : (unsigned)sizeof(body) - 1;
        memcpy(body, b->data, n);
        body[n] = '\0';
    }
    p = strstr(body, "Voice-Message:");
    if (!p) p = strstr(body, "voice-message:");
    if (p) sscanf(p + 14, " %d/%d", &nw, &old);
    else if (strstr(body, "Messages-Waiting: yes")) nw = 1;
    mwi_account(body, account, sizeof(account));
    g_cb.on_mwi(acc_id, nw, old, account);
}

static int map_blf(const pjsua_buddy_info *bi, char *note, size_t cap)
{
    copy_pjstr(note, cap, &bi->status_text);
    /* Asterisk res_pjsip_exten_state PIDF notes: Ready / On the phone / Ringing / On hold / Unavailable */
    if (strstr(note, "Ringing") || strstr(note, "ringing")) return IVR_BLF_RINGING;
    if (strstr(note, "hold") || strstr(note, "Hold")) return IVR_BLF_HOLD;
    if (bi->rpid.activity == PJRPID_ACTIVITY_BUSY || strstr(note, "phone") || strstr(note, "Busy") || strstr(note, "In use"))
        return IVR_BLF_BUSY;
    switch (bi->status) {
    case PJSUA_BUDDY_STATUS_ONLINE:  return IVR_BLF_AVAILABLE;
    case PJSUA_BUDDY_STATUS_OFFLINE: return IVR_BLF_OFFLINE;
    default:                         return IVR_BLF_UNKNOWN;
    }
}

/* A BLF subscription ended. Rejected credentials (pjsua puts the SUBSCRIBE's final code in term_code): no resubscribe,
   and the account's other subscriptions stop too. Runs under the buddy's dialog lock. */
static void on_buddy_evsub_state(pjsua_buddy_id buddy_id, pjsip_evsub *sub, pjsip_event *event)
{
    pjsua_buddy *b;
    int code;
    PJ_UNUSED_ARG(event);
    if (buddy_id < 0 || buddy_id >= (int)PJSUA_MAX_BUDDIES || pjsip_evsub_get_state(sub) != PJSIP_EVSUB_STATE_TERMINATED)
        return;
    b = &pjsua_var.buddy[buddy_id];
    code = (int)b->term_code;
    if (code != 401 && code != 403 && code != 407) return;
    b->monitor = PJ_FALSE;
    if (b->timer.id) { pjsua_cancel_timer(&b->timer); b->timer.id = PJ_FALSE; }
    g_buddy_waiting[buddy_id] = 1;
    subs_block(pjsua_acc_find_for_outgoing(&b->uri));
}

/* The MWI subscription ended. pjsua gives no response code here: the subscription's termination reason is the final
   response's reason phrase when the SUBSCRIBE was refused. */
static void on_mwi_state(pjsua_acc_id acc_id, pjsip_evsub *sub)
{
    const pj_str_t *r;
    if (pjsip_evsub_get_state(sub) != PJSIP_EVSUB_STATE_TERMINATED) return;
    r = pjsip_evsub_get_termination_reason(sub);
    if (r && (pj_stricmp2(r, "Unauthorized") == 0 || pj_stricmp2(r, "Forbidden") == 0 ||
              pj_stricmp2(r, "Proxy Authentication Required") == 0))
        subs_block(acc_id);
}

static void on_buddy_state(pjsua_buddy_id buddy_id)
{
    pjsua_buddy_info bi;
    char note[128];
    if (!g_cb.on_buddy_state) return;
    if (pjsua_buddy_get_info(buddy_id, &bi) != PJ_SUCCESS) return;
    g_cb.on_buddy_state(buddy_id, map_blf(&bi, note, sizeof(note)), note);
}

/* ---------------- received REFER: wait for the user (ABI 4) ----------------
 * pjsua follows a received REFER by itself (on_call_transferred dials at once). pjsua calls the app's
 * on_call_tsx_state first and handles the REFER only while its transaction is still TRYING; answering it here (202, or a
 * refusal) moves it on, so pjsua leaves it alone. As on the Mac: 202 + NOTIFY 100, the app asks the user, and
 * ivr_call_answer_transfer dials (or declines with NOTIFY 603). */

/* 0 when the Refer-To value names a sip:/sips: URI this account can call: no user:password, no ;transport= other than
   the account's (never a TLS downgrade). out = the URI without < > (URI headers such as Replaces kept). */
static int refer_target_ok(int call_id, const pj_str_t *val, char *out, size_t cap)
{
    const char *p = val->ptr, *e = val->ptr + val->slen, *lt, *gt = NULL;
    size_t len;
    pj_pool_t *pool;
    pjsip_uri *uri;
    int ok = 0;

    lt = memchr(p, '<', (size_t)(e - p));
    if (lt) { gt = memchr(lt, '>', (size_t)(e - lt)); if (!gt) return -1; p = lt + 1; e = gt; }
    while (p < e && (*p == ' ' || *p == '\t')) p++;
    while (e > p && (e[-1] == ' ' || e[-1] == '\t')) e--;
    len = (size_t)(e - p);
    if (len < 5 || len >= cap || len > 256) return -1;
    for (size_t i = 0; i < len; i++) {
        unsigned char ch = (unsigned char)p[i];
        if (ch <= 0x20 || ch == 0x7f || ch == '<' || ch == '>' || ch == '"') return -1;
    }
    memcpy(out, p, len);
    out[len] = '\0';
    if (_strnicmp(out, "sip:", 4) != 0 && _strnicmp(out, "sips:", 5) != 0) return -1;

    pool = pjsua_pool_create("refer", 512, 512);
    if (!pool) return -1;
    {
        char *copy = (char *)pj_pool_alloc(pool, len + 1);
        memcpy(copy, out, len + 1);
        uri = pjsip_parse_uri(pool, copy, len, 0);
    }
    if (uri && (PJSIP_URI_SCHEME_IS_SIP(uri) || PJSIP_URI_SCHEME_IS_SIPS(uri))) {
        const pjsip_sip_uri *su = (const pjsip_sip_uri *)pjsip_uri_get_uri(uri);
        ok = su->host.slen > 0 && su->passwd.slen == 0;
        if (ok && su->transport_param.slen > 0) {
            pjsua_transport_id tid = pjsua_var.acc[pjsua_var.calls[call_id].acc_id].cfg.transport_id;
            pjsua_transport_info ti;
            if (tid != PJSUA_INVALID_ID && pjsua_transport_get_info(tid, &ti) == PJ_SUCCESS)
                ok = pj_stricmp(&su->transport_param, &ti.type_name) == 0;
        }
    }
    pj_pool_release(pool);
    return ok ? 0 : -1;
}

static void xfer_on_evsub_state(pjsip_evsub *sub, pjsip_event *event)
{
    PJ_UNUSED_ARG(event);
    if (pjsip_evsub_get_state(sub) != PJSIP_EVSUB_STATE_TERMINATED) return;
    {   /* as pjsua's xfer_server_on_evsub_state, for a REFER we followed */
        pjsua_call *call = (pjsua_call *)pjsip_evsub_get_mod_data(sub, pjsua_var.mod.id);
        if (call) {
            pjsip_evsub_set_mod_data(sub, pjsua_var.mod.id, NULL);
            call->xfer_sub = NULL;
        }
    }
    for (int i = 0; i < (int)PJSUA_MAX_CALLS; i++) {
        if (g_xfer[i].sub != sub) continue;
        g_xfer[i].sub = NULL;
        if (g_xfer[i].pending) {   /* the transferor gave up, or the subscription expired, before the user chose */
            g_xfer[i].pending = 0;
            if (g_xfer_cb) g_xfer_cb(i, "");
        }
    }
}

static void on_call_tsx_state(pjsua_call_id call_id, pjsip_transaction *tsx, pjsip_event *e)
{
    static const pj_str_t s_refer_to = { "Refer-To", 8 }, s_ref_by = { "Referred-By", 11 };
    pjsip_rx_data *rdata;
    pjsip_dialog *dlg;
    pjsip_generic_string_hdr *refer_to, *ref_by;
    pjsip_evsub_user cb;
    pjsip_evsub *sub;
    xfer_request *x;
    char target[300];

    if (tsx->role != PJSIP_ROLE_UAS || tsx->state != PJSIP_TSX_STATE_TRYING ||
        pjsip_method_cmp(&tsx->method, pjsip_get_refer_method()) != 0) return;
    if (!VALID_CALL(call_id) || !e || e->type != PJSIP_EVENT_TSX_STATE || !(rdata = e->body.tsx_state.src.rdata)) return;
    if (!(dlg = pjsip_rdata_get_dlg(rdata))) return;
    x = &g_xfer[call_id];

    refer_to = (pjsip_generic_string_hdr *)pjsip_msg_find_hdr_by_name(rdata->msg_info.msg, &s_refer_to, NULL);
    if (!refer_to) { pjsip_dlg_respond(dlg, rdata, 400, NULL, NULL, NULL); return; }
    if (x->pending) { pjsip_dlg_respond(dlg, rdata, 491, NULL, NULL, NULL); return; }   /* one request at a time */
    if (!g_xfer_cb || refer_target_ok(call_id, &refer_to->hvalue, target, sizeof(target)) != 0) {
        PJ_LOG(3, (THIS_FILE, g_xfer_cb ? "received REFER refused: the target is not a usable SIP URI for this account"
                                        : "received REFER refused: no handler"));
        pjsip_dlg_respond(dlg, rdata, 603, NULL, NULL, NULL);
        return;
    }

    pj_bzero(&cb, sizeof(cb));
    cb.on_evsub_state = &xfer_on_evsub_state;
    if (pjsip_xfer_create_uas(dlg, &cb, rdata, &sub) != PJ_SUCCESS) { pjsip_dlg_respond(dlg, rdata, 500, NULL, NULL, NULL); return; }
    if (pjsip_xfer_accept(sub, rdata, 202, NULL) != PJ_SUCCESS) return;

    snprintf(x->target, sizeof(x->target), "%s", target);
    x->referred_by[0] = '\0';
    ref_by = (pjsip_generic_string_hdr *)pjsip_msg_find_hdr_by_name(rdata->msg_info.msg, &s_ref_by, NULL);
    if (ref_by) copy_pjstr(x->referred_by, sizeof(x->referred_by), &ref_by->hvalue);
    x->sub = sub;
    x->pending = 1;
    xfer_notify(sub, PJSIP_EVSUB_STATE_ACTIVE, 100);
    PJ_LOG(3, (THIS_FILE, "REFER received on call %d: waiting for the user", call_id));
    g_xfer_cb(call_id, x->target);
}

static void on_call_transfer_status(pjsua_call_id call_id, int st_code, const pj_str_t *st_text, pj_bool_t final, pj_bool_t *p_cont)
{
    PJ_UNUSED_ARG(st_text);
    if (p_cont) *p_cont = PJ_TRUE;
    if (g_cb.on_transfer_status) g_cb.on_transfer_status(call_id, st_code, final ? 1 : 0);
}

/* ---------------- lifecycle ---------------- */
IVR_API int IVR_CALL ivr_abi_version(void) { return IVR_ABI_VERSION; }

IVR_API const char *IVR_CALL ivr_engine_version(void) { return pj_get_version(); }

static void split_into(const char *csv, pj_str_t *arr, unsigned *count, unsigned max, char *storage, size_t storage_cap)
{
    char *tok, *ctx = NULL;
    *count = 0;
    if (!has_text(csv)) return;
    strncpy(storage, csv, storage_cap - 1);
    storage[storage_cap - 1] = '\0';
    for (tok = strtok_s(storage, ",", &ctx); tok && *count < max; tok = strtok_s(NULL, ",", &ctx)) {
        while (*tok == ' ') tok++;
        if (*tok) arr[(*count)++] = pj_str(tok);
    }
}

/* ivr_init_config.sip_port: 0 = random (the app); else UDP and TCP on that port and TLS on the next one, as baresip's
   sip_listen on the Mac. A port in use falls back to a random one. */
static int g_sip_port = 0;

static pj_status_t create_transport(pjsip_transport_type_e type, pjsua_transport_id *out)
{
    pjsua_transport_config tc;
    int tls = type == PJSIP_TRANSPORT_TLS || type == PJSIP_TRANSPORT_TLS6;
    pj_status_t st;
    pjsua_transport_config_default(&tc);
    tc.port = g_sip_port > 0 && g_sip_port < 65535 ? (unsigned)(g_sip_port + (tls ? 1 : 0)) : 0;
    if (tls) {
        tc.tls_setting.proto = PJ_SSL_SOCK_PROTO_TLS1_2 | PJ_SSL_SOCK_PROTO_TLS1_3;
        tc.tls_setting.verify_server = PJ_TRUE;  /* never "trust all" */
        tc.tls_setting.verify_client = PJ_FALSE;
        tc.tls_setting.timeout.sec = 10;
    }
    st = pjsua_transport_create(type, &tc, out);
    if (st != PJ_SUCCESS && tc.port != 0) {
        PJ_LOG(2, (THIS_FILE, "SIP port %u not available, using a random port", tc.port));
        tc.port = 0;
        st = pjsua_transport_create(type, &tc, out);
    }
    return st;
}

IVR_API int IVR_CALL ivr_init(const ivr_init_config *cfg, const ivr_callbacks *cb)
{
    static char ns_store[512], stun_store[512];
    pjsua_config ua;
    pjsua_logging_config log;
    pjsua_media_config med;
    pj_status_t st;
    unsigned i;

    if (g_running) return PJ_EEXISTS;
    if (!cfg || !cb) return PJ_EINVAL;

    memset(&g_cb, 0, sizeof(g_cb));
    g_cb = *cb;
    for (i = 0; i < PJSUA_MAX_CALLS; ++i) {
        memset(&g_calls[i], 0, sizeof(call_extra));
        g_calls[i].recorder = PJSUA_INVALID_ID;
        g_calls[i].tone_slot = PJSUA_INVALID_ID;
    }

    st = pjsua_create();
    if (st != PJ_SUCCESS) return st;

    pjsua_config_default(&ua);
    ua.user_agent = S(has_text(cfg->user_agent) ? cfg->user_agent : "IVRTOP-Dialer");
    ua.max_calls = (cfg->max_calls > 0 && cfg->max_calls <= (int)PJSUA_MAX_CALLS) ? (unsigned)cfg->max_calls : 8;
    ua.cb.on_reg_state2 = &on_reg_state2;
    ua.cb.on_incoming_call = &on_incoming_call;
    ua.cb.on_call_state = &on_call_state;
    ua.cb.on_call_media_state = &on_call_media_state;
    ua.cb.on_dtmf_digit2 = &on_dtmf_digit2;
    ua.cb.on_mwi_info = &on_mwi_info;
    ua.cb.on_buddy_state = &on_buddy_state;
    ua.cb.on_buddy_evsub_state = &on_buddy_evsub_state;
    ua.cb.on_mwi_state = &on_mwi_state;
    ua.cb.on_call_transfer_status = &on_call_transfer_status;
    ua.cb.on_call_tsx_state = &on_call_tsx_state;   /* received REFER: wait for the user */
    split_into(cfg->nameservers, ua.nameserver, &ua.nameserver_count, PJ_ARRAY_SIZE(ua.nameserver), ns_store, sizeof(ns_store));
    split_into(cfg->stun_servers, ua.stun_srv, &ua.stun_srv_cnt, PJ_ARRAY_SIZE(ua.stun_srv), stun_store, sizeof(stun_store));
    ua.stun_ignore_failure = PJ_TRUE;

    pjsua_logging_config_default(&log);
    log.level = (unsigned)(cfg->log_level < 0 ? 0 : cfg->log_level);
    log.console_level = log.level;   /* pjsua hands a line to log.cb only up to console_level (0 sent nothing to the app);
                                        with a callback set nothing is written to the console */
    log.msg_logging = cfg->log_level >= 4 ? PJ_TRUE : PJ_FALSE;
    log.cb = &on_log;
    log.decor |= PJ_LOG_HAS_THREAD_ID;
    if (has_text(cfg->log_file)) log.log_filename = S(cfg->log_file);

    pjsua_media_config_default(&med);
    g_clock_rate = cfg->clock_rate > 0 ? (unsigned)cfg->clock_rate : 16000;
    med.clock_rate = g_clock_rate;
    med.snd_clock_rate = 0;
    med.channel_count = 1;
    med.quality = 8;
    med.ec_tail_len = (cfg->audio_flags & IVR_AUDIO_EC) ? (unsigned)(cfg->ec_tail_ms > 0 ? cfg->ec_tail_ms : 200) : 0;
    med.ec_options = build_ec_options(cfg->audio_flags);
    med.no_vad = (cfg->audio_flags & IVR_AUDIO_VAD) ? PJ_FALSE : PJ_TRUE;
    med.snd_auto_close_time = 1; /* release the sound device shortly after calls end */

    st = pjsua_init(&ua, &log, &med);
    if (st != PJ_SUCCESS) { pjsua_destroy(); return st; }
    memset(g_subs_blocked, 0, sizeof(g_subs_blocked));
    memset(g_mwi_wanted, 0, sizeof(g_mwi_wanted));
    memset(g_registered, 0, sizeof(g_registered));
    g_sub_last_ms = 0;
    memset(g_buddy_waiting, 0, sizeof(g_buddy_waiting));
    st = pjsip_endpt_register_module(pjsua_get_pjsip_endpt(), &g_umwi_mod);
    if (st != PJ_SUCCESS) { pjsua_destroy(); return st; }

    /* Transports. Failure of an optional transport is logged, not fatal. */
    g_sip_port = cfg ? cfg->sip_port : 0;
    create_transport(PJSIP_TRANSPORT_UDP, &g_tp_udp);
    create_transport(PJSIP_TRANSPORT_TCP, &g_tp_tcp);
    if (create_transport(PJSIP_TRANSPORT_TLS, &g_tp_tls) != PJ_SUCCESS) g_tp_tls = PJSUA_INVALID_ID;
    if (cfg->enable_ipv6) {
        create_transport(PJSIP_TRANSPORT_UDP6, &g_tp_udp6);
        create_transport(PJSIP_TRANSPORT_TCP6, &g_tp_tcp6);
        if (create_transport(PJSIP_TRANSPORT_TLS6, &g_tp_tls6) != PJ_SUCCESS) g_tp_tls6 = PJSUA_INVALID_ID;
    }
    if (g_tp_udp == PJSUA_INVALID_ID && g_tp_tcp == PJSUA_INVALID_ID && g_tp_tls == PJSUA_INVALID_ID) {
        pjsua_destroy();
        return PJ_ENOTSUP;
    }

    st = pjsua_start();
    if (st != PJ_SUCCESS) { pjsua_destroy(); return st; }
#ifdef IVR_TEST_NULL_AUDIO
    /* engine test builds only: never the microphone or the speakers. IVR_TEST_AUDIO=1: the test device (tone in,
       WAV out), else no sound device at all */
    if (ivr_test_audio_start() != PJ_SUCCESS) pjsua_set_null_snd_dev();
#endif

    g_running = 1;
    PJ_LOG(3, (THIS_FILE, "IVRTOP SIP core started (pjsip %s, abi %d)", pj_get_version(), IVR_ABI_VERSION));
    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_shutdown(void)
{
    if (!g_running) return PJ_SUCCESS;
    register_thread();
    g_running = 0;
    pjsua_call_hangup_all();
    {
        unsigned i;
        for (i = 0; i < PJSUA_MAX_CALLS; ++i) reset_call_extra((int)i);
    }
    pjsua_destroy();
    memset(&g_cb, 0, sizeof(g_cb));
    memset(g_xfer, 0, sizeof(g_xfer));
    g_tp_udp = g_tp_tcp = g_tp_tls = g_tp_udp6 = g_tp_tcp6 = g_tp_tls6 = PJSUA_INVALID_ID;
    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_strerror(int status, char *buf, int buf_len)
{
    pj_str_t r;
    if (!buf || buf_len <= 0) return PJ_EINVAL;
    r = pj_strerror((pj_status_t)status, buf, (pj_size_t)buf_len);
    if (r.slen < buf_len) buf[r.slen] = '\0'; else buf[buf_len - 1] = '\0';
    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_handle_ip_change(void)
{
    pjsua_ip_change_param p;
    ENTER();
    pjsua_ip_change_param_default(&p);
    p.restart_listener = PJ_TRUE;
    p.restart_lis_delay = 100;
    return pjsua_handle_ip_change(&p);
}

/* ---------------- accounts ---------------- */
static pj_status_t fill_acc(const ivr_account_config *c, pjsua_acc_config *acc)
{
    if (!c || !has_text(c->id_uri) || !has_text(c->registrar_uri)) return PJ_EINVAL;
    if (pjsua_verify_url(c->id_uri) != PJ_SUCCESS) return PJSIP_EINVALIDURI;
    if (pjsua_verify_url(c->registrar_uri) != PJ_SUCCESS) return PJSIP_EINVALIDURI;

    pjsua_acc_config_default(acc);
    acc->id = S(c->id_uri);
    acc->reg_uri = S(c->registrar_uri);
    acc->reg_timeout = c->reg_expires > 0 ? (unsigned)c->reg_expires : 300;
    acc->reg_retry_interval = 0;           /* retries are driven by RegistrationManager (Fail2Ban-safe) */
    acc->reg_first_retry_interval = 0;
    acc->unreg_timeout = 2000;
    acc->register_on_acc_add = c->register_on_add ? PJ_TRUE : PJ_FALSE;
    acc->ka_interval = c->keep_alive >= 0 ? (unsigned)c->keep_alive : 15;
    acc->mwi_enabled = c->mwi ? PJ_TRUE : PJ_FALSE;
    acc->allow_contact_rewrite = PJ_TRUE;
    acc->allow_via_rewrite = PJ_TRUE;
    if (has_text(c->reg_contact_params)) acc->reg_contact_params = S(c->reg_contact_params);

    acc->cred_count = 1;
    acc->cred_info[0].scheme = pj_str("digest");
    acc->cred_info[0].realm = S(has_text(c->realm) ? c->realm : "*");
    acc->cred_info[0].username = S(c->auth_username);
    acc->cred_info[0].data_type = PJSIP_CRED_DATA_PLAIN_PASSWD;
    acc->cred_info[0].data = S(c->password);

    if (has_text(c->proxy_uri)) {
        if (pjsua_verify_url(c->proxy_uri) != PJ_SUCCESS) return PJSIP_EINVALIDURI;
        acc->proxy_cnt = 1;
        acc->proxy[0] = S(c->proxy_uri);
    }

    switch (c->transport) {
    case IVR_TP_TLS: acc->transport_id = (c->ip_version == IVR_IP_V6 && g_tp_tls6 != PJSUA_INVALID_ID) ? g_tp_tls6 : g_tp_tls; break;
    case IVR_TP_TCP: acc->transport_id = (c->ip_version == IVR_IP_V6 && g_tp_tcp6 != PJSUA_INVALID_ID) ? g_tp_tcp6 : g_tp_tcp; break;
    case IVR_TP_UDP: acc->transport_id = (c->ip_version == IVR_IP_V6 && g_tp_udp6 != PJSUA_INVALID_ID) ? g_tp_udp6 : g_tp_udp; break;
    default: acc->transport_id = PJSUA_INVALID_ID; break;
    }
    if (c->transport == IVR_TP_TLS && acc->transport_id == PJSUA_INVALID_ID) return PJ_ENOTSUP; /* never downgrade */

    switch (c->srtp) {
    case IVR_SRTP_MANDATORY: acc->use_srtp = PJMEDIA_SRTP_MANDATORY; break;
    case IVR_SRTP_OPTIONAL:  acc->use_srtp = PJMEDIA_SRTP_OPTIONAL;  break;
    default:                 acc->use_srtp = PJMEDIA_SRTP_DISABLED;  break;
    }
    acc->srtp_secure_signaling = c->srtp_secure_signaling ? 1 : 0;
    acc->enable_rtcp_mux = c->rtcp_mux ? PJ_TRUE : PJ_FALSE;

    acc->ice_cfg_use = PJSUA_ICE_CONFIG_USE_CUSTOM;
    acc->ice_cfg.enable_ice = c->ice ? PJ_TRUE : PJ_FALSE;
    acc->sip_stun_use = c->use_stun ? PJSUA_STUN_USE_DEFAULT : PJSUA_STUN_USE_DISABLED;
    acc->media_stun_use = c->use_stun ? PJSUA_STUN_USE_DEFAULT : PJSUA_STUN_USE_DISABLED;

    if (has_text(c->turn_server)) {
        acc->turn_cfg_use = PJSUA_TURN_CONFIG_USE_CUSTOM;
        acc->turn_cfg.enable_turn = PJ_TRUE;
        acc->turn_cfg.turn_server = S(c->turn_server);
        acc->turn_cfg.turn_conn_type = PJ_TURN_TP_UDP;
        acc->turn_cfg.turn_auth_cred.type = PJ_STUN_AUTH_CRED_STATIC;
        acc->turn_cfg.turn_auth_cred.data.static_cred.username = S(c->turn_username);
        acc->turn_cfg.turn_auth_cred.data.static_cred.data_type = PJ_STUN_PASSWD_PLAIN;
        acc->turn_cfg.turn_auth_cred.data.static_cred.data = S(c->turn_password);
    }

    if (c->ip_version == IVR_IP_V6 || c->ip_version == IVR_IP_V6_PREFERRED)
        acc->ipv6_media_use = PJSUA_IPV6_ENABLED;

    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_account_add(const ivr_account_config *cfg, int *out_acc_id)
{
    pjsua_acc_config acc;
    pjsua_acc_id id = PJSUA_INVALID_ID;
    pj_status_t st;
    ENTER();
    if (!out_acc_id) return PJ_EINVAL;
    st = fill_acc(cfg, &acc);
    if (st != PJ_SUCCESS) return st;
    st = pjsua_acc_add(&acc, PJ_FALSE, &id); /* pjsua copies the config (incl. password) into its pool */
    *out_acc_id = (int)id;
    if (st == PJ_SUCCESS && id >= 0 && id < (int)PJSUA_MAX_ACC) {
        PJSUA_LOCK();
        g_subs_blocked[id] = 0;
        g_registered[id] = 0;
        g_mwi_wanted[id] = cfg->mwi ? 1 : 0;
        PJSUA_UNLOCK();
    }
    return st;
}

IVR_API int IVR_CALL ivr_account_modify(int acc_id, const ivr_account_config *cfg)
{
    pjsua_acc_config acc;
    pj_status_t st;
    ENTER();
    st = fill_acc(cfg, &acc);
    if (st != PJ_SUCCESS) return st;
    if (acc_id < 0 || acc_id >= (int)PJSUA_MAX_ACC) return PJ_EINVAL;
    PJSUA_LOCK();
    g_mwi_wanted[acc_id] = cfg->mwi ? 1 : 0;
    if (g_subs_blocked[acc_id]) acc.mwi_enabled = PJ_FALSE;   /* stopped until the next successful REGISTER */
    PJSUA_UNLOCK();
    return pjsua_acc_modify(acc_id, &acc);
}

IVR_API int IVR_CALL ivr_account_remove(int acc_id)
{
    ENTER();
    if (!pjsua_acc_is_valid(acc_id)) return PJ_ENOTFOUND;
    return pjsua_acc_del(acc_id);
}

IVR_API int IVR_CALL ivr_account_set_registration(int acc_id, int renew)
{
    ENTER();
    if (!pjsua_acc_is_valid(acc_id)) return PJ_ENOTFOUND;
    return pjsua_acc_set_registration(acc_id, renew ? PJ_TRUE : PJ_FALSE);
}

/* ---------------- calls ---------------- */
IVR_API int IVR_CALL ivr_call_make(int acc_id, const char *dest_uri, const char *headers, int *out_call_id)
{
    pjsua_call_setting opt;
    pjsua_msg_data md;
    pjsip_generic_string_hdr hdrs[IVR_MAX_HEADERS];
    char storage[IVR_MAX_HEADERS][2][256];
    pj_str_t uri;
    pjsua_call_id cid = PJSUA_INVALID_ID;
    pj_status_t st;
    unsigned nh = 0;
    int have_ppi = 0;

    ENTER();
    if (!has_text(dest_uri) || !out_call_id) return PJ_EINVAL;
    if (pjsua_verify_url(dest_uri) != PJ_SUCCESS) return PJSIP_EINVALIDURI;

    pjsua_call_setting_default(&opt);
    opt.aud_cnt = 1;
    opt.vid_cnt = 0;
    pjsua_msg_data_init(&md);

    /* Optional custom headers (header_allowed): X- headers and one P-Preferred-Identity, no CR/LF injection. */
    if (has_text(headers)) {
        const char *p = headers;
        while (*p && nh < IVR_MAX_HEADERS) {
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
                    pj_str_t hn, hv;
                    if (kind == 2) have_ppi = 1;
                    memcpy(storage[nh][0], p, nlen); storage[nh][0][nlen] = '\0';
                    memcpy(storage[nh][1], v, vlen); storage[nh][1][vlen] = '\0';
                    hn = pj_str(storage[nh][0]); hv = pj_str(storage[nh][1]);
                    pjsip_generic_string_hdr_init2(&hdrs[nh], &hn, &hv);
                    pj_list_push_back(&md.hdr_list, &hdrs[nh]);
                    nh++;
                }
            }
            if (!eol) break;
            p = eol + 1;
        }
    }

    uri = S(dest_uri);
    st = pjsua_call_make_call(acc_id, &uri, &opt, NULL, &md, &cid);
    if (st == PJ_SUCCESS) reset_call_extra(cid);
    *out_call_id = (int)cid;
    return st;
}

IVR_API int IVR_CALL ivr_call_answer(int call_id, int code)
{
    pjsua_call_setting opt;
    ENTER();
    if (!pjsua_call_is_active(call_id)) return PJ_ENOTFOUND;
    pjsua_call_setting_default(&opt);
    opt.aud_cnt = 1;
    opt.vid_cnt = 0;
    return pjsua_call_answer2(call_id, &opt, (unsigned)(code > 0 ? code : 200), NULL, NULL);
}

IVR_API int IVR_CALL ivr_call_hangup(int call_id, int code, const char *reason)
{
    pj_str_t r;
    ENTER();
    if (!pjsua_call_is_active(call_id)) return PJ_ENOTFOUND;
    r = S(reason);
    return pjsua_call_hangup(call_id, (unsigned)(code > 0 ? code : 0), has_text(reason) ? &r : NULL, NULL);
}

IVR_API int IVR_CALL ivr_call_redirect(int call_id, const char *target_uri)
{
    pjsua_msg_data md;
    pjsip_generic_string_hdr contact;
    pj_str_t hn = pj_str("Contact"), hv, reason = pj_str("Moved Temporarily");
    char buf[300];
    ENTER();
    if (!pjsua_call_is_active(call_id) || !has_text(target_uri)) return PJ_EINVAL;
    if (pjsua_verify_url(target_uri) != PJ_SUCCESS) return PJSIP_EINVALIDURI;
    snprintf(buf, sizeof(buf), "<%s>", target_uri);
    hv = pj_str(buf);
    pjsua_msg_data_init(&md);
    pjsip_generic_string_hdr_init2(&contact, &hn, &hv);
    pj_list_push_back(&md.hdr_list, &contact);
    return pjsua_call_hangup(call_id, 302, &reason, &md);
}

/* A hold right after digits would cut off the ones still queued (the re-INVITE updates the stream): as on the Mac, it
   waits until the RFC 4733 events (pjmedia has no public "digits pending" call: estimated from what was queued) and
   the in-band tones are out, polling every IVR_HOLD_POLL_MS, at most IVR_HOLD_WAIT_MAX polls. A resume cancels it. */
#define IVR_DTMF_DURATION_MS 160   /* RFC 4733 event length */
#define IVR_DTMF_SLOT_MS     240   /* event + 3 end packets + gap */
#define IVR_INFO_DURATION_MS 250   /* Duration in SIP INFO, as the Mac sends */
#define IVR_HOLD_POLL_MS     20
#define IVR_HOLD_WAIT_MAX    150   /* 3 s */

static int dtmf_busy(int call_id)
{
    call_extra *x = &g_calls[call_id];
    if (x->tone_port && pjmedia_tonegen_is_busy(x->tone_port)) return 1;
    return now_ms() < x->dtmf_until_ms;
}

static void hold_timer_cb(void *user_data)
{
    pj_size_t v = (pj_size_t)user_data;
    int id = (int)(v & 0xff), go = 0, again = 0;
    unsigned seq = (unsigned)(v >> 8);
    call_extra *x;

    if (!g_running || !VALID_CALL(id)) return;
    x = &g_calls[id];
    PJSUA_LOCK();
    if (x->hold_pending && x->hold_seq == seq) {
        if (dtmf_busy(id) && ++x->hold_wait < IVR_HOLD_WAIT_MAX) again = 1;
        else { x->hold_pending = 0; go = 1; }
    }
    PJSUA_UNLOCK();
    if (again) pjsua_schedule_timer2(&hold_timer_cb, user_data, IVR_HOLD_POLL_MS);
    else if (go && pjsua_call_is_active(id) && pjsua_call_set_hold(id, NULL) != PJ_SUCCESS)
        PJ_LOG(2, (THIS_FILE, "hold after the DTMF digits failed"));
}

IVR_API int IVR_CALL ivr_call_set_hold(int call_id, int hold)
{
    call_extra *x;
    int was_pending, wait = 0;
    unsigned seq = 0;
    ENTER();
    if (!VALID_CALL(call_id) || !pjsua_call_is_active(call_id)) return PJ_ENOTFOUND;
    x = &g_calls[call_id];
    PJSUA_LOCK();
    was_pending = x->hold_pending;
    x->hold_pending = 0;
    if (hold && dtmf_busy(call_id)) {
        seq = ++g_hold_seq & 0xffffff;
        x->hold_pending = 1;
        x->hold_wait = 0;
        x->hold_seq = seq;
        wait = 1;
    }
    PJSUA_UNLOCK();
    if (wait) return pjsua_schedule_timer2(&hold_timer_cb, (void *)(((pj_size_t)seq << 8) | (pj_size_t)call_id), IVR_HOLD_POLL_MS);
    if (!hold && was_pending) return PJ_SUCCESS;   /* the hold never went out: nothing to resume */
    if (hold) return pjsua_call_set_hold(call_id, NULL);
    return pjsua_call_reinvite(call_id, PJSUA_CALL_UNHOLD, NULL);
}

static pj_status_t send_inband(int call_id, const char *digits)
{
    call_extra *x = &g_calls[call_id];
    pjsua_conf_port_id cslot = call_audio_slot(call_id);
    pjmedia_tone_digit d[32];
    unsigned n = 0;
    pj_status_t st;

    if (cslot == PJSUA_INVALID_ID) return PJ_EINVALIDOP;
    if (!x->tone_port) {
        x->tone_pool = pjsua_pool_create("ivr-tone", 512, 512);
        st = pjmedia_tonegen_create(x->tone_pool, g_clock_rate, 1, g_clock_rate * 20 / 1000, 16, 0, &x->tone_port);
        if (st != PJ_SUCCESS) { reset_call_extra(call_id); return st; }
        st = pjsua_conf_add_port(x->tone_pool, x->tone_port, &x->tone_slot);
        if (st != PJ_SUCCESS) { reset_call_extra(call_id); return st; }
        pjsua_conf_connect(x->tone_slot, cslot);
        if (x->recorder != PJSUA_INVALID_ID) pjsua_conf_connect(x->tone_slot, pjsua_recorder_get_conf_port(x->recorder));
    }
    for (; *digits && n < PJ_ARRAY_SIZE(d); ++digits) {
        d[n].digit = *digits;
        d[n].on_msec = 120;
        d[n].off_msec = 80;
        d[n].volume = 0;
        n++;
    }
    return pjmedia_tonegen_play_digits(x->tone_port, n, d, 0);
}

IVR_API int IVR_CALL ivr_call_send_dtmf(int call_id, const char *digits, int method)
{
    pjsua_call_send_dtmf_param p;
    const char *c;
    pj_status_t st;
    ENTER();
    if (!VALID_CALL(call_id) || !pjsua_call_is_active(call_id) || !has_text(digits)) return PJ_EINVAL;
    for (c = digits; *c; ++c)
        if (!((*c >= '0' && *c <= '9') || *c == '*' || *c == '#' || (*c >= 'A' && *c <= 'D'))) return PJ_EINVAL;

    if (method == IVR_DTMF_INBAND) return send_inband(call_id, digits);

    pjsua_call_send_dtmf_param_default(&p);
    p.method = method == IVR_DTMF_SIP_INFO ? PJSUA_DTMF_METHOD_SIP_INFO : PJSUA_DTMF_METHOD_RFC2833;
    p.digits = S(digits);
    p.duration = method == IVR_DTMF_SIP_INFO ? IVR_INFO_DURATION_MS : IVR_DTMF_DURATION_MS;
    st = pjsua_call_send_dtmf(call_id, &p);
    if (st == PJ_SUCCESS && method != IVR_DTMF_SIP_INFO) {
        call_extra *x = &g_calls[call_id];
        pj_uint64_t now = now_ms();
        PJSUA_LOCK();
        if (x->dtmf_until_ms < now) x->dtmf_until_ms = now;
        x->dtmf_until_ms += (pj_uint64_t)strlen(digits) * IVR_DTMF_SLOT_MS;
        PJSUA_UNLOCK();
    }
    return st;
}

IVR_API int IVR_CALL ivr_call_transfer(int call_id, const char *dest_uri)
{
    pj_str_t d;
    ENTER();
    if (!pjsua_call_is_active(call_id) || !has_text(dest_uri)) return PJ_EINVAL;
    if (pjsua_verify_url(dest_uri) != PJ_SUCCESS) return PJSIP_EINVALIDURI;
    d = S(dest_uri);
    return pjsua_call_xfer(call_id, &d, NULL);
}

IVR_API int IVR_CALL ivr_call_transfer_replaces(int call_id, int dest_call_id)
{
    ENTER();
    if (!pjsua_call_is_active(call_id) || !pjsua_call_is_active(dest_call_id)) return PJ_EINVAL;
    return pjsua_call_xfer_replaces(call_id, dest_call_id, 0, NULL);
}

/* ABI 4, received transfers (REFER), as on the Mac: nothing is dialed until the user chose. */
IVR_API int IVR_CALL ivr_set_transfer_request_handler(ivr_transfer_request_cb cb)
{
    g_xfer_cb = cb;
    return PJ_SUCCESS;
}

/* The call's dialog, locked (as pjsua's acquire_call: pjsua lock, then try the dialog lock, retry). NULL if none. */
static pjsip_dialog *lock_call_dialog(int call_id)
{
    for (int retry = 0; retry < 50; retry++) {
        pjsip_dialog *dlg;
        PJSUA_LOCK();
        dlg = pjsua_var.calls[call_id].inv ? pjsua_var.calls[call_id].inv->dlg : NULL;
        if (!dlg) { PJSUA_UNLOCK(); return NULL; }
        if (pjsip_dlg_try_inc_lock(dlg) == PJ_SUCCESS) { PJSUA_UNLOCK(); return dlg; }
        PJSUA_UNLOCK();
        pj_thread_sleep(retry / 10);
    }
    return NULL;
}

static void xfer_notify(pjsip_evsub *sub, pjsip_evsub_state state, int code)
{
    pjsip_tx_data *tdata;
    if (sub && pjsip_xfer_notify(sub, state, code, NULL, &tdata) == PJ_SUCCESS) (void)pjsip_xfer_send_request(sub, tdata);
}

IVR_API int IVR_CALL ivr_call_answer_transfer(int call_id, int accept, int *new_call_id)
{
    pjsip_dialog *dlg;
    xfer_request *x;
    pj_status_t st = PJ_SUCCESS;

    if (new_call_id) *new_call_id = -1;
    ENTER();
    if (!VALID_CALL(call_id) || (accept && !new_call_id)) return PJ_EINVAL;
    dlg = lock_call_dialog(call_id);
    if (!dlg) return PJ_EINVAL;
    x = &g_xfer[call_id];
    if (!x->pending || !x->sub) st = PJ_EINVAL;
    else if (!accept) {
        pjsip_evsub *sub = x->sub;
        x->pending = 0;
        x->sub = NULL;
        xfer_notify(sub, PJSIP_EVSUB_STATE_TERMINATED, 603);   /* the transferor learns "declined"; the call goes on */
    }
    else {
        pjsip_evsub *sub = x->sub;
        pjsua_call_setting opt;
        pjsua_msg_data md;
        pjsip_generic_string_hdr ref_by;
        pj_str_t uri = S(x->target), hn = pj_str("Referred-By"), hv = S(x->referred_by);
        pjsua_call_id nc = PJSUA_INVALID_ID;
        pjsua_call_info ci;

        x->pending = 0;
        x->sub = NULL;
        if (pjsua_call_get_info(call_id, &ci) == PJ_SUCCESS && ci.media_status == PJSUA_CALL_MEDIA_ACTIVE)
            (void)pjsua_call_set_hold(call_id, NULL);   /* the first call waits on hold, as on the Mac */
        pjsua_call_setting_default(&opt);
        opt.aud_cnt = 1;
        opt.vid_cnt = 0;
        pjsua_msg_data_init(&md);
        if (has_text(x->referred_by)) {
            pjsip_generic_string_hdr_init2(&ref_by, &hn, &hv);
            pj_list_push_back(&md.hdr_list, &ref_by);
        }
        st = pjsua_call_make_call(pjsua_var.calls[call_id].acc_id, &uri, &opt, NULL, &md, &nc);
        if (st != PJ_SUCCESS) xfer_notify(sub, PJSIP_EVSUB_STATE_TERMINATED, 500);
        else {
            /* as pjsua's own REFER handling: the new call's progress goes to the transferor as NOTIFY sipfrag, and
               the transferor ends the first call when the target answers */
            reset_call_extra(nc);
            pjsua_var.calls[nc].xfer_sub = sub;
            pjsip_evsub_set_mod_data(sub, pjsua_var.mod.id, &pjsua_var.calls[nc]);
            *new_call_id = (int)nc;
        }
    }
    pjsip_dlg_dec_lock(dlg);
    return st;
}

IVR_API int IVR_CALL ivr_call_set_mute(int call_id, int mute)
{
    pjsua_conf_port_id slot;
    ENTER();
    if (!VALID_CALL(call_id)) return PJ_EINVAL;
    g_calls[call_id].muted = mute ? 1 : 0;
    if (g_calls[call_id].recorder != PJSUA_INVALID_ID) {   /* the recording has what is sent: no microphone while muted */
        pjsua_conf_port_id rs = pjsua_recorder_get_conf_port(g_calls[call_id].recorder);
        if (mute) pjsua_conf_disconnect(0, rs); else pjsua_conf_connect(0, rs);
    }
    slot = call_audio_slot(call_id);
    if (slot == PJSUA_INVALID_ID) return PJ_SUCCESS; /* applied when media becomes active */
    return mute ? pjsua_conf_disconnect(0, slot) : pjsua_conf_connect(0, slot);
}

IVR_API int IVR_CALL ivr_call_conference(const int *call_ids, int count, int join)
{
    int i, j;
    ENTER();
    if (!call_ids || count < 2 || count > (int)PJSUA_MAX_CALLS) return PJ_EINVAL;
    for (i = 0; i < count; ++i) {
        pjsua_conf_port_id a = call_audio_slot(call_ids[i]);
        if (a == PJSUA_INVALID_ID) continue;
        for (j = 0; j < count; ++j) {
            pjsua_conf_port_id b;
            if (i == j) continue;
            b = call_audio_slot(call_ids[j]);
            if (b == PJSUA_INVALID_ID) continue;
            if (join) pjsua_conf_connect(a, b); else pjsua_conf_disconnect(a, b);
        }
    }
    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_call_get_stats(int call_id, ivr_call_stats *out)
{
    pjsua_stream_info si;
    pjsua_stream_stat ss;
    pjmedia_transport_info ti;
    int idx;
    ENTER();
    if (!out) return PJ_EINVAL;
    memset(out, 0, sizeof(*out));
    if (!pjsua_call_is_active(call_id)) return PJ_ENOTFOUND;
    idx = first_audio_media_index(call_id);
    if (idx < 0) return PJ_ENOTFOUND;

    if (pjsua_call_get_stream_info(call_id, (unsigned)idx, &si) == PJ_SUCCESS && si.type == PJMEDIA_TYPE_AUDIO) {
        copy_pjstr(out->codec, sizeof(out->codec), &si.info.aud.fmt.encoding_name);
        out->clock_rate = (int)si.info.aud.fmt.clock_rate;
    }
    if (pjsua_call_get_stream_stat(call_id, (unsigned)idx, &ss) == PJ_SUCCESS) {
        out->rtt_ms = ss.rtcp.rtt.mean / 1000.0;
        out->jitter_ms = ss.rtcp.rx.jitter.mean / 1000.0;
        out->rx_packets = ss.rtcp.rx.pkt;
        out->rx_lost = ss.rtcp.rx.loss;
        out->tx_bytes = ss.rtcp.tx.bytes;
        out->rx_bytes = ss.rtcp.rx.bytes;
    }
    pjmedia_transport_info_init(&ti);
    if (pjsua_call_get_med_transport_info(call_id, (unsigned)idx, &ti) == PJ_SUCCESS) {
        pjmedia_srtp_info *srtp = (pjmedia_srtp_info *)pjmedia_transport_info_get_spc_info(&ti, PJMEDIA_TRANSPORT_TYPE_SRTP);
        out->srtp_active = (srtp && srtp->active) ? 1 : 0;
    }
    out->valid = 1;
    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_call_record_start(int call_id, const char *wav_path)
{
    call_extra *x;
    pj_str_t fn;
    pjsua_conf_port_id rs, cs;
    pj_status_t st;
    ENTER();
    if (!VALID_CALL(call_id) || !has_text(wav_path)) return PJ_EINVAL;
    x = &g_calls[call_id];
    if (x->recorder != PJSUA_INVALID_ID) return PJ_EEXISTS;
    fn = S(wav_path);
    st = pjsua_recorder_create(&fn, 0, NULL, -1, 0, &x->recorder);
    if (st != PJ_SUCCESS) { x->recorder = PJSUA_INVALID_ID; return st; }
    rs = pjsua_recorder_get_conf_port(x->recorder);
    cs = call_audio_slot(call_id);
    if (cs != PJSUA_INVALID_ID) pjsua_conf_connect(cs, rs); /* remote party */
    if (!x->muted) pjsua_conf_connect(0, rs);               /* local microphone (what is sent: not while muted) */
    if (x->tone_slot != PJSUA_INVALID_ID) pjsua_conf_connect(x->tone_slot, rs);   /* in-band DTMF we send */
    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_call_record_stop(int call_id)
{
    ENTER();
    if (!VALID_CALL(call_id)) return PJ_EINVAL;
    if (g_calls[call_id].recorder == PJSUA_INVALID_ID) return PJ_SUCCESS;
    pjsua_recorder_destroy(g_calls[call_id].recorder);
    g_calls[call_id].recorder = PJSUA_INVALID_ID;
    return PJ_SUCCESS;
}

/* ---------------- audio ---------------- */
IVR_API int IVR_CALL ivr_audio_refresh(void) { ENTER(); return pjmedia_aud_dev_refresh(); }

IVR_API int IVR_CALL ivr_audio_dev_count(void)
{
    if (!g_running) return 0;
    register_thread();
    return (int)pjmedia_aud_dev_count();
}

IVR_API int IVR_CALL ivr_audio_dev_info(int index, ivr_audio_device *out)
{
    pjmedia_aud_dev_info info;
    pj_status_t st;
    ENTER();
    if (!out) return PJ_EINVAL;
    st = pjmedia_aud_dev_get_info(index, &info);
    if (st != PJ_SUCCESS) return st;
    memset(out, 0, sizeof(*out));
    out->index = index;
    strncpy(out->name, info.name, sizeof(out->name) - 1);
    strncpy(out->driver, info.driver, sizeof(out->driver) - 1);
    out->input_count = (int)info.input_count;
    out->output_count = (int)info.output_count;
    return PJ_SUCCESS;
}

IVR_API int IVR_CALL ivr_audio_set_devices(int capture_index, int playback_index)
{
    pjsua_snd_dev_param prm;
    ENTER();
    /* pjsua_set_snd_dev() opens the microphone right away, even with no call. The app re-applies the devices on
       every Windows device event, so the mic-in-use indicator kept flashing. With NO_IMMEDIATE_OPEN pjsua only
       stores the choice while the device is closed; it opens on the first call, and is reopened at once when a
       call is already active (device switch mid-call). */
    pjsua_snd_dev_param_default(&prm);
    prm.capture_dev = capture_index;
    prm.playback_dev = playback_index;
    prm.mode = PJSUA_SND_DEV_NO_IMMEDIATE_OPEN;
    return pjsua_set_snd_dev2(&prm);
}

IVR_API int IVR_CALL ivr_audio_set_processing(int audio_flags, int ec_tail_ms)
{
    ENTER();
    if (!(audio_flags & IVR_AUDIO_EC)) return pjsua_set_ec(0, 0);
    return pjsua_set_ec((unsigned)(ec_tail_ms > 0 ? ec_tail_ms : 200), build_ec_options(audio_flags));
}

IVR_API int IVR_CALL ivr_audio_capture_level(void)
{
    unsigned tx = 0, rx = 0;
    if (!g_running) return 0;
    register_thread();
    /* For the sound-device port (slot 0) rx_level is the level received FROM the microphone: the frame's mean absolute
       sample as a complemented u-law byte (0..127), so the app's meter never went past half. Same scale as the Mac:
       dBov of the RMS, -60 dBov and below = 0, 0 dBov = 255 (RMS ~ 1.11 x mean absolute value for a tone or voice). */
    if (pjsua_conf_get_signal_level(0, &tx, &rx) != PJ_SUCCESS) return 0;
    {
        int lin = pjmedia_ulaw2linear((unsigned char)(rx ^ 0xff));
        double db;
        int lvl;
        if (lin < 0) lin = -lin;
        if (lin <= 0) return 0;
        db = 20.0 * log10(lin * 1.1107 / 32767.0);
        lvl = (int)((db + 60.0) * 255.0 / 60.0 + 0.5);
        return lvl < 0 ? 0 : lvl > 255 ? 255 : lvl;
    }
}

IVR_API int IVR_CALL ivr_audio_echo_test(int enable)
{
    ENTER();
    /* as on the Mac: never during a call (the microphone would also play into the call's speaker mix) */
    if (enable && pjsua_call_get_count() > 0) return PJ_EBUSY;
    return enable ? pjsua_conf_connect(0, 0) : pjsua_conf_disconnect(0, 0);
}

IVR_API int IVR_CALL ivr_codec_set_priority(const char *codec_id, int priority)
{
    pj_str_t id;
    ENTER();
    if (!has_text(codec_id)) return PJ_EINVAL;
    id = S(codec_id);
    if (priority < 0) priority = 0;
    if (priority > 255) priority = 255;
    return pjsua_codec_set_priority(&id, (pj_uint8_t)priority);
}

/* ---------------- presence / BLF ---------------- */
IVR_API int IVR_CALL ivr_buddy_add(const char *uri, int *out_buddy_id)
{
    pjsua_buddy_config bc;
    pjsua_buddy_id id = PJSUA_INVALID_ID;
    pj_status_t st;
    ENTER();
    if (!has_text(uri) || !out_buddy_id) return PJ_EINVAL;
    if (pjsua_verify_url(uri) != PJ_SUCCESS) return PJSIP_EINVALIDURI;
    pjsua_buddy_config_default(&bc);
    bc.uri = S(uri);
    bc.subscribe = PJ_FALSE;   /* subscribes below, or once its account is registered (Fail2Ban) */
    st = pjsua_buddy_add(&bc, &id);
    *out_buddy_id = (int)id;
    if (st != PJ_SUCCESS || id < 0 || id >= (int)PJSUA_MAX_BUDDIES) return st;
    PJSUA_LOCK();
    g_buddy_gen[id]++;
    g_buddy_waiting[id] = 1;
    PJSUA_UNLOCK();
    if (acc_ready(buddy_account(id))) st = buddy_subscribe_spaced(id);
    return st;
}

IVR_API int IVR_CALL ivr_buddy_remove(int buddy_id)
{
    ENTER();
    if (!pjsua_buddy_is_valid(buddy_id)) return PJ_ENOTFOUND;
    if (buddy_id < (int)PJSUA_MAX_BUDDIES) {
        PJSUA_LOCK();
        g_buddy_gen[buddy_id]++;
        g_buddy_waiting[buddy_id] = 0;
        PJSUA_UNLOCK();
    }
    return pjsua_buddy_del(buddy_id);
}
