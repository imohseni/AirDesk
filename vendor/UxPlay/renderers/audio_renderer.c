/**
 * RPiPlay - An open-source AirPlay mirroring server for Raspberry Pi
 * Copyright (C) 2019 Florian Draschbacher
 * Modified for:
 * UxPlay - An open-source AirPlay mirroring server
 * Copyright (C) 2021-23 F. Duncanh
 *
 * This program is free software; you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation; either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program; if not, write to the Free Software Foundation,
 * Inc., 51 Franklin Street, Fifth Floor, Boston, MA 02110-1301  USA
 */

#include <math.h>
#include <gst/gst.h>
#include <gst/app/gstappsrc.h>
#ifdef _WIN32
#include "popcornairplay_fingerprint.h"
#endif
#include "audio_renderer.h"
#define SECOND_IN_NSECS 1000000000ULL

#define NFORMATS 2     /* set to 4 to enable AAC_LD and PCM:  allowed, but  never seen in real-world use */

static GstClockTime gst_audio_pipeline_base_time = GST_CLOCK_TIME_NONE;
static logger_t *logger = NULL;
const char * format[NFORMATS];

static const gchar *avdec_aac = "avdec_aac";
static const gchar *avdec_alac = "avdec_alac";
static gboolean aac = FALSE;
static gboolean alac = FALSE;
static gboolean render_audio = FALSE;
static gboolean async = FALSE;
static gboolean vsync = FALSE;
static gboolean sync = FALSE;
static gboolean audio_rtp = FALSE;
static gdouble volume_level = 1.0;

typedef struct audio_renderer_s {
    GstElement *appsrc; 
    GstElement *pipeline;
    GstElement *output;
    GstElement *volume;
    GstBus *bus;
    unsigned char ct;
    gint decoded_seen;
    guint recovery_source;
    gint recovery_attempts;
    gboolean recovery_pending;
} audio_renderer_t ;
static audio_renderer_t *renderer_type[NFORMATS];
static audio_renderer_t *renderer = NULL;

static gboolean popcornairplay_retry_audio_pipeline(gpointer data);

static void popcornairplay_schedule_audio_retry(audio_renderer_t *r) {
    static const guint delays[] = { 1, 2, 4, 8, 16 };
    if (!r || r->recovery_source || !r->recovery_pending) return;
    gint attempt = g_atomic_int_get(&r->recovery_attempts);
    if (attempt >= (gint) G_N_ELEMENTS(delays)) {
        logger_log(logger, LOGGER_WARNING,
                   "PopCornAirplay audio: automatic restart limit reached; receiver remains available and will retry on the next audio setup");
        return;
    }
    g_atomic_int_set(&r->recovery_attempts, attempt + 1);
    guint delay = delays[attempt];
    logger_log(logger, LOGGER_WARNING, "PopCornAirplay audio: retrying the output pipeline in %u second(s), attempt %d of %u",
               delay, attempt + 1, (guint) G_N_ELEMENTS(delays));
    r->recovery_source = g_timeout_add_seconds(delay, popcornairplay_retry_audio_pipeline, r);
}

static gboolean popcornairplay_retry_audio_pipeline(gpointer data) {
    audio_renderer_t *r = (audio_renderer_t *) data;
    if (!r) return G_SOURCE_REMOVE;
    r->recovery_source = 0;
    if (renderer != r || !r->recovery_pending || !r->pipeline || !r->bus) return G_SOURCE_REMOVE;

    gst_bus_set_flushing(r->bus, FALSE);
    GstStateChangeReturn result = gst_element_set_state(r->pipeline, GST_STATE_PLAYING);
    if (result == GST_STATE_CHANGE_FAILURE) {
        logger_log(logger, LOGGER_WARNING, "PopCornAirplay audio: output pipeline could not restart yet");
        gst_bus_set_flushing(r->bus, TRUE);
        gst_element_set_state(r->pipeline, GST_STATE_NULL);
        popcornairplay_schedule_audio_retry(r);
        return G_SOURCE_REMOVE;
    }
    r->recovery_pending = FALSE;
    gst_audio_pipeline_base_time = gst_element_get_base_time(r->appsrc);
    logger_log(logger, LOGGER_INFO, "PopCornAirplay audio: output pipeline restart requested");
    return G_SOURCE_REMOVE;
}

