/*
 * ivr_spike.c - interactive test harness for the baresip engine (ivrtop_sip.h). Spike only.
 *
 *   ivr_spike <user> <domain> [tls|tcp|udp] [srtp|srtp-mand|none] [local_sip_port]
 *
 * The password is read from the console without echo. It never appears on the command line (CLAUDE.md rule 3).
 * Nothing is sent to the PBX until you type "r". Every REGISTER is one deliberate action (Fail2Ban, rule 6).
 *
 * Commands:  r register · u unregister · c <number> call · a answer · h hang up · o hold/resume
 *            m mute/unmute · d <digits> DTMF · t <number> blind transfer · f <number> redirect (302) an unanswered call · s stats
 *            k <id> select a call (call waiting) · o 1 / o 0 hold / resume the selected call
 *            T <id> attended transfer: REFER on the selected call, replacing call <id> · i <digits> DTMF as SIP INFO · w <ms> wait · q quit
 *            y / n follow / decline a received REFER on the selected call (y selects the new call)
 *            l list audio devices · R rescan devices · v <cap> <play> choose devices (-1/-2 = default)
 *            b <number> watch an extension's BLF · B <id> stop watching
 *            I <n> wait (at most 10 s) until the n-th incoming call has arrived (tests: no race with a slow peer)
 *            H <headers> headers for the next calls, lines separated by '|' (H alone clears them)
 * When stdin is not a console (scripted test), the first stdin line is the password.
 */
#include "ivrtop_sip.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#if defined(_WIN32)
#  include <conio.h>
#  include <io.h>
#  include <windows.h>
#  define isatty _isatty
#  define fileno _fileno
#  define msleep(ms) Sleep(ms)
#else
#  include <termios.h>
#  include <unistd.h>
#  include <time.h>
static void msleep(int ms)   /* usleep() is only defined below 1 s by POSIX; the tests wait up to 75 s */
{
    struct timespec ts = { ms / 1000, (long)(ms % 1000) * 1000000L };
    while (nanosleep(&ts, &ts) != 0) {}
}
#endif

static int g_acc = -1, g_call = -1, g_hold = 0, g_mute = 0, g_echo = 0;
static volatile int g_incoming = 0;   /* incoming calls so far (command I) */
static char g_domain[256], g_tp[8];

static const char *st_name(int s)
{
    static const char *n[] = { "NULL", "CALLING", "INCOMING", "EARLY", "CONNECTING", "CONFIRMED", "DISCONNECTED" };
    return s >= 0 && s <= 6 ? n[s] : "?";
}

/* callbacks: print only, never call back into the engine */
static void IVR_CALL on_reg(int acc, int code, const char *reason, int expires, int active)
{ printf("[reg] acc=%d code=%d %s expires=%d active=%d\n", acc, code, reason, expires, active); }

static void IVR_CALL on_inc(int acc, int call, const char *remote, const char *cid, const char *pai, const char *ai, const char *pbx)
{
    g_call = call;
    g_incoming++;
    printf("[incoming] acc=%d call=%d from %s (Call-ID %s) - type a to answer\n", acc, call, remote, cid);
    printf("[incoming-hdrs] pai=[%s] alert=[%s] pbx=[%s]\n", pai ? pai : "(null)", ai ? ai : "(null)", pbx ? pbx : "(null)");
}

static void IVR_CALL on_state(int call, int st, int last, const char *reason, int early, const char *cid, const char *remote)
{
    (void)cid;
    printf("[call] %d %s last=%d %s early=%d %s\n", call, st_name(st), last, reason, early, remote);
    if (st == 6 && call == g_call) { g_call = -1; g_hold = g_mute = 0; }
}

static void IVR_CALL on_media(int call, int active, int lh, int rh)
{ printf("[media] call=%d active=%d local_hold=%d remote_hold=%d\n", call, active, lh, rh); }

