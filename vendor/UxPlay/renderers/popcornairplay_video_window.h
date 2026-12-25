#pragma once
#ifdef _WIN32
#include <windows.h>
#include <stdio.h>

/* The window owns its message loop. Rendering and the AirPlay main loop
 * never synchronously wait for a window move, resize, or fullscreen change. */
#define POPCORNAIRPLAY_WM_ORIENTATION (WM_APP + 41)
#define POPCORNAIRPLAY_WM_HIDE        (WM_APP + 42)
#define POPCORNAIRPLAY_WM_SHOW        (WM_APP + 43)
static HWND popcornairplay_video_hwnd = NULL;
static HANDLE popcornairplay_window_ready = NULL;
static WINDOWPLACEMENT popcornairplay_placement = {sizeof(WINDOWPLACEMENT)};
static BOOL popcornairplay_fullscreen = FALSE;

/* Fit portrait video to the current monitor's work area, preserving its aspect
 * ratio. Run only on the window thread, when the decoded dimensions change. */
static void popcornairplay_window_fit_portrait(HWND hwnd, int width, int height) {
    if (popcornairplay_fullscreen || width <= 0 || height <= width) return;
    MONITORINFO monitor = {sizeof(MONITORINFO)};
    RECT outer, client;
    if (!GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), &monitor) ||
        !GetWindowRect(hwnd, &outer) || !GetClientRect(hwnd, &client)) return;
    int border_w = (outer.right - outer.left) - (client.right - client.left);
    int border_h = (outer.bottom - outer.top) - (client.bottom - client.top);
    if (border_w < 0 || border_h < 0) return;
    int work_w = monitor.rcWork.right - monitor.rcWork.left;
    int work_h = monitor.rcWork.bottom - monitor.rcWork.top;
    int h = (work_h * 85 / 100) - border_h;
    int max_w = (work_w * 85 / 100) - border_w;
    if (h <= 0 || max_w <= 0) return;
    int w = (int)((long long)h * width / height);
    if (w > max_w) {
        w = max_w;
        h = (int)((long long)w * height / width);
    }
    if (w < 1 || h < 1) return;
    int total_w = w + border_w, total_h = h + border_h;
    int x = monitor.rcWork.left + (work_w - total_w) / 2;
    int y = monitor.rcWork.top + (work_h - total_h) / 2;
    SetWindowPos(hwnd, NULL, x, y, total_w, total_h, SWP_NOZORDER | SWP_NOACTIVATE);
}

static void popcornairplay_window_fullscreen(HWND hwnd, BOOL enable) {
    if (enable == popcornairplay_fullscreen) return;
    if (enable) {
        MONITORINFO monitor = {sizeof(MONITORINFO)};
        if (!GetWindowPlacement(hwnd, &popcornairplay_placement) ||
            !GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), &monitor)) return;
        SetWindowLongPtrW(hwnd, GWL_STYLE, WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN);
        SetWindowPos(hwnd, HWND_TOP, monitor.rcMonitor.left, monitor.rcMonitor.top,
                     monitor.rcMonitor.right - monitor.rcMonitor.left,
                     monitor.rcMonitor.bottom - monitor.rcMonitor.top,
                     SWP_FRAMECHANGED | SWP_NOACTIVATE);
    } else {
        SetWindowLongPtrW(hwnd, GWL_STYLE, WS_OVERLAPPEDWINDOW | WS_VISIBLE | WS_CLIPCHILDREN);
        SetWindowPlacement(hwnd, &popcornairplay_placement);
        SetWindowPos(hwnd, NULL, 0, 0, 0, 0,
                     SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }
    popcornairplay_fullscreen = enable;
}