#ifdef _WIN32
static GstPadProbeReturn popcornairplay_decoded_audio_probe(GstPad *pad, GstPadProbeInfo *info, gpointer data) {
    audio_renderer_t *r = (audio_renderer_t *) data;
    if ((GST_PAD_PROBE_INFO_TYPE(info) & GST_PAD_PROBE_TYPE_BUFFER) &&
        g_atomic_int_compare_and_exchange(&r->decoded_seen, 0, 1)) {
        g_atomic_int_set(&r->recovery_attempts, 0);
        logger_log(logger, LOGGER_INFO, "PopCornAirplay audio: first decoded PCM buffer reached the output pipeline");
    }
    return GST_PAD_PROBE_OK;
}
#endif

/* GStreamer Caps strings for Airplay-defined audio compression types (ct) */

/* ct = 1; linear PCM (uncompressed): 44100/16/2, S16LE */
static const char lpcm_caps[]="audio/x-raw,rate=(int)44100,channels=(int)2,format=S16LE,layout=interleaved";

/* ct = 2; codec_data is ALAC magic cookie:  44100/16/2 spf = 352 */    
static const char alac_caps[] = "audio/x-alac,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,codec_data=(buffer)"
                           "00000024""616c6163""00000000""00000160""0010280a""0e0200ff""00000000""00000000""0000ac44";

/* ct = 4; codec_data from MPEG v4 ISO 14996-3 Section 1.6.2.1:  AAC-LC 44100/2 spf = 1024 */
static const char aac_lc_caps[] ="audio/mpeg,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,codec_data=(buffer)1210";

/* ct = 8; codec_data from MPEG v4 ISO 14996-3 Section 1.6.2.1: AAC_ELD 44100/2  spf = 480 */
static const char aac_eld_caps[] ="audio/mpeg,mpegversion=(int)4,channels=(int)2,rate=(int)44100,stream-format=raw,codec_data=(buffer)f8e85000";

static gboolean check_plugins (void)
{
    GstRegistry *registry = NULL;
    const gchar *needed[] = { "app", "libav", "playback", "autodetect", "videoparsersbad",  NULL};
    const gchar *gst[] = {"plugins-base", "libav", "plugins-base", "plugins-good", "plugins-bad", NULL};
    registry = gst_registry_get ();
    gboolean ret = TRUE;
    for (int i = 0; i < g_strv_length ((gchar **) needed); i++) {
        GstPlugin *plugin = NULL;
        plugin = gst_registry_find_plugin (registry, needed[i]);
        if (!plugin) {
            g_print ("Required gstreamer plugin '%s' not found\n"
                     "Missing plugin is contained in  '[GStreamer 1.x]-%s'\n",needed[i], gst[i]);
            ret = FALSE;
            continue;
        }
        gst_object_unref (plugin);
        plugin = NULL;
    }
    if (ret == FALSE) {
        g_print ("\nif the plugin is installed, but not found, your gstreamer registry may have been corrupted.\n"
                 "to rebuild it when gstreamer next starts, clear your gstreamer cache with:\n"
                 "\"rm -rf ~/.cache/gstreamer-1.0\"\n\n");
    }
    return ret;
}

static gboolean check_plugin_feature (const gchar *needed_feature)
{
    GstPluginFeature *plugin_feature = NULL;
    GstRegistry *registry = gst_registry_get ();
    gboolean ret = TRUE;

    plugin_feature = gst_registry_find_feature (registry, needed_feature, GST_TYPE_ELEMENT_FACTORY);
    if (!plugin_feature) {
        g_print ("Required gstreamer libav plugin feature '%s' not found:\n\n"
	         "This may be missing because the FFmpeg package used by GStreamer-1.x-libav is incomplete.\n"
	         "(Some distributions provide an incomplete FFmpeg due to License or Patent issues:\n"
	         "in such cases a complete version for that distribution is usually made available elsewhere)\n",
	         needed_feature);
        ret = FALSE;
    } else {
        gst_object_unref (plugin_feature);
        plugin_feature = NULL;
    }
    if (ret == FALSE) {
        g_print ("\nif the plugin feature is installed, but not found, your gstreamer registry may have been corrupted.\n"
                 "to rebuild it when gstreamer next starts, clear your gstreamer cache with:\n"
                 "\"rm -rf ~/.cache/gstreamer-1.0\"\n\n");
    }
    return ret;
}

bool gstreamer_init(){
    gst_init(NULL,NULL);    
    return (bool) check_plugins ();
}

