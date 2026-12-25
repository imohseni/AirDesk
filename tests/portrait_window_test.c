#include "../vendor/UxPlay/renderers/popcornairplay_video_window.h"
#include <stdio.h>
#include <stdlib.h>

/* Exercise the real sizing code on a hidden window. */
static int check_size(HWND window, int width, int height) {
    RECT client, outer;
    MONITORINFO monitor = {sizeof(MONITORINFO)};
    popcornairplay_window_fit_portrait(window, width, height);
    if (!GetClientRect(window, &client) || !GetWindowRect(window, &outer) ||
        !GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), &monitor)) return 1;
    int w = client.right - client.left, h = client.bottom - client.top;
    printf("%dx%d -> client %dx%d\n", width, height, w, h);
    return w <= 0 || h <= 0 || abs(w * height - h * width) > height * 2 ||
        outer.left < monitor.rcWork.left || outer.top < monitor.rcWork.top ||
        outer.right > monitor.rcWork.right || outer.bottom > monitor.rcWork.bottom;
}

int main(void) {
    HWND window = CreateWindowExW(0, L"STATIC", L"PopCornAirplay sizing test", WS_OVERLAPPEDWINDOW,
        100, 100, 960, 560, NULL, NULL, GetModuleHandleW(NULL), NULL);
    if (!window) return 1;
    int failed = check_size(window, 1080, 1920) | check_size(window, 720, 1600);
    DestroyWindow(window);
    return failed;
}
