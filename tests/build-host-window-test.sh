#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
gcc -O2 -Wl,--subsystem,windows tests/host_window_test.c \
    -o /ucrt64/bin/popcornairplay-host-window-test.exe \
    $(pkg-config --cflags --libs gstreamer-1.0 gstreamer-video-1.0 gstreamer-app-1.0) -lgdi32 -luser32