void audio_renderer_init(logger_t *render_logger, const char* audiosink, const bool* audio_sync, const bool* video_sync, const char *artp_pipeline) {
    GError *error = NULL;
    GstCaps *caps = NULL;
    GstClock *clock = gst_system_clock_obtain();
    g_object_set(clock, "clock-type", GST_CLOCK_TYPE_REALTIME, NULL);

    audio_rtp = (bool) strlen(artp_pipeline);
    if (audio_rtp) {
        g_print("*** Audio RTP mode enabled: sending to %s\n", artp_pipeline);
    }

    logger = render_logger;
    
    aac = check_plugin_feature (avdec_aac);
    alac = check_plugin_feature (avdec_alac);

    for (int i = 0; i < NFORMATS ; i++) {
        renderer_type[i] = (audio_renderer_t *)  calloc(1,sizeof(audio_renderer_t));
        g_assert(renderer_type[i]);
        GString *launch = g_string_new("appsrc name=audio_source ! ");
        g_string_append(launch, "queue ! ");
        switch (i) {
        case 0:    /* AAC-ELD */
        case 2:    /* AAC-LC */
            if (aac) g_string_append(launch, "avdec_aac name=popcornairplay_decoder ! ");
            break;
        case 1:    /* ALAC */
            if (alac) g_string_append(launch, "avdec_alac name=popcornairplay_decoder ! ");
            break;
        case 3:   /*PCM*/
            break;
        default:
            break;
        }
#ifdef _WIN32
        gboolean analysis = g_getenv("POPCORNAIRPLAY_FINGERPRINT") != NULL || g_getenv("POPCORNAIRPLAY_VISUALIZER") != NULL;
        if (analysis) g_string_append(launch, "tee name=popcornairplay_tee ! queue ! ");
#endif
        g_string_append (launch, "audioconvert ! ");
        g_string_append (launch, "audioresample quality=10 ! ");    /* maximum resampling quality for 44.1kHz -> 48kHz audio */
        g_string_append (launch, "volume name=volume ! ");

        if (!audio_rtp) {
            /* Normal path: local audio output */
            g_string_append (launch, "level ! ");
            g_string_append_printf(launch, "%s name=popcornairplay_audio_output", audiosink);
            switch(i) {
            case 1:  /*ALAC*/
                if (*audio_sync) {
                    g_string_append (launch, " sync=true");
                    async = TRUE;
                } else {
                    g_string_append (launch, " sync=false");
                    async = FALSE;
                }
                break;
            default:
                if (*video_sync) {
                    g_string_append (launch, " sync=true");
                    vsync = TRUE;
                } else {
                    g_string_append (launch, " sync=false");
                    vsync = FALSE;
                }
                break;
            }
        } else {
            /* RTP path: send decoded PCM over RTP */
            /* rtpL16pay requires S16BE (big-endian) format */
            g_string_append (launch, "audioconvert ! audio/x-raw,format=S16BE,rate=44100,channels=2 ! ");
            g_string_append (launch, "rtpL16pay ");
            g_string_append (launch, artp_pipeline);
        }
#ifdef _WIN32
        if (analysis) g_string_append(launch, " popcornairplay_tee. ! queue leaky=downstream max-size-buffers=16 ! "
            "audioconvert ! audioresample ! audio/x-raw,format=S16LE,rate=11025,channels=1,layout=interleaved ! "
            "appsink name=popcornairplay_fingerprint sync=false max-buffers=8 drop=true");
#endif
        renderer_type[i]->pipeline  = gst_parse_launch(launch->str, &error);
	if (error) {
          g_error ("gst_parse_launch error (audio %d):\n %s\n", i+1, error->message);
          g_clear_error (&error);
        }

        g_assert (renderer_type[i]->pipeline);
#ifdef _WIN32
        if (g_getenv("POPCORNAIRPLAY_AUDIO_DIAGNOSTICS")) {
            GstElement *decoder = gst_bin_get_by_name(GST_BIN(renderer_type[i]->pipeline), "popcornairplay_decoder");
            if (decoder) {
                GstPad *pad = gst_element_get_static_pad(decoder, "src");
                if (pad) {
                    gst_pad_add_probe(pad, GST_PAD_PROBE_TYPE_BUFFER, popcornairplay_decoded_audio_probe, renderer_type[i], NULL);
                    gst_object_unref(pad);
                }
                gst_object_unref(decoder);
            }
        }
        if (analysis) popcornairplay_fingerprint_attach(renderer_type[i]->pipeline);
#endif
        gst_pipeline_use_clock(GST_PIPELINE_CAST(renderer_type[i]->pipeline), clock);
        renderer_type[i]->bus = gst_element_get_bus(renderer_type[i]->pipeline);
        renderer_type[i]->appsrc = gst_bin_get_by_name (GST_BIN (renderer_type[i]->pipeline), "audio_source");
        renderer_type[i]->volume = gst_bin_get_by_name (GST_BIN (renderer_type[i]->pipeline), "volume");
        renderer_type[i]->output = gst_bin_get_by_name (GST_BIN (renderer_type[i]->pipeline), "popcornairplay_audio_output");
        if (renderer_type[i]->volume) {
            g_object_set(renderer_type[i]->volume, "volume", volume_level, NULL);
        }
        switch (i) {
        case 0:
            caps =  gst_caps_from_string(aac_eld_caps);
            renderer_type[i]->ct = 8;
            format[i] = "AAC-ELD 44100/2";
            break;
        case 1:
            caps =  gst_caps_from_string(alac_caps);
            renderer_type[i]->ct = 2;
            format[i] = "ALAC 44100/16/2";
            break;
        case 2:
            caps =  gst_caps_from_string(aac_lc_caps);
            renderer_type[i]->ct = 4;
            format[i] = "AAC-LC 44100/2";
            break;
        case 3:
            caps =  gst_caps_from_string(lpcm_caps);
            renderer_type[i]->ct = 1;
            format[i] = "PCM 44100/16/2 S16LE";
            break;
        default:
            break;
        }
        logger_log(logger, LOGGER_DEBUG, "Audio format %d: %s",i+1,format[i]);
        logger_log(logger, LOGGER_DEBUG, "GStreamer audio pipeline %d: \"%s\"", i+1, launch->str);
        g_string_free(launch, TRUE);
        g_object_set(renderer_type[i]->appsrc, "caps", caps, "stream-type", 0, "is-live", TRUE, "format", GST_FORMAT_TIME, NULL);
        gst_caps_unref(caps);
    }
    g_object_unref(clock);
}

