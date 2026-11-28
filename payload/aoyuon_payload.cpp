// SPDX-License-Identifier: GPL-3.0-or-later
// Aoyuon-Dock payload: injected into explorer.exe.
// Attaches to the XAML diagnostics tree of the taskbar, then restyles
// Taskbar.TaskbarFrame into a floating liquid-glass dock.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <ocidl.h>
#include <dwmapi.h>
#include <xamlom.h>
#include <windows.ui.xaml.hosting.desktopwindowxamlsource.h>

#undef GetCurrentTime

#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Core.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Hosting.h>
#include <winrt/Windows.UI.Xaml.Media.Animation.h>
#include <winrt/Windows.UI.Xaml.Shapes.h>
#include <winrt/Windows.UI.Xaml.Markup.h>

#include <algorithm>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <limits>
#include <mutex>
#include <string>

namespace wf = winrt::Windows::Foundation;
namespace wux = winrt::Windows::UI::Xaml;
namespace wuc = winrt::Windows::UI::Composition;
namespace wuxc = winrt::Windows::UI::Xaml::Controls;

static HMODULE g_module = nullptr;
static std::mutex g_logMutex;

static std::wstring LogPath()
{
    wchar_t dir[MAX_PATH]{};
    DWORD n = GetEnvironmentVariableW(L"AOYUON_LOG_DIR", dir, MAX_PATH);
    std::wstring path;
    if (n > 0 && n < MAX_PATH) {
        path = dir;
    } else {
        n = GetEnvironmentVariableW(L"LOCALAPPDATA", dir, MAX_PATH);
        path = (n > 0 && n < MAX_PATH) ? std::wstring(dir)
                                       : std::wstring(L"C:\\Windows\\Temp");
        path += L"\\AoyuonDock";
    }
    CreateDirectoryW(path.c_str(), nullptr);
    path += L"\\payload.log";
    return path;
}

static void Log(const wchar_t* fmt, ...)
{
    wchar_t buf[2048];
    va_list ap;
    va_start(ap, fmt);
    vswprintf(buf, 2048, fmt, ap);
    va_end(ap);

    SYSTEMTIME st;
    GetLocalTime(&st);
    wchar_t line[2300];
    swprintf(line, 2300, L"[%02u:%02u:%02u.%03u tid=%u] %ls\r\n",
             st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, GetCurrentThreadId(), buf);

    char utf8[9216];
    int bytes = WideCharToMultiByte(CP_UTF8, 0, line, -1, utf8, sizeof(utf8), nullptr, nullptr);
    if (bytes <= 0) return;

    std::lock_guard<std::mutex> lock(g_logMutex);
    FILE* f = _wfopen(LogPath().c_str(), L"ab");
    if (f) {
        fwrite(utf8, 1, static_cast<size_t>(bytes - 1), f);
        fclose(f);
    }
}

static HMODULE CurrentModule()
{
    HMODULE module = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                           GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       reinterpret_cast<LPCWSTR>(&CurrentModule), &module);
    return module;
}

// {A0A0D0C4-10C7-4D0C-9C0A-7A0C0D0C0D0C}
static constexpr CLSID CLSID_AoyuonTAP =
    {0xa0a0d0c4, 0x10c7, 0x4d0c, {0x9c, 0x0a, 0x7a, 0x0c, 0x0d, 0x0c, 0x0d, 0x0c}};

class AoyuonTAP;
static winrt::com_ptr<class VisualTreeWatcher> g_watcher;
static wux::FrameworkElement g_taskbarFrame{nullptr};
static wux::FrameworkElement g_taskbarBackground{nullptr};
static wux::FrameworkElement g_trayFrame{nullptr};
static wux::Media::Brush g_oldRootBackground{nullptr};
static wux::Visibility g_oldEdgeVisibility{wux::Visibility::Visible};
static wux::Media::Brush g_oldTaskbarBackground{nullptr};
static wux::Media::Brush g_oldGridBackground{nullptr};
static wux::Media::Brush g_oldFillBrush{nullptr};
static wux::Visibility g_oldFillVisibility{wux::Visibility::Visible};
static wux::Visibility g_oldStrokeVisibility{wux::Visibility::Visible};
static bool g_savedOriginal = false;
static int g_acrylicSource = 1;   // 0 = Backdrop, 1 = HostBackdrop
static double g_tintOpacity = 0.52;
static double g_appTint = 0.68;
static double g_trayTint = 0.55;
static int g_fallbackAlpha = 0xD8;
static double g_cornerRadius = 20.0;
static double g_pillHeight = 40.0;

static void DumpNode(wux::DependencyObject const& node, int depth);


static std::wstring AoyuonDataPath(wchar_t const* name)
{
    wchar_t dir[MAX_PATH]{};
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", dir, MAX_PATH);
    std::wstring base = (n > 0 && n < MAX_PATH) ? std::wstring(dir, n)
                                                : std::wstring(L"C:\\Windows\\Temp");
    base += L"\\AoyuonDock";
    CreateDirectoryW(base.c_str(), nullptr);
    return base + L"\\" + name;
}

