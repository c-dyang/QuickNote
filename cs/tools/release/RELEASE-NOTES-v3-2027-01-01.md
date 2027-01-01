QuickNote 2027.1.1.1 — 记事本升级：动态根 / 三区侧栏 / 去本地根 / 托盘与外部打开修复

安装（Windows x64）：

- **正式安装包** `QuickNote-Setup-v3-2027-01-01.exe`（Inno Setup 6，按用户安装到 `%LOCALAPPDATA%\Programs\QuickNote`，免管理员；可选桌面快捷方式；带卸载项；卸载保留 `data\` 用户数据）。`.md` 关联与开机自启仍由 App 设置页管理。
- 便携版 `QuickNote-v3-2027-01-01-win64.zip` 照旧：解压即用。

重构与功能（C# 版，2027-01-01）：

- **目录结构重整**：项目从「按卡命名」的目录整理为常规多项目工程 —— 根 `QuickNote.Cs.sln`、`src/`（QuickNote.Cs / QuickNote.Core / CalDAVNet / CalDavService / FileStore / LocalCal / probe）、`tests/`（4 个项目）、`tools/`（含 `release/`）、`docs/`、`handoff/`、`refs/`；构建/自检命令同步更新到 README。
- **动态根**：侧栏文件树不再要求配置「本地根」——**当前文档所在文件夹就是根**，切标签根跟着变（本地 / WebDAV 各用各自后端）；草稿、临时标签没有用户路径时树为空，不暴露 `data\`。
- **非文本由系统打开**：md / txt 进 QuickNote 标签；docx / xlsx / 图片 / 压缩包等按系统默认程序打开（不进标签）。新建 / 另存默认目录按「当前根 → 上次目录 → 桌面」。
- **侧栏三区 + 共享过滤**：侧栏 = 顶部「过滤文件名…」+ **动态区** + **临时区**（未保存存档等）+ **远端树**（配置了 WebDAV 就显示）；一个过滤框同时筛三区。
- **侧栏可调**：面板宽度可拖（写入 `tree_width`，重启保持），三区高度可拖（按比例，最小高度保护，过滤/重填不重置）；折叠后不再残留空白列（修掉 160px 残留）；边界有常驻可点的展开/收起把手；树开关快捷键可配置（`tree_hotkey`，默认 Ctrl+B，可在 设置 → 热键 修改或留空禁用）。
- **搜索范围**：默认 = 当前动态根（本地：Everything 按根过滤、不可用时目录枚举回退；WebDAV：IFileStore 递归）；可切「全部（Everything 全盘）」或手选目录（保留后端身份）；无根时不静默搜全盘。
- **去本地根配置**：设置界面移除「本地根目录」项与校验（旧键仅兼容读取）；日记 / 日历本地后端改为绝对保存路径；追加目标 = 文件路径。
- **草稿关闭**：不再弹「草稿不可关闭」对话框，改为状态栏提示（草稿仍保留）。
- **托盘「设置」**：只弹出设置窗，不再把主窗口唤起 / 置前；主窗口隐藏时设置窗独立显示。
- **外部打开 .md**：无论窗口此前是显示、隐藏、最小化还是在后台，都会把 QuickNote 置前并打开文件。
- **稳定性**：未处理异常兜底新增吸收 Wpf.Ui TitleBar `ContentRendered` 的「Hwnd 无效」ArgumentException（窗口 Show 后立刻 Close 的竞态，避免整进程退出）。
- **自检**：新增 28 条断言（分母 264 → 292，`--selftest --ui --batch-z` PASS 293/292），旧断言按新契约调整 6 处（草稿关闭弹窗期望、tray-settings 不再叫 bringToFront、filter-reset / 远端索引相关、临时标签）。

已知边界（沿用）：

- 极端内存回收（切标签全窗重绘）为既定行为，不算 bug。
- native（MdXaml）预览不做实时刷新与 Mermaid 渲染；实时预览走 WebView2。
- 三区高度暂只做进程内记忆（重启回到三等分）；另存「上次目录」同理。
- 既有环境项偶发（`panel-lazy-calendar` 计时、窗口快速关闭的 Wpf.Ui ContentRendered 竞态）在自检里仍可能出现，复跑即过。