void audio_renderer_stop() {
    if (renderer) {
        if (renderer->recovery_source) { g_source_remove(renderer->recovery_source); renderer->recovery_source = 0; }
        gst_app_src_end_of_stream(GST_APP_SRC(renderer->appsrc));
        gst_element_set_state (renderer->pipeline, GST_STATE_NULL);
        gst_bus_set_flushing(renderer->bus, FALSE);
        renderer->recovery_pending = FALSE;
        g_atomic_int_set(&renderer->recovery_attempts, 0);
        renderer = NULL;
    }
}

static void get_renderer_type(unsigned char *ct, int *id) {
    render_audio = FALSE;
    *id = -1;
    for (int i = 0; i < NFORMATS; i++) {
        if (renderer_type[i]->ct == *ct) {
	    *id = i;
            break;
        }
    }
    switch (*id) {
    case 2:
    case 0:
        if (aac) {
            render_audio = TRUE;
        } else {
            logger_log(logger, LOGGER_INFO, "*** GStreamer libav plugin feature avdec_aac is missing, cannot decode AAC audio");
        }
        sync = vsync;
        break;
    case 1:
        if (alac) {
            render_audio = TRUE;
        } else {
            logger_log(logger, LOGGER_INFO, "*** GStreamer libav plugin feature avdec_alac is missing, cannot decode ALAC audio");
        }
        sync = async;
        break;
    case 3:
        render_audio = TRUE;
	sync = FALSE;
        break;
    default:
        break;
    }
}

void  audio_renderer_start(unsigned char *ct) {
    int id = -1;
    get_renderer_type(ct, &id);
    if (id >= 0 && renderer_type[id]) g_atomic_int_set(&renderer_type[id]->decoded_seen, 0);
    if (id >= 0 && renderer) {
        if(*ct != renderer->ct) {
            if (renderer->recovery_source) { g_source_remove(renderer->recovery_source); renderer->recovery_source = 0; }
            gst_app_src_end_of_stream(GST_APP_SRC(renderer->appsrc));
            gst_element_set_state (renderer->pipeline, GST_STATE_NULL);
            logger_log(logger, LOGGER_INFO, "changed audio connection, format %s", format[id]);
            renderer = renderer_type[id];
            renderer->recovery_pending = FALSE;
            g_atomic_int_set(&renderer->recovery_attempts, 0);
            gst_bus_set_flushing(renderer->bus, FALSE);
            gst_element_set_state (renderer->pipeline, GST_STATE_PLAYING);
            gst_audio_pipeline_base_time = gst_element_get_base_time(renderer->appsrc);
        } else if (renderer->recovery_pending) {
            if (renderer->recovery_source) { g_source_remove(renderer->recovery_source); renderer->recovery_source = 0; }
            g_atomic_int_set(&renderer->recovery_attempts, 0);
            popcornairplay_retry_audio_pipeline(renderer);
        }
    } else if (id >= 0) {
        logger_log(logger, LOGGER_INFO, "start audio connection, format %s", format[id]);
        renderer = renderer_type[id];
        renderer->recovery_pending = FALSE;
        g_atomic_int_set(&renderer->recovery_attempts, 0);
        gst_bus_set_flushing(renderer->bus, FALSE);
        gst_element_set_state (renderer->pipeline, GST_STATE_PLAYING);
        gst_audio_pipeline_base_time = gst_element_get_base_time(renderer->appsrc);
    } else {
        logger_log(logger, LOGGER_ERR, "unknown audio compression type ct = %d", *ct);
    }
}

