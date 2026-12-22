#pragma once
#ifdef _WIN32
#include <gst/gst.h>
void airdesk_fingerprint_attach(GstElement *pipeline);
#endif