static void LoadConfig()
{
    wchar_t envPath[MAX_PATH]{};
    std::wstring path = (GetEnvironmentVariableW(L"AOYUON_CONFIG", envPath, MAX_PATH) > 0)
                            ? std::wstring(envPath)
                            : AoyuonDataPath(L"config.ini");
    FILE* f = _wfopen(path.c_str(), L"rb");
    if (!f) return;
    char line[256];
    while (fgets(line, sizeof(line), f)) {
        char key[64]{};
        double value = 0;
        if (sscanf(line, " %63[^=]=%lf", key, &value) == 2) {
            if (!strcmp(key, "source")) g_acrylicSource = static_cast<int>(value);
            else if (!strcmp(key, "tint")) g_tintOpacity = value;
            else if (!strcmp(key, "appTint")) g_appTint = value;
            else if (!strcmp(key, "trayTint")) g_trayTint = value;
            else if (!strcmp(key, "fallback")) g_fallbackAlpha = static_cast<int>(value);
            else if (!strcmp(key, "radius")) g_cornerRadius = value;
            else if (!strcmp(key, "height")) g_pillHeight = value;
        }
    }
    fclose(f);
    Log(L"config: source=%d tint=%.2f appTint=%.2f trayTint=%.2f fallback=%d radius=%.1f height=%.1f",
        g_acrylicSource, g_tintOpacity, g_appTint, g_trayTint, g_fallbackAlpha, g_cornerRadius, g_pillHeight);
}
static winrt::Windows::UI::Core::CoreDispatcher g_dispatcher{nullptr};
static bool g_stopCommandThread = false;

static bool SameName(wux::FrameworkElement const& fe, wchar_t const* name)
{
    return fe && std::wstring(fe.Name().c_str()) == name;
}

static wux::Media::SolidColorBrush MakeTint(winrt::Windows::UI::Color color)
{
    wux::Media::SolidColorBrush brush;
    brush.Color(color);
    return brush;
}

static bool IsLightTheme()
{
    try {
        return wux::Application::Current().RequestedTheme() != wux::ApplicationTheme::Dark;
    } catch (...) {
        return true;
    }
}

// Real backdrop material. HostBackdrop samples the desktop behind the
// taskbar window, which is exactly what the iOS glass needs.
static wux::Media::Brush MakeGlassBrush()
{
    const bool light = IsLightTheme();
    try {
        wux::Media::AcrylicBrush acrylic;
        acrylic.BackgroundSource(g_acrylicSource == 1
                                     ? wux::Media::AcrylicBackgroundSource::HostBackdrop
                                     : wux::Media::AcrylicBackgroundSource::Backdrop);
        acrylic.TintColor(winrt::Windows::UI::Color{0xFF, 0xFF, 0xFF, 0xFF});
        acrylic.TintOpacity(g_tintOpacity);
        acrylic.FallbackColor(winrt::Windows::UI::Color{static_cast<uint8_t>(g_fallbackAlpha), 0xFF, 0xFF, 0xFF});
        acrylic.AlwaysUseFallback(false);
        Log(L"glass: acrylic source=%d tint=%.2f fallback=%d created",
            g_acrylicSource, g_tintOpacity, g_fallbackAlpha);
        return acrylic;
    } catch (...) {
        Log(L"glass: acrylic failed hr=%08X", winrt::to_hresult());
    }
    return MakeTint(light ? winrt::Windows::UI::Color{0xC8, 0xEE, 0xF1, 0xF6}
                          : winrt::Windows::UI::Color{0xC8, 0x16, 0x18, 0x20});
}

// Bright top rim fading to almost nothing at the bottom. Built through
// XamlReader because GradientStopCollection::Append confuses GCC's
// return-type deduction when called on a projected WinRT object.
static wux::Media::Brush MakeRimBrush()
{
    const wchar_t* xaml = LR"(<LinearGradientBrush
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        StartPoint="0,0" EndPoint="1,1">
        <GradientStop Color="#B3FFFFFF" Offset="0"/>
        <GradientStop Color="#3AFFFFFF" Offset="0.22"/>
        <GradientStop Color="#12FFFFFF" Offset="0.50"/>
        <GradientStop Color="#26000000" Offset="0.78"/>
        <GradientStop Color="#55000000" Offset="1"/>
    </LinearGradientBrush>)";
    try {
        return wux::Markup::XamlReader::Load(xaml).as<wux::Media::Brush>();
    } catch (...) {
        Log(L"rim: gradient failed hr=%08X", winrt::to_hresult());
        return MakeTint(winrt::Windows::UI::Color{0x66, 0xFF, 0xFF, 0xFF});
    }
}

static wuxc::Grid FindBackgroundGrid()
{
    if (!g_taskbarBackground) return nullptr;
    try {
        if (wux::Media::VisualTreeHelper::GetChildrenCount(g_taskbarBackground) > 0) {
            return wux::Media::VisualTreeHelper::GetChild(g_taskbarBackground, 0).try_as<wuxc::Grid>();
        }
    } catch (...) {
        Log(L"FindBackgroundGrid exception hr=%08X", winrt::to_hresult());
    }
    return nullptr;
}

static wux::Media::Brush MakeShineBrush()
{
    const wchar_t* xaml = LR"(<LinearGradientBrush
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        StartPoint="0,0" EndPoint="0,1">
        <GradientStop Color="#66FFFFFF" Offset="0"/>
        <GradientStop Color="#26FFFFFF" Offset="0.10"/>
        <GradientStop Color="#08FFFFFF" Offset="0.30"/>
        <GradientStop Color="#00FFFFFF" Offset="0.60"/>
        <GradientStop Color="#00000000" Offset="0.82"/>
        <GradientStop Color="#22000000" Offset="1"/>
    </LinearGradientBrush>)";
    try {
        return wux::Markup::XamlReader::Load(xaml).as<wux::Media::Brush>();
    } catch (...) {
        Log(L"shine: gradient failed hr=%08X", winrt::to_hresult());
        return MakeTint(winrt::Windows::UI::Color{0x22, 0xFF, 0xFF, 0xFF});
    }
}

