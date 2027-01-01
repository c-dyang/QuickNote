# HANDOFF — 块1：编辑器主窗口布局骨架 + 区域拆分

## 1 为什么做

块0 已交付可运行的壳（`--selftest` 6/6 通过），但那个 `MainWindow` 实际上是**380×620 无边框置顶的日历面板弹窗**（它加载 `panel.html`），**不是编辑器主窗口**。编辑器主窗口（菜单 / 文件树 / 标签页 / 编辑区 / 状态栏）一个控件都还没有。

本卡建**编辑器主窗口的布局骨架**，并把主区按区域拆成独立 `UserControl`。原因很实在：后续有四批（菜单、文件树、标签页、编辑器）会**并行**开发，如果都往同一个 `MainWindow.xaml` 里塞布局，合并必炸。**拆开之后每批只改自己那个文件。**

**本卡不实现任何编辑功能**（打开/保存/搜索/补全都不是本卡的事），只做骨架 + 区域占位 + 可机械验证的 UI 自检。

## 2 定案（不许改）

- **允许修改**：`card0-skeleton/src/QuickNote.Cs/` 下的全部文件（新增 + 修改）
- **不许删**：块0 的 `--selftest` 六段自检能力（**必须保持 6/6 通过**，不许回归）
- **不许改**：`ITrayService` / `IHotkeyService` / `IWebHostService` 三个接口签名；`app.manifest` 的 DPI 配置
- 框架：WPF net48（沿用），**不引入任何 MVVM 框架**（Prism / MVVM Light 一律不用），就用手写 code-behind + 事件

### 2.1 正名（必须先做）

把现有的 `MainWindow.xaml` / `MainWindow.xaml.cs` **重命名为 `PanelWindow`**（类名、文件、XAML 的 `x:Class` 全部同步改）。它现在的职责就是日历面板弹窗，名字必须诚实，否则后面一定有人把它当主窗改。

同时 `AppShell.cs` / `Program.cs` 中对它的引用一并更新。

### 2.2 新建编辑器主窗口 `EditorWindow.xaml`

```
EditorWindow            900×640，可缩放，MinWidth=640 MinHeight=420，ShowInTaskbar=True
├── 菜单栏  Menu x:Name="MainMenu"
│     └─ 三个顶级菜单：文件 / 视图 / 帮助     （菜单项内容本卡只放占位，由批B 填）
├── 主区    Grid x:Name="MainArea"（2 列 + GridSplitter）
│     ├── FileTreePane  （宽度默认 240，MinWidth=160，可拖）
│     └── EditorPane    （占满剩余）
└── 状态栏  StatusBar x:Name="StatusBar"
      ├─ 左：TextBlock x:Name="StatusText"（提示文字）
      └─ 右：TextBlock x:Name="CursorInfo"（显示 "Ln 1, Col 1"）
```

**`tree_position` 支持**：`Grid` 两列，取值 `"left"`（默认，树在列 0）或 `"right"`（树在列 1），切换时**交换两个子元素所在的列并镜像列宽**，不销毁控件。本卡只要求有这个方法 `ApplyTreePosition(string)` 且能被调用，切换效果正确。

### 2.3 两个 UserControl（本卡只做壳，不放业务）

| 文件 | 内容 | 后续归属 |
|---|---|---|
| `Views/FileTreePane.xaml` | 顶部一排小工具按钮（新建文件/新建目录/刷新，**按钮本卡只放空 handler**）+ 一个 `TreeView x:Name="Tree"` 占位 | 批C |
| `Views/EditorPane.xaml` | 一个 `TabControl x:Name="Tabs"` 占位；TabControl 里**先不接 AvalonEdit**（那是批E），仅放一个 `TextBlock` 说明"编辑器待接入" | 批E |

两个 UserControl 都必须有公开属性/方法供宿主访问：
- `FileTreePane`：`public TreeView TreeControl { get; }`
- `EditorPane`：`public TabControl TabHost { get; }`

