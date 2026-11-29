# HANDOFF — 卡R：预览换 WebView2 宿主（CSS 主题可编辑）+ 设置页分割重排

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 基线 = 卡Q 交付后的工作树（`SELFTEST 196/196`、`LocalCal 31/31`）。
> 产物写 `card0-skeleton\_cb_out\20261129-cardR\**`（**新目录，不复用历史 cardR 目录**）。

## 一、为什么做

1. 预览现在走 `MdXaml.MarkdownScrollViewer`（FlowDocument）。用户要的是**CSS 可控**：主题能换、能编辑、刷新不丢滚动位置。
2. 用户明确要求这个宿主要**懒加载 + 关闭清空**（不打开预览就零进程零内存，关掉要真回收）。
3. 设置页现在 7 页各写各的两列 `Grid`，**页面内分割乱**（说明文字与控件混排、行高不一致），要一次重排到位 —— 因为还要加两个新开关，改两遍就浪费。

## 二、定案（不要自行改方向）

### 2.1 预览宿主（**只加不替换**）

- 新增 `Views\PreviewPaneWeb.xaml(.cs)`：`Border(Stretch，禁任何显式 Width/Height)` → `WebView2`。
- 配置开关 `preview_engine = native | web`，**默认 `native`**；`Views\PreviewPane.xaml`（MdXaml）原样保留做留底。
- **懒加载**：不打开预览时**不创建** `WebView2`（断言里要能看到 0 个 `msedgewebview2` 进程）；首次打开才 `EnsureCoreWebView2Async`（缓存 `CoreWebView2Environment` 复用，别每次 CreateAsync）。
- **关闭清空**：`PreviewHost.Content = null` → `Dispose()` → 置 null；实测基线：Dispose 后 1 秒内进程归零。
- **刷新**：首次 `NavigateToString(壳 HTML + CSS)`；之后内容变化一律 `ExecuteScriptAsync("window.qnRender(<html>)")`，**禁止**用 `NavigateToString` 重载（会丢滚动位置）。
- 已知红线：不用 `WebView2CompositionControl`（#5398）；`CoreWebView2` 只允许出现在 `PreviewPaneWeb.xaml.cs` 一个文件里。

### 2.1.1 日历链接前缀的提示（**只加一行文字，不校验、不阻塞**）

`Views\SettingsPages\CalendarPage.*` 里卡Q 已加好 `calendar_link_base` 输入框；本卡在它下面加一条 12px 灰色提示（`SectionNote` 位置）：

> 手机只读日历事件，写进事件的链接必须是公网能开的绝对地址。填 `https://cdn.sirenyp.cn:5055/Webdavmini/Notes` 这类外网入口；留空时按 `webdav.url` 拼，可能是内网地址（手机打不开）。

三条禁止：① 不对该输入框做格式校验；② 不因它为空/非法而阻止保存；③ 不弹错误框、不标红。**它只是提示文字**，顺序逻辑本身不动。

### 2.2 主题（CSS 可编辑）

```
data\preview-themes\   ← 随包发布：github.css / notion.css / vue.css / catppuccin-latte.css / nord.css
data\preview-custom\   ← 用户自己的，升级不覆盖
```

- 每份 CSS 暴露变量：`--qn-fg / --qn-bg / --qn-font / --qn-code-bg / --qn-accent / --qn-maxw`。
- 设置页（外观组）三项：**主题下拉**（扫两个目录）、**在编辑器打开当前 CSS**（开成标签页，保存后重绘）、**导入主题…**（选 .css 复制进 `preview-custom`）。
- 壳 HTML 只 `@import` 选中的那一个文件；切换主题后重绘但**不清空滚动位置**（保持 scrollTop）。

### 2.3 设置页重排（页面内分割）

