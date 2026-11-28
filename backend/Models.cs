namespace AoyuonDock.Backend;

public sealed record ScreenInfo(int Width, int Height);

public sealed record TaskbarRect(int X, int Y, int Width, int Height);

public sealed record TaskbarInfo(long Hwnd, TaskbarRect Rect, uint Dpi, string Edge);

public sealed record SystemEntry(string Id, string Name, string Kind);

public sealed record PinnedItem(
    string Id,
    string Name,
    string Target,
    string Arguments,
    string? Aumid,
    string State,
    IReadOnlyList<string> RunningWindowIds);

public sealed record RunningWindow(
    string Id,
    long Hwnd,
    uint Pid,
    string ProcessName,
    string? Path,
    string Title,
    string? Aumid,
    string? PinnedId,
    bool Foreground);

public sealed record Counts(
    int Pinned,
    int PinnedRunning,
    int PinnedOnly,
    int Running,
    int RunningUnpinned,
    int System);

public sealed record TaskbarSnapshot(
    DateTimeOffset GeneratedAt,
    ScreenInfo Screen,
    TaskbarInfo Taskbar,
    IReadOnlyList<SystemEntry> System,
    IReadOnlyList<PinnedItem> Pinned,
    IReadOnlyList<RunningWindow> Running,
    Counts Counts);
