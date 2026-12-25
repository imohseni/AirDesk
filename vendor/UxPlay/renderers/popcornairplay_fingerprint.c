#include "popcornairplay_fingerprint.h"
#ifdef _WIN32
#include <gst/app/gstappsink.h>
#include <chromaprint.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <math.h>

#define FP_RATE 11025
#define FP_SECONDS 12
#define BANDS 12
#define VIS_SAMPLES 1024
#define CLIP_SAMPLES (FP_RATE * FP_SECONDS)
typedef struct {
    ChromaprintContext *ctx;
    int samples, visual_count;
    gboolean fingerprint, visual;
    gboolean clips;
    int clip_count;
    int signal_samples, silent_blocks, signal_state;
    int signal_peak;
    int16_t clip[CLIP_SAMPLES];
    float visual_data[VIS_SAMPLES], window[VIS_SAMPLES], coeff[BANDS];
} FingerprintState;

/* Packet arrival alone does not imply audible playback. Report sustained silence
 * separately so a manually aligned clock can pause during a silent stream. */
static void signal_sample(FingerprintState *s, const int16_t *pcm, int count) {
    for (int i = 0; i < count; ++i) {
        int value = abs((int)pcm[i]);
        if (value > s->signal_peak) s->signal_peak = value;
        if (++s->signal_samples < FP_RATE / 5) continue;
        if (s->signal_peak >= 80) s->silent_blocks = 0;
        else if (s->silent_blocks < 10) s->silent_blocks++;
        int state = s->silent_blocks >= 10 ? 0 : s->silent_blocks == 0 ? 1 : s->signal_state;
        if (state != s->signal_state) { s->signal_state = state; printf("POPCORNAIRPLAY_SIGNAL %d\n", state); fflush(stdout); }
        s->signal_samples = s->signal_peak = 0;
    }
}

static void reset_state(FingerprintState *s) {
    if (s->ctx) chromaprint_free(s->ctx);
    s->ctx = s->fingerprint ? chromaprint_new(CHROMAPRINT_ALGORITHM_DEFAULT) : NULL;
    if (s->ctx && !chromaprint_start(s->ctx, FP_RATE, 1)) { chromaprint_free(s->ctx); s->ctx = NULL; }
    s->samples = 0;
}