static wuxc::Grid FindFirstGrid(wux::DependencyObject const& root, int maxDepth = 3, int depth = 0)
{
    if (!root || depth > maxDepth) return nullptr;
    if (auto grid = root.try_as<wuxc::Grid>()) return grid;
    try {
        int count = wux::Media::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < count; ++i) {
            if (auto found = FindFirstGrid(wux::Media::VisualTreeHelper::GetChild(root, i),
                                           maxDepth, depth + 1))
                return found;
        }
    } catch (...) {
    }
    return nullptr;
}

static void DumpTray()
{
    if (!g_trayFrame) {
        Log(L"tray: no SystemTrayFrame");
        return;
    }
    Log(L"=== TRAY DUMP ===");
    try {
        wux::DependencyObject cur = g_trayFrame;
        for (int i = 0; i < 8 && cur; ++i) {
            std::wstring type = L"?";
            try { type = winrt::get_class_name(cur).c_str(); } catch (...) {}
            auto fe = cur.try_as<wux::FrameworkElement>();
            if (fe) {
                Log(L"tray-parent[%d] %ls name=%ls actual=%.1fx%.1f", i, type.c_str(),
                    fe.Name().c_str(), fe.ActualWidth(), fe.ActualHeight());
            } else {
                Log(L"tray-parent[%d] %ls", i, type.c_str());
            }
            cur = wux::Media::VisualTreeHelper::GetParent(cur);
        }
    } catch (...) {
        Log(L"tray parent chain exception hr=%08X", winrt::to_hresult());
    }
    DumpNode(g_trayFrame, 0);
    Log(L"=== END TRAY ===");
}


static wux::FrameworkElement FindByClassName(
    wux::DependencyObject const& root, wchar_t const* cls, int maxDepth = 12, int depth = 0)
{
    if (!root || depth > maxDepth) return nullptr;
    auto fe = root.try_as<wux::FrameworkElement>();
    if (fe) {
        try {
            auto cn = winrt::get_class_name(fe);
            if (std::wstring(cn.c_str()) == cls) return fe;
        } catch (...) {
        }
    }
    try {
        int count = wux::Media::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < count; ++i) {
            auto found = FindByClassName(
                wux::Media::VisualTreeHelper::GetChild(root, i), cls, maxDepth, depth + 1);
            if (found) return found;
        }
    } catch (...) {
    }
    return nullptr;
}

static void ClearPanelBackgrounds(wux::DependencyObject const& root, int depth = 0)
{
    if (!root || depth > 6) return;
    if (auto panel = root.try_as<wuxc::Panel>()) panel.Background(nullptr);
    if (auto control = root.try_as<wuxc::Control>()) control.Background(nullptr);
    if (auto border = root.try_as<wuxc::Border>()) border.Background(nullptr);
    if (auto cp = root.try_as<wuxc::ContentPresenter>()) cp.Background(nullptr);
    try {
        int count = wux::Media::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < count; ++i)
            ClearPanelBackgrounds(wux::Media::VisualTreeHelper::GetChild(root, i), depth + 1);
    } catch (...) {
    }
}

static void StyleTray()
{
    if (!g_trayFrame) {
        Log(L"tray: no SystemTrayFrame");
        return;
    }
    g_trayFrame.VerticalAlignment(wux::VerticalAlignment::Bottom);
    g_trayFrame.Margin(wux::Thickness{0, 0, 10, 0});
    if (auto control = g_trayFrame.try_as<wuxc::Control>()) {
        control.CornerRadius(wux::CornerRadius{20, 20, 20, 20});
        control.Background(nullptr);
        control.BorderBrush(nullptr);
        control.BorderThickness(wux::Thickness{0, 0, 0, 0});
        Log(L"tray: Control styled");
    } else {
        Log(L"tray: not a Control");
    }

    wuxc::Panel panel = g_trayFrame.try_as<wuxc::Panel>();
    if (!panel) {
        try {
            if (wux::Media::VisualTreeHelper::GetChildrenCount(g_trayFrame) > 0) {
                panel = wux::Media::VisualTreeHelper::GetChild(g_trayFrame, 0).try_as<wuxc::Panel>();
            }
        } catch (...) {
        }
    }
    if (!panel) {
        Log(L"tray: no panel found for background");
        return;
    }

    panel.Background(MakeTint(winrt::Windows::UI::Color{
        static_cast<uint8_t>(g_trayTint * 255.0), 0xFF, 0xFF, 0xFF}));
    panel.Margin(wux::Thickness{0, 0, 0, 0});
    if (auto chevron = FindByClassName(g_trayFrame, L"SystemTray.ChevronIconView")) {
        ClearPanelBackgrounds(chevron);
        Log(L"tray: chevron backgrounds cleared");
    }
    Log(L"tray: styled panel actual=%.1fx%.1f", panel.ActualWidth(), panel.ActualHeight());
}

static wux::FrameworkElement FindDescendantByName(
    wux::DependencyObject const& root, wchar_t const* name, int maxDepth = 10, int depth = 0)
{
    if (!root || depth > maxDepth) return nullptr;
    auto fe = root.try_as<wux::FrameworkElement>();
    if (SameName(fe, name)) return fe;
    try {
        int count = wux::Media::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < count; ++i) {
            auto child = wux::Media::VisualTreeHelper::GetChild(root, i);
            if (auto found = FindDescendantByName(child, name, maxDepth, depth + 1)) return found;
        }
    } catch (...) {
    }
    return nullptr;
}

