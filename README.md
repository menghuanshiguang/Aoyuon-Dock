# Aoyuon-Dock

把 Windows 11 原生任务栏变成 iOS 26 风格的液态玻璃 Dock。

![Aoyuon-Dock](docs/dock.png)

![原生任务栏与 Aoyuon-Dock 对比](docs/before-after.png)

## v0.2.4 独立悬浮 Dock（新方向）

> v0.2.4 起背景改为 **DXGI Desktop Duplication 实时捕获**（30fps），玻璃采样的是 dock 背后的实时桌面，不再是静态 `backdrop.png`；窗口用 `WDA_EXCLUDEFROMCAPTURE` 排除自身，避免自采样。因此系统截图/截屏工具里看不到这条 dock，这是预期行为。
>
> v0.2.2 的 `dotnet publish` 输出漏掉 `AoyuonDock.pri`，XAML 资源无法加载导致启动崩溃；v0.2.3 改为打包包含 PRI 的 build 输出，已实机管理员启动验证。请使用 v0.2.3，不要再用 v0.2.2。

![Aoyuon-Dock 独立悬浮 Dock](docs/standalone.png)

`dockapp/` 是一个独立的 WinUI3 悬浮 Dock：它不使用系统 `Windows.UI.Composition`
的自定义 effect 白名单，而是直接使用现成的
[LiquidGlassWinUI](https://github.com/luckyelysia/LiquidGlassWinUI) 库
（`LiquidGlassBrush` + 其 native `CustomEffectRuntimeNative.dll`）渲染液态玻璃。
Dock 自己枚举快捷方式与运行窗口、显示图标/时钟，运行时隐藏
`Shell_TrayWnd`，右键 **Exit Aoyuon Dock** 或正常关闭时恢复原生任务栏。

```text
dockapp/
  DockApp.csproj        net8.0-windows10.0.19041, WindowsAppSDK 2.2.0, x64
  MainWindow.xaml       LiquidGlassBrush 916x76, 图标 + 标签 + 选中胶囊/辉光 + 时钟
  MainWindow.xaml.cs    快捷方式图标 / EnumWindows 运行窗口 / 点击激活 / 选中态
  App.xaml.cs          单实例、退出恢复任务栏、日志
  app.manifest         PerMonitorV2 + requireAdministrator
  Assets/backdrop.png  内置渐变背景；可用 exe 旁的 backdrop.png 覆盖
```

构建（本机已验证）：

```bat
D:\dsh\dotnet\dotnet.exe build dockapp\DockApp.csproj -c Release -p:Platform=x64
```

运行 `dockapp\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\AoyuonDock.exe`。
程序带 `requireAdministrator` manifest，会请求 UAC；隐藏/恢复任务栏需要管理员权限。
v0.2.1 起每个图标带标签，选中项显示为蓝色胶囊 + 径向辉光；玻璃仍由
`LiquidGlassBrush` 渲染，没有自写 shader。

本次视觉验证是在未提升权限的预览进程 + PowerShell 手动隐藏任务栏下完成的；
`AoyuonDock.exe` 自带的提升隐藏/恢复路径还需要一次 UAC 交互验证。
当前版本的限制：背景是启动时读取的静态图（exe 旁 `backdrop.png` 或内置渐变），
不随窗口实时变化；没有托盘网络/音量图标；没有图标放大、拖拽排序；仅主屏底部任务栏。

## Backend API（当前优先）

任务栏数据后端在 [`backend/`](backend/README.md)。它只读当前用户的固定项、固定且运行、运行窗口和系统槽位，输出 JSON，并提供本地 HTTP：

```powershell
backend\bin\Release\net8.0-windows\AoyuonDock.Backend.exe --json
backend\bin\Release\net8.0-windows\AoyuonDock.Backend.exe --serve --port 8765
```

```text
GET http://127.0.0.1:8765/api/taskbar
GET http://127.0.0.1:8765/health
```

字段、匹配规则和限制见 [`backend/README.md`](backend/README.md)。

以下为 v0.1.0 的注入式实现（legacy）。

Aoyuon-Dock 不替换任务栏、不新建一个悬浮窗口，而是把 explorer 里现有的
`Taskbar.TaskbarFrame` / `SystemTray.SystemTrayFrame` 直接改成两个玻璃岛：
左边是应用 Dock，右边是托盘。开始按钮、任务按钮、托盘图标、时钟、跳转列表、
Win 键、任务视图仍然是系统原生控件，只是外观和可点击区域被重新塑形。

## 特性

- **两个液态玻璃岛**：应用 Dock（开始 + 任务按钮 + 任务视图）与托盘，左右分离。
- **真实背景模糊**：DWM `DwmEnableBlurBehindWindow` + 自定义 `hRgnBlur`，
  模糊的是壁纸/窗口内容，不是半透明纯色。
- **玻璃层次**：白 tint、顶部高光、四角内侧亮边、底部暗边；tint 可配置。
- **原生交互**：岛内仍是 `MSTaskSwWClass` / `TrayNotifyWnd`，点击、右键菜单、
  跳转列表、托盘弹出、时钟仍由原系统控件处理（本轮只回归了点击、托盘与时钟）。
- **岛外点击穿透**：`SetWindowRgn(Shell_TrayWnd, 两个圆角矩形并集)`，空白区域的
  点击直接落到桌面，不会挡住壁纸上的图标。
- **无后台常驻**：`AoyuonDock.exe` 注入完成后退出；payload 留在 explorer 内，
  直到下次重启 explorer。
- **可恢复**：`--restore` 会还原原始 XAML 画刷、窗口 region 和 DWM blur。

## 快速开始

### 使用 Release

1. 从 [Releases](https://github.com/menghuanshiguang/Aoyuon-Dock/releases) 下载
   `AoyuonDock.exe` 和 `aoyuon_payload.dll`，放在同一个目录。
2. 右键 `AoyuonDock.exe` → **以管理员身份运行**，或直接双击让程序自己请求 UAC。
   默认行为就是 `--dock`。
3. 想恢复原生任务栏，运行：

   ```bat
   AoyuonDock.exe --restore
   ```

> 需要管理员权限。explorer.exe 在本机是 High 完整性级别，非管理员无法
> `OpenProcess(PROCESS_VM_WRITE)` 写入 payload。

explorer 重启或系统重启后 payload 不会保留，需要重新运行 `AoyuonDock.exe`。

### 命令行

```text
AoyuonDock.exe --dock        注入 payload 并应用 Dock（默认）
AoyuonDock.exe --restore     还原原生任务栏
AoyuonDock.exe --broker      常驻管理员进程，从 broker_cmd.txt 接收命令
AoyuonDock.exe --dll <path>  指定 payload DLL
AoyuonDock.exe --help        显示帮助
```

`--broker` 用于开发/调试：管理员进程只启动一次，之后把
`inject <dll>` / `dock` / `restore` / `exit` 写入
`%LOCALAPPDATA%\AoyuonDock\broker_cmd.txt`，不再反复弹 UAC。

## 配置

首次运行会生成：

```text
%LOCALAPPDATA%\AoyuonDock\config.ini
```

```ini
appTint=0.68
trayTint=0.55
tint=0.55
fallback=0
radius=20
height=40
source=0
```

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `appTint` | `0.68` | 应用 Dock 白色 tint 强度，0–1；越大越接近银白玻璃 |
| `trayTint` | `0.55` | 托盘白色 tint 强度，0–1 |
| `radius` | `20` | 玻璃岛圆角（DIP） |
| `height` | `40` | 玻璃岛高度（DIP），任务栏高度 48 DIP |
| `tint` | `0.55` | 旧版 AcrylicBrush 的 tint；当前版本解析但不再参与最终渲染 |
| `fallback` | `0` | 旧版 AcrylicBrush fallback alpha；当前版本解析但不再参与最终渲染 |
| `source` | `0` | 旧版 AcrylicBrush source；当前版本解析但不再参与最终渲染 |

修改后重新执行 `AoyuonDock.exe --restore` 再 `--dock`，或重启 explorer。

日志：

```text
%LOCALAPPDATA%\AoyuonDock\payload.log
%LOCALAPPDATA%\AoyuonDock\broker.log
```

payload 启动时会打印 `FOUND TaskbarFrame ...`，应用时打印
`geom: pill px=... tray px=...` 和 `region: applied`，可用于核对坐标。

## 实现

```text
AoyuonDock.exe (Rust)
  │  OpenProcess + VirtualAllocEx + CreateRemoteThread(LoadLibraryW)
  ▼
explorer.exe
  └─ aoyuon_payload.dll (C++/WinRT)
       ├─ InitializeXamlDiagnosticsEx  → XAML Diagnostics TAP
       ├─ IVisualTreeService3::AdviseVisualTreeChange
       ├─ 找到 Taskbar.TaskbarFrame / SystemTray.SystemTrayFrame
       ├─ 改 XAML：居中、Auto 宽、圆角、tint、rim、shine、隐藏原生底/描边
       ├─ DwmEnableBlurBehindWindow(Shell_TrayWnd, 两个圆角矩形 region)
       └─ SetWindowRgn(Shell_TrayWnd, 两个圆角矩形并集)
```

关键点：

1. **不移动/不缩放 `Shell_TrayWnd`**。任务栏窗口仍是全宽 2560×72，
   只是用 `SetWindowRgn` 把可见区域裁成两个岛；原生任务栏的布局、DPI、
   自动隐藏逻辑不需要重写。
2. **DWM blur 的 region 就是两个岛**。`DwmEnableBlurBehindWindow` 的
   `hRgnBlur` 只覆盖 Dock 和托盘，所以岛外不会有整条模糊带。
3. **XAML 只改视觉属性**：`TaskbarFrame` 改成居中/Auto 宽，
   `TaskbarBackground` 的内部 `Grid` 设 `CornerRadius`、白色 tint、
   `BackgroundFill` 作为顶部高光，`BackgroundStroke` 作为内侧 rim。
4. **点击穿透由 window region 负责**，不是 XAML `IsHitTestVisible`。
   岛外像素不属于窗口，鼠标直接落到桌面。
5. **还原**：payload 在第一次应用前保存原始画刷/可见性，`--restore`
   按保存值还原，并 `SetWindowRgn(hwnd, nullptr)` + 关闭 DWM blur。

### 为什么不是 Vulkan 覆盖层

最初的方向是 Rust + Vulkan 独立覆盖层。评估后放弃了：覆盖层需要额外一个
透明、置顶、点击穿透的窗口，还要处理与任务栏 XAML/DWM 的 z-order、hover、
跳转列表、托盘弹出和拖拽；这些交互要么重写，要么转发给原任务栏。
现在的方案让 explorer 自己的合成器画玻璃，DWM 提供真实背景模糊，
只增加少量 XAML 属性修改、窗口 region 与 DWM 调用，运行时没有额外
渲染循环（只有一个 400ms 的命令文件轮询）。Rust 用于注入器/CLI，
C++/WinRT 用于 XAML 互操作。

## 从源码构建

### 依赖

- Windows 11 x64
- Rust **GNU** 工具链（本机验证 1.97.1）：

  ```powershell
  rustup toolchain install stable-x86_64-pc-windows-gnu
  ```

- MinGW-w64 g++ 15.2（本机 `C:\mingw64`）
- C++/WinRT 头文件。本机使用 Windhawk 自带的编译器头：

  ```text
  C:\Program Files\Windhawk\Compiler\include
  ```

  其中包含 `winrt/`、`xamlom.h`、`windows.ui.xaml.hosting.desktopwindowxamlsource.h`。
  没有 Windhawk 时，也可以安装 Visual Studio 的 C++/WinRT 与 Windows SDK，
  把 `build.ps1` 里的 `$windhawkInc` 改成对应 include 路径；MSVC 构建未在本机验证。

### 构建

PowerShell：

```powershell
.\build.ps1
```

MSYS2 / Git Bash：

```bash
./build.sh
```

产物：

```text
dist/AoyuonDock.exe
dist/aoyuon_payload.dll
```

如果 `dist/aoyuon_payload.dll` 正被 explorer 加载，链接会报
`Permission denied`。先 `AoyuonDock.exe --restore`，再重启 explorer，
或把输出改成新文件名后重新注入。

### 目录

```text
crates/aoyuondock/src/main.rs   Rust CLI / 注入器 / broker
payload/aoyuon_payload.cpp      C++/WinRT XAML payload
docs/                           截图
build.ps1 / build.sh            构建脚本
```

## 已知限制

- 本机验证环境：Windows 11 build **26200.9974**，2560×1440 @ **150%**，
  原生任务栏；StartAllBack 已安装但其“增强型经典任务栏”开关处于关闭状态，
  本项目不依赖、也不针对 StartAllBack。其他 build、缩放比例、分辨率
  可能改变 XAML 名称或 DIP 尺寸。
- 只处理主任务栏（`Shell_TrayWnd`），且任务栏需在屏幕底部。多显示器副任务栏
  （`Shell_SecondaryTrayWnd`）尚未处理。
- 任务栏自动隐藏未测试；region 计算假设任务栏在底部且可见。
- 没有图标放大/悬停动画。当前是静态玻璃形状，原生 hover/选中态保留。
- 任务栏 XAML 来自 `Taskbar.View.dll`，Windows 功能更新可能改元素名。
  如果日志没有 `FOUND TaskbarFrame`，说明该 build 的树结构变了。
- payload 被 pin 在 explorer 内，`--restore` 只还原外观，不卸载 DLL；
  完全清除需要重启 explorer 或重新登录。
- 首次运行必须过 UAC；`--broker` 之后可复用管理员进程。

## 故障排查

| 现象 | 检查 |
| --- | --- |
| `inject failed: OpenProcess failed: 5` | 没有管理员权限；右键以管理员身份运行 |
| 日志没有 `FOUND TaskbarFrame` | 该 Windows build 的 XAML 树名称变化；看 `payload.log` 的 dump |
| 任务栏变成整条灰色 | 旧版本留下的 XAML 画刷；`--restore` 后重启 explorer，再重新 `--dock` |
| 岛外仍挡住桌面点击 | 确认 `region: applied`；`SetWindowRgn` 是否成功 |
| 托盘没有玻璃 | 确认 `geom: tray px=...` 和 `tray: styled panel` |

## 参考与致谢

- 视觉参考：[Vialibrex/FlClash](https://github.com/Vialibrex/FlClash)、
  [chen08209/prism_ui](https://github.com/chen08209/prism_ui) 的 iOS 液态玻璃底栏。
- 任务栏 XAML / WinRT 逆向知识：
  [ramensoftware/windhawk-mods](https://github.com/ramensoftware/windhawk-mods)
  的 `windows-11-taskbar-styler.wh.cpp`、`taskbar-dock-animation.wh.cpp`、
  `dynamicdock.wh.cpp`（GPL-3.0）。
- 圆角 region 思路：[RoundedTB](https://github.com/torchgm/RoundedTB)。
- 本项目没有在运行时依赖 Windhawk、StartAllBack 或 RoundedTB。

## License

GPL-3.0-or-later。见 [LICENSE](LICENSE)。