void audio_renderer_render_buffer(unsigned char* data, int *data_len, unsigned short *seqnum, uint64_t *ntp_time) {
    GstBuffer *buffer = NULL;

    if (!render_audio) return;    /* do nothing unless render_audio == TRUE */

    GstClockTime pts = (GstClockTime) *ntp_time ;    /* now in nsecs */
    //GstClockTimeDiff latency = GST_CLOCK_DIFF(gst_element_get_current_clock_time (renderer->appsrc), pts);
    if (sync) {
        if (pts >= gst_audio_pipeline_base_time) {
            pts -= gst_audio_pipeline_base_time;
        } else {
            logger_log(logger, LOGGER_ERR, "*** invalid ntp_time < gst_audio_pipeline_base_time\n%8.6f ntp_time\n%8.6f base_time",
                       ((double) *ntp_time) / SECOND_IN_NSECS, ((double) gst_audio_pipeline_base_time) / SECOND_IN_NSECS);
            return;
        }
    }
    if (data_len == 0 || renderer == NULL) return;

    /* all audio received seems to be either ct = 8 (AAC_ELD 44100/2 spf 460 ) AirPlay Mirror protocol *
     * or ct = 2 (ALAC 44100/16/2 spf 352) AirPlay protocol.                                           *
     * first byte data[0] of ALAC frame is 0x20,                                                       *
     * first byte of AAC_ELD is 0x8c, 0x8d or 0x8e: 0x100011(00,01,10) in modern devices               *
     *                   but is 0x80, 0x81 or 0x82: 0x100000(00,01,10) in ios9, ios10 devices          *
     * first byte of AAC_LC should be 0xff (ADTS) (but has never been  seen).                          */
    
    buffer = gst_buffer_new_allocate(NULL, *data_len, NULL);
    g_assert(buffer != NULL);
    //g_print("audio latency %8.6f\n", (double) latency / SECOND_IN_NSECS);
    if (sync) {
        GST_BUFFER_PTS(buffer) = pts;
    }
    gst_buffer_fill(buffer, 0, data, *data_len);
    bool valid = false;
    switch (renderer->ct){
    case 8: /*AAC-ELD (44100/2), raw ISO/IEC 14496-3 access units*/
        /* Top 3 bits (id_syn_ele):
         *   4 (100xxxxx -> 0x80..0x9F): ID_DSE (Apple AudioToolbox 0x80..0x82, 0x8c..0x8e;
         *                                       also libfdk-aac active frames 0x81..0x82)
         *   1 (001xxxxx -> 0x20..0x3F): ID_CPE (standard stereo element)
         *   0 (000xxxxx -> 0x00..0x1F): ID_SCE (mono / ELDv2 / libfdk-aac silence 0x14)
         */
        {
            unsigned char syn_ele = data[0] >> 5;
            valid = (syn_ele == 4 || syn_ele == 1 || syn_ele == 0);
        }
        break;
    case 2: /*ALAC (44100/16/2*/
        valid = (data[0] == 0x20);
        break;
    case 4:  /*AAC_LC (ADTS)*/
        valid = (data[0] == 0xff );
 	break;
    default:
        valid = true;
        break;
    }
    if (valid) {
        gst_app_src_push_buffer(GST_APP_SRC(renderer->appsrc), buffer);
    } else {
        logger_log(logger, LOGGER_ERR, "*** ERROR invalid  audio frame (compression_type %d) skipped ", renderer->ct);
        logger_log(logger, LOGGER_ERR, "***       first byte of invalid frame was  0x%2.2x ", (unsigned int) data[0]);
    }
}