static void IVR_CALL on_dtmf(int call, int d) { printf("[dtmf] call=%d '%c'\n", call, d); }
static void IVR_CALL on_xfer(int call, int code, int fin) { printf("[transfer] call=%d code=%d final=%d\n", call, code, fin); }
static void IVR_CALL on_refer(int call, const char *target)
{
    if (target && *target) printf("[refer] call=%d target=%s\n", call, target);
    else printf("[refer] call=%d withdrawn\n", call);
}
static void IVR_CALL on_mwi(int acc, int nw, int old, const char *account)
{
    printf("[mwi] acc=%d new=%d old=%d account=%s\n", acc, nw, old, account ? account : "(null)");
}
static void IVR_CALL on_buddy(int id, int st, const char *note)
{
    static const char *n[] = { "UNKNOWN", "AVAILABLE", "BUSY", "RINGING", "OFFLINE", "HOLD" };
    printf("[blf] buddy=%d %s \"%s\"\n", id, st >= 0 && st <= 5 ? n[st] : "?", note);
}

static void list_devices(void)
{
    ivr_audio_device d;
    int n = ivr_audio_dev_count();
    printf("%d audio devices (-1 / -2 = system default):\n", n);
    for (int i = 0; i < n; i++)
        if (!ivr_audio_dev_info(i, &d))
            printf("  %2d %s in=%d out=%d  %s\n", d.index, d.driver, d.input_count, d.output_count, d.name);
}
static void IVR_CALL on_log(int level, const char *msg) { if (level <= (getenv("IVR_VERBOSE") ? 5 : 3)) printf("[log%d] %s", level, msg); }

static void read_password(char *buf, size_t sz)
{
    size_t n = 0;
    if (!isatty(fileno(stdin))) {             /* scripted run: first line */
        if (fgets(buf, (int)sz, stdin)) n = strcspn(buf, "\r\n");
        buf[n] = 0;
        return;
    }
    printf("SIP password (not shown): ");
    fflush(stdout);
#if defined(_WIN32)
    for (;;) {
        int ch = _getch();
        if (ch == '\r' || ch == '\n') break;
        if (ch == '\b') { if (n) n--; continue; }
        if (n + 1 < sz) buf[n++] = (char)ch;
    }
#else
    struct termios old, noecho;
    tcgetattr(STDIN_FILENO, &old);
    noecho = old; noecho.c_lflag &= ~(tcflag_t)ECHO;
    tcsetattr(STDIN_FILENO, TCSANOW, &noecho);
    if (fgets(buf, (int)sz, stdin)) n = strcspn(buf, "\r\n");
    tcsetattr(STDIN_FILENO, TCSANOW, &old);
#endif
    buf[n] = 0;
    printf("\n");
}

static void dest_uri(const char *number, char *out, size_t sz)
{
    if (strncmp(number, "sip:", 4) == 0 || strncmp(number, "sips:", 5) == 0) snprintf(out, sz, "%s", number);
    else snprintf(out, sz, "sip:%s@%s;transport=%s", number, g_domain, g_tp);
}

static void check(const char *what, int err)
{
    char buf[128];
    if (!err) return;
    ivr_strerror(err, buf, sizeof(buf));
    printf("! %s failed: %d %s\n", what, err, buf);
}