static LRESULT CALLBACK popcornairplay_video_proc(HWND hwnd, UINT msg, WPARAM wparam, LPARAM lparam) {
    switch (msg) {
    case POPCORNAIRPLAY_WM_ORIENTATION:
        ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        {
            int width = LOWORD(wparam), height = HIWORD(wparam);
            BOOL landscape = width == 0 && height == 0 ? TRUE : width > height;
            if (lparam) popcornairplay_window_fullscreen(hwnd, landscape);
            if (!landscape) popcornairplay_window_fit_portrait(hwnd, width, height);
        }
        return 0;
    case POPCORNAIRPLAY_WM_SHOW:
        ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        return 0;
    case POPCORNAIRPLAY_WM_HIDE:
        ShowWindow(hwnd, SW_HIDE);
        return 0;
    case WM_SYSKEYDOWN:
        if (wparam == VK_RETURN && (lparam & (1L << 29))) {
            popcornairplay_window_fullscreen(hwnd, !popcornairplay_fullscreen);
            return 0;
        }
        break;
    case WM_LBUTTONDBLCLK:
        popcornairplay_window_fullscreen(hwnd, !popcornairplay_fullscreen);
        return 0;
    case WM_CLOSE:
        ShowWindow(hwnd, SW_HIDE);
        /* The UI stops the receiver on this notification. */
        printf("POPCORNAIRPLAY_WINDOW_CLOSED\n");
        fflush(stdout);
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wparam, lparam);
}

static DWORD WINAPI popcornairplay_window_thread(void *unused) {
    (void)unused;
    HINSTANCE instance = GetModuleHandleW(NULL);
    WNDCLASSW cls = {0};
    cls.style = CS_DBLCLKS;
    cls.lpfnWndProc = popcornairplay_video_proc;
    cls.hInstance = instance;
    cls.hIcon = LoadIconW(instance, MAKEINTRESOURCEW(101));
    cls.hCursor = LoadCursorW(NULL, MAKEINTRESOURCEW(32512));
    cls.hbrBackground = (HBRUSH)GetStockObject(BLACK_BRUSH);
    cls.lpszClassName = L"PopCornAirplayVideoWindow";
    if (RegisterClassW(&cls) || GetLastError() == ERROR_CLASS_ALREADY_EXISTS) {
        popcornairplay_video_hwnd = CreateWindowExW(0, cls.lpszClassName, L"PopCornAirplay Video",
            WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN, CW_USEDEFAULT, CW_USEDEFAULT,
            960, 560, NULL, NULL, instance, NULL);
    }
    SetEvent(popcornairplay_window_ready);
    if (!popcornairplay_video_hwnd) return 1;
    MSG message;
    while (GetMessageW(&message, NULL, 0, 0) > 0) {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
    return 0;
}

static BOOL popcornairplay_window_start(void) {
    if (popcornairplay_video_hwnd) return TRUE;
    popcornairplay_window_ready = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!popcornairplay_window_ready) return FALSE;
    HANDLE thread = CreateThread(NULL, 0, popcornairplay_window_thread, NULL, 0, NULL);
    if (!thread) { CloseHandle(popcornairplay_window_ready); return FALSE; }
    DWORD ready = WaitForSingleObject(popcornairplay_window_ready, 5000);
    CloseHandle(thread);
    /* Leave the event valid on timeout while the thread might still use it. */
    if (ready != WAIT_OBJECT_0) return FALSE;
    CloseHandle(popcornairplay_window_ready);
    popcornairplay_window_ready = NULL;
    return popcornairplay_video_hwnd != NULL;
}

static void popcornairplay_window_orientation(int landscape, int width, int height) {
    (void)landscape;
    if (popcornairplay_video_hwnd)
        PostMessageW(popcornairplay_video_hwnd, POPCORNAIRPLAY_WM_ORIENTATION, MAKELPARAM(width, height),
                     GetEnvironmentVariableW(L"POPCORNAIRPLAY_AUTO_FULLSCREEN", NULL, 0) != 0);
}
static void popcornairplay_window_hide(void) {
    if (popcornairplay_video_hwnd) PostMessageW(popcornairplay_video_hwnd, POPCORNAIRPLAY_WM_HIDE, 0, 0);
}
static void popcornairplay_window_show(void) {
    if (popcornairplay_video_hwnd) PostMessageW(popcornairplay_video_hwnd, POPCORNAIRPLAY_WM_SHOW, 0, 0);
}
#endif
