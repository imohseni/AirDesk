#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
gcc tests/rotation_test.c -o .tools/rotation-test.exe $(pkg-config --cflags --libs gstreamer-1.0)
.tools/rotation-test.exe