static void DumpNode(wux::DependencyObject const& node, int depth)
{
    if (!node) return;
    std::wstring type = L"?";
    try {
        type = winrt::get_class_name(node).c_str();
    } catch (...) {
    }

    auto fe = node.try_as<wux::FrameworkElement>();
    if (fe) {
        auto m = fe.Margin();
        Log(L"%*s%ls name=%ls actual=%.1fx%.1f margin=(%.1f,%.1f,%.1f,%.1f) align=%d/%d vis=%d",
            depth * 2, L"", type.c_str(), fe.Name().c_str(),
            fe.ActualWidth(), fe.ActualHeight(),
            m.Left, m.Top, m.Right, m.Bottom,
            static_cast<int>(fe.HorizontalAlignment()),
            static_cast<int>(fe.VerticalAlignment()),
            static_cast<int>(fe.Visibility()));
        if (auto panel = fe.try_as<wuxc::Panel>()) {
            auto bg = panel.Background();
            Log(L"%*s  panel bg=%ls", depth * 2, L"",
                bg ? winrt::get_class_name(bg).c_str() : L"null");
        }
        if (auto grid = fe.try_as<wuxc::Grid>()) {
            auto cr = grid.CornerRadius();
            Log(L"%*s  grid radius=(%.1f,%.1f,%.1f,%.1f) border=%.1f", depth * 2, L"",
                cr.TopLeft, cr.TopRight, cr.BottomRight, cr.BottomLeft,
                grid.BorderThickness().Left);
        }
    } else {
        Log(L"%*s%ls", depth * 2, L"", type.c_str());
    }

    if (depth >= 4) return;
    try {
        int count = wux::Media::VisualTreeHelper::GetChildrenCount(node);
        for (int i = 0; i < count; ++i) {
            DumpNode(wux::Media::VisualTreeHelper::GetChild(node, i), depth + 1);
        }
    } catch (...) {
    }
}

static void DumpAll()
{
    Log(L"=== TREE DUMP ===");
    if (!g_taskbarFrame) {
        Log(L"no TaskbarFrame");
        return;
    }

    try {
        wux::DependencyObject cur = g_taskbarFrame;
        for (int i = 0; i < 8 && cur; ++i) {
            std::wstring type = L"?";
            try {
                type = winrt::get_class_name(cur).c_str();
            } catch (...) {
            }
            auto fe = cur.try_as<wux::FrameworkElement>();
            if (fe) {
                Log(L"parent[%d] %ls name=%ls actual=%.1fx%.1f", i, type.c_str(),
                    fe.Name().c_str(), fe.ActualWidth(), fe.ActualHeight());
            } else {
                Log(L"parent[%d] %ls", i, type.c_str());
            }
            cur = wux::Media::VisualTreeHelper::GetParent(cur);
        }
    } catch (...) {
        Log(L"parent chain exception hr=%08X", winrt::to_hresult());
    }

    DumpNode(g_taskbarFrame, 0);
    DumpTray();
    Log(L"=== END TREE ===");
}

static wuxc::Panel GetTrayPanel()
{
    if (!g_trayFrame) return nullptr;
    if (auto panel = g_trayFrame.try_as<wuxc::Panel>()) return panel;
    try {
        if (wux::Media::VisualTreeHelper::GetChildrenCount(g_trayFrame) > 0) {
            return wux::Media::VisualTreeHelper::GetChild(g_trayFrame, 0).try_as<wuxc::Panel>();
        }
    } catch (...) {
    }
    return nullptr;
}

static wuxc::ScrollViewer FindScrollViewer(wux::DependencyObject node)
{
    for (int i = 0; i < 12 && node; ++i) {
        if (auto sv = node.try_as<wuxc::ScrollViewer>()) return sv;
        try {
            node = wux::Media::VisualTreeHelper::GetParent(node);
        } catch (...) {
            break;
        }
    }
    return nullptr;
}

static bool GetElementRect(wux::FrameworkElement const& fe, wf::Rect& out)
{
    if (!fe || !g_taskbarFrame) return false;
    try {
        auto root = g_taskbarFrame.XamlRoot().Content().try_as<wux::UIElement>();
        if (!root) {
            Log(L"geom: no xaml root");
            return false;
        }
        auto transform = fe.TransformToVisual(root);
        out = transform.TransformBounds(
            wf::Rect{0.0f, 0.0f, (float)fe.ActualWidth(), (float)fe.ActualHeight()});
        if (auto sv = FindScrollViewer(fe)) {
            const float ox = (float)sv.HorizontalOffset();
            const float oy = (float)sv.VerticalOffset();
            out.X += ox;
            out.Y += oy;
            Log(L"geom: scroll offset %.1f,%.1f", ox, oy);
        }
        return true;
    } catch (...) {
        Log(L"geom: transform failed hr=%08X", winrt::to_hresult());
        return false;
    }
}

