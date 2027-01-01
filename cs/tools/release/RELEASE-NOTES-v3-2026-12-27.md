QuickNote 2026.12.27.1 — 打印 A4 + Mermaid 渲染

新增（C# 版）：

- **文件菜单 ›「打印 A4…」**：把当前标签的 Markdown（含未保存内容）生成为自包含 HTML，自动用 Edge 打开并弹出打印（`--app=file:///…?print=1`，内含 `@page{size:A4;margin:15mm}`、打印时强制浅色、`break-inside:avoid`、`<base href>` 相对图片）；**不依赖当前预览引擎**，native / web 都能打印。找不到 msedge.exe 时退回默认浏览器打开 HTML 并写日志。
- **Mermaid 渲染**：Web 预览与打印都支持 ```` ```mermaid ```` → SVG（随包 Mermaid 10 运行时 `data\preview-runtime\mermaid.min.js`，不走 CDN）；非法 mermaid 保留可读错误提示、不崩；切换主题时已渲染 SVG 保留。
- **回归**：自检新增 3 条断言（`UI print-html` / `UI preview-mermaid` / `UI preview-mermaid-error`）；全量 `--selftest --ui --batch-z --no-acrylic --software-render` 通过（PASS 260/259）。版本号升至 `2026.12.27.1`。

已知边界：

- 真实打印机纸张分页 / 长表格跨页 / Edge 打印对话框的观感需你在实机确认（自动流程只做到验证 DOM 与页面门控）。
- Mermaid 主题固定浅色 default；native（MdXaml）预览不接 Mermaid，只有 Web 预览与打印支持。
- WebDAV / 草稿等无本地目录的文档没有 `<base href>`，相对图片可能缺图（渲染/打印本身不崩）。
- 发布包 `data\preview-runtime\mermaid.min.js` 必须随 exe 同目录的 `data\preview-runtime\` 存在，否则 mermaid 不渲染（只写 warn 日志）。

说明：全新的空目录（无 `data\quicknote_config.json`）下全量 `--batch-x` 自检中 `UI empty-state` 一项在本机环境失败，属既有环境相关偶发（上一版 `2026.12.24.1` 的发布包同样在该项失败，非本次引入）；带本机配置的 Release 目录下全量 `--batch-z` 通过（PASS 260/259）。