// Transfer short PCM windows to the local UI process only. The UI decides whether
// the user has authorized an online lookup. No clip is written to disk here.
static void clip_sample(FingerprintState *s, const int16_t *pcm, int count) {
    int offset = 0;
    while (offset < count) {
        int n = MIN(count - offset, CLIP_SAMPLES - s->clip_count);
        memcpy(s->clip + s->clip_count, pcm + offset, n * sizeof(int16_t));
        offset += n; s->clip_count += n;
        if (s->clip_count == CLIP_SAMPLES) {
            gchar *encoded = g_base64_encode((const guchar *)s->clip, sizeof(s->clip));
            if (encoded) { printf("POPCORNAIRPLAY_CLIP %s\n", encoded); fflush(stdout); g_free(encoded); }
            s->clip_count = 0;
        }
    }
}
// A small, windowed Goertzel spectrum from the decoded mono audio.
static void visual_sample(FingerprintState *s, const int16_t *pcm, int count) {
    for (int i = 0; i < count; i++) {
        s->visual_data[s->visual_count] = (pcm[i] / 32768.0f) * s->window[s->visual_count];
        if (++s->visual_count != VIS_SAMPLES) continue;
        int bands[BANDS];
        for (int b = 0; b < BANDS; b++) {
            float a = 0, c = 0;
            for (int n = 0; n < VIS_SAMPLES; n++) {
                float next = s->visual_data[n] + s->coeff[b] * a - c;
                c = a; a = next;
            }
            float power = fmaxf(0, a*a + c*c - s->coeff[b]*a*c);
            float amplitude = sqrtf(power) / (VIS_SAMPLES * 0.25f);
            float level = log1pf(40.0f * amplitude) / log1pf(40.0f);
            bands[b] = (int)(100 * fminf(1, fmaxf(0, level)));
        }
        printf("POPCORNAIRPLAY_BANDS %d %d %d %d %d %d %d %d %d %d %d %d\n",
            bands[0], bands[1], bands[2], bands[3], bands[4], bands[5],
            bands[6], bands[7], bands[8], bands[9], bands[10], bands[11]);
        fflush(stdout);
        s->visual_count = 0;
    }
}
static GstFlowReturn fingerprint_sample(GstAppSink *sink, gpointer data) {
    FingerprintState *s = data;
    GstSample *sample = gst_app_sink_pull_sample(sink);
    if (!sample) return GST_FLOW_OK;
    GstBuffer *buffer = gst_sample_get_buffer(sample);
    GstMapInfo map;
    if (buffer && GST_BUFFER_FLAG_IS_SET(buffer, GST_BUFFER_FLAG_DISCONT)) {
        if (s->samples) reset_state(s);
        s->clip_count = 0;
    }
    if (buffer && (s->ctx || s->visual || s->clips) && gst_buffer_map(buffer, &map, GST_MAP_READ)) {
        int count = (int)(map.size / sizeof(int16_t)), offset = 0;
        signal_sample(s, (const int16_t *)map.data, count);
        if (s->clips) clip_sample(s, (const int16_t *)map.data, count);
        if (s->visual) visual_sample(s, (const int16_t *)map.data, count);
        while (offset < count && s->ctx) {
            int n = MIN(count - offset, FP_RATE * FP_SECONDS - s->samples);
            chromaprint_feed(s->ctx, ((const int16_t *)map.data) + offset, n);
            offset += n; s->samples += n;
            if (s->samples == FP_RATE * FP_SECONDS) {
                uint32_t *fp = NULL; int size = 0;
                if (chromaprint_finish(s->ctx) && chromaprint_get_raw_fingerprint(s->ctx, &fp, &size) && size > 0) {
                    gchar *encoded = g_base64_encode((const guchar *)fp, (gsize)size * sizeof(uint32_t));
                    if (encoded) {
                        gint64 step = (gint64)chromaprint_get_item_duration(s->ctx) * 1000000 / chromaprint_get_sample_rate(s->ctx);
                        printf("POPCORNAIRPLAY_FINGERPRINT %s %" G_GINT64_FORMAT "\n", encoded, step);
                        fflush(stdout); g_free(encoded);
                    }
                    chromaprint_dealloc(fp);
                }
                reset_state(s);
            }
        }
        gst_buffer_unmap(buffer, &map);
    }
    gst_sample_unref(sample);
    return GST_FLOW_OK;
}
static void fingerprint_free(gpointer data) {
    FingerprintState *s = data;
    if (s->ctx) chromaprint_free(s->ctx);
    g_free(s);
}
void popcornairplay_fingerprint_attach(GstElement *pipeline) {
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline), "popcornairplay_fingerprint");
    if (!sink) return;
    FingerprintState *state = g_new0(FingerprintState, 1);
    state->signal_state = -1;
    state->fingerprint = g_getenv("POPCORNAIRPLAY_FINGERPRINT") != NULL;
    state->visual = g_getenv("POPCORNAIRPLAY_VISUALIZER") != NULL;
    state->clips = g_getenv("POPCORNAIRPLAY_CLIPS") != NULL;
    if (state->visual) {
        for (int n = 0; n < VIS_SAMPLES; n++) state->window[n] = 0.5f - 0.5f * cosf(6.2831853f * n / (VIS_SAMPLES - 1));
        for (int b = 0; b < BANDS; b++) {
            float hz = 65.0f * powf(4800.0f / 65.0f, b / (float)(BANDS - 1));
            state->coeff[b] = 2.0f * cosf(6.2831853f * hz / FP_RATE);
        }
    }
    reset_state(state);
    GstAppSinkCallbacks callbacks = {0}; callbacks.new_sample = fingerprint_sample;
    gst_app_sink_set_callbacks(GST_APP_SINK(sink), &callbacks, state, fingerprint_free);
    gst_object_unref(sink);
}
#endif
