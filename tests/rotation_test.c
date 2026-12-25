#include <assert.h>
#include "../vendor/UxPlay/renderers/popcornairplay_orientation.h"

static void send_size(popcornairplay_orientation_t *state, int width, int height) {
    GstCaps *caps = gst_caps_new_simple("video/x-raw", "width", G_TYPE_INT, width,
                                       "height", G_TYPE_INT, height, NULL);
    GstEvent *event = gst_event_new_caps(caps);
    GstPadProbeInfo info = {0};
    GST_PAD_PROBE_INFO_DATA(&info) = event;
    popcornairplay_orientation_probe(NULL, &info, state);
    while (g_main_context_iteration(NULL, FALSE)) {}
    gst_event_unref(event);
    gst_caps_unref(caps);
}

static void send_pad_size(GstPad *pad, int width, int height) {
    GstCaps *caps = gst_caps_new_simple("video/x-raw", "width", G_TYPE_INT, width,
                                       "height", G_TYPE_INT, height, NULL);
    gst_pad_send_event(pad, gst_event_new_caps(caps));
    gst_caps_unref(caps);
    while (g_main_context_iteration(NULL, FALSE)) {}
}

int main(int argc, char **argv) {
    gst_init(&argc, &argv);
    g_setenv("POPCORNAIRPLAY_AUTO_FULLSCREEN", "1", TRUE);
    GError *error = NULL;
    GstElement *pipeline = gst_parse_launch(
        "videotestsrc ! identity name=popcornairplay_scale ! d3d11videosink name=d3d11videosink_h264", &error);
    assert(pipeline && !error);
    popcornairplay_enable_orientation(pipeline, "h264");
    GstElement *sink = gst_bin_get_by_name(GST_BIN(pipeline), "d3d11videosink_h264");
    assert(sink);
    GstElement *scale = gst_bin_get_by_name(GST_BIN(pipeline), "popcornairplay_scale");
    GstPad *pad = gst_element_get_static_pad(scale, "sink");
    gst_pad_set_active(pad, TRUE);
    gboolean fullscreen = FALSE;
    send_pad_size(pad, 1920, 1080);
    g_object_get(sink, "fullscreen", &fullscreen, NULL);
    assert(fullscreen);
    send_pad_size(pad, 608, 1080);
    g_object_get(sink, "fullscreen", &fullscreen, NULL);
    assert(!fullscreen);
    gst_pad_set_active(pad, FALSE);
    gst_object_unref(pad);
    gst_object_unref(scale);
    popcornairplay_orientation_t state = {sink, -1};
    send_size(&state, 1920, 1080);
    g_object_get(sink, "fullscreen", &fullscreen, NULL);
    assert(fullscreen && state.landscape == 1);
    send_size(&state, 608, 1080);
    g_object_get(sink, "fullscreen", &fullscreen, NULL);
    assert(!fullscreen && state.landscape == 0);
    send_size(&state, 1000, 1000);
    assert(state.landscape == 0);
    gst_object_unref(sink);
    gst_object_unref(pipeline);
    g_print("Landscape, portrait and square orientation checks passed.\n");
    return 0;
}