static HRGN BuildIslandRegion(HWND hwnd)
{
    auto grid = FindBackgroundGrid();
    auto panel = GetTrayPanel();
    wf::Rect gr{}, tr{};
    if (grid && panel && GetElementRect(grid, gr) && GetElementRect(panel, tr)) {
        const double s = GetDpiForWindow(hwnd) / 96.0;
        const int radius = (int)std::lround(g_cornerRadius * s);
        const int gx0 = (int)std::lround(gr.X * s);
        const int gy0 = (int)std::lround(gr.Y * s);
        const int gx1 = (int)std::lround((gr.X + gr.Width) * s);
        const int gy1 = (int)std::lround((gr.Y + gr.Height) * s);
        const int trayH = (int)std::lround(g_pillHeight * s);
        const int tx0 = (int)std::lround(tr.X * s);
        const int tx1 = (int)std::lround((tr.X + tr.Width) * s);
        const int ty0 = (int)std::lround((tr.Y + (tr.Height - g_pillHeight) / 2.0) * s);
        const int ty1 = ty0 + trayH;
        Log(L"geom: grid=%.1f,%.1f %.1fx%.1f tray=%.1f,%.1f %.1fx%.1f scale=%.2f",
            gr.X, gr.Y, gr.Width, gr.Height, tr.X, tr.Y, tr.Width, tr.Height, s);
        Log(L"geom: pill px=%d,%d-%d,%d tray px=%d,%d-%d,%d",
            gx0, gy0, gx1, gy1, tx0, ty0, tx1, ty1);
        HRGN rgn = CreateRoundRectRgn(gx0, gy0, gx1, gy1, radius * 2, radius * 2);
        HRGN tray = CreateRoundRectRgn(tx0, ty0, tx1, ty1, radius * 2, radius * 2);
        CombineRgn(rgn, rgn, tray, RGN_OR);
        return rgn;
    }
    Log(L"geom: falling back to fixed region");
    HRGN rgn = CreateRoundRectRgn(850, 6, 1710, 66, 60, 60);
    HRGN tray = CreateRoundRectRgn(2065, 6, 2545, 66, 60, 60);
    CombineRgn(rgn, rgn, tray, RGN_OR);
    return rgn;
}

static void EnableDwmBlur()
{
    HWND hwnd = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (!hwnd) {
        Log(L"dwm: Shell_TrayWnd not found");
        return;
    }
    HRGN rgn = BuildIslandRegion(hwnd);
    if (!rgn) {
        Log(L"dwm: no region");
        return;
    }
    DWM_BLURBEHIND bb{};
    bb.dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION;
    bb.fEnable = TRUE;
    bb.hRgnBlur = rgn;
    HRESULT hr = DwmEnableBlurBehindWindow(hwnd, &bb);
    DeleteObject(rgn);
    Log(L"dwm: blur hwnd=%p hr=%08X", hwnd, hr);
}

static void ApplyWindowRegion()
{
    HWND hwnd = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (!hwnd) {
        Log(L"region: Shell_TrayWnd not found");
        return;
    }
    HRGN rgn = BuildIslandRegion(hwnd);
    if (!rgn) {
        Log(L"region: no region");
        return;
    }
    int ok = SetWindowRgn(hwnd, rgn, TRUE);
    if (ok == 0) {
        DeleteObject(rgn);
        Log(L"region: SetWindowRgn failed err=%lu", GetLastError());
    } else {
        Log(L"region: applied");
    }
}

static void ApplyDock()
{
    if (!g_taskbarFrame) {
        Log(L"dock: no TaskbarFrame");
        return;
    }

    Log(L"dock: applying");
    LoadConfig();
    auto frame = g_taskbarFrame;
    frame.HorizontalAlignment(wux::HorizontalAlignment::Center);
    frame.VerticalAlignment(wux::VerticalAlignment::Bottom);
    frame.Width(std::numeric_limits<double>::quiet_NaN());
    frame.Margin(wux::Thickness{0, 0, 0, 0});
    if (auto panel = frame.try_as<wuxc::Panel>()) panel.Background(nullptr);

    // The full-width taskbar fill lives on RootGrid; clearing it lets the
    // desktop show through outside the dock.
    if (auto root = FindDescendantByName(frame, L"RootGrid")) {
        if (auto panel = root.try_as<wuxc::Panel>()) {
            if (!g_savedOriginal) g_oldRootBackground = panel.Background();
            panel.Background(nullptr);
        }
        Log(L"dock: RootGrid background cleared");
    }
    if (auto edge = FindDescendantByName(frame, L"ScreenEdgeStroke")) {
        if (!g_savedOriginal) g_oldEdgeVisibility = edge.Visibility();
        edge.Visibility(wux::Visibility::Collapsed);
    }

    if (g_taskbarBackground) {
        if (auto bg = g_taskbarBackground.try_as<wuxc::Panel>()) {
            if (!g_savedOriginal) g_oldTaskbarBackground = bg.Background();
            bg.Background(nullptr);
        }
        auto grid = FindBackgroundGrid();
        if (grid) {
            if (!g_savedOriginal) {
                g_oldGridBackground = grid.Background();
            }
            grid.CornerRadius(wux::CornerRadius{g_cornerRadius, g_cornerRadius,
                                                g_cornerRadius, g_cornerRadius});
            grid.Background(MakeTint(winrt::Windows::UI::Color{
                static_cast<uint8_t>(g_appTint * 255.0), 0xFF, 0xFF, 0xFF}));
            grid.BorderBrush(MakeRimBrush());
            grid.BorderThickness(wux::Thickness{1, 1, 1, 1});
            grid.Height(g_pillHeight);
            grid.VerticalAlignment(wux::VerticalAlignment::Center);
            grid.Margin(wux::Thickness{0, 4, 0, 4});
            Log(L"dock: grid styled actual=%.1fx%.1f radius=%.1f",
                grid.ActualWidth(), grid.ActualHeight(), grid.CornerRadius().TopLeft);
            // ThemeShadow is ignored by the taskbar's XAML island; rely on rim/shine.
        } else {
            Log(L"dock: no background grid");
        }
    } else {
        Log(L"dock: no TaskbarBackground");
    }

    if (auto fill = FindDescendantByName(frame, L"BackgroundFill")) {
        if (auto rect = fill.try_as<wux::Shapes::Rectangle>()) {
            if (!g_savedOriginal) {
                g_oldFillBrush = rect.Fill();
                g_oldFillVisibility = rect.Visibility();
            }
            rect.Fill(MakeShineBrush());
            rect.RadiusX(g_cornerRadius);
            rect.RadiusY(g_cornerRadius);
            rect.Visibility(wux::Visibility::Visible);
            Log(L"dock: BackgroundFill used as top shine");
        }
    }
    if (auto stroke = FindDescendantByName(frame, L"BackgroundStroke")) {
        if (!g_savedOriginal) g_oldStrokeVisibility = stroke.Visibility();
        stroke.Visibility(wux::Visibility::Collapsed);
    }
    g_savedOriginal = true;

    frame.UpdateLayout();
    StyleTray();
    frame.UpdateLayout();
    EnableDwmBlur();
    ApplyWindowRegion();

    Log(L"dock: frame actual=%.1fx%.1f align=%d", frame.ActualWidth(), frame.ActualHeight(),
        static_cast<int>(frame.HorizontalAlignment()));
}

