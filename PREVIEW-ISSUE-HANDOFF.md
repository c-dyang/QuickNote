# QuickNote C# 版：预览面板「纵向不铺满」问题交接（求外部诊断）

> 日期：2026-11-28　｜　代码仓：https://github.com/c-dyang/QuickNote （分支 `cs-rewrite`）
> 关键词：WPF / .NET Framework 4.8 / 预览面板 / FlowDocument / WebView2 / 最大化后内容不铺满
> 一句话：**同一扇窗格里，预览内容的白色区域永远只占中间一段，上下露出宿主背景灰；拖分割条宽度会重排，纵向永远不跟。**

---

## 1. 现象（可复现）

- 环境：Windows 10 IoT LTSC 19044（HTPC，远程 RDP 会话，DPR 1.25）与 Windows 11 24H2（实体机），两者都复现。
- 步骤：打开 QuickNote → 打开任意 `.md` → 工具栏「预览」（或 `Ctrl+P`）→ 拉大窗口 / 最大化。
- 结果：预览列（窗格最右侧，宽约 480 DIP）里，**白色内容区只占中间一段**（约 1000 px 高），上下各露出约 400–500 px 的宿主灰（`#FAFAFA`，即 `ApplicationBackgroundBrush`）。
- 反证：内容文字本身渲染正确、排版正确、滚动也正常；**宽度方向完全正常**（拖分割条会重排）。

像素实证（本机截图 3858×2128，最大化后；沿预览列中线 `x=3500` 竖向采样）：

```
y   50 …  470  → RGB(250,250,250)   宿主灰
y  700 … 1500  → RGB(255,255,255)   白色内容区
y 1600 … 2110  → RGB(250,250,250)   宿主灰
```

---

## 2. 已经排除的假设（每条都做过实验，不是推测）

| # | 假设 | 做法 | 结果 |
|---|---|---|---|
| 1 | 预览 HTML/CSS 不铺满（页面问题） | 把生成预览用的同一套 CSS 抽成独立 html，用 `msedge --headless=new --window-size=1200,800 --screenshot` 渲染 | **整屏纯白、无灰带** ⇒ CSS 无罪 |
| 2 | WebView2 子窗口（HwndHost）不跟父窗口 | 加 Win32 `EnumChildWindows` + `SetWindowPos` 把子窗口铺满；日志打 `host=WxH childCount=N child0=WxH` | 日志显示 `child0 == host`（如 675×875）⇒ 子窗口已被撑满，问题不在窗口尺寸 |
| 3 | 最大化时 WPF 布局回调不触发 | 在自身 HWND 上挂 `HwndSourceHook`，处理 `WM_SIZE(0x5)` / `WM_WINDOWPOSCHANGED(0x47)`，立即 + `Dispatcher` 延后各同步一次；并挂 `Window.StateChanged` + 180ms 定时再同步 | 仍然不铺满 |
| 4 | 视觉托管能绕开 airspace | 升级 `Microsoft.Web.WebView2` 1.0.2592.51 → 1.0.4370.26，控件换成 `WebView2CompositionControl`（无独立 HWND） | 内容**偏移更严重**（与 WebView2Feedback #5398「bounds/ParentWindow 不随父窗口更新」描述一致） |
| 5 | 外部进程预览壳（`SetParent` 别人的窗口） | 自研 `preview.exe`（Go+WebView2）以 `--embed-hwnd` 嵌入，WPF 侧用 `HwndHost` 造子窗口当父 | 内容正确但**只占中间一条**；`child0 == host` 已证；在 previewer 里补 `w.SetSize()` 强制 `PutBounds` 也无效 |
| 6 | **是不是根本就有浏览器参与** | 上一版直接改成 **MdXaml**（`MarkdownScrollViewer`，`FlowDocumentScrollViewer` 子类，**纯 WPF、零 HWND、零浏览器**），`Viewer.Markdown = md` | **同样只占中间一段**（就是上面第 1 节的像素实证）⇒ 与 Edge/WebView2/previewer 全部无关 |

### 6 号实验是本次交接的关键
去掉所有浏览器与子窗口后现象不变，说明病根在 **WPF 布局/文档区**，不在渲染器：

- 白色内容区高度 ≈ FlowDocument 文档自身需要的高度（并不跟随可用高度）
- 上下露出的灰 = 宿主 `ApplicationBackgroundBrush`
- 换句话说：**“内容区没被要求撑满可用高度”**，而不是“被裁掉了”

---

## 3. 相关代码位置（都在 `cs-rewrite` 分支）

