QuickNote 2026.12.31.1 — 实时预览 + Mermaid 缓存 + 反引号补全修复

新增（C# 版）：

- **Web 预览实时刷新**：预览面板打开时，编辑区文本改动 → 150ms 防抖 → 自动重渲染（不再要按 Ctrl+S 才更新）；渲染单飞串行 + generation 作废旧渲染、排队合并最新文本，不阻塞键入；关闭预览即停表并摘订阅；打开预览 / 切标签 / 保存后的立即渲染语义不变。Markdig 解析移入线程池。
- **Mermaid 缓存**：按源码内容指纹缓存已生成的 SVG（上限 64 条，最旧淘汰；块删除/内容变更时清理）；同内容刷新直接复用，不再重复渲染；保留 `qnMermaidBusy`、错误回退与 `mermaid-fallback`；`qnRender` 与异步 Mermaid 完成都会恢复滚动位置。
- **回归**：新增 5 条自检断言（`preview-live-typing` / `preview-live-debounce` / `preview-live-scroll` / `preview-live-closed` / `preview-mermaid-cache`）；全量 `--selftest --ui --batch-z --no-acrylic --software-render` 通过（PASS 265/264）。版本号升至 `2026.12.31.1`。

修复：

- **连键敲 ```` ```mermaid ```` 被吞字/错位**：`MarkdownCompleter` 的反引号自动补全（"`"→"``" 与 "```"→代码块骨架）会在行尾出现触发串后吞掉下一个字符；已把这两条从模式表移除——反引号按原样输入，不再自动配对/展开。
- **Mermaid 缓存命中后预览冻结**：缓存全命中时 async IIFE 同步跑完，内层 finally 的 `qnMermaidPromise=null` 发生在 `window.qnMermaidPromise=p` 之前被覆盖 ⇒ 已决 promise 永久占位，后续 `qnMermaidRun` 无限递归微任务循环（WebView 卡死、预览停在旧画面，关掉预览重开才恢复）。改为在外层 `p.then` 里按身份清空。
- **刷新留下的 Mermaid 错误图**：mermaid 渲染失败时会把「Syntax error in text」错误图挂在 `document.body` 的 `div#d<id>` 不删，每次失败累积一张；`qnRender` 只换 `#qn-content` 清不掉。现在 catch 里顺带移除该容器。

已知边界（沿用）：

- native（MdXaml）预览是兜底路径，不做实时刷新与 Mermaid 渲染；实时预览只走 web（WebView2）引擎。
- 自检里 image 类、既有环境项偶发等说明沿用上一版。
