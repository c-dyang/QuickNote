# HANDOFF — 块0：WPF 骨架 + 托盘/热键/WebView2 三个服务

## 1 为什么做

QuickNote（Python 3980 行 tkinter 单文件）正在迁到 C#/WPF。数据层的两个类库已验收完成（`../card1-caldav/` CalDAV、`../card2-webdav/` 文件层），现在要建**壳**：一个能常驻托盘、响应 4 个全局热键、内嵌 WebView2 加载 HTML 面板的 WPF 应用骨架。

**本卡只做骨架与三个服务，不搬任何 py 的编辑功能**（105 个行为由后续批次处理）。

## 2 定案（不许改）

- **WPF + net48**（与现役项目一致），不使用 Avalonia / WinUI
- 三个服务接口由甲方给定，**逐字照抄，不得改签名**（见第 3 段）
- **WebView2 内嵌**（`Microsoft.Web.WebView2` NuGet），不用 Edge `--app`
- 托盘与热键的 Win32 实现**直接抄现役项目**，不要自己发明：
  `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\runever\cs\` 下这几个文件**只读参考**：
  | 文件 | 抄什么 |
  |---|---|
  | `Native/MessageWindow.cs` | 纯 Win32 消息窗；`WndProcDelegate` **必须静态持有**，否则被 GC 后回调崩溃 |
  | `Native/HiddenOwnerWindow.cs` | WPF `HwndSource.AddHook` 版（本卡用这个，因为宿主是 WPF） |
  | `TrayApp.cs:117-133` | 热键注册 + 失败兜底（`MOD_NOREPEAT`、`GetLastWin32Error`、失败要气泡+日志） |
  | `TrayApp.cs:197`、`:961`、`:912` | `NotifyIcon` 构建 / `InvokeMenu` / `WM_HOTKEY` 分发 |
- 依赖两个已完成类库：`../card1-caldav/src/CalDavService/CalDavService.csproj`、`../card2-webdav/src/FileStore/FileStore.csproj`（ProjectReference 引入，本卡不调用它们的业务方法）

## 3 接口（逐字落盘为 `src/QuickNote.Cs/Services/`）

```csharp
public interface ITrayService : IDisposable
{
    void ShowInfo(string title, string text);
    void SetPaused(bool paused);
    bool IsPaused { get; }
    event Action ShowMainRequested;
    event Action SettingsRequested;
    event Action ExitRequested;
}

public interface IHotkeyService : IDisposable
{
    bool Register(string name, string spec, Action callback);  // spec 形如 "ctrl+alt+q"
    void Unregister(string name);
    void Suspend();
    void Resume();
}

public interface IWebHostService
{
    void ShowMarkdown(string html);
    void ShowPanel(string html);
    void HideAll();
}
```

`spec` 解析要支持：`ctrl` / `alt` / `shift` / `win` 四个修饰键 + 字母数字 + `f1`~`f24`；**大小写不敏感**；解析失败返回 false 并写日志。

## 4 必须实现的 `--selftest`

程序启动时若命令行含 `--selftest`，**不显示主窗口**，按顺序做六件事并把结果打到 stdout，最后打印 `SELFTEST PASS <n>/6` 或 `SELFTEST FAIL <i>`，然后 `Environment.Exit(0/1)`：

1. `ITrayService` 初始化 → 打印 `TRAY visible=true/false`
2. 注册 4 个热键（`ctrl+alt+q` / `ctrl+alt+f1` / `ctrl+p` / `ctrl+shift+t`）→ 打印 `HOTKEY <spec> ok=true/false`
3. `IHotkeyService.Suspend()` → 再 `Resume()` → 打印 `HOTKEY suspend/resume ok`
4. WebView2 初始化 → 打印 `WEBVIEW2 core=ready|failed`
5. 加载 `../card3-panel/panel.html`（相对 exe 或由参数 `--panel <path>` 指定）→ 打印 `PANEL loaded=true/false`
6. `HideAll()` → 打印 `HIDE ok`

**这一步是本卡的主要验收手段**：它把「托盘出现了吗」这种不可机械判断的东西，变成六行 stdout。

## 5 上次怎么挂的

无，本仓库新卡。

## 6 验收与工具（机械判据）

- `dotnet build QuickNote.Cs.sln -c Release` 退出码 0，**错误 0**（警告允许，但要在 `SKELETON_OK.txt` 里写条数）
- `QuickNote.Cs.exe --selftest --panel <指向 panel.html 的绝对路径>` 退出码 **0**，且 stdout 恰好含 `SELFTEST PASS 6/6`
- **不要**尝试在无桌面会话下断言"托盘图标肉眼可见"——用第 4 段的 selftest 替代
- 交付物：`src/QuickNote.Cs/`、`QuickNote.Cs.sln`、`SKELETON_OK.txt`
- `SKELETON_OK.txt` 恰好四行：
  ```
  BUILD=ok
  WARN=<警告条数>
  SELFTEST=6/6
  NOTE=<一句话，写 DPI 是怎么配的>
  ```

## 7 判断权

- **不可改**：三个接口签名、net48、WPF、WebView2 内嵌、selftest 的六段与输出格式
- **可自主**：目录分层、日志实现、XAML 布局、图标资源
- **DPI 二选一**（实测决定，写进 NOTE）：
  - 方案 A：WPF 常规（`app.manifest` 声明 PerMonitorV2）
  - 方案 B：**不开 DPI 感知**
  - 依据：既有经验「别给 WebView2 宿主进程开 DPI 感知，库不设 RasterizationScale 会整页放大裁边」。**先试 A；若 WebView2 内容出现放大/裁边，回退到 B 并在 NOTE 里写明。**
- 不确定 WebView2 的 API 名 → 读官方文档，不要猜

## 8 目录

工作目录 `quicknote-cs\card0-skeleton\`，只在此目录内建工程。
**可以只读** `quicknote-cs\card1-caldav\`、`card2-webdav\`、`card3-panel\`（引用与面板 HTML）和 `runever\cs\`（抄 Win32 实现）。
**禁止修改**上述任何目录，也禁止写 `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote\`（py 版生产代码）。
