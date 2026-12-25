#include <windows.h>
#include <gst/gst.h>
#include <gst/app/gstappsink.h>
#include <chromaprint.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

static const char *field(const GstTagList *tags, const char *key) {
    gchar *value = NULL;
    if (tags) gst_tag_list_get_string(tags, key, &value);
    if (!value || !g_utf8_validate(value, -1, NULL)) { g_free(value); return "-"; }
    gchar *encoded = g_base64_encode((const guchar *)value, strlen(value));
    g_free(value);
    return encoded ? encoded : "-"; /* Released when this short-lived process exits. */
}

/* Decode only the selected local file. No network access is performed. */
int wmain(int argc, wchar_t **argv) {
    if (argc != 2) return 2;
    gchar *path = g_utf16_to_utf8((const gunichar2 *)argv[1], -1, NULL, NULL, NULL);
    if (!path) return 2;
    gchar *uri = g_filename_to_uri(path, NULL, NULL); g_free(path);
    if (!uri || !g_str_has_prefix(uri, "file:")) { g_free(uri); return 2; }
    gst_init(NULL, NULL);
    GError *error = NULL;
    GstElement *pipeline = gst_parse_launch("uridecodebin name=source ! audioconvert ! audioresample ! "
        "audio/x-raw,format=S16LE,rate=11025,channels=1,layout=interleaved ! appsink name=sink sync=false", &error);
    if (!pipeline || error) { if (error) g_error_free(error); if (pipeline) gst_object_unref(pipeline); g_free(uri); return 3; }
    GstElement *source = gst_bin_get_by_name(GST_BIN(pipeline), "source");
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline), "sink");
    GstBus *bus = gst_element_get_bus(pipeline);
    g_object_set(source, "uri", uri, NULL); g_free(uri); gst_object_unref(source);
    ChromaprintContext *ctx = chromaprint_new(CHROMAPRINT_ALGORITHM_DEFAULT);
    if (!ctx || !chromaprint_start(ctx, 11025, 1)) { if (ctx) chromaprint_free(ctx); gst_object_unref(sink); gst_object_unref(bus); gst_object_unref(pipeline); return 4; }
    GstTagList *tags = NULL;
    gint64 duration = 0; int samples = 0, failed = 0;
    gst_element_set_state(pipeline, GST_STATE_PLAYING);
    while (samples < 11025 * 600) {
        GstSample *sample = gst_app_sink_try_pull_sample(GST_APP_SINK(sink), 5 * GST_SECOND);
        GstMessage *message;
        while ((message = gst_bus_pop(bus))) {
            if (GST_MESSAGE_TYPE(message) == GST_MESSAGE_ERROR) failed = 1;
            if (GST_MESSAGE_TYPE(message) == GST_MESSAGE_TAG) {
                GstTagList *new_tags = NULL; gst_message_parse_tag(message, &new_tags);
                if (new_tags) { GstTagList *merged = tags ? gst_tag_list_merge(tags, new_tags, GST_TAG_MERGE_KEEP) : gst_tag_list_copy(new_tags);
                    if (tags) gst_tag_list_unref(tags); gst_tag_list_unref(new_tags); tags = merged; }
            }
            gst_message_unref(message);
        }
        if (failed) { if (sample) gst_sample_unref(sample); break; }
        if (!sample) { if (!gst_app_sink_is_eos(GST_APP_SINK(sink))) failed = 1; break; }
        GstBuffer *buffer = gst_sample_get_buffer(sample); GstMapInfo map;
        if (buffer && gst_buffer_map(buffer, &map, GST_MAP_READ)) {
            int n = (int)(map.size / sizeof(int16_t));
            n = MIN(n, 11025 * 600 - samples);
            if (!chromaprint_feed(ctx, (const int16_t *)map.data, n)) failed = 1;
            samples += n; gst_buffer_unmap(buffer, &map);
        }
        gst_sample_unref(sample);
        if (failed) break;
    }
    gst_element_query_duration(pipeline, GST_FORMAT_TIME, &duration);
    uint32_t *fp = NULL; int size = 0, ok = 0;
    if (!failed && samples >= 11025 * 6 && chromaprint_finish(ctx) &&
        chromaprint_get_raw_fingerprint(ctx, &fp, &size) && size > 0) {
        gchar *encoded = g_base64_encode((const guchar *)fp, (gsize)size * sizeof(uint32_t));
        if (encoded) {
            printf("POPCORNAIRPLAY_INDEX %s\n", encoded);
            printf("POPCORNAIRPLAY_INDEX_TAGS %s %s %s %s\n", field(tags, GST_TAG_TITLE), field(tags, GST_TAG_ARTIST),
                   field(tags, GST_TAG_ALBUM), field(tags, GST_TAG_GENRE));
            printf("POPCORNAIRPLAY_INDEX_DURATION %" G_GINT64_FORMAT "\n", duration > 0 ? duration / GST_MSECOND : (gint64)samples * 1000 / 11025);
            printf("POPCORNAIRPLAY_INDEX_STEP %" G_GINT64_FORMAT "\n", (gint64)chromaprint_get_item_duration(ctx) * 1000000 / chromaprint_get_sample_rate(ctx));
            g_free(encoded); ok = 1;
        }
        chromaprint_dealloc(fp);
    }
    if (tags) gst_tag_list_unref(tags);
    chromaprint_free(ctx); gst_element_set_state(pipeline, GST_STATE_NULL);
    gst_object_unref(sink); gst_object_unref(bus); gst_object_unref(pipeline);
    return ok ? 0 : 5;
}
