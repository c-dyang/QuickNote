# HANDOFF — 批J：Acrylic 背景 + 控件级 WPF-UI + Snackbar

## 1 为什么做

WPF-UI 已经装好（4.0.2，仅资源字典模式），但界面用的还是 WPF 原生控件，观感停在"系统默认"。本卡把**真正能提升观感又便宜**的三件事做掉。

**必须先理解一个硬事实**：本机是 **Windows 10 IoT Enterprise LTSC 2021，Build 19044**。

| 效果 | 本机 | 结论 |
|---|---|---|
| Mica 背景 | ❌ 需 Win11 22000+ | **不要碰** |
| 窗口圆角 | ❌ 需 Win11 | **不要碰** |
| Tabbed/Auto backdrop | ❌ 需 22523+ | **不要碰** |
| **Acrylic 模糊** | ✅ Win7+ | **本卡做这个** |
| 77+ 个 `ui:` 控件 | ✅ 全可用 | 本卡用 |

所以**本卡不换 `FluentWindow`、不改窗口基类**。Acrylic 用静态类 `WindowBackdrop.Apply` 就能加在标准 `Window` 上。

## 2 定案（不许改）

允许修改：
- `EditorWindow.xaml`、`EditorWindow.xaml.cs`
- `Views/SearchBar.xaml(.cs)`（换控件）
- `SelfTestRunner.cs`

**不许碰**：`Views/CodeEditor.*`（AvalonEdit 内部模板很敏感）、`Views/FileTreePane.*`、`Views/PreviewPane.*`、`Services/TabManager.cs`、`UiTheme.cs`、`core/`、`card1~3/`

## 3 三件事

### 3.1 Acrylic 背景（10 行）

在 `EditorWindow` 的 `OnSourceInitialized`（不是构造里，要等 HWND 存在）或 `Loaded` 里：

```csharp
using Wpf.Ui.Controls;

WindowBackdrop.Apply(this, WindowBackdropType.Acrylic);
```

要点：
- 它会调 `RemoveBackground`（把窗口背景设成透明），所以**必须给内容容器铺底色**，否则控件会飘在亚克力上看不清。做法：`MainArea` 外层 `Grid` 设 `Background="{DynamicResource ApplicationBackgroundBrush}"`（WPF-UI 提供的画刷），或直接 `#F9F9FB` 半透明。
- 失败要静默（老系统/远程桌面下可能不生效）：`try/catch` + `Log.Info("Acrylic 已应用/不可用")`。
- **RDP 下效果可能与本地不同**，这不影响验收，但只要 `Apply` 不抛异常就算过。

### 3.2 控件级 WPF-UI

只换 `EditorWindow.xaml` 与 `SearchBar` 里的控件，**不重写布局**：

| 原 | 换成 | 说明 |
|---|---|---|
| `<Button>` 工具栏 | `<ui:Button Content="新建文件" Icon="{ui:SymbolIcon DocumentAdd24}">` | 带 Fluent 图标 |
| 搜索框 `<TextBox>` | `<ui:TextBox>` 或 `<ui:AutoSuggestBox>` | 二选一，后者带下拉建议但更重 |
| 状态栏 `<TextBlock>` | `<ui:TextBlock>` | 可选 |
| 菜单项 | **保留原生 `<MenuItem>`** | 已经在批B 验收过（10 项 + 3 加速键），**不要动** |

图标先用这几个（`SymbolRegular` 枚举，编译期就能校验拼写）：
- 新建文件 `DocumentAdd24`
- 新建目录 `FolderAdd24`
- 刷新 `ArrowSync24`
- 预览 `Eye24`
- 设置 `Settings24`

若某个枚举名不存在，**换一个同义图标即可，不要为此改 `SymbolRegular` 的引用方式**。

### 3.3 Snackbar 替代操作反馈

- 在 `EditorWindow` 加一个 `ui:SnackbarPresenter`（右下角，`Grid` 最后一个子元素，`Panel.ZIndex` 拉高）
- 暴露 `public void Toast(string title, string message = "")`
- 原来 `SetStatus(...)` 的调用点**不用全改**：只把「保存成功 / 追加成功 / 热键切换」这几处额外调一次 `Toast`（状态栏仍保留，它是持久信息，Snackbar 是瞬时反馈）
- **托盘气球不动**（`TrayService.ShowInfo`）：窗口隐藏时用户看不到 Snackbar，气球是唯一通道

## 4 必须扩展的 selftest（`--batch-j`）

⚠ 加一批要**同时改 5 处**（批次字母 `J`，旗标 `--batch-j`）。现有批次：`batchb / batchE / batchC / batchD / batchE2 / batchF2 / batchG2 / batchH2 / batchI`。

在现有 60 段后追加 5 段：

```
UI acrylic ok=true        ← WindowBackdrop.Apply 不抛异常（RDP 下不生效也算 ok，打印 applied=<bool>）
UI ui-button ok=true      ← 工具栏至少有一个控件是 Wpf.Ui.Controls.Button 类型
UI symbol-icon ok=true    ← 至少一个 Wpf.Ui.Controls.SymbolIcon 实例存在
UI snackbar ok=true       ← Toast("测试") 后 presenter 里有可见的 Snackbar（或至少不抛）
UI theme-res ok=true      ← Application.Current.Resources 里能取到 WPF-UI 的画刷键（证明资源字典在）
SELFTEST PASS 65/65
```

- `--selftest --ui --batch-j` → 退出码 0 且 `PASS 65/65`
- **十套历史判据全部照旧**（`6/15/20/25/30/35/40/45/50/55/60`）

## 5 验收

- build 0 错误
- `BATCH_J_OK.txt`，十二行：`BUILD=ok` + 十套历史 + `BATCH_J=65/65`
- **真截图必须看**（RunEver v9 的教训：模型层自检全绿 ≠ 渲染正确）。截一张主窗给我，我亲眼看 Acrylic 和图标是否到位。

## 6 判断权

- **不可改**：不换 `FluentWindow`、不做 Mica/圆角、不动菜单结构、不动 CodeEditor
- **可自主**：图标选哪个、Toast 的位置与时长、Acrylic 的底色值

## 7 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`
