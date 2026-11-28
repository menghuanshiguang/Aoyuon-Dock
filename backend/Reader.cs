using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace AoyuonDock.Backend;

public static class TaskbarReader
{
    private static readonly string[] WindowClassBlacklist =
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW",
        "Windows.UI.Core.CoreWindow", "ApplicationFrameWindow", "#32770"
    };

    private static readonly string[] ProcessBlacklist =
    {
        "ApplicationFrameHost", "TextInputHost"
    };

    private sealed record PinnedFile(
        string Id,
        string Name,
        string Target,
        string Arguments,
        string? Aumid,
        string NormalizedTarget);

    public static TaskbarSnapshot Read()
    {
        var screen = new ScreenInfo(
            Native.GetSystemMetrics(Native.SM_CXSCREEN),
            Native.GetSystemMetrics(Native.SM_CYSCREEN));

        var shell = Native.FindWindowW("Shell_TrayWnd", null);
        var taskbarRect = new TaskbarRect(0, 0, 0, 0);
        var dpi = 96u;
        var edge = "unknown";
        if (shell != IntPtr.Zero)
        {
            Native.GetWindowRect(shell, out var rect);
            taskbarRect = new TaskbarRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            dpi = Native.GetDpiForWindow(shell);
            if (rect.Bottom >= screen.Height - 2) edge = "bottom";
            else if (rect.Top <= 2) edge = "top";
            else if (rect.Left <= 2) edge = "left";
            else if (rect.Right >= screen.Width - 2) edge = "right";
        }

        var pinnedFiles = ReadPinnedFiles();
        var windows = ReadWindows();
        var foreground = Native.GetForegroundWindow();

        var running = new List<RunningWindow>(windows.Count);
        foreach (var window in windows)
        {
            var match = pinnedFiles.FirstOrDefault(p => Matches(p, window));
            running.Add(new RunningWindow(
                Id: "win:" + window.Hwnd.ToString("x"),
                Hwnd: window.Hwnd.ToInt64(),
                Pid: window.Pid,
                ProcessName: window.ProcessName,
                Path: window.Path,
                Title: window.Title,
                Aumid: window.Aumid,
                PinnedId: match?.Id,
                Foreground: window.Hwnd == foreground));
        }

        var pinned = pinnedFiles.Select(p =>
        {
            var ids = running.Where(r => r.PinnedId == p.Id).Select(r => r.Id).ToArray();
            return new PinnedItem(
                Id: p.Id,
                Name: p.Name,
                Target: p.Target,
                Arguments: p.Arguments,
                Aumid: p.Aumid,
                State: ids.Length > 0 ? "running" : "pinned",
                RunningWindowIds: ids);
        }).ToArray();

        var system = new[]
        {
            new SystemEntry("system:start", "开始", "start"),
            new SystemEntry("system:search", "搜索", "search"),
            new SystemEntry("system:taskview", "任务视图", "taskview")
        };

        var pinnedRunning = pinned.Count(p => p.State == "running");
        var counts = new Counts(
            Pinned: pinned.Length,
            PinnedRunning: pinnedRunning,
            PinnedOnly: pinned.Length - pinnedRunning,
            Running: running.Count,
            RunningUnpinned: running.Count(r => r.PinnedId == null),
            System: system.Length);

        return new TaskbarSnapshot(
            GeneratedAt: DateTimeOffset.Now,
            Screen: screen,
            Taskbar: new TaskbarInfo(shell.ToInt64(), taskbarRect, dpi, edge),
            System: system,
            Pinned: pinned,
            Running: running,
            Counts: counts);
    }

    private static List<PinnedFile> ReadPinnedFiles()
    {
        var result = new List<PinnedFile>();
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");

        if (!Directory.Exists(folder))
            return result;

        foreach (var path in Directory.GetFiles(folder, "*.lnk"))
        {
            try
            {
                var (target, arguments, aumid) = ReadShortcut(path);
                var name = Path.GetFileNameWithoutExtension(path);
                var normalizedTarget = Normalize(target);
                if (normalizedTarget.Length == 0 && name.Contains("Explorer", StringComparison.OrdinalIgnoreCase))
                {
                    target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    normalizedTarget = Normalize(target);
                }

                var key = name + "|" + target + "|" + (aumid ?? "");
                result.Add(new PinnedFile(
                    Id: "pin:" + ShortHash(key),
                    Name: name,
                    Target: target,
                    Arguments: arguments,
                    Aumid: aumid,
                    NormalizedTarget: normalizedTarget));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"pinned read failed: {path}: {ex.Message}");
            }
        }

        return result;
    }

    private static bool Matches(PinnedFile pinned, WindowInfo window)
    {
        if (!string.IsNullOrEmpty(pinned.Aumid) && !string.IsNullOrEmpty(window.Aumid)
            && string.Equals(pinned.Aumid, window.Aumid, StringComparison.OrdinalIgnoreCase))
            return true;

        if (pinned.NormalizedTarget.Length > 0 && window.NormalizedPath.Length > 0
            && string.Equals(pinned.NormalizedTarget, window.NormalizedPath, StringComparison.OrdinalIgnoreCase))
            return true;

        if (pinned.NormalizedTarget.Length == 0
            && pinned.Name.Contains("Explorer", StringComparison.OrdinalIgnoreCase)
            && window.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private sealed record WindowInfo(
        IntPtr Hwnd,
        uint Pid,
        string ProcessName,
        string? Path,
        string NormalizedPath,
        string Title,
        string? Aumid,
        string ClassName);

    private static List<WindowInfo> ReadWindows()
    {
        var result = new List<WindowInfo>();

        Native.EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!Native.IsWindowVisible(hwnd)) return true;
                if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return true;
                if (Native.GetWindowTextLengthW(hwnd) <= 0) return true;
                if ((Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOOLWINDOW) != 0) return true;
                if (Native.IsCloaked(hwnd)) return true;

                var classBuffer = new StringBuilder(256);
                Native.GetClassNameW(hwnd, classBuffer, classBuffer.Capacity);
                var className = classBuffer.ToString();
                if (WindowClassBlacklist.Contains(className, StringComparer.OrdinalIgnoreCase)) return true;

                var titleBuffer = new StringBuilder(1024);
                Native.GetWindowTextW(hwnd, titleBuffer, titleBuffer.Capacity);
                var title = titleBuffer.ToString().Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (title.Length == 0) return true;

                Native.GetWindowThreadProcessId(hwnd, out var pid);
                var path = Native.GetProcessPath(pid);
                var processName = path is null
                    ? SafeProcessName(pid)
                    : Path.GetFileNameWithoutExtension(path);
                if (processName.Length == 0) return true;
                if (ProcessBlacklist.Contains(processName, StringComparer.OrdinalIgnoreCase)) return true;

                string? aumid = null;
                var iid = Native.IID_IPropertyStore;
                if (Native.SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) == 0)
                {
                    try { aumid = Native.ReadAumid(store); }
                    finally { Marshal.ReleaseComObject(store); }
                }

                result.Add(new WindowInfo(
                    Hwnd: hwnd,
                    Pid: pid,
                    ProcessName: processName,
                    Path: path,
                    NormalizedPath: Normalize(path),
                    Title: title,
                    Aumid: aumid,
                    ClassName: className));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"window read failed: {ex.Message}");
            }
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static string SafeProcessName(uint pid)
    {
        try { return Process.GetProcessById((int)pid).ProcessName; }
        catch { return ""; }
    }

    private static (string Target, string Arguments, string? Aumid) ReadShortcut(string path)
    {
        var link = (Native.IShellLinkW)new Native.ShellLink();
        try
        {
            ((Native.IPersistFile)link).Load(path, 0);

            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);

            var arguments = new StringBuilder(1024);
            link.GetArguments(arguments, arguments.Capacity);

            string? aumid = null;
            var iid = Native.IID_IPropertyStore;
            if (Native.SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var store) == 0)
            {
                try { aumid = Native.ReadAumid(store); }
                finally { Marshal.ReleaseComObject(store); }
            }

            return (target.ToString().Trim().Trim('"'), arguments.ToString().Trim(), aumid);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    private static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var value = path.Trim().Trim('"');
            if (value.StartsWith(@"\\?\", StringComparison.Ordinal)) value = value[4..];
            return Path.GetFullPath(value).TrimEnd('\\').ToLowerInvariant();
        }
        catch
        {
            return path.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
        }
    }

    private static string ShortHash(string value)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes)[..12].ToLowerInvariant();
    }
}
