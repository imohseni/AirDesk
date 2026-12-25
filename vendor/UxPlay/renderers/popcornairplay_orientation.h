#pragma once
#include <gst/gst.h>
#ifdef _WIN32
/* PopCornAirplay follows the decoded frame orientation on the D3D11 window. */
typedef struct {
    GstElement *sink;
    int landscape;
    int width, height;
    void (*on_orientation)(int, int, int);
} popcornairplay_orientation_t;

typedef struct {
    GstElement *sink;
    gboolean fullscreen;
} popcornairplay_fullscreen_request_t;

static gboolean popcornairplay_apply_fullscreen(gpointer data) {
    popcornairplay_fullscreen_request_t *request = (popcornairplay_fullscreen_request_t *) data;
    g_object_set(request->sink, "fullscreen", request->fullscreen, NULL);
    gst_object_unref(request->sink);
    g_free(request);
    return G_SOURCE_REMOVE;
}

static GstPadProbeReturn popcornairplay_orientation_probe(GstPad *pad, GstPadProbeInfo *info, gpointer data) {
    popcornairplay_orientation_t *state = (popcornairplay_orientation_t *) data;
    GstEvent *event = GST_PAD_PROBE_INFO_EVENT(info);
    if (!event || GST_EVENT_TYPE(event) != GST_EVENT_CAPS) return GST_PAD_PROBE_OK;
    GstCaps *caps = NULL;
    gst_event_parse_caps(event, &caps);
    if (!caps || gst_caps_is_empty(caps) || gst_caps_is_any(caps)) return GST_PAD_PROBE_OK;
    const GstStructure *structure = gst_caps_get_structure(caps, 0);
    int width = 0, height = 0;
    if (!gst_structure_get_int(structure, "width", &width) ||
        !gst_structure_get_int(structure, "height", &height) || width <= 0 || height <= 0)
        return GST_PAD_PROBE_OK;
    /* Ignore square frames, which carry no orientation information. */
    if (width == height) return GST_PAD_PROBE_OK;
    int landscape = width > height;
    if (state->width != width || state->height != height) {
        int changed = state->landscape != landscape;
        state->landscape = landscape;
        state->width = width;
        state->height = height;
        if (state->on_orientation) {
            state->on_orientation(landscape, width, height);
            return GST_PAD_PROBE_OK;
        }
        if (!changed) return GST_PAD_PROBE_OK;
        popcornairplay_fullscreen_request_t *request = g_new0(popcornairplay_fullscreen_request_t, 1);
        request->sink = GST_ELEMENT(gst_object_ref(state->sink));
        request->fullscreen = landscape;
        g_idle_add(popcornairplay_apply_fullscreen, request);
    }
    return GST_PAD_PROBE_OK;
}

static void popcornairplay_orientation_free(gpointer data) {
    popcornairplay_orientation_t *state = (popcornairplay_orientation_t *) data;
    gst_object_unref(state->sink);
    g_free(state);
}

static void popcornairplay_enable_orientation_callback(GstElement *pipeline, const char *codec,
                                                void (*callback)(int, int, int)) {
    if (!callback && !g_getenv("POPCORNAIRPLAY_AUTO_FULLSCREEN")) return;
    gchar *sink_name = g_strdup_printf("d3d11videosink_%s", codec);
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline), sink_name);
    g_free(sink_name);
    GstElement *scale = gst_bin_get_by_name(GST_BIN(pipeline), "popcornairplay_scale");
    if (!sink || !scale || (!callback &&
        (!g_object_class_find_property(G_OBJECT_GET_CLASS(sink), "fullscreen-toggle-mode") ||
         !g_object_class_find_property(G_OBJECT_GET_CLASS(sink), "fullscreen")))) {
        if (sink) gst_object_unref(sink);
        if (scale) gst_object_unref(scale);
        return;
    }
    /* GST_D3D11_WINDOW_FULLSCREEN_TOGGLE_MODE_PROPERTY */
    if (!callback) g_object_set(sink, "fullscreen-toggle-mode", 4, NULL);
    GstPad *pad = gst_element_get_static_pad(scale, "sink");
    if (pad) {
        popcornairplay_orientation_t *state = g_new0(popcornairplay_orientation_t, 1);
        state->sink = GST_ELEMENT(gst_object_ref(sink));
        state->landscape = -1;
        state->on_orientation = callback;
        gst_pad_add_probe(pad, GST_PAD_PROBE_TYPE_EVENT_DOWNSTREAM, popcornairplay_orientation_probe,
                          state, popcornairplay_orientation_free);
        gst_object_unref(pad);
    }
    gst_object_unref(scale);
    gst_object_unref(sink);
}
static void popcornairplay_enable_orientation(GstElement *pipeline, const char *codec) {
    popcornairplay_enable_orientation_callback(pipeline, codec, NULL);
}
#endif