/* Compare an incoming packet's PTS with the position reported by the output sink.
 * This includes changing queue and device latency, which packet arrival time cannot see. */
bool audio_renderer_get_render_offset(uint64_t ntp_time, int64_t *offset_ns) {
    if (!renderer || !renderer->output || !sync || !offset_ns ||
        gst_audio_pipeline_base_time == GST_CLOCK_TIME_NONE || ntp_time < gst_audio_pipeline_base_time)
        return false;

    gint64 rendered_position = -1;
    if (!gst_element_query_position(renderer->output, GST_FORMAT_TIME, &rendered_position) || rendered_position < 0)
        return false;

    uint64_t packet_position = ntp_time - gst_audio_pipeline_base_time;
    if (packet_position > G_MAXINT64) return false;
    *offset_ns = rendered_position - (int64_t) packet_position;
    return true;
}

void audio_renderer_set_volume(double volume) {
    if (!renderer) {
       return;
    }
    volume = (volume > 10.0) ? 10.0 : volume;
    volume = (volume < 0.0) ? 0.0 : volume;
    volume_level = (gdouble) volume;
    for (int i = 0; i < NFORMATS; i++) {
        if (renderer_type[i] && renderer_type[i]->volume) {
            g_object_set(renderer_type[i]->volume, "volume", volume_level, NULL);
        }
    }
}

void audio_renderer_flush() {
}

void audio_renderer_destroy() {
    for (int i = 0; i < NFORMATS ; i++ ) {
        renderer = renderer_type[i];
        audio_renderer_stop();
        gst_object_unref (renderer_type[i]->bus);
        renderer_type[i]->bus = NULL;
        gst_object_unref (renderer_type[i]->volume);
        renderer_type[i]->volume = NULL;
        if (renderer_type[i]->output) gst_object_unref (renderer_type[i]->output);
        renderer_type[i]->output = NULL;
        gst_object_unref (renderer_type[i]->appsrc);
        renderer_type[i]->appsrc = NULL;
        gst_object_unref (renderer_type[i]->pipeline);
        renderer_type[i]->pipeline = NULL;
        free(renderer_type[i]);
    }
}

static gboolean gstreamer_audio_pipeline_bus_callback(GstBus *bus, GstMessage *message, void *loop) {
    (void) loop;
    switch (GST_MESSAGE_TYPE(message)) {
    case GST_MESSAGE_ERROR: {
        GError *err = NULL;
        gchar *debug = NULL;
        gst_message_parse_error (message, &err, &debug);
        logger_log(logger, LOGGER_WARNING, "GStreamer error (audio): %s %s",
                   GST_MESSAGE_SRC_NAME(message), err ? err->message : "unknown error");
        g_free(debug);
        audio_renderer_t *failed = NULL;
        for (int i = 0; i < NFORMATS; i++) {
            if (renderer_type[i] && renderer_type[i]->bus == bus) {
                failed = renderer_type[i];
                break;
            }
        }
        if (err) g_error_free(err);
        if (!failed) return TRUE;
        if (failed->appsrc) gst_app_src_end_of_stream(GST_APP_SRC(failed->appsrc));
        gst_bus_set_flushing(bus, TRUE);
        gst_element_set_state(failed->pipeline, GST_STATE_NULL);
        failed->recovery_pending = TRUE;
        if (failed == renderer) popcornairplay_schedule_audio_retry(failed);
        logger_log(logger, LOGGER_WARNING, "PopCornAirplay audio: receiver stays available while the audio output recovers");
	break;
    }
    case GST_MESSAGE_EOS:
        logger_log(logger, LOGGER_INFO, "GStreamer: End-Of-Stream (audio)");
        break;
    case GST_MESSAGE_ELEMENT:
      // many "level" messages may be sent
        break;
    default:
        /* unhandled message */
        logger_log(logger, LOGGER_DEBUG,"GStreamer unhandled audio bus message: src = %s type = %s",
                   GST_MESSAGE_SRC_NAME(message), GST_MESSAGE_TYPE_NAME(message));
        break;
    }
    return TRUE;
}

unsigned int audio_renderer_listen(void *loop, int id) {
    g_assert(id >= 0 && id < NFORMATS);
    return (unsigned int) gst_bus_add_watch(renderer_type[id]->bus,(GstBusFunc)
                                            gstreamer_audio_pipeline_bus_callback, (gpointer) loop); 
}
