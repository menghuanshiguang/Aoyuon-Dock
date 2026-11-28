# Aoyuon-Dock Backend

当前用户任务栏数据的只读后端。目标不是“猜一个任务栏”，而是把三组数据分开：

| 组 | 含义 |
| --- | --- |
| `pinned` | 任务栏固定项（`%APPDATA%\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar` 里的快捷方式） |
| `pinned[*].state` | `running` = 固定且当前有可见窗口；`pinned` = 仅固定 |
| `running` | 当前可见的顶层应用窗口，包含 `pinnedId`（若匹配到固定项） |
| `system` | 开始 / 搜索 / 任务视图三个系统槽位 |

匹配固定项和运行窗口的顺序：

1. AppUserModelID 完全相同；
2. 快捷方式目标路径与进程路径相同（大小写不敏感）；
3. File Explorer 的空目标快捷方式按 `explorer.exe` 特判。

没有匹配到的窗口就是 `running` 里的独立项，`pinnedId` 为 `null`。

## 启动

```powershell
cd D:\dsh\Aoyuon-Dock\backend
dotnet build -c Release
dotnet run -c Release -- --json
dotnet run -c Release -- --check
dotnet run -c Release -- --serve --port 8765
```

直接运行构建产物：

```powershell
backend\bin\Release\net8.0-windows\AoyuonDock.Backend.exe --json
backend\bin\Release\net8.0-windows\AoyuonDock.Backend.exe --serve --port 8765
```

`--check` 校验 ID 唯一性、`state` 与 `runningWindowIds` 的一致性、以及 counts 是否与数组长度一致；返回 0 表示结构自洽。

## HTTP

只监听回环地址，不对外网开放。

```text
GET http://127.0.0.1:8765/api/taskbar
GET http://127.0.0.1:8765/health
```

响应 `Content-Type: application/json; charset=utf-8`，`Cache-Control: no-store`。`--json` 输出同一份结构。

## 返回结构

```json
{
  "generatedAt": "2026-11-28T21:43:38.8948318+08:00",
  "screen": { "width": 2560, "height": 1440 },
  "taskbar": {
    "hwnd": 2359764,
    "rect": { "x": 0, "y": 1368, "width": 2560, "height": 72 },
    "dpi": 144,
    "edge": "bottom"
  },
  "system": [
    { "id": "system:start", "name": "开始", "kind": "start" },
    { "id": "system:search", "name": "搜索", "kind": "search" },
    { "id": "system:taskview", "name": "任务视图", "kind": "taskview" }
  ],
  "pinned": [
    {
      "id": "pin:00225f08e970",
      "name": "File Explorer",
      "target": "C:\\Windows\\explorer.exe",
      "arguments": "",
      "aumid": "Microsoft.Windows.Explorer",
      "state": "running",
      "runningWindowIds": ["win:2d0eec", "win:580df8", "win:10a0928"]
    }
  ],
  "running": [
    {
      "id": "win:2d0eec",
      "hwnd": 2952940,
      "pid": 10744,
      "processName": "explorer",
      "path": "C:\\Windows\\explorer.exe",
      "title": "release - 文件资源管理器",
      "aumid": "Microsoft.Windows.Explorer",
      "pinnedId": "pin:00225f08e970",
      "foreground": false
    }
  ],
  "counts": {
    "pinned": 7,
    "pinnedRunning": 3,
    "pinnedOnly": 4,
    "running": 9,
    "runningUnpinned": 4,
    "system": 3
  }
}
```

字段说明：

- `pinned[*].runningWindowIds` 可能包含多个窗口（例如多个 File Explorer 窗口归到同一个固定项）。
- `running` 是窗口级数据，不是进程级数据；同一进程多个窗口会出现多条。
- `foreground` 只标记 `GetForegroundWindow()` 返回的那个窗口。
- `hwnd` 在 JSON 里是十进制数字；进程重启后会变化，不要把 `win:<hwnd>` 当永久 ID。
- `pin:<hash>` 由名称、目标路径、AUMID 计算，任务栏固定项不变时稳定。

## 窗口过滤

读取的是“任务栏会关心的窗口”：

- `IsWindowVisible` 为真；
- 没有 owner；
- 标题非空；
- 不是 `WS_EX_TOOLWINDOW`；
- 不被 DWM cloak；
- 排除 `Shell_TrayWnd` / `Progman` / `WorkerW` / `ApplicationFrameWindow` / `Windows.UI.Core.CoreWindow` / `#32770`；
- 排除 `ApplicationFrameHost`、`TextInputHost` 进程。

这是任务栏窗口的常用启发式，不读取 `Taskbar.View.dll` 的 XAML 内部树。

## 限制

- `pinned` 顺序来自固定目录的枚举顺序，不保证等于任务栏显示顺序。
- `system` 是系统槽位声明，不检测每个槽位当前是否可见。
- UWP 固定项可能没有目标路径，只能靠 AUMID 匹配；AUMID 读不到时会落到“仅固定”。
- 悬浮工具栏、覆盖层、对话框可能被过滤掉，也可能被计入；这是启发式结果。
- 服务只绑定 `127.0.0.1`，没有鉴权，不要暴露到公网。
