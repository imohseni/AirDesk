/* Windows smoke test for the same host window and overlay used by PopCornAirplay. */
#include <gst/gst.h>
#include <gst/video/videooverlay.h>
#include <gst/app/gstappsrc.h>
#include "../vendor/UxPlay/renderers/popcornairplay_video_window.h"
#include "../vendor/UxPlay/renderers/popcornairplay_orientation.h"

static FILE *logfile;
static gboolean push_frame(gpointer data) {
    static guint64 frame = 0;
    const gsize size = 960 * 540 * 4;
    GstBuffer *buffer = gst_buffer_new_allocate(NULL, size, NULL);
    GstMapInfo map;
    gst_buffer_map(buffer, &map, GST_MAP_WRITE);
    for (gsize i = 0; i < size; i += 4) {
        map.data[i] = (guint8)(i / 4 + frame * 2);
        map.data[i + 1] = (guint8)(i / 3840 + frame);
        map.data[i + 2] = 100;
        map.data[i + 3] = 255;
    }
    gst_buffer_unmap(buffer, &map);
    GST_BUFFER_PTS(buffer) = frame * GST_SECOND / 30;
    GST_BUFFER_DURATION(buffer) = GST_SECOND / 30;
    ++frame;
    gst_app_src_push_buffer(GST_APP_SRC(data), buffer);
    return G_SOURCE_CONTINUE;
}
static GstBusSyncReply overlay_sync(GstBus *bus, GstMessage *message, gpointer data) {
    if (gst_is_video_overlay_prepare_window_handle_message(message)) {
        gst_video_overlay_set_window_handle(GST_VIDEO_OVERLAY(GST_MESSAGE_SRC(message)),
                                            (guintptr)popcornairplay_video_hwnd);
        gst_message_unref(message);
        return GST_BUS_DROP;
    }
    return GST_BUS_PASS;
}
static gboolean check_window(gpointer data) {
    GstElement *pipeline = GST_ELEMENT(data);
    GstState state = GST_STATE_NULL;
    gst_element_get_state(pipeline, &state, NULL, 0);
    fprintf(logfile, "visible=%d hung=%d pipeline=%d\n",
            IsWindowVisible(popcornairplay_video_hwnd), IsHungAppWindow(popcornairplay_video_hwnd), state);
    fflush(logfile);
    return G_SOURCE_CONTINUE;
}
int main(int argc, char **argv) {
    wchar_t path[MAX_PATH];
    GetModuleFileNameW(NULL, path, MAX_PATH);
    wchar_t *slash = wcsrchr(path, L'\\');
    if (!slash) return 1;
    gchar *module = g_utf16_to_utf8((const gunichar2 *)path, -1, NULL, NULL, NULL);
    gchar *bin = g_path_get_dirname(module);
    gchar *plugins = g_build_filename(bin, "..", "lib", "gstreamer-1.0", NULL);
    gchar *scanner = g_build_filename(bin, "gst-plugin-scanner.exe", NULL);
    gchar *registry = g_build_filename(g_get_tmp_dir(), "popcornairplay-host-test-registry.bin", NULL);
    g_setenv("GST_PLUGIN_SYSTEM_PATH_1_0", plugins, TRUE);
    g_setenv("GST_PLUGIN_PATH_1_0", "", TRUE);
    g_setenv("GST_PLUGIN_SCANNER_1_0", scanner, TRUE);
    g_setenv("GST_REGISTRY_1_0", registry, TRUE);
    g_free(module); g_free(bin); g_free(plugins); g_free(scanner); g_free(registry);
    wcscpy(slash + 1, L"popcornairplay-host-test.log");
    logfile = _wfopen(path, L"w");
    if (!logfile) return 1;
    fprintf(logfile, "started\n"); fflush(logfile);
    gst_init(&argc, &argv);
    fprintf(logfile, "gst initialized\n"); fflush(logfile);
    if (!popcornairplay_window_start()) return 2;
    fprintf(logfile, "window created\n"); fflush(logfile);
    GError *error = NULL;
    GstElement *pipeline = gst_parse_launch(
        "appsrc name=source is-live=true format=time caps=video/x-raw,format=BGRA,width=960,height=540,framerate=30/1 ! queue ! "
        "identity name=popcornairplay_scale ! d3d11videosink name=d3d11videosink_h264 sync=false", &error);
    if (!pipeline || error) { fprintf(logfile, "pipeline error: %s\n", error ? error->message : "unknown"); fclose(logfile); return 3; }
    fprintf(logfile, "pipeline created\n"); fflush(logfile);
    GstBus *bus = gst_element_get_bus(pipeline);
    gst_bus_set_sync_handler(bus, overlay_sync, NULL, NULL);
    popcornairplay_enable_orientation_callback(pipeline, "h264", popcornairplay_window_orientation);
    fprintf(logfile, "setting playing\n"); fflush(logfile);
    gst_element_set_state(pipeline, GST_STATE_PLAYING);
    GstElement *source = gst_bin_get_by_name(GST_BIN(pipeline), "source");
    g_timeout_add(33, push_frame, source);
    fprintf(logfile, "playing requested\n"); fflush(logfile);
    g_timeout_add_seconds(2, check_window, pipeline);
    GMainLoop *loop = g_main_loop_new(NULL, FALSE);
    g_main_loop_run(loop);
    return 0;
}