| 文件 | 作用 |
|---|---|
| `card0-skeleton/src/QuickNote.Cs/EditorWindow.xaml` | 主区四列：`TreeColumn(240) / EditorColumn(*) / PreviewSplitterColumn(0) / PreviewColumn(0)`；第 4 列里是 `<ContentControl x:Name="PreviewHost" Grid.Column="3" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch"/>`；`RootGrid` 行定义 = `Auto(菜单栏) / *(MainArea) / Auto(搜索条) / Auto(状态栏)` |
| `card0-skeleton/src/QuickNote.Cs/EditorWindow.xaml.cs` | `ShowPreviewPane()` 设列宽：`PreviewSplitterColumn.Width = 6`、`PreviewColumn.Width = new GridLength(EffectivePreviewWidth())`（≥360）；`PreviewHost.Content = pane`；`ClosePreviewPane()` 归 0 并 Dispose |
| `card0-skeleton/src/QuickNote.Cs/Views/PreviewPane.xaml` | 现在：`<Grid Background="White"><md:MarkdownScrollViewer x:Name="Viewer" VerticalScrollBarVisibility="Auto" IsToolBarVisible="False" MarkdownStyleName="GithubLike" Padding="18,14,18,40"/></Grid>` |
| `card0-skeleton/src/QuickNote.Cs/Views/PreviewPane.xaml.cs` | `RenderAsync()` → `Viewer.AssetPathRoot = noteDir; Viewer.Markdown = markdown;` |
| （历史）`Views/PreviewPane.xaml.cs.bak-20261128-webview2` | 上一版 WebView2 实现（452 行，含 `SyncViewBounds()`、previewer 壳、`PreviewChildHost`） |

> 备注：`SyncViewBounds()` 曾经把 `ViewControl.Width/Height` 钉成父容器尺寸 —— 已确认那是错误做法，现版本不设任何显式宽高，全部 `Stretch`。

---

## 4. 我们想问的问题（求外部诊断）

1. WPF 里 `FlowDocumentScrollViewer` / `FlowDocument` 的**文档区高度**是否默认不跟随可用高度？正确做法是设 `Document.PageHeight`、控制 `PagePadding`，还是换成 `RichTextBox`/`FlowDocumentReader`，或者在外部再包一层 `ScrollViewer`？
2. 现象更像是 **(a) 文档区高度=内容高度**，还是 **(b) 某处给了固定高度/垂直居中**？有什么现成手段能把实际参与测量的数值打出来（`ActualHeight` / `Document.Blocks` 的 `ExtentHeight` / `ViewportHeight`）？
3. 我们的骨架是「`Grid.Column=*` → `ContentControl(VerticalContentAlignment=Stretch)` → `UserControl` → `Grid` → 控件」。这套链路上有没有已知会让 `UserControl` 高度停在“上一次测量值”的坑（比如 `Measure` 被 `ScrollViewer` 缓存、或 `MaxHeight` 被某个隐式 Style 设了）？`PreviewHost.MaxHeight` 在代码里被设成 `_config.PreviewH`（默认 0=不限，但值得怀疑）。
4. 若确认是 WPF 文档区的固有行为，业界（QOwnNotes 用 Qt `QTextBrowser`、FlyMD/Tauri 用整窗 webview）之外的 **C# 现成 Markdown 预览控件**里，哪个是“天生铺满窗格”的？（我们试过：`MdXaml`、`Markdig.Wpf`；还有 `MarkdownViewer`、`MdXaml.Plugins`、`AvalonEdit+FlowDocument` 等，欢迎点单）

## 5. 已尝试方案的结论汇总（供别人少走弯路）

| 方案 | 结果 |
|---|---|
| WPF `WebView2`（HwndHost） | 纵向不跟；`child0==host` 已排除尺寸问题 |
| `WebView2CompositionControl` | 偏移更严重（#5398 同类） |
| 外部 `preview.exe` + `SetParent` | 内容 OK，纵向仍只占中间一条 |
| **`MdXaml`（FlowDocument）** | **同样只占中间一条 ⇒ 定位到 WPF 层** |
| 自研 `RruleExpander`（与预览无关，顺带说明已修） | CalDAV 循环事件展开已修并验证（14 资源 → 19 实例） |

## 6. 复现入口（谁都能跑）

```powershell
git clone https://github.com/c-dyang/QuickNote.git -b cs-rewrite
cd QuickNote\card0-skeleton\src\QuickNote.Cs
dotnet build -c Release          # .NET Framework 4.8 + dotnet SDK 8 即可
.\bin\Release\QuickNote.Cs.exe   # 打开任意 md → Ctrl+P → 最大化
```

自检（182 条断言，含 `UI preview-render`）：

```powershell
Start-Process .\bin\Release\QuickNote.Cs.exe -ArgumentList '--selftest','--ui','--batch-z' -NoNewWindow -Wait -RedirectStandardOutput out.txt
# 期望最后一行：SELFTEST PASS 182/182
```
