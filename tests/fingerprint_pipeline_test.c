#include <gst/gst.h>
#include "../vendor/UxPlay/renderers/popcornairplay_fingerprint.h"

/* Test the live branch without starting an AirPlay receiver. */
int main(int argc, char **argv) {
    if (argc != 2) return 2;
    gst_init(NULL, NULL);
    GError *error = NULL;
    GstElement *pipeline = gst_parse_launch("filesrc name=source ! wavparse ! tee name=t ! queue ! fakesink sync=true "
        "t. ! queue leaky=downstream max-size-buffers=16 ! audioconvert ! audioresample ! "
        "audio/x-raw,format=S16LE,rate=11025,channels=1,layout=interleaved ! "
        "appsink name=popcornairplay_fingerprint sync=false max-buffers=8 drop=true", &error);
    if (!pipeline || error) { if (error) g_printerr("%s\n", error->message); return 3; }
    GstElement *source = gst_bin_get_by_name(GST_BIN(pipeline), "source");
    g_object_set(source, "location", argv[1], NULL); gst_object_unref(source);
    popcornairplay_fingerprint_attach(pipeline);
    GstBus *bus = gst_element_get_bus(pipeline); gst_element_set_state(pipeline, GST_STATE_PLAYING);
    GstMessage *message = gst_bus_timed_pop_filtered(bus, 60 * GST_SECOND, GST_MESSAGE_ERROR | GST_MESSAGE_EOS);
    int ok = message && GST_MESSAGE_TYPE(message) == GST_MESSAGE_EOS;
    if (message) gst_message_unref(message);
    gst_element_set_state(pipeline, GST_STATE_NULL); gst_object_unref(bus); gst_object_unref(pipeline);
    return ok ? 0 : 4;
}
