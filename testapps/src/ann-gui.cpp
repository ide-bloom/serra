// A small windowed program: a "Greet" button updates a label. Any window needs win32k, so it is
// incompatible with "Disable Win32k system calls".
#include "common.h"

namespace
{
constexpr int kGreetId = 101;
constexpr int kLabelId = 102;
HWND g_label = nullptr;

LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    switch (msg)
    {
    case WM_CREATE:
        CreateWindowW(L"BUTTON", L"Greet", WS_CHILD | WS_VISIBLE | BS_PUSHBUTTON, 20, 20, 120, 32, hwnd,
                      reinterpret_cast<HMENU>(static_cast<INT_PTR>(kGreetId)), nullptr, nullptr);
        g_label = CreateWindowW(L"STATIC", L"Waiting", WS_CHILD | WS_VISIBLE, 20, 70, 260, 24, hwnd,
                                reinterpret_cast<HMENU>(static_cast<INT_PTR>(kLabelId)), nullptr, nullptr);
        return 0;
    case WM_COMMAND:
        if (LOWORD(wParam) == kGreetId)
        {
            SetWindowTextW(g_label, L"Hello from ann-gui");
        }
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    default:
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
}  // namespace

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int show)
{
    WNDCLASSW wc{};
    wc.lpfnWndProc = WndProc;
    wc.hInstance = instance;
    wc.lpszClassName = L"AnnGuiWindow";
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hbrBackground = reinterpret_cast<HBRUSH>(COLOR_WINDOW + 1);
    if (!RegisterClassW(&wc))
    {
        return kBlocked;
    }
    HWND hwnd = CreateWindowW(L"AnnGuiWindow", L"Ann GUI", WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 320, 160,
                              nullptr, nullptr, instance, nullptr);
    if (hwnd == nullptr)
    {
        return kBlocked;
    }
    ShowWindow(hwnd, show);
    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0)
    {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    return static_cast<int>(msg.wParam);
}
