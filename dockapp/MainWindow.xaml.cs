using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Storage.Streams;
using WinRT.Interop;
using DrawingIcon = System.Drawing.Icon;
using DrawingImageFormat = System.Drawing.Imaging.ImageFormat;
using XamlImage = Microsoft.UI.Xaml.Controls.Image;

namespace DockApp;

public sealed partial class MainWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int SW_HIDE = 0;
    private const int SW_RESTORE = 9;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint WM_GETICON = 0x007F;
    private const int ICON_BIG = 1;
    private const int ICON_SMALL2 = 2;
    private const int GCLP_HICON = -14;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom,
        int width, int height);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
        ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern IntPtr GetClassLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags,
        StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const byte VK_LWIN = 0x5B;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private readonly DispatcherTimer _taskbarTimer;
    private readonly DispatcherTimer _clockTimer;
    private readonly HashSet<string> _pinnedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seenProcessPaths = new(StringComparer.OrdinalIgnoreCase);
    private long _tick;
    private DesktopCapture? _capture;
    private WriteableBitmap? _liveBitmap;

    public MainWindow()
    {
        App.Log("MainWindow ctor");
        try
        {
            InitializeComponent();
            App.Log("InitializeComponent done");
            try
            {
                var localBackdrop = Path.Combine(AppContext.BaseDirectory, "backdrop.png");
                if (!File.Exists(localBackdrop))
                    localBackdrop = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "AoyuonDock", "backdrop.png");
                if (File.Exists(localBackdrop))
                {
                    BackdropImage.Source = new BitmapImage(new Uri(localBackdrop));
                    App.Log("local backdrop: " + localBackdrop);
                }
            }
            catch (Exception ex)
            {
                App.Log("backdrop load failed: " + ex.Message);
            }

            var hwnd = WindowNative.GetWindowHandle(this);
            App.Log($"hwnd={hwnd}");
            if (Environment.GetEnvironmentVariable("AOYUON_NO_WDA") != "1")
            {
                var excluded = SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
                App.Log($"capture exclude={excluded}");
            }
            else App.Log("capture exclude skipped (debug)");

            var appWindow = AppWindow;
            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
            }
            App.Log("presenter done");

            // 1230x96 physical pixels at the bottom centre of a 2560x1440 display.
            appWindow.MoveAndResize(new RectInt32(590, 1314, 1380, 120));
            App.Log("MoveAndResize done");

            var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            App.Log("topmost done");

            var rgn = CreateRoundRectRgn(2, 2, 1378, 118, 38, 38);
            SetWindowRgn(hwnd, rgn, true);
            App.Log("region done");
            Activated += (_, _) => ApplyBorderlessFrame();

            if (Environment.GetEnvironmentVariable("AOYUON_STATIC") == "1")
            {
                App.Log("live capture skipped (debug static)");
                return;
            }
            _liveBitmap = new WriteableBitmap(1380, 120);
            BackdropImage.Source = _liveBitmap;
            _capture = new DesktopCapture(590, 1314, 1380, 120);
            _capture.FrameReady += (pixels, stride) =>
            {
                var copy = new byte[pixels.Length];
                System.Buffer.BlockCopy(pixels, 0, copy, 0, pixels.Length);
                DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        using var stream = _liveBitmap.PixelBuffer.AsStream();
                        stream.Write(copy, 0, copy.Length);
                        _liveBitmap.Invalidate();
                    }
                    catch (Exception ex) { App.Log("live frame failed: " + ex.Message); }
                });
            };
            _capture.Failed += msg => App.Log("capture failed: " + msg);
            _capture.Start();
            App.Log("live capture started");

            _taskbarTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _taskbarTimer.Tick += (_, _) =>
            {
                var tray = FindWindow("Shell_TrayWnd", null);
                var ok = tray != IntPtr.Zero && ShowWindow(tray, SW_HIDE);
                _tick++;
                if (_tick % 20 == 0) App.Log($"tick={_tick} tray={tray} hide={ok}");
            };
            _taskbarTimer.Start();

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => UpdateClock();
            _clockTimer.Start();
            UpdateClock();
            App.Log("timers started");

            DockGlass.RightTapped += (_, e) =>
            {
                var menu = new MenuFlyout();
                var exit = new MenuFlyoutItem { Text = "Exit Aoyuon Dock" };
                exit.Click += (_, _) => Close();
                menu.Items.Add(exit);
                menu.ShowAt(DockGlass, e.GetPosition(DockGlass));
            };

            Closed += (_, _) =>
            {
                App.Log("Closed");
                _taskbarTimer.Stop();
                _clockTimer.Stop();
                _capture?.Dispose();
                _capture = null;
                var tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero)
                {
                    var r1 = ShowWindow(tray, SW_RESTORE);
                    var r2 = ShowWindow(tray, 5);
                    var r3 = SetWindowPos(tray, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0040);
                    App.Log($"restore tray={tray} show={r1}/{r2} pos={r3}");
                }
            };

            _ = LoadPinnedAppsAsync();
        }
        catch (Exception ex)
        {
            App.Log("MainWindow exception: " + ex);
            throw;
        }
    }

    private void ApplyBorderlessFrame()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        int borderNone = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(hwnd, 34, ref borderNone, sizeof(int));
        int corner = 2;
        DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
        var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("dd/MM");
    }

    private async Task LoadPinnedAppsAsync()
    {
        try
        {
            AddStartButton();

            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            App.Log("pinned dir: " + dir + " exists=" + Directory.Exists(dir));
            if (Directory.Exists(dir))
            {
                foreach (var lnk in Directory.GetFiles(dir, "*.lnk").OrderBy(p => p))
                {
                    var target = ResolveShortcutTarget(lnk);
                    if (!string.IsNullOrEmpty(target))
                        _pinnedPaths.Add(target);

                    var bitmap = await LoadShortcutIconAsync(lnk, target);
                    if (bitmap is null)
                    {
                        App.Log("icon failed: " + lnk);
                        continue;
                    }

                    AddIcon(bitmap, Path.GetFileNameWithoutExtension(lnk), () =>
                    {
                        try { Process.Start(new ProcessStartInfo(lnk) { UseShellExecute = true }); }
                        catch (Exception ex) { App.Log("launch failed: " + ex.Message); }
                    });
                }
            }

            App.Log("pinned icons loaded: " + IconPanel.Children.Count);
            await LoadRunningAppsAsync();
        }
        catch (Exception ex)
        {
            App.Log("LoadPinnedApps exception: " + ex);
        }
    }

    private async Task LoadRunningAppsAsync()
    {
        try
        {
            var windows = new List<(IntPtr Hwnd, string Title, string Path)>();
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || GetWindowTextLength(hwnd) == 0) return true;
                if (GetWindow(hwnd, 4) != IntPtr.Zero) return true;

                var cls = new StringBuilder(256);
                GetClassName(hwnd, cls, cls.Capacity);
                var className = cls.ToString();
                if (className is "Shell_TrayWnd" or "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow")
                    return true;

                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == (uint)Process.GetCurrentProcess().Id) return true;

                var path = GetProcessPath(pid);
                if (string.IsNullOrEmpty(path)) return true;
                if (_pinnedPaths.Contains(path)) return true;
                if (!_seenProcessPaths.Add(path)) return true;

                var title = new StringBuilder(512);
                GetWindowText(hwnd, title, title.Capacity);
                windows.Add((hwnd, title.ToString(), path));
                return true;
            }, IntPtr.Zero);

            App.Log("running windows: " + windows.Count);
            foreach (var w in windows)
            {
                var hIcon = SendMessage(w.Hwnd, WM_GETICON, (IntPtr)ICON_BIG, IntPtr.Zero);
                if (hIcon == IntPtr.Zero)
                    hIcon = SendMessage(w.Hwnd, WM_GETICON, (IntPtr)ICON_SMALL2, IntPtr.Zero);
                if (hIcon == IntPtr.Zero)
                    hIcon = GetClassLongPtr(w.Hwnd, GCLP_HICON);

                BitmapImage? bitmap = null;
                if (hIcon != IntPtr.Zero)
                    bitmap = await LoadHIconAsync(hIcon, destroy: false);
                if (bitmap is null)
                    bitmap = await LoadIconFromPathAsync(w.Path);

                if (bitmap is null) continue;

                var hwnd = w.Hwnd;
                AddIcon(bitmap, Path.GetFileNameWithoutExtension(w.Path), () =>
                {
                    if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                    SetForegroundWindow(hwnd);
                });
            }
            App.Log("total icons: " + IconPanel.Children.Count);
            if (_selectedIndex < 0 && _iconDecor.Count > 0) SelectIcon(0);
            App.Log($"layout win={AppWindow.Size.Width}x{AppWindow.Size.Height} root={Root.ActualWidth}x{Root.ActualHeight} glass={DockGlass.ActualWidth}x{DockGlass.ActualHeight} icons={IconPanel.ActualWidth} clock={ClockText.ActualWidth} clockvis={ClockText.Visibility}");
        }
        catch (Exception ex)
        {
            App.Log("LoadRunningApps exception: " + ex);
        }
    }

    private void AddIcon(BitmapImage bitmap, string label, Action onClick)
    {
        var image = new XamlImage
        {
            Source = bitmap,
            Width = 24,
            Height = 24,
            Stretch = Stretch.Uniform
        };
        AddDockItem(image, label, onClick);
    }

    private readonly List<(Border Pill, Border Glow)> _iconDecor = new();
    private int _selectedIndex = -1;

    private static RadialGradientBrush MakeGlowBrush()
    {
        var b = new RadialGradientBrush
        {
            Center = new Windows.Foundation.Point(0.5, 0.5),
            GradientOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RadiusX = 0.55,
            RadiusY = 0.55
        };
        b.GradientStops.Add(new GradientStop
        {
            Color = Windows.UI.Color.FromArgb(150, 59, 130, 246),
            Offset = 0
        });
        b.GradientStops.Add(new GradientStop
        {
            Color = Windows.UI.Color.FromArgb(0, 59, 130, 246),
            Offset = 1
        });
        return b;
    }

    private void AddDockItem(UIElement icon, string label, Action onClick)
    {
        var glow = new Border
        {
            Width = 62,
            Height = 56,
            CornerRadius = new CornerRadius(21),
            Background = MakeGlowBrush(),
            Opacity = 0,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var pill = new Border
        {
            Width = 50,
            Height = 52,
            CornerRadius = new CornerRadius(17),
            Background = new SolidColorBrush(Colors.Transparent),
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var text = new TextBlock
        {
            Text = label,
            FontSize = 9,
            MaxWidth = 52,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 226, 236, 255))
        };
        var stack = new StackPanel
        {
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(icon);
        stack.Children.Add(text);

        var grid = new Grid { Width = 56, Height = 64 };
        grid.Children.Add(glow);
        grid.Children.Add(pill);
        grid.Children.Add(stack);

        var button = new Button
        {
            Content = grid,
            Width = 56,
            Height = 64,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(button, label);
        var index = _iconDecor.Count;
        _iconDecor.Add((pill, glow));
        button.Click += (_, _) =>
        {
            SelectIcon(index);
            onClick();
        };
        IconPanel.Children.Add(button);
    }

    private void SelectIcon(int index)
    {
        for (var i = 0; i < _iconDecor.Count; i++)
        {
            var selected = i == index;
            _iconDecor[i].Pill.Background = new SolidColorBrush(selected
                ? Windows.UI.Color.FromArgb(225, 37, 99, 235)
                : Colors.Transparent);
            _iconDecor[i].Glow.Opacity = selected ? 1 : 0;
        }
        _selectedIndex = index;
    }

    private static string ResolveShortcutTarget(string lnk)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            return target.ToString();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task<BitmapImage?> LoadShortcutIconAsync(string lnk, string target)
    {
        var iconPath = !string.IsNullOrEmpty(target) && File.Exists(target) ? target : lnk;
        var info = new SHFILEINFO();
        var result = SHGetFileInfo(iconPath, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_LARGEICON);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;

        try
        {
            return await LoadHIconAsync(info.hIcon, destroy: true);
        }
        finally
        {
            // LoadHIconAsync destroys the handle; nothing else to do here.
        }
    }

    private static async Task<BitmapImage?> LoadIconFromPathAsync(string path)
    {
        var info = new SHFILEINFO();
        var result = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_LARGEICON);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        return await LoadHIconAsync(info.hIcon, destroy: true);
    }

    private static async Task<BitmapImage?> LoadHIconAsync(IntPtr hIcon, bool destroy)
    {
        try
        {
            using var icon = DrawingIcon.FromHandle(hIcon);
            using var bitmap = icon.ToBitmap();
            using var memory = new MemoryStream();
            bitmap.Save(memory, DrawingImageFormat.Png);
            var bytes = memory.ToArray();

            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
            }
            stream.Seek(0);

            var image = new BitmapImage();
            await image.SetSourceAsync(stream);
            return image;
        }
        catch (Exception ex)
        {
            App.Log("LoadHIcon exception: " + ex.Message);
            return null;
        }
        finally
        {
            if (destroy) DestroyIcon(hIcon);
        }
    }

    private static string GetProcessPath(uint pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return string.Empty;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size)
                ? buffer.ToString(0, (int)size)
                : string.Empty;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private void AddStartButton()
    {
        var logo = new Grid { Width = 22, Height = 22 };
        for (var i = 0; i < 4; i++)
        {
            var square = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = 9,
                Height = 9,
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 76, 194, 255)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(i % 2 == 1 ? 13 : 0, i / 2 == 1 ? 13 : 0, 0, 0)
            };
            logo.Children.Add(square);
        }

        AddDockItem(logo, "开始", () =>
        {
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        });
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile,
            int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath,
            int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder ppszFileName);
    }
}
