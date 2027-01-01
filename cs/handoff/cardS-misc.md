# HANDOFF — 卡S：杂项三合一（死代码与文案 + 拖拽打开 + 标签分类色）

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 基线 = 卡R 交付后的工作树。
> 产物写 `card0-skeleton\_cb_out\20261129-cardS\**`（新目录，不复用历史）。哨兵文件名 = `VERIFY-cardS.txt`（交付物第一项就是它，两者必须同名）。
> 三件事合并成一张卡（用户明确要求：别拆太碎）。三块文件不重叠，可一次做完。

## 一、为什么做

1. **死代码与文案**：面板改成原生绘制后，`WebHostService` / `PanelApiBridge` / `PanelWindow` 里还留着一批 WebView2 时代的死路径，日志还打印 `WebView2 已释放`（实际早就是原生控件），排障时误导人。
2. **拖拽打开**：py 版有「把文件拖到窗口就打开」，C# 版**完全没有**（全仓无 `AllowDrop`/`DragOver`/`Drop` 处理器）。
3. **标签分类色**：用户要按标签类型区分底色 —— **常驻草稿 / 临时草稿 / 本地文件 / 远端文件**，并带开关。

## 二、定案（不要自行改方向）

### 2.1 死代码与文案（只清不新建）

- 删掉 `Services\WebHostService.cs`、`Services\PreviewChildHost.cs` 以及 `PanelApiBridge` / `PanelWindow` 里**未被任何路径实例化**的 WebView2 残留；判据是「删完 `grep CoreWebView2` 命中数下降，且编译与自检全绿」。
- 两条日志文案改对：`WebHostService.cs:239` 与 `EditorWindow.xaml.cs:1538` 的 `WebView2 已释放` → 改成实际释放的对象（原生预览控件）。
- **保留**：`Views\PreviewPaneWeb.*`（卡R 新宿主）与 `Microsoft.Web.WebView2` 包引用 —— 它们现在是活的。
- selftest 里那批 webview 相关断言：**改断言语义，不许删**（批次分母不得下降）。

### 2.2 拖拽打开

- `EditorWindow` 设 `AllowDrop=true`；`DragOver` 判扩展名白名单：`.md` / `.txt` / `.markdown`；按住 `Shift` 时放行任意文本文件。
- 多文件：逐个交给现有 `OpenQueue`（复用「外部打开」链路），**不要新写一套打开逻辑**。
- 拖目录：忽略（不做「加到树」）。
- 处理器必须抽成可直接调用的静态方法（供断言调用），事件里只做转发。

### 2.3 标签分类色

- `TabDocument` 增加 `TabKind { PinnedDraft, TempDraft, Local, Remote }`（`IsDraft` 保留兼容）；由现有字段推导：草稿 + 常驻 ⇒ `PinnedDraft`；草稿临时 ⇒ `TempDraft`；`Store` 是本地 ⇒ `Local`；WebDAV ⇒ `Remote`。
- `Views\EditorPane.xaml` 的 `TabControl` 加 `ItemTemplate`：`Border` 背景按 `TabKind` 走 `DataTrigger`。
- 色值放配置（4 个 hex + 深色主题第二套），配置键 `tab_color_by_kind`（默认 `true`）；关闭时全部回主题默认底色。

## 三、可改文件（白名单）

- 改：`Services\WebHostService.cs`（删/降级）、`Services\PreviewChildHost.cs`（删）、`Services\PanelApiBridge.cs`、`PanelWindow.xaml.cs`、`Views\EditorWindow.xaml(.cs)`（**仅**拖拽相关 + 那一条日志）、`Views\EditorPane.xaml`、`Services\TabManager.cs`、`Views\SettingsPages\AppearancePage.*`（加一个开关行）
- **禁改**：`Views\PreviewPaneWeb.*`、`Views\PreviewPane.xaml`、`Services\MarkdownRenderer.cs`、`Services\PanelEventSource.cs`、`Services\DayBindingStore.cs`、`card5-localcal\**`、py 版、`~/.dsh\docs\**`

## 四、上次怎么挂的（别重犯）

- **不许改既有 selftest 判据数值、不许删断言**（改语义可以，分母只能增）。
- **不许做 UI 视觉验证**：不截图、不做观感判断、不写视觉断言。**代码对了就交，配色与拖拽手感由用户实机验**。
- 拖拽处理器里不许 `try/catch` 吞掉异常（要 `Log.Warn` 后返回 false）。
- 每文件一次写成，禁回读自己产物再补全。
- 删文件前先 `grep` 确认无引用点，并在 `DIFF.txt` 里列出删除清单。

## 五、验收（机械判据，全部代码级）

```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release   # ① : error = 0
QuickNote.Cs.exe --selftest --ui --batch-z                                    # ② PASS n/n，n ≥ 卡R 基线 且批次逐条不降
```

新增断言（名称固定）：

| 断言 | 判据 |
|---|---|
| `drop-accept-md` | 传 `{"C:\\x\\a.md"}` ⇒ 返回 true 且入队 1 个 |
| `drop-reject-bin` | 传 `{"C:\\x\\a.exe"}` ⇒ 返回 false、队列不变 |
| `drop-multi` | 传 3 个 md ⇒ 入队 3 个且顺序保持 |
| `drop-shift-any` | `.log` + Shift ⇒ 返回 true |
| `tabkind-four` | 造 4 种标签 ⇒ `TabKind` 依次为 PinnedDraft / TempDraft / Local / Remote |
| `tabcolor-toggle` | `tab_color_by_kind=false` ⇒ 模板不注入背景色；`true` ⇒ 注入 4 个不同色 |
| `deadcode-grep` | 构建后 `grep -c CoreWebView2` 落在 `Services\PanelApiBridge.cs` / `PanelWindow.xaml.cs` 为 **0**（`WebHostService` 已删） |

交付物：`VERIFY-cardS.txt`（哨兵，出现即算交付）、`NOTES.txt`、`DIFF.txt`、`build.log`、`selftest-batch-z-*.txt`、`grep-before-after.txt`。

## 六、判断权与边界

- 允许：白名单文件内的删除/实现 + 7 条新断言 + 一个外观开关行。
- 不允许：动禁改清单、做 UI 验证、改版本号、打包发布、连坐删掉卡R 的新宿主。
- 拿不准 ⇒ `defer` + 理由写 `NOTES.txt`。
- 时间盒 45 分钟；到点先交现状。
