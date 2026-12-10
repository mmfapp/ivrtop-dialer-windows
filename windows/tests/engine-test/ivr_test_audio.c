/*
 * ivr_test_audio.c - a pjmedia audio device for the engine tests only (mac/scripts/test-engine.sh on the Windows engine).
 * Built into the test program by windows/scripts/build-engine-test.ps1, never into ivrtop_sip.dll.
 *
 * The same test audio as the Mac engine (baresip's ausine / aufile modules), so the audio checks run unchanged:
 *  - capture: a sine tone (IVR_TEST_TONE Hz, default 440, peak 8191) instead of a microphone;
 *  - playback: written to ivr_test_rx.wav in the current folder (16-bit mono PCM; created when the device opens).
 *    Trailing silence is left out: pjsua keeps the device open a second after a call (snd_auto_close_time), baresip's
 *    player closes with the call, and the checks measure from the end of the file;
 *  - IVR_TEST_ECHO: a simulated room, what is played comes back into the "microphone" 60 ms later, both at half level
 *    (the echo canceller in pjsua's sound port should remove it);
 *  - IVR_TEST_CODECS=<name>: only that codec (e.g. PCMU), as the Mac test build does.
 * The device runs on its own thread with a steady 20 ms clock (play, then capture), like a real sound card.
 *
 * License: GPL-3.0-or-later, as the rest of the project.
 */
#include <pjsua-lib/pjsua.h>
#include <pjmedia-audiodev/audiodev_imp.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define THIS_FILE   "ivr_test_audio.c"
#define TA_NAME     "IVR test audio"
#define TA_ECHO_MS  60
#define TA_PEAK     8191.0
#define TA_PI       3.14159265358979323846

typedef struct ta_factory {
    pjmedia_aud_dev_factory base;
    pj_pool_factory        *pf;
    pj_pool_t              *pool;
} ta_factory;

typedef struct ta_stream {
    pjmedia_aud_stream  base;
    pj_pool_t          *pool;
    pjmedia_aud_param   param;
    pjmedia_aud_rec_cb  rec_cb;
    pjmedia_aud_play_cb play_cb;
    void               *user_data;
    pj_thread_t        *thread;
    volatile int        quit;
    int                 running;
    FILE               *wav;
    pj_uint32_t         wav_bytes;
    pj_uint32_t         wav_zeros;   /* silent samples held back (written only if sound follows) */
    double              phase, step;
    pj_int16_t         *echo;        /* ring of the last TA_ECHO_MS of playback */
    unsigned            echo_len, echo_pos;
    int                 echo_on;
} ta_stream;

/* ---------------- WAV ---------------- */
static void put32(unsigned char *p, pj_uint32_t v) { p[0] = (unsigned char)v; p[1] = (unsigned char)(v >> 8); p[2] = (unsigned char)(v >> 16); p[3] = (unsigned char)(v >> 24); }
static void put16(unsigned char *p, unsigned v) { p[0] = (unsigned char)v; p[1] = (unsigned char)(v >> 8); }

static void wav_header(FILE *f, unsigned rate, pj_uint32_t data_bytes)
{
    unsigned char h[44];
    memcpy(h, "RIFF", 4); put32(h + 4, 36 + data_bytes); memcpy(h + 8, "WAVEfmt ", 8);
    put32(h + 16, 16); put16(h + 20, 1); put16(h + 22, 1); put32(h + 24, rate); put32(h + 28, rate * 2);
    put16(h + 32, 2); put16(h + 34, 16); memcpy(h + 36, "data", 4); put32(h + 40, data_bytes);
    fseek(f, 0, SEEK_SET);
    fwrite(h, 1, sizeof(h), f);
    fseek(f, 0, SEEK_END);
}

