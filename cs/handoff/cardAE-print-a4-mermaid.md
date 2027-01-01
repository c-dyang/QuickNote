# cardAE · QuickNote 打印 A4 + Mermaid 渲染

> 卡号：20261226-qn-print-mermaid ｜ 工作区：`<本文件所在目录>`（`repo/` 是基线源码快照；`inputs/mermaid-10.min.js` 是只读输入）
> 基线：`repo/` 可用 `dotnet build card0-skeleton/QuickNote.Cs.sln -c Release` 通过（2026-12-26 实测 0 错）。
> 基线自检（本机 HTPC）**不是全绿**：`--selftest --ui --batch-z` 跑到第 60 条就停在既有失败 `UI preview-mem ok=false private=161.3MB baseline=136MB delta=+25.3MB`（实测两次一致；`--software-render` 下另停在第 131 条 `empty-state ok=false`）。**这是既有环境失败，不是本卡引入；不要去修它，也不要因为它不再推进自检。**

## 一、为什么做这件事

QuickNote（C# WPF，源码在 `repo/card0-skeleton/src/QuickNote.Cs`）的 Markdown 预览只有预览、没有打印，` ```mermaid ` 围栏块也只显示成代码文本。用户 2026-12-26 定了两件功能（一张卡）：

1. 当前 md 能打成 **A4**：菜单「打印 A4…」→ 用现有 Markdown 渲染生成 **自包含 HTML** → 交给 Edge 打开 → 页面加载完（含 Mermaid）**自动弹打印对话框**（`window.print()`，不用用户再按 Ctrl+P）。
2. Markdown 里的 Mermaid 图能渲染：web 预览与打印 HTML 里 ` ```mermaid ` 变 SVG。

用户明确拍板：**打印不依赖当前预览引擎（native / web 都行，也不要求预览面板开着），不调 WebView2 打印 API，不做 FlowDocument 打印**；直接“生成 HTML 交给 Edge”。Mermaid 只在 web 预览（WebView2）和打印 HTML 里做，native MdXaml 不接。默认 `preview_engine=native` 保持不变。

## 二、要做成什么样

### A. 打印 A4（菜单 → 自包含 HTML → Edge → 自动 window.print）

- 菜单「文件」新增 **「打印 A4…」**（`EditorWindow.xaml` 的 FileMenu 里；Click 走 `EditorWindow` 现有 code-behind/转发方式，如既有 `OnPreviewClick`）。不要动帮助/视图菜单结构，不加新窗口、不加交互对话框。
- 命令取**当前活动标签的编辑器文本**（含未保存修改；与 `EditorWindow.RenderPreviewAsync` 里 `doc.Editor.Text` 同源，不要读磁盘文件）。草稿/无路径也尽量可打；无当前文档时状态栏报一句即可。
- 用 `MarkdownRenderer`（Markdig）生成**完整自包含 HTML**（`<meta charset="utf-8">`、内联 CSS），写到临时目录（如 `%TEMP%\QuickNote\print\print-<时间戳>.html`；不要写进笔记目录）。生成后启动 Edge 打开（`msedge.exe --app="file:///...?print=1"`；Edge 路径从常见安装位置找，如 `Program Files (x86)\Microsoft\Edge\Application\msedge.exe` 等；找不到则退 ShellExecute 打开 HTML，并写日志）。
- HTML 要求：
  - 打印样式：`@page { size: A4; margin: 15mm; }` 左右的页边距；`@media print` 下强制浅色/深字（系统深色模式不能把纸打成黑底）、去掉侧栏式的窄宽度限制；表格/代码块/图片/图不跨页断（`break-inside: avoid`）；长表格/长代码可换行。
  - 自包含：**不得引用 `https://qnpreview.local/...`**（那是 WebView2 虚拟主机，Edge 里打不开）；主题 CSS 如需使用则内联读入，或使用独立打印样式。
  - 图片：本地文档用 `<base href="file:///<文档目录>/">`（按文档所在目录，路径要 URL 转义）让相对图片可解析；WebDAV/无本地路径时尽力而为，失败不崩溃。**必须处理笔记路径带空格/中文的情况**。
  - 带 ` ```mermaid ` 的文档：把本地 `mermaid.min.js` 放到生成 HTML 的同目录（或绝对 file URL 引用），用 `<script>` 引入（见 B 的可复用 JS）；渲染完再打印。
  - 自动打印：脚本只在 URL 带 `print=1` 时、等 `window.load` + Mermaid 完成后调一次 `window.print()`；不带参数打开不弹。不要用 `--kiosk-printing`（会静默打到默认打印机）。
- 菜单点击后即可返回，不阻塞 UI；日志写 `Log.Info`，异常不能崩主窗（与预览同风格）。

### B. Mermaid 渲染（web 预览 + 打印 HTML）

- 把 `inputs/mermaid-10.min.js`（3,337,857 B，mermaid@10，只读）拷为 `repo/card0-skeleton/src/QuickNote.Cs/data/preview-runtime/mermaid.min.js`；在 `csproj` 里让它随构建复制到输出 `data\preview-runtime\`（参照 `data\preview-themes\*.css` 的 Content 写法）；`_release\package.ps1` 打包时把它拷进发布包 `data\preview-runtime\`（当前脚本只白名单拷主题 CSS）；`_release\verify-artifacts.ps1` 若需要加存在性断言可加。**禁止 CDN/网络加载**。
- web 预览（`PreviewPaneWeb`，`preview_engine=web`）：
  - HTML 壳里（`MarkdownRenderer.Shell` 或等价）用虚拟主机 `https://qnpreview.local/preview-runtime/mermaid.min.js` 加载（该 host 已映射 `DataDir`；如 about:blank 下加载受限，退路是内联脚本，但仍不许 CDN；无论哪条路，实测为准）。
  - 在 `qnRender(html, base)` 注入正文后，把 `#qn-content pre > code.language-mermaid` 变成 Mermaid 图（`mermaid.run()` 或等价）；保留原 `data-src` 文本。**必须异步等它完成**——现有 `qnRender` 是同步设 innerHTML 后恢复 scrollTop，修改后必须保持已有「切主题不丢 scrollTop」行为（现有 selftest 有断言）。
  - 切主题 `qnSetTheme` 后图不能消失/错乱（至少重新渲染；Mermaid 主题用 default 浅色即可，别跟系统深色套）。
  - 语法错误：不抛未捕获异常、不白屏；保留可读的原始代码/错误文本（例如加 `mermaid-error` 类）。脚本加载失败时退化为原始代码块。
  - 多张图/单张图/无图都正确；渲染完成可被 C# 侧查询到（如 `window.qnMermaidBusy`/DOM 状态），供 selftest 与打印等待使用。