static void RestoreDock()
{
    if (!g_taskbarFrame) {
        Log(L"restore: no TaskbarFrame");
        return;
    }

    {
        HWND hwnd = FindWindowW(L"Shell_TrayWnd", nullptr);
        if (hwnd) {
            SetWindowRgn(hwnd, nullptr, TRUE);
            DWM_BLURBEHIND bb{};
            bb.dwFlags = DWM_BB_ENABLE;
            bb.fEnable = FALSE;
            DwmEnableBlurBehindWindow(hwnd, &bb);
            Log(L"restore: window region and blur removed");
        }
    }

    if (!g_savedOriginal) {
        // A fresh payload may be injected only to run --restore.  Do not
        // overwrite the taskbar's native brushes in that case.
        Log(L"restore: no saved original; leaving XAML untouched");
        return;
    }

    auto frame = g_taskbarFrame;
    frame.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
    frame.VerticalAlignment(wux::VerticalAlignment::Stretch);
    frame.Width(std::numeric_limits<double>::quiet_NaN());
    frame.Margin(wux::Thickness{0, 0, 0, 0});

    if (g_taskbarBackground) {
        if (auto bg = g_taskbarBackground.try_as<wuxc::Panel>())
            bg.Background(g_oldTaskbarBackground);
        if (auto grid = FindBackgroundGrid()) {
            grid.CornerRadius(wux::CornerRadius{0, 0, 0, 0});
            grid.Background(g_oldGridBackground);
            grid.BorderBrush(nullptr);
            grid.BorderThickness(wux::Thickness{0, 0, 0, 0});
            grid.Height(std::numeric_limits<double>::quiet_NaN());
            grid.VerticalAlignment(wux::VerticalAlignment::Stretch);
            grid.Margin(wux::Thickness{0, 0, 0, 0});
        }
    }

    if (auto root = FindDescendantByName(frame, L"RootGrid")) {
        if (auto panel = root.try_as<wuxc::Panel>()) panel.Background(g_oldRootBackground);
    }
    if (auto edge = FindDescendantByName(frame, L"ScreenEdgeStroke"))
        edge.Visibility(g_oldEdgeVisibility);

    if (g_trayFrame) {
        g_trayFrame.VerticalAlignment(wux::VerticalAlignment::Stretch);
        g_trayFrame.Margin(wux::Thickness{0, 0, 0, 0});
    }

    if (auto fill = FindDescendantByName(frame, L"BackgroundFill")) {
        if (auto rect = fill.try_as<wux::Shapes::Rectangle>()) {
            rect.Fill(g_oldFillBrush);
            rect.Visibility(g_oldFillVisibility);
            rect.RadiusX(0);
            rect.RadiusY(0);
        }
    }
    if (auto stroke = FindDescendantByName(frame, L"BackgroundStroke"))
        stroke.Visibility(g_oldStrokeVisibility);

    if (g_trayFrame) {
        if (auto control = g_trayFrame.try_as<wuxc::Control>()) {
            control.Background(nullptr);
            control.CornerRadius(wux::CornerRadius{0, 0, 0, 0});
            control.BorderThickness(wux::Thickness{0, 0, 0, 0});
        }
        if (auto panel = GetTrayPanel()) panel.Background(nullptr);
    }

    frame.UpdateLayout();
    g_savedOriginal = false;
    Log(L"restore: done frame actual=%.1fx%.1f", frame.ActualWidth(), frame.ActualHeight());
}

static bool RunOnUI(void (*fn)())
{
    if (!g_dispatcher) {
        Log(L"command: no dispatcher yet");
        return false;
    }
    try {
        g_dispatcher.RunAsync(winrt::Windows::UI::Core::CoreDispatcherPriority::Low,
                              [fn]() { fn(); });
        return true;
    } catch (...) {
        Log(L"RunOnUI exception hr=%08X", winrt::to_hresult());
        return false;
    }
}