/* ---------------- stream ---------------- */
static int ta_thread(void *arg)
{
    ta_stream *s = (ta_stream *)arg;
    unsigned spf = s->param.samples_per_frame, i;
    unsigned frame_ms = spf * 1000 / s->param.clock_rate;
    pj_int16_t *play = (pj_int16_t *)pj_pool_zalloc(s->pool, spf * 2), *cap = (pj_int16_t *)pj_pool_zalloc(s->pool, spf * 2);
    pj_timestamp ts, t0, now;
    pj_uint64_t n = 0;

    ts.u64 = 0;
    pj_get_timestamp(&t0);
    while (!s->quit) {
        pjmedia_frame f;

        if (s->param.dir & PJMEDIA_DIR_PLAYBACK) {
            pj_bzero(&f, sizeof(f));
            f.type = PJMEDIA_FRAME_TYPE_AUDIO;
            f.buf = play;
            f.size = spf * 2;
            f.timestamp.u64 = ts.u64;
            if (s->play_cb(s->user_data, &f) != PJ_SUCCESS) break;
            if (f.type != PJMEDIA_FRAME_TYPE_AUDIO) pj_bzero(play, spf * 2);
            if (s->wav) {
                int silent = 1;
                for (i = 0; i < spf && silent; ++i) silent = play[i] == 0;
                if (silent) s->wav_zeros += spf;
                else {
                    static const pj_int16_t z[320] = { 0 };
                    while (s->wav_zeros) {
                        unsigned k = s->wav_zeros < 320 ? s->wav_zeros : 320;
                        fwrite(z, 2, k, s->wav);
                        s->wav_bytes += k * 2;
                        s->wav_zeros -= k;
                    }
                    fwrite(play, 2, spf, s->wav);
                    s->wav_bytes += spf * 2;
                }
            }
        }
        else pj_bzero(play, spf * 2);

        if (s->param.dir & PJMEDIA_DIR_CAPTURE) {
            for (i = 0; i < spf; ++i) {
                int v = (int)(sin(s->phase) * TA_PEAK);
                s->phase += s->step;
                if (s->phase > 2 * TA_PI) s->phase -= 2 * TA_PI;
                if (s->echo_on) {   /* near end and the echo of what was played TA_ECHO_MS ago, each at half level */
                    v = v / 2 + s->echo[s->echo_pos] / 2;
                    s->echo[s->echo_pos] = play[i];
                    s->echo_pos = (s->echo_pos + 1) % s->echo_len;
                }
                cap[i] = (pj_int16_t)v;
            }
            pj_bzero(&f, sizeof(f));
            f.type = PJMEDIA_FRAME_TYPE_AUDIO;
            f.buf = cap;
            f.size = spf * 2;
            f.timestamp.u64 = ts.u64;
            if (s->rec_cb(s->user_data, &f) != PJ_SUCCESS) break;
        }
        ts.u64 += spf;

        /* steady clock: frame n+1 is due at (n+1) * frame_ms from the start */
        ++n;
        pj_get_timestamp(&now);
        {
            pj_uint32_t el = pj_elapsed_msec(&t0, &now);
            pj_uint64_t due = n * frame_ms;
            if (due > el) pj_thread_sleep((unsigned)(due - el));
            else if (el - due > 200) { n = el / frame_ms; }   /* fell far behind (debugger, load): skip, do not burst */
        }
    }
    return 0;
}

static pj_status_t ta_get_param(pjmedia_aud_stream *st, pjmedia_aud_param *p) { *p = ((ta_stream *)st)->param; return PJ_SUCCESS; }
static pj_status_t ta_get_cap(pjmedia_aud_stream *st, pjmedia_aud_dev_cap cap, void *v) { PJ_UNUSED_ARG(st); PJ_UNUSED_ARG(cap); PJ_UNUSED_ARG(v); return PJMEDIA_EAUD_INVCAP; }
static pj_status_t ta_set_cap(pjmedia_aud_stream *st, pjmedia_aud_dev_cap cap, const void *v) { PJ_UNUSED_ARG(st); PJ_UNUSED_ARG(cap); PJ_UNUSED_ARG(v); return PJMEDIA_EAUD_INVCAP; }