- 打印 HTML 复用同一段 Mermaid 处理逻辑（可以抽到 C# 字符串/JS 常量共享，避免两份漂移）。
- 不要求 native 预览（MdXaml）显示 Mermaid。

### C. 不回归

- 不改现有 文件/视图/帮助 菜单项语义、不改 `preview_engine` 默认值、不改主题选择与滚动保持逻辑、不改 caldav/webdav/core/card3-panel 等无关模块。
- 现有 selftest 中本卡之前能通过的断言仍 `ok=true`；不引入新的 `ok=false`（既有 `preview-mem`/`empty-state` 环境失败除外）。

## 三、已定决策（不要改）

| 决策 | 内容 |
|---|---|
| 打印路径 | 菜单项 → 自包含 HTML → Edge → 自动 `window.print()`；**不**用 WebView2 `PrintAsync/ShowPrintUI`，**不**做 native FlowDocument 打印，不要求预览面板打开 |
| 打印数据源 | 当前活动标签的编辑器文本（`doc.Editor.Text`，含未保存），不是磁盘 |
| Mermaid 版本 | 固定 mermaid@10，文件 = `inputs/mermaid-10.min.js`（3,337,857 B），不升级 |
| Mermaid 范围 | 仅 web 预览 HTML + 打印 HTML；native 不接 |
| 默认引擎 | `preview_engine` 默认仍是 `native`，不要改 |
| 不新增依赖 | 不新增 NuGet 包；不引 Node/npm/独立服务；只用已有 WebView2 / Edge |
| 硬边界 | 不部署、不打包发布 zip、不 push git、不动 `D:\Tools\QuickNote`；只在 `repo/` 里改 + 在工作区根产出 VERIFY |

## 四、常见失败长什么样

1. 打印 HTML 里引用 `qnpreview.local` 或依赖当前主题 CSS 的外部文件 → Edge 打开没样式。必须自包含。
2. 打印读磁盘文件而不是当前编辑器文本 → 未保存改动丢失。必须 `doc.Editor.Text`。
3. `window.print()` 在 Mermaid 还没完成时就调 → 打出空图。必须等渲染完成（Promise/轮询）；`window.onload` 不够时再加等待。
4. 不带 `print=1` 也自动弹打印，或刷新就再弹 → 每次打印都弹。用 query 标志门控。
5. Mermaid 用 CDN 或从 `about:blank` 访问失败 → 断网无图。本地文件 + 实测验证。
6. 同步 `qnRender` 改异步后丢了 `scrollTop`、或切主题图消失/白屏、或 `preview-render`/`preview-toggle` 等既有 selftest 断言被打坏。
7. Mermaid 错误样本让整个预览抛异常/空白；必须有错误回退。
8. `mermaid.min.js` 没进 csproj 的复制输出或 `package.ps1` 白名单 → 源码能跑、发布包丢失。两处都要改。
9. 只改自检总数的 `total` 一处，`Fail()` 里的默认值或 batch 校验没同步 → 自检必红（现有 `SelfTestRunner.cs` 里总数有多处字面量）。
10. 改了禁止清单里的文件（card1-caldav/card2-webdav/card5-localcal/core、其他 handoff 文档、default 引擎）→ 越界。
11. 为了让基线 selftest 全绿而去修 `preview-mem`/`empty-state` 既有环境失败 → 越权、超时。基线失败事实照实记进 VERIFY。

## 五、验收标准与工具