static std::wstring CommandPath()
{
    wchar_t buf[MAX_PATH]{};
    DWORD n = GetEnvironmentVariableW(L"AOYUON_CMD", buf, MAX_PATH);
    if (n > 0 && n < MAX_PATH) return buf;
    return AoyuonDataPath(L"cmd.txt");
}

static DWORD WINAPI CommandThread(LPVOID)
{
    Log(L"command thread started path=%ls", CommandPath().c_str());
    std::wstring last;
    while (!g_stopCommandThread) {
        std::wstring cmd;
        FILE* f = _wfopen(CommandPath().c_str(), L"rb");
        if (f) {
            char raw[512]{};
            size_t got = fread(raw, 1, sizeof(raw) - 1, f);
            fclose(f);
            if (got > 0) {
                int wlen = MultiByteToWideChar(CP_UTF8, 0, raw, static_cast<int>(got), nullptr, 0);
                if (wlen > 0) {
                    std::wstring w(wlen, L'\0');
                    MultiByteToWideChar(CP_UTF8, 0, raw, static_cast<int>(got), w.data(), wlen);
                    size_t a = w.find_first_not_of(L" \t\r\n");
                    size_t b = w.find_last_not_of(L" \t\r\n");
                    if (a != std::wstring::npos) cmd = w.substr(a, b - a + 1);
                }
            }
        }

        if (!cmd.empty() && cmd != last) {
            bool handled = false;
            Log(L"command=%ls", cmd.c_str());
            if (cmd == L"dump") handled = RunOnUI(DumpAll);
            else if (cmd == L"dock") handled = RunOnUI(ApplyDock);
            else if (cmd == L"restore") handled = RunOnUI(RestoreDock);
            else if (cmd == L"restart") {
                Log(L"restart: exiting explorer for a clean baseline");
                ExitProcess(0);
            }
            else if (cmd == L"quit") {
                g_stopCommandThread = true;
                handled = true;
            }
            // If the dispatcher is not ready yet, keep the command pending
            // instead of marking it as the last processed value.
            if (handled) last = cmd;
        }
        Sleep(400);
    }
    Log(L"command thread stopped");
    return 0;
}

class VisualTreeWatcher
    : public winrt::implements<VisualTreeWatcher, IVisualTreeServiceCallback2, winrt::non_agile>
{
public:
    explicit VisualTreeWatcher(winrt::com_ptr<IUnknown> site)
        : m_diag(site.as<IXamlDiagnostics>())
    {
        Log(L"VisualTreeWatcher constructed");
        AddRef();
        HANDLE thread = CreateThread(
            nullptr, 0,
            [](LPVOID param) -> DWORD {
                auto self = static_cast<VisualTreeWatcher*>(param);
                try {
                    auto service = self->m_diag.as<IVisualTreeService3>();
                    HRESULT hr = service->AdviseVisualTreeChange(self);
                    Log(L"AdviseVisualTreeChange hr=%08X", hr);
                } catch (...) {
                    Log(L"AdviseVisualTreeChange exception hr=%08X", winrt::to_hresult());
                }
                self->Release();
                return 0;
            },
            this, 0, nullptr);
        if (thread) {
            CloseHandle(thread);
        } else {
            Log(L"CreateThread failed %u", GetLastError());
            Release();
        }
    }

    void Unadvise()
    {
        try {
            m_diag.as<IVisualTreeService3>()->UnadviseVisualTreeChange(this);
        } catch (...) {
            Log(L"Unadvise exception hr=%08X", winrt::to_hresult());
        }
    }

private:
    wf::IInspectable FromHandle(InstanceHandle handle)
    {
        wf::IInspectable obj{nullptr};
        winrt::check_hresult(m_diag->GetIInspectableFromHandle(
            handle, reinterpret_cast<::IInspectable**>(winrt::put_abi(obj))));
        return obj;
    }

    HRESULT STDMETHODCALLTYPE OnVisualTreeChange(
        ParentChildRelation relation, VisualElement element,
        VisualMutationType mutationType) override
    {
        try {
            if (mutationType == Add) {
                auto obj = FromHandle(element.Handle);
                auto fe = obj.try_as<wux::FrameworkElement>();
                if (fe) {
                    std::wstring type = element.Type ? element.Type : L"";
                    if (type == L"Taskbar.TaskbarFrame") {
                        g_taskbarFrame = fe;
                        try {
                            if (!g_dispatcher) g_dispatcher = fe.Dispatcher();
                        } catch (...) {
                            Log(L"get dispatcher exception hr=%08X", winrt::to_hresult());
                        }
                        Log(L"FOUND TaskbarFrame actual=%.1fx%.1f width=%.1f margin=(%.1f,%.1f,%.1f,%.1f) halign=%d",
                            fe.ActualWidth(), fe.ActualHeight(), fe.Width(),
                            fe.Margin().Left, fe.Margin().Top, fe.Margin().Right, fe.Margin().Bottom,
                            static_cast<int>(fe.HorizontalAlignment()));
                    } else if (type == L"Taskbar.TaskbarBackground") {
                        g_taskbarBackground = fe;
                        Log(L"FOUND TaskbarBackground actual=%.1fx%.1f", fe.ActualWidth(), fe.ActualHeight());
                    } else if (type == L"SystemTray.SystemTrayFrame") {
                        g_trayFrame = fe;
                        Log(L"FOUND SystemTrayFrame actual=%.1fx%.1f", fe.ActualWidth(), fe.ActualHeight());
                    } else if (type.find(L"Taskbar.") == 0 || type.find(L"SystemTray.") == 0 ||
                               type == L"Grid" || type == L"Border") {
                        Log(L"%ls name=%ls actual=%.1fx%.1f", type.c_str(),
                            fe.Name().c_str(), fe.ActualWidth(), fe.ActualHeight());
                    }
                }
            }
        } catch (...) {
            Log(L"OnVisualTreeChange exception hr=%08X", winrt::to_hresult());
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnElementStateChanged(
        InstanceHandle, VisualElementState, LPCWSTR) noexcept override
    {
        return S_OK;
    }

    winrt::com_ptr<IXamlDiagnostics> m_diag;
};

template <class T>
struct SimpleFactory : winrt::implements<SimpleFactory<T>, IClassFactory, winrt::non_agile>
{
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        if (outer) return CLASS_E_NOAGGREGATION;
        try {
            *ppv = nullptr;
            return winrt::make<T>().as(riid, ppv);
        } catch (...) {
            return winrt::to_hresult();
        }
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL) noexcept override { return S_OK; }
};

class AoyuonTAP : public winrt::implements<AoyuonTAP, IObjectWithSite, winrt::non_agile>
{
public:
    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* site) override
    {
        try {
            if (g_watcher) {
                g_watcher->Unadvise();
                g_watcher = nullptr;
            }
            if (site) {
                winrt::com_ptr<IUnknown> siteRef;
                siteRef.copy_from(site);
                m_site = siteRef;
                // Decrease the refcount InitializeXamlDiagnosticsEx added.
                FreeLibrary(g_module);
                g_watcher = winrt::make_self<VisualTreeWatcher>(siteRef);
                Log(L"SetSite ok");
            } else {
                Log(L"SetSite null");
            }
            return S_OK;
        } catch (...) {
            HRESULT hr = winrt::to_hresult();
            Log(L"SetSite exception hr=%08X", hr);
            return hr;
        }
    }

    HRESULT STDMETHODCALLTYPE GetSite(REFIID riid, void** ppv) noexcept override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (m_site) return m_site.as(riid, ppv);
        return E_NOTIMPL;
    }