static pj_status_t ta_start(pjmedia_aud_stream *st)
{
    ta_stream *s = (ta_stream *)st;
    if (s->running) return PJ_SUCCESS;
    s->quit = 0;
    if (pj_thread_create(s->pool, "ivr-test-audio", &ta_thread, s, 0, 0, &s->thread) != PJ_SUCCESS) return PJ_ENOMEM;
    s->running = 1;
    return PJ_SUCCESS;
}

static pj_status_t ta_stop(pjmedia_aud_stream *st)
{
    ta_stream *s = (ta_stream *)st;
    if (!s->running) return PJ_SUCCESS;
    s->quit = 1;
    pj_thread_join(s->thread);
    pj_thread_destroy(s->thread);
    s->thread = NULL;
    s->running = 0;
    return PJ_SUCCESS;
}

static pj_status_t ta_destroy(pjmedia_aud_stream *st)
{
    ta_stream *s = (ta_stream *)st;
    ta_stop(st);
    if (s->wav) { wav_header(s->wav, s->param.clock_rate, s->wav_bytes); fclose(s->wav); s->wav = NULL; }
    pj_pool_release(s->pool);
    return PJ_SUCCESS;
}

static pjmedia_aud_stream_op ta_stream_op = { &ta_get_param, &ta_get_cap, &ta_set_cap, &ta_start, &ta_stop, &ta_destroy };

/* ---------------- factory ---------------- */
static pj_status_t ta_f_init(pjmedia_aud_dev_factory *f) { PJ_UNUSED_ARG(f); return PJ_SUCCESS; }
static pj_status_t ta_f_destroy(pjmedia_aud_dev_factory *f) { pj_pool_release(((ta_factory *)f)->pool); return PJ_SUCCESS; }
static unsigned ta_f_count(pjmedia_aud_dev_factory *f) { PJ_UNUSED_ARG(f); return 1; }
static pj_status_t ta_f_refresh(pjmedia_aud_dev_factory *f) { PJ_UNUSED_ARG(f); return PJ_SUCCESS; }

static pj_status_t ta_f_info(pjmedia_aud_dev_factory *f, unsigned index, pjmedia_aud_dev_info *info)
{
    PJ_UNUSED_ARG(f);
    if (index != 0) return PJMEDIA_EAUD_INVDEV;
    pj_bzero(info, sizeof(*info));
    pj_ansi_strxcpy(info->name, TA_NAME, sizeof(info->name));
    pj_ansi_strxcpy(info->driver, "ivrtest", sizeof(info->driver));
    info->input_count = 1;
    info->output_count = 1;
    info->default_samples_per_sec = 16000;
    return PJ_SUCCESS;
}

static pj_status_t ta_f_default_param(pjmedia_aud_dev_factory *f, unsigned index, pjmedia_aud_param *p)
{
    PJ_UNUSED_ARG(f);
    if (index != 0) return PJMEDIA_EAUD_INVDEV;
    pj_bzero(p, sizeof(*p));
    p->dir = PJMEDIA_DIR_CAPTURE_PLAYBACK;
    p->rec_id = (int)index;
    p->play_id = (int)index;
    p->clock_rate = 16000;
    p->channel_count = 1;
    p->samples_per_frame = 320;
    p->bits_per_sample = 16;
    return PJ_SUCCESS;
}