工作目录：本 HANDOFF 所在目录（`repo/` 为源码根）。先确保没有遗留 QuickNote 进程（HTPC 上通常没有）。

```powershell
cd <本文件所在目录>\repo\card0-skeleton
dotnet build QuickNote.Cs.sln -c Release -t:Rebuild
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath (Resolve-Path $exe) -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_ae.txt" -RedirectStandardError "$env:TEMP\st_ae_err.txt" -Wait
Get-Content "$env:TEMP\st_ae.txt" -Tail 30
```

**通过条件（缺一不可，全部写进 VERIFY）**

1. `dotnet build ... -t:Rebuild` → **0 个错误**。
2. 自检 `--selftest --ui --batch-z`：
   - 本机既有失败会停在 `UI preview-mem ok=false ...`（基线是 60 前通过、60 失败；`SELFTEST FAIL <通过数>/<total>` 原文贴进 VERIFY）；
   - **新增断言（≥3 条）必须出现在该失败之前并打印 `ok=true`**（建议加在 `preview-render` 之后、`preview-mem` 之前；或能证明在基线失败前执行的位置），VERIFY 贴每条的原样行；
   - 除既有 `preview-mem` 外，不新增 `ok=false`；selftest 分母 `total`（及 `Fail()` 等处字面量）同步更新为 256 + 新增条数；
   - 新增断言至少覆盖：
     a. **打印 HTML 构建**：由当前 markdown 文本生成 HTML（不读盘）——包含 `@page` 与 `A4`、`window.print`、Mermaid 脚本引用；**不含** `qnpreview.local`；含 `<meta charset` ；
     b. **web 预览 Mermaid**：对含 ` ```mermaid ` 的样本调用 `PreviewCurrentTabAsync`（或等价的公开路径）后，等渲染完成，用 DOM 回执断言 `document.querySelectorAll('#qn-content .mermaid svg').length >= 1`（或 `data-processed` 回执）；用脚本回执，不用截图；
     c. **Mermaid 错误回退**：非法 Mermaid 代码不抛异常，保留可读错误/代码（例如 `.mermaid-error` 或代码文本仍在），且预览过程未崩。
   - 如果新增断言放在 60 之后无法被跑到，则需提供能独立观测它们 `ok=true` 的入口并写进 VERIFY（不得改既有判据语义）。
3. 打包/输出检查：`bin\Release\data\preview-runtime\mermaid.min.js` 存在且大小 = 3,337,857；`QuickNote.Cs.csproj` 有对应 Content；`_release\package.ps1` 有对应拷贝（grep 原文贴出）。
4. 交付物 `VERIFY-20261226-qn-print-mermaid.txt` 落**工作区根**（不是 repo 里），内容：
   - build 末 3 行（含 0 错）；
   - selftest 末 20 行 + 新增断言原样行；
   - 改动文件清单（每文件 +/- 行数）；
   - 未做/风险 `defer` 项（如 Edge 实机打印窗口的视觉验收留给用户/主 agent；说明本地 / WebDAV 图片限制等）；
   - 声明没有改禁止范围文件。
5. 如便于落盘，把一两个**不含个人内容**的生成样本（如 `sample-print.html` + 同目录 `mermaid.min.js`）写到工作区根，供主 agent 用 headless Edge 复核；不做硬性要求。
6. 主 agent 会独立复跑：不复信你的 PASS；UI 实机打印由用户/主 agent 验。**不要截图当判据**（[EXP#2771]）。

## 六、你的判断权与边界

- 没写到的实现细节按「五年后还成立吗 / 别人能不能照着做」判断；拿不准写 `defer` + 理由，宁可少改一处。
- 时间盒 **约 90 分钟**；先保证 A 打印 + 静态断言，再做 B（Mermaid）的预览接入与 DOM 断言。若时间不够，B 可留“打印 HTML 已带 Mermaid、web 预览未接”的明确 `defer`，但正文不能假装完成。
- 硬边界：只在 `repo/` 里改源码/数据/打包脚本；`inputs/mermaid-10.min.js` 只读（复制进 data 不算改它）；不部署、不打包 zip、不 push git、不动 `D:\Tools\QuickNote`。
- **本次只允许碰这些文件**（其余一律不改；需要改先写 `defer` 并说明）：
  - `repo\card0-skeleton\src\QuickNote.Cs\Services\MarkdownRenderer.cs`
  - `repo\card0-skeleton\src\QuickNote.Cs\Services\PrintExportService.cs`（新文件，或等价命名的新文件，VERIFY 里写明）
  - `repo\card0-skeleton\src\QuickNote.Cs\Views\PreviewPaneWeb.xaml.cs`
  - `repo\card0-skeleton\src\QuickNote.Cs\EditorWindow.xaml` / `.xaml.cs`
  - `repo\card0-skeleton\src\QuickNote.Cs\SelfTestRunner.cs`
  - `repo\card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj`
  - `repo\card0-skeleton\src\QuickNote.Cs\data\preview-runtime\mermaid.min.js`（从 inputs 复制）
  - `repo\card0-skeleton\_release\package.ps1`
  - `repo\card0-skeleton\_release\verify-artifacts.ps1`（仅必要）