private:
    winrt::com_ptr<IUnknown> m_site;
};

extern "C" __declspec(dllexport) HRESULT STDAPICALLTYPE DllGetClassObject(
    REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    if (rclsid != CLSID_AoyuonTAP) return CLASS_E_CLASSNOTAVAILABLE;
    try {
        *ppv = nullptr;
        return winrt::make<SimpleFactory<AoyuonTAP>>().as(riid, ppv);
    } catch (...) {
        return winrt::to_hresult();
    }
}

extern "C" __declspec(dllexport) HRESULT STDAPICALLTYPE DllCanUnloadNow()
{
    return g_watcher ? S_FALSE : S_OK;
}

static DWORD WINAPI InitThread(LPVOID)
{
    Sleep(150);
    Log(L"payload attached module=%p", g_module);

    wchar_t location[MAX_PATH]{};
    if (!GetModuleFileNameW(g_module, location, MAX_PATH)) {
        Log(L"GetModuleFileNameW failed %u", GetLastError());
        return 0;
    }
    Log(L"tap path=%ls", location);

    HMODULE wux = LoadLibraryExW(L"Windows.UI.Xaml.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!wux) {
        Log(L"LoadLibrary Windows.UI.Xaml.dll failed %u", GetLastError());
        return 0;
    }
    using PFN_IXDE = HRESULT(WINAPI*)(PCWSTR, DWORD, PCWSTR, PCWSTR, CLSID, IUnknown*);
    auto ixde = reinterpret_cast<PFN_IXDE>(GetProcAddress(wux, "InitializeXamlDiagnosticsEx"));
    if (!ixde) {
        Log(L"InitializeXamlDiagnosticsEx not found");
        return 0;
    }

    HRESULT hr = E_FAIL;
    for (int i = 1; i <= 10000; ++i) {
        wchar_t name[64];
        swprintf(name, 64, L"VisualDiagConnection%d", i);
        hr = ixde(name, GetCurrentProcessId(), L"", location, CLSID_AoyuonTAP, nullptr);
        if (hr != HRESULT_FROM_WIN32(ERROR_NOT_FOUND)) {
            Log(L"InitializeXamlDiagnosticsEx connection=%ls hr=%08X", name, hr);
            break;
        }
    }
    if (hr == HRESULT_FROM_WIN32(ERROR_NOT_FOUND)) {
        Log(L"InitializeXamlDiagnosticsEx exhausted connections");
    }

    HANDLE cmdThread = CreateThread(nullptr, 0, CommandThread, nullptr, 0, nullptr);
    if (cmdThread) {
        CloseHandle(cmdThread);
    } else {
        Log(L"CreateThread command failed %u", GetLastError());
    }
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        // Pin the module: XAML keeps calling into this DLL for the lifetime of
        // the taskbar, and the TAP ref is dropped by SetSite.
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN |
                                    GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                                reinterpret_cast<LPCWSTR>(&DllMain), &g_module)) {
            g_module = inst;
        }
        DisableThreadLibraryCalls(inst);
        HANDLE thread = CreateThread(nullptr, 0, InitThread, nullptr, 0, nullptr);
        if (thread) CloseHandle(thread);
    }
    return TRUE;
}