### 2.4 状态栏 API（后续批次会调）

`EditorWindow` 上暴露两个公开方法：

```csharp
public void SetStatus(string text);                       // 状态栏左侧
public void SetCursorInfo(int line, int column);          // 状态栏右侧，渲染成 "Ln {line}, Col {column}"
```

### 2.5 启动分工（必须改对）

- 默认启动 = **只显示托盘**，主窗口不自动弹（与 py 版一致：py 版启动是主窗口显示的，但我们的 C# 版以托盘常驻为主）
- 托盘菜单「显示主窗口」→ 打开/激活 `EditorWindow`
- 托盘菜单「退出」→ 真退出
- `--selftest` 路径下**不显示任何窗口**（与块0 行为一致）

> 若块0 当前默认是启动即显示主窗口，本卡改为"只托盘"，并用托盘事件驱动。

## 3 必须扩展的 `--selftest --ui`

保留原有六段（**顺序与文案不许改**），在其后**追加** UI 段。完整输出格式：

```
TRAY visible=true
HOTKEY ctrl+alt+q ok=true
HOTKEY ctrl+alt+f1 ok=true
HOTKEY ctrl+p ok=true
HOTKEY ctrl+shift+t ok=true
HOTKEY suspend/resume ok
WEBVIEW2 core=ready
PANEL loaded=true
HIDE ok
UI editorwindow=true
UI mainmenu=true branches=3
UI filetreepane=true
UI editorpane=true
UI statusbar=true
UI treeposition right=ok
SELFTEST PASS 15/15
```

- `UI treeposition right=ok`：调用 `ApplyTreePosition("right")` 后**断言 FileTreePane 的实际所在列号变成 1**，再切回 `"left"` 断言变回 0
- 任何一段失败 → 打印该段 `false` 或 `FAIL`，末行 `SELFTEST FAIL <通过数>/15`，退出码 1
- **不带 `--ui` 时仍只跑原六段**（保持块0 判据可复跑）

## 4 上次怎么挂的

无。但**注意块0 的教训**：它把 `MainWindow` 做成了面板弹窗而命名未区分，导致主窗口缺失。本卡第一件事就是正名，别重犯。

## 5 验收与工具（机械判据）

- `dotnet build QuickNote.Cs.sln -c Release` 退出码 0，**错误 0**
- `QuickNote.Cs.exe --selftest`（不带 `--ui`）退出码 0，输出含 `SELFTEST PASS 6/6` ← **块0 判据不许回归**
- `QuickNote.Cs.exe --selftest --ui` 退出码 0，输出含 `SELFTEST PASS 15/15`
- 交付物：改后的 `src/QuickNote.Cs/`、`EDITOR_UI_OK.txt`
- `EDITOR_UI_OK.txt` 恰好四行：
  ```
  BUILD=ok
  SELFTEST_BASE=6/6
  SELFTEST_UI=15/15
  NOTE=<一句话，写 tree_position 是怎么换列的>
  ```

## 6 判断权

- **不可改**：三个服务接口签名、`app.manifest` 的 DPI 段、原六段 selftest 文案、`EDITOR_UI_OK.txt` 格式、目标框架
- **可自主**：XAML 视觉细节（颜色/边距/字体）、UserControl 内部分层、`ApplyTreePosition` 的实现手法（换列 / 换 Grid 定义 / 拆两个 Grid 都行，只要断言成立）
- 不确定 WPF API → 查官方文档，不要猜
- 遇到块0 代码与本节要求冲突：**以本节为准**，并在 `NOTE` 里写一行说明改了什么

## 7 目录

工作目录：`quicknote-cs\card0-skeleton\`（**在块0 工程内扩展，不新建工程**）
只读参考：`quicknote-cs\handoff\card0-skeleton.md`（块0 规格）、`quicknote-cs\card3-panel\panel.html`
禁止修改：`quicknote-cs\card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`、`runever\`
