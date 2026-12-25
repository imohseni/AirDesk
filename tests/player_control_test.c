/* Exercise the actual PopCornAirplay HLS controls against a local GStreamer pipeline. */
#include <assert.h>
#include "../vendor/UxPlay/renderers/video_renderer.c"

int main(int argc, char **argv) {
    gst_init(&argc, &argv);
    GError *error = NULL;
    GstElement *pipeline = gst_parse_launch("videotestsrc ! video/x-raw,framerate=30/1 ! fakesink sync=true", &error);
    assert(pipeline && !error);
    video_renderer_t test = {0};
    test.pipeline = pipeline;
    renderer = &test;
    hls_video = true;
    hls_buffer_full = TRUE;
    gst_element_set_state(pipeline, GST_STATE_PLAYING);
    GstState state;
    gst_element_get_state(pipeline, &state, NULL, GST_SECOND);
    assert(popcornairplay_hls_state() == 1);
    popcornairplay_hls_control("toggle");
    gst_element_get_state(pipeline, &state, NULL, GST_SECOND);
    assert(state == GST_STATE_PAUSED && popcornairplay_hls_state() == 2);
    gint64 before = 0, after = 0;
    assert(gst_element_query_position(pipeline, GST_FORMAT_TIME, &before));
    popcornairplay_hls_control("forward");
    gst_element_get_state(pipeline, &state, NULL, GST_SECOND);
    assert(gst_element_query_position(pipeline, GST_FORMAT_TIME, &after));
    assert(after > before + 5 * GST_SECOND);
    popcornairplay_hls_control("toggle");
    gst_element_get_state(pipeline, &state, NULL, GST_SECOND);
    assert(state == GST_STATE_PLAYING && popcornairplay_hls_state() == 1);
    hls_video = false;
    assert(popcornairplay_hls_state() == 0);
    popcornairplay_hls_control("toggle");
    gst_element_get_state(pipeline, &state, NULL, GST_SECOND);
    assert(state == GST_STATE_PLAYING);
    gst_element_set_state(pipeline, GST_STATE_NULL);
    gst_object_unref(pipeline);
    renderer = NULL;
    g_print("Direct playback pause, resume, seek and mirror guard passed.\n");
    return 0;
}