- 抽 `Views\Controls\SettingRow.xaml`：左列固定 140（标题 + 12px 灰色副描述），右侧控件 `Stretch`；行高 40（单行）/ 56（带描述）；**行间 1px 分隔线，Section 内最后一行无分隔线**。
- 每页 = `ScrollViewer(24px 边距) → StackPanel → Section(Card) × N`；`Section = Header(14px SemiBold) + SettingRow × N + Note(12px 灰，整段，只放底部)`。
- 三条例行规矩：①一页只允许一种行模型（不许再手写两列 Grid）；②说明文字只出现在 Section 底部；③需要重启的项行尾挂 `重启` 徽标。
- 左导航收成 6 组：**连接**（本地 + WebDAV + CalDAV 三键）/ **外观**（界面主题 + 预览主题 + 标签配色开关占位）/ **编辑** / **追加** / **热键** / **诊断**。
- 顶部加**搜索框**：对「标题 + 描述」本地过滤，无匹配显示「无匹配」。搜索是 7 页共用的一处实现。

### 2.4 可改文件（白名单）

- 新增：`Views\PreviewPaneWeb.xaml(.cs)`、`Views\Controls\SettingRow.xaml(.cs)`、`data\preview-themes\*.css`
- 改：`Services\MarkdownRenderer.cs`（补 HTML 输出与主题注入）、`Views\SettingsPages\**`、`Views\SettingsWindow.xaml(.cs)`、`EditorWindow.xaml(.cs)` **仅**预览宿主接线段（`ShowPreviewPane/ClosePreviewPane`）
- **禁改**：`Services\TabManager.cs`、`Views\EditorPane.xaml`、`Services\Panel*`、`card5-localcal\**`、`Views\PreviewPane.xaml`（native 留底）、py 版、`~/.dsh\docs\**`

## 三、决策表

| 项 | 决定 |
|---|---|
| 默认引擎 | `native`（web 需显式开） |
| WebView2 实例数 | 全局 1 个，关面板即 Dispose |
| 主题目录 | 包内 `preview-themes`，用户 `preview-custom`，升级只覆盖前者 |
| 刷新方式 | `qnRender(html)`，保留滚动位置 |
| 行模型 | `SettingRow` 唯一 |
| 搜索 | 前端本地过滤，不走索引 |

## 四、上次怎么挂的（别重犯）

- **不许给控件设显式宽高**（`PreviewHost.MaxHeight` 曾把内容压成中间一条）。
- **不许用 `WebView2CompositionControl`**。
- **不许做 UI 视觉验证**：不截图、不起窗口判断观感、不写视觉断言。**代码对了就交，UI 由用户实机验**。
- 不许改既有 selftest 判据数值、不许删断言。
- 每文件一次写成，禁回读自己产物再补全；口令不进日志。

## 五、验收（机械判据，全部代码级）

```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release   # ① : error = 0
QuickNote.Cs.exe --selftest --ui --batch-z                                    # ② PASS n/n，n ≥ 189 且批次逐条不降
```

新增断言（名称固定）：

| 断言 | 判据 |
|---|---|
| `preview-web-lazy` | `preview_engine=web` 且未打开预览 ⇒ `Process.GetProcessesByName("msedgewebview2").Length == 0` |
| `preview-web-open` | 打开预览 ⇒ 进程数 > 0 且 `PreviewHost.Content` 是 `PreviewPaneWeb` |
| `preview-web-dispose` | 关闭预览后轮询 ≤5s ⇒ 进程数回到打开前的值；`Content == null` |
| `preview-theme-list` | `preview-themes` 目录下 ≥3 个 `.css` 被列出（按文件名排序稳定） |
| `preview-theme-apply` | 切换主题 ⇒ 壳 HTML 的 `@import` 指向新文件；滚动位置记录值不变 |
| `settings-fields` | 字段数 21 → **24**（新增 `preview_engine` / `preview_theme` / `tab_color_by_kind`） |
| `settings-rows` | 每个 SettingsPage 至少 1 个 `SettingRow`（用 VisualTree 计数，不做像素判断）|

交付物：`VERIFY-PREVIEW.txt`、`NOTES.txt`、`DIFF.txt`、`build.log`、`selftest-batch-z-*.txt`。

## 六、判断权与边界

- 允许：2.4 白名单内的实现 + 7 条新断言 + 新增两个 css 目录。
- 不允许：改判据数值、动 `PreviewPane.xaml`（留底）、做 UI 验证、改版本号、打包发布。
- 拿不准 ⇒ `defer` + 理由写 `NOTES.txt`。
- 时间盒 45 分钟；到点先交现状。