static pj_status_t ta_f_create_stream(pjmedia_aud_dev_factory *f, const pjmedia_aud_param *param, pjmedia_aud_rec_cb rec_cb,
                                      pjmedia_aud_play_cb play_cb, void *user_data, pjmedia_aud_stream **p_strm)
{
    ta_factory *tf = (ta_factory *)f;
    pj_pool_t *pool;
    ta_stream *s;
    const char *tone = getenv("IVR_TEST_TONE");
    int hz = tone ? atoi(tone) : 440;

    if (param->channel_count != 1 || param->bits_per_sample != 16) return PJMEDIA_EAUD_BADFORMAT;
    pool = pj_pool_create(tf->pf, "ivr-test-audio-strm", 1024, 1024, NULL);
    if (!pool) return PJ_ENOMEM;
    s = PJ_POOL_ZALLOC_T(pool, ta_stream);
    s->pool = pool;
    s->param = *param;
    s->rec_cb = rec_cb;
    s->play_cb = play_cb;
    s->user_data = user_data;
    if (hz < 10 || hz > 20000) hz = 440;
    s->step = 2 * TA_PI * hz / param->clock_rate;
    s->echo_on = getenv("IVR_TEST_ECHO") != NULL;
    s->echo_len = param->clock_rate * TA_ECHO_MS / 1000;
    s->echo = (pj_int16_t *)pj_pool_zalloc(pool, s->echo_len * 2);
    if (param->dir & PJMEDIA_DIR_PLAYBACK) {
        s->wav = fopen("ivr_test_rx.wav", "wb");
        if (s->wav) wav_header(s->wav, param->clock_rate, 0);
    }
    s->base.op = &ta_stream_op;
    *p_strm = &s->base;
    PJ_LOG(4, (THIS_FILE, "test audio open: %u Hz, %d Hz tone%s", param->clock_rate, hz, s->echo_on ? ", echo" : ""));
    return PJ_SUCCESS;
}

static pjmedia_aud_dev_factory_op ta_factory_op = {
    &ta_f_init, &ta_f_destroy, &ta_f_count, &ta_f_info, &ta_f_default_param, &ta_f_create_stream, &ta_f_refresh
};

static pjmedia_aud_dev_factory *ta_factory_create(pj_pool_factory *pf)
{
    pj_pool_t *pool = pj_pool_create(pf, "ivr-test-audio", 512, 512, NULL);
    ta_factory *f = PJ_POOL_ZALLOC_T(pool, ta_factory);
    f->pf = pf;
    f->pool = pool;
    f->base.op = &ta_factory_op;
    return &f->base;
}

/* IVR_TEST_CODECS: only the named codec stays enabled. */
static void ta_codecs(void)
{
    const char *want = getenv("IVR_TEST_CODECS");
    pjsua_codec_info ci[32];
    unsigned n = PJ_ARRAY_SIZE(ci), i;
    if (!want || !*want || pjsua_enum_codecs(ci, &n) != PJ_SUCCESS) return;
    for (i = 0; i < n; ++i) {
        size_t wl = strlen(want);
        int keep = (size_t)ci[i].codec_id.slen > wl && pj_ansi_strnicmp(ci[i].codec_id.ptr, want, wl) == 0 && ci[i].codec_id.ptr[wl] == '/';
        pjsua_codec_set_priority(&ci[i].codec_id, (pj_uint8_t)(keep ? 255 : 0));
    }
}

/* Called by ivrtop_sip.c (IVR_TEST_NULL_AUDIO builds) after pjsua_start. Without IVR_TEST_AUDIO: PJ_ENOTFOUND, and the
   caller uses pjsua's null sound device. */
pj_status_t ivr_test_audio_start(void)
{
    unsigned i, n;
    pj_status_t st;
    if (!getenv("IVR_TEST_AUDIO")) return PJ_ENOTFOUND;
    ta_codecs();
    st = pjmedia_aud_register_factory(&ta_factory_create);
    if (st != PJ_SUCCESS) return st;
    n = pjmedia_aud_dev_count();
    for (i = 0; i < n; ++i) {
        pjmedia_aud_dev_info info;
        if (pjmedia_aud_dev_get_info((pjmedia_aud_dev_index)i, &info) == PJ_SUCCESS && strcmp(info.name, TA_NAME) == 0)
            return pjsua_set_snd_dev((int)i, (int)i);
    }
    return PJ_ENOTFOUND;
}
