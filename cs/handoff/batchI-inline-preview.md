# HANDOFF — 批I：预览内嵌（把独立预览窗改成主窗右侧折叠面板）

## 1 为什么做

批G2 交付的预览是**独立窗口**（`Views/PreviewWindow.xaml.cs`，224 行）。用户定案：**改成内嵌**——WPF 用 XAML 布局做矩形限制就不会与浮层叠（airspace 只在"浮层要画到 WebView2 上方"时才咬人，避开即可），而且折叠面板**点开即渲染**，比独立窗少一次窗口创建/激活开销。

目标体验：编辑区右边一栏实时预览，`ctrl+p` 开关，切换标签内容跟着变。

## 2 定案（不许改）

允许修改：
- `EditorWindow.xaml`、`EditorWindow.xaml.cs`（加预览列 + 切换逻辑）
- `Services/WebHostService.cs`（**移除** Markdown 预览职责，只保留日历面板）
- `SelfTestRunner.cs`

**允许新增**：
- `Views/PreviewPane.xaml(.cs)`（内嵌预览控件）

**允许删除**：
- `Views/PreviewWindow.xaml`、`Views/PreviewWindow.xaml.cs`（改内嵌后不再需要）

**不许碰**：`Views/CodeEditor.*`、`Views/SearchBar.*`、`Views/FileTreePane.*`、`Services/TabManager.cs`、`Services/MarkdownRenderer.cs`、`Services/RemoteImageCache.cs`、`UiTheme.cs`、`core/`、`card1~3/`

> ⚠ **`MarkdownRenderer` 与 `RemoteImageCache` 原样复用**，一个字都别改——批G2 刚验收过（含虚拟主机映射 `qnimg`、缓存命中、HTML 外壳 UTF-8）。

## 3 布局改法

当前 `EditorWindow.xaml` 的 `MainArea`（约 L66-70）是两列：

```xml
<Grid x:Name="MainArea" Grid.Row="1">
    <Grid.ColumnDefinitions>
        <ColumnDefinition x:Name="TreeColumn" Width="240" MinWidth="160" />
        <ColumnDefinition x:Name="EditorColumn" Width="*" />
    </Grid.ColumnDefinitions>
```

改成 **5 列**（保留原有两个 splitter 的既有行为，只追加）：

```xml
<Grid.ColumnDefinitions>
    <ColumnDefinition x:Name="TreeColumn"   Width="240" MinWidth="160" />
    <ColumnDefinition x:Name="EditorColumn" Width="*" />
    <ColumnDefinition x:Name="PreviewSplitterColumn" Width="0" />   <!-- 0 或 6 -->
    <ColumnDefinition x:Name="PreviewColumn"         Width="0" MinWidth="0" />
</Grid.ColumnDefinitions>
```

- `PreviewColumn` 关闭时 `Width = new GridLength(0)`，打开时恢复上次宽度（默认 **420**）
- `PreviewSplitterColumn` 关闭时 0，打开时 `6`
- 新 `GridSplitter` 只在 `PreviewSplitterColumn` 里，`HorizontalAlignment=Stretch`

## 4 `PreviewPane` 契约

```csharp
public sealed partial class PreviewPane : UserControl, IDisposable
{
    public bool CoreReady { get; }          // WebView2 是否就绪
    public string CoreError { get; }        // 初始化失败原因（Runtime 缺失时给 selftest 判 SKIP）
    public Task<bool> RenderAsync(string markdown, string noteDir);   // 渲染（内部走 MarkdownRenderer + RemoteImageCache）
    public void Dispose();                  // 释放 WebView2（幂等）
}
```

- `InitializeAsync()` 内部建 `CoreWebView2Environment` + `EnsureCoreWebView2Async`
- 虚拟主机映射：`qnimg` → `RemoteImageCache.CacheDir`，**照 `PreviewWindow` 的原实现搬**（那段已验证）
- **不缓存、不隐藏**：面板收起 → `Dispose()`；再打开 → 重建
- `noteDir` 为 null（草稿）时跳过相对图片改写，与批G2 一致

## 5 生命周期（本卡的灵魂）

| 动作 | 行为 |
|---|---|
| `ctrl+p` 且面板关 | 展开列（`0 → 420`）+ 懒建 `PreviewPane`（第一次才建）+ 渲染当前标签 |
| `ctrl+p` 且面板开 | 收起列（`→ 0`）+ **`PreviewPane.Dispose()`** + `_previewPane = null` |
| 面板开着时切标签 | 复用同一个 `PreviewPane`，只 `RenderAsync` 新内容（不重建 WebView2） |
| 面板开着时保存 | 重新渲染（内容变了） |
| 窗口关闭 | `Dispose()` |

**内存纪律**：收起后主进程 private 必须回到 **60 MB 以内**（基线 54 MB）。selftest 要打印实测值。

## 6 必须扩展的 selftest（`--batch-i`）

⚠ 加一批要**同时改 5 处**（批次字母 `I`，旗标 `--batch-i`，方法 `HasBatchIFlag`）。现有：`batchb / batchE / batchC / batchD / batchE2 / batchF2 / batchG2 / batchH2`。

在现有 55 段后追加 5 段：

```
UI preview-inline ok=true      ← 预览控件是 EditorWindow 的后代（LogicalTreeHelper 上溯），不是独立 Window
UI preview-toggle ok=true      ← ctrl+p 展开后 PreviewColumn.Width.Value > 100；再按回到 0
UI preview-render ok=true      ← 面板内 WebView2 就绪且 HTML 含 <h1>（Runtime 缺失则 ok=skip）
UI preview-dispose ok=true     ← 收起后 CoreReady=false 且再次展开能重建（不抛异常）
UI preview-mem ok=true         ← 收起后主进程 private <= 60MB（打印实测值，超了判 FAIL）
SELFTEST PASS 60/60
```

- `--selftest --ui --batch-i` → 退出码 0 且 `PASS 60/60`
- **九套历史判据全部照旧**（`6/15/20/25/30/35/40/45/50/55`）
- ⚠ selftest 里**不要真按键盘**（`SendKeys` 触发不了 `RegisterHotKey`，已踩过），直接调 `PreviewCurrentTab()` 公开方法

## 7 验收

- build 0 错误（**先杀运行中的 QuickNote.Cs**，否则 MSB3026 连续重试）
- `BATCH_I_OK.txt`，十一行：`BUILD=ok` + 九套历史 + `BATCH_I=60/60`，末行 `MEM_AFTER_COLLAPSE=<n>MB`

## 8 判断权

- **不可改**：`MarkdownRenderer` / `RemoteImageCache` 的调用方式；`qnimg` 虚拟主机名；收起必须 Dispose
- **可自主**：列宽默认值（≥360）、splitter 样式、渲染失败时的提示方式

## 9 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`