int main(int argc, char **argv)
{
    ivr_init_config ic;
    ivr_callbacks cb;
    ivr_account_config ac;
    char id[512], reg[512], pass[256], line[512], uri[600], hdrs[512] = "";
    const char *srtp = argc > 4 ? argv[4] : "srtp";
    int err;

    if (argc < 3) {
        fprintf(stderr, "usage: %s <user> <domain> [tls|tcp|udp] [srtp|srtp-mand|none] [local_sip_port]\n", argv[0]);
        return 2;
    }
    snprintf(g_domain, sizeof(g_domain), "%s", argv[2]);
    snprintf(g_tp, sizeof(g_tp), "%s", argc > 3 ? argv[3] : "tls");

    printf("engine: %s, ABI %d\n", ivr_engine_version(), ivr_abi_version());

    setvbuf(stdout, NULL, _IONBF, 0);
    memset(&ic, 0, sizeof(ic));
    ic.user_agent = "IVRTOP Dialer spike";
    ic.sip_port = argc > 5 ? atoi(argv[5]) : 0;
    ic.log_level = 3;   /* pjsua (Windows engine): its warnings reach on_log; the baresip engine ignores it */
    memset(&cb, 0, sizeof(cb));
    cb.on_reg_state = on_reg; cb.on_incoming_call = on_inc; cb.on_call_state = on_state;
    cb.on_call_media_state = on_media; cb.on_dtmf = on_dtmf; cb.on_transfer_status = on_xfer; cb.on_log = on_log;
    cb.on_buddy_state = on_buddy; cb.on_mwi = on_mwi;

    err = ivr_init(&ic, &cb);
    if (err) { check("ivr_init", err); return 1; }
    ivr_set_transfer_request_handler(on_refer);
    if (!getenv("IVR_TEST_CODECS"))   /* engine test [22]: carol keeps only G.711 */
        (void)ivr_codec_set_priority("opus/48000/2", 254);   /* pjsua: Opus first, as the app sets it (baresip: not supported, has its own order) */
    printf("engine started\n");

    read_password(pass, sizeof(pass));

    snprintf(id, sizeof(id), "<sip:%s@%s>", argv[1], g_domain);
    snprintf(reg, sizeof(reg), "sip:%s;transport=%s", g_domain, g_tp);
    memset(&ac, 0, sizeof(ac));
    ac.id_uri = id; ac.registrar_uri = reg; ac.auth_username = argv[1]; ac.realm = "*"; ac.password = pass;
    ac.transport = strcmp(g_tp, "udp") == 0 ? IVR_TP_UDP : strcmp(g_tp, "tcp") == 0 ? IVR_TP_TCP : IVR_TP_TLS;
    ac.reg_expires = 300;
    ac.srtp = strcmp(srtp, "srtp-mand") == 0 ? IVR_SRTP_MANDATORY : strcmp(srtp, "none") == 0 ? IVR_SRTP_DISABLED : IVR_SRTP_OPTIONAL;
    ac.register_on_add = 0;   /* never REGISTER without an explicit "r" */
    ac.mwi = getenv("IVR_MWI") ? 1 : 0;   /* voicemail SUBSCRIBE after REGISTER (engine test [8]) */

    err = ivr_account_add(&ac, &g_acc);
    memset(pass, 0, sizeof(pass));
    if (err) { check("ivr_account_add", err); ivr_shutdown(); return 1; }
    printf("account %d ready (%s). Type r to REGISTER.\n", g_acc, g_tp);

    while (fgets(line, sizeof(line), stdin)) {
        char *arg = line + 1;
        line[strcspn(line, "\r\n")] = 0;
        while (*arg == ' ') arg++;
        switch (line[0]) {
        case 'r': check("register", ivr_account_set_registration(g_acc, 1)); break;
        case 'u': check("unregister", ivr_account_set_registration(g_acc, 0)); break;
        case 'c': dest_uri(arg, uri, sizeof(uri)); check("call", ivr_call_make(g_acc, uri, hdrs[0] ? hdrs : NULL, &g_call)); break;
        case 'H': {
            char *q;
            snprintf(hdrs, sizeof(hdrs), "%s", arg);
            for (q = hdrs; *q; q++) if (*q == '|') *q = '\n';
            break;
        }
        case 'a': check("answer", ivr_call_answer(g_call, 200)); break;
        case 'h': check("hangup", ivr_call_hangup(g_call, 0, NULL)); break;
        case 'o': g_hold = *arg ? atoi(arg) != 0 : !g_hold; check("hold", ivr_call_set_hold(g_call, g_hold)); break;
        case 'k': g_call = atoi(arg); printf("selected call %d\n", g_call); break;
        case 'T': check("attended transfer", ivr_call_transfer_replaces(g_call, atoi(arg))); break;
        case 'y': {
            int nc = -1;
            int e = ivr_call_answer_transfer(g_call, 1, &nc);
            check("follow transfer", e);
            if (e == 0) {
                printf("transfer call %d (from call %d)\n", nc, g_call);
                g_call = nc;
            }
            break;
        }
        case 'n': check("decline transfer", ivr_call_answer_transfer(g_call, 0, NULL)); break;
        case 'm': g_mute = !g_mute; check("mute", ivr_call_set_mute(g_call, g_mute)); printf("mute=%d\n", g_mute); break;
        case 'd': check("dtmf", ivr_call_send_dtmf(g_call, arg, IVR_DTMF_RFC4733)); break;
        case 'i': check("dtmf info", ivr_call_send_dtmf(g_call, arg, IVR_DTMF_SIP_INFO)); break;
        case 'D': check("dtmf inband", ivr_call_send_dtmf(g_call, arg, IVR_DTMF_INBAND)); break;
        case 'J': case 'j': {   /* J <call ids>: conference; j <call ids>: out of it */
            int ids[8], n = 0, used = 0;
            const char *p = arg;
            while (n < 8 && sscanf(p, "%d%n", &ids[n], &used) == 1) { n++; p += used; }
            check(line[0] == 'J' ? "conference" : "conference leave", ivr_call_conference(ids, n, line[0] == 'J'));
            printf("conference %s %d calls\n", line[0] == 'J' ? "join" : "leave", n);
            break;
        }
        case 't': dest_uri(arg, uri, sizeof(uri)); check("transfer", ivr_call_transfer(g_call, uri)); break;
        case 'f': dest_uri(arg, uri, sizeof(uri)); check("redirect", ivr_call_redirect(g_call, uri)); break;
        case 's': {
            ivr_call_stats s;
            if (!ivr_call_get_stats(g_call, &s))
                printf("call %d codec=%s/%d rtt=%.1fms jitter=%.1fms rx=%u lost=%u tx_bytes=%llu rx_bytes=%llu srtp=%d\n",
                       g_call, s.codec, s.clock_rate, s.rtt_ms, s.jitter_ms, s.rx_packets, s.rx_lost,
                       s.tx_bytes, s.rx_bytes, s.srtp_active);
            break;
        }
        case 'w': msleep(atoi(arg)); break;
        case 'I': {
            int n = atoi(arg), waited = 0;
            while (g_incoming < n && waited < 10000) { msleep(20); waited += 20; }
            if (g_incoming < n) printf("! incoming call %d did not arrive\n", n);
            break;
        }
        case 'l': list_devices(); break;
        case 'R': check("audio refresh", ivr_audio_refresh()); list_devices(); break;
        case 'v': {
            int cap = -1, play = -2;
            sscanf(arg, "%d %d", &cap, &play);
            check("set devices", ivr_audio_set_devices(cap, play));
            break;
        }
        case 'b': {
            int id = -1;
            dest_uri(arg, uri, sizeof(uri));
            check("buddy add", ivr_buddy_add(uri, &id));
            printf("buddy %d = %s\n", id, uri);
            break;
        }
        case 'B': check("buddy remove", ivr_buddy_remove(atoi(arg))); break;
        case 'e': {
            int on = *arg ? atoi(arg) != 0 : !g_echo;
            int e = ivr_audio_echo_test(on);
            check("echo test", e);
            if (e == 0) g_echo = on;
            printf("echo=%d\n", g_echo);
            break;
        }
        case 'L': printf("[level] %d\n", ivr_audio_capture_level()); break;
        case 'P': check("audio processing", ivr_audio_set_processing(atoi(arg), 0)); printf("processing=%d\n", atoi(arg)); break;
        case 'W': { int e = ivr_call_record_start(g_call, arg); check("record", e); if (!e) printf("record=1\n"); break; }
        case 'Z': check("record stop", ivr_call_record_stop(g_call)); printf("record=0\n"); break;
        case 'q': goto done;
        default: if (line[0]) printf("commands: r u c<num> H<hdrs> a h o m d<digits> i<digits> D<digits> J<ids> j<ids> t<num> s l R v<cap> <play> b<num> B<id> e[0|1] L P<flags> W<wav> Z w<ms> q\n");
        }
    }
done:
    ivr_shutdown();
    printf("bye\n");
    return 0;
}
