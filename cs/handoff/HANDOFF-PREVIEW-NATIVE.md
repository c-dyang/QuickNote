# HANDOFF — QuickNote 预览改为 WPF 原生渲染（弃 WebView2）

## 一、为什么做
QuickNote（C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton\src\QuickNote.Cs，WPF .NET Framework 4.8）的 Markdown 预览窗格有多轮未修的布局缺陷：
窗口最大化后预览内容只占中间一条带（上下留白），拖分割条时正常。
已排除：①CSS（用 headless Edge 渲染我们 Wrap() 的 CSS，整屏铺满）；②页面渲染器；③子窗口是否被撑满（日志 child0 == host）。
现走的两条路都不可靠：HwndHost 的 WebView2（airspace，最大化后 HWND 尺寸/位置滞后）、WebView2CompositionControl（已知 bounds/ParentWindow 不更新缺陷）。外部 preview.exe 走 SetParent 同样有父子窗口尺寸问题。
参考实现：QOwnNotes 的预览是 **Qt 原生富文本控件 QTextBrowser**（src/widgets/notepreviewwidget.cpp），由布局引擎给尺寸、内容在控件内部滚动 —— 从没有过这类坑。本项目按同样思路改为 **WPF 原生富文本渲染（Markdig → FlowDocument）**，彻底不碰浏览器 HWND。

## 二、定案（不要自行改方向）
1. 预览渲染走 **Markdig（FlowDocument 路线）**：`Markdig` 包（net48 可用，版本 ≥0.37）+ 自写 `MarkdownFlowDocumentBuilder`：Heading/Paragraph/List/CodeBlock/Table/Blockquote/Link/Image（本地相对路径 + `qnimg://` 虚拟主机映射必须支持，见 Services/RemoteImageCache.cs 现有映射）。
2. 预览控件换成 `FlowDocumentScrollViewer`（`VerticalScrollBarVisibility=Auto`、`IsToolBarVisible=False`、`Background` 用主题色），**替换掉 PreviewPane 里的 WebView2**。
3. **禁止**：不得再用 HwndHost / 外部进程 / SetParent / WebView2；不得改 `--selftest` 判据数值；不得改其它模块行为。
4. 主题：跟随现有 `ApplicationThemeManager`（浅/深），正文前景/背景/代码块背景三色对齐 `Services/MarkdownRenderer.cs` 里现有 CSS 变量值。

## 三、决策表
| 项 | 决定 |
|---|---|
| 渲染库 | Markdig（不新增其它依赖） |
| 控件 | FlowDocumentScrollViewer |
| 图片 | 本地文件直接 BitmapImage；`qnimg://` 走现有缓存目录映射 |
| 代码块 | `FontFamily=Consolas`、`Background=#f4f4f6`（深色 #26262b） |
| 表格 | Table + TableRowGroup，首行加粗、隔行 `#fafafa` |
| 现有 WebView2 代码 | 保留文件不删，但 PreviewPane 不再实例化；`previewer_embed` 分支保留不动 |

## 四、上次怎么挂的（别重犯）
- 有人把 `ViewControl.Width/Height` 钉成父容器尺寸 ⇒ 最大化时被钉在旧高度 ⇒ 纵向卡住。**新代码禁止给控件设显式宽高**，一律 Stretch。
- 有人加了大量 Dispatcher 延迟同步逻辑试图救 HWND ⇒ 越加越乱。**新方案不需要任何尺寸同步代码**，布局引擎负责。

## 五、验收（机械判据，必须自己跑通并贴输出）
```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release
```
1. `: error ` 计数 = **0**
2. 运行 `card0-skeleton\src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe --selftest --ui --batch-z`，最后一行必须是 `SELFTEST PASS 182/182`，且 `ok=false` 计数 = **0**（GUI 子系统程序，需 Start-Process -RedirectStandardOutput 取输出）
3. 交付 `PREVIEW-NATIVE-REPORT.md`：改了哪些文件、每个文件的行数增删、Markdown 语法覆盖清单（标题/段落/列表/代码块/表格/引用/链接/图片），以及"未给控件设显式宽高"的自证（grep 结果）
4. 产物目录 = `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\preview-native`，源文件可直接改（本机同盘）

## 六、判断权
- 允许：新增 `Services/MarkdownFlowDocument.cs`、改 `Views/PreviewPane.xaml(.cs)`、csproj 加 Markdig。
- 不允许：改 selftest 判据、改 EditorWindow 的预览列宽逻辑、删 WebView2 依赖包。
- 拿不准的语法覆盖（如脚注/任务列表）按「先支持，渲染不出就降级为纯文本」处理，不阻塞交付。
