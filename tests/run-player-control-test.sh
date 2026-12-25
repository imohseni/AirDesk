#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
gcc -O2 -ffunction-sections -fdata-sections tests/player_control_test.c vendor/UxPlay/lib/logger.c -o .tools/player-control-test.exe \
    -Wl,--gc-sections $(pkg-config --cflags --libs gstreamer-1.0 gstreamer-app-1.0 gstreamer-video-1.0) -lgdi32 -luser32
.tools/player-control-test.exe
