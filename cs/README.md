# QuickNote

**不挂载远端磁盘，也能直接管理 WebDAV 文件；把 Markdown 内容和日历事件放进同一个轻量桌面工作区。**

Windows 原生（WPF / .NET Framework 4.8），8 MB 单 exe，免安装。

![platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)
![runtime](https://img.shields.io/badge/runtime-.NET%20Framework%204.8-512BD4)
![size](https://img.shields.io/badge/download-8.2%20MB%20zip-success)
![selftest](https://img.shields.io/badge/regression%20assertions-240%2B-brightgreen)
![license](https://img.shields.io/badge/license-MIT-blue)

![主窗](docs/images/main-window.png)

## 它其实解决的是两个"入口"问题

常见做法是把两件事都做重：要编辑远端文件，得先把 WebDAV 映射成系统盘（或装一个同步客户端把整个库拉下来）；要看日程，得打开一整套日历/知识库系统。

QuickNote 把这两个入口都压到最小：

- **文件入口**——不挂载、不同步整库，直接把 WebDAV 上的文件当工作区浏览和编辑。
- **时间入口**——不打开庞大的日历系统，点开就看今天的事件，顺带能建、改、删。

两者合起来才是一件事：**时间负责组织事件，Markdown 负责承载内容，本地与 WebDAV 负责存储。**

| 层 | 是什么 | 你会怎么用它 |
|---|---|---|
| **WebDAV 文件工作区** | 远端文件即工作文件，文件名索引本地缓存 | 打开就能改 NAS 上的笔记，不用同步盘 |
| **轻量时间轴** | 日历 + 当天事件 + 待办，一个热键唤出 | 看今天有什么，随手记一笔 |
| **个人信息管理** | 事件按日期组织，内容落在 Markdown | 从时间找到事，从事找到内容 |

## 一句话说清它和别人的区别

| 常见做法 | QuickNote 的做法 |
|---|---|
| 本地笔记库 + 同步客户端（Obsidian / Joplin / Logseq） | **远端直读直写**：你的 WebDAV 上的文件就是工作文件，打开即下载、保存即上传 |
| 自动保存，持续覆盖远端 | **只有你按保存才写远端**；编辑过程中的内容由**本地快照**兜底，保存成功后立即清除 |
| 应用内做端到端加密 | 加密落在存储与链路层：网盘版本历史、回收站、HTTPS/VPN。**应用不碰你的密码学** |
| 插件生态撑功能 | 内置核心：编辑 / 预览 / 文件树 / 日历 / 待办 / 浮窗，一个壳里齐活 |

同类里最接近的是 [QOwnNotes](https://github.com/pbek/qownnotes)（同样是纯 Markdown + 轻量原生 + 待办），差别是它依赖 Nextcloud/ownCloud 的同步客户端，而 QuickNote 自己就是个 WebDAV 客户端。

## 工程约束：为什么能这么小

轻量不是卖点，是**实现"两个入口塞进一个小程序"的工程约束**——只有原生栈才做得下来。

同机实测（HTPC / Windows / net48 / WPF / 单进程，`QuickNote.Cs.exe --mem-probe`）：

| 状态 | Private Bytes | Working Set |
|---|---|---|
| 主窗 + 若干标签 | **75.8 MB** | 88.5 MB |
| 空闲（不渲染） | — | 约 20 MB |
| 渲染中（用户实测） | — | 约 60 MB |

对照数据来自 [motemd.com/benchmarks](https://motemd.com/benchmarks)（Ubuntu 24.04 / i5-11300H、**PSS 整棵进程树**、100 KB 874 行文档、idle 后采样、3 次中位数）：Obsidian 1.12.7 **346 MB**、MarkText **405 MB**、Typora **457 MB**；Joplin **1575 MB / 18 进程**（另一来源同机实测）。

> **口径必须说明**：QuickNote 那一行是 Windows 上的 Private Bytes / Working Set 单进程，对照行是 Linux 上的 PSS 整棵进程树 —— **两者不是同一件事，跨口径差 2–4 倍很常见**。所以这张表只用来判断"落在哪个量级档位"，不作逐个排名；完整口径、复现方式与反例都记在仓库 `docs/` 的横评文档里。

## 界面

主窗：左边是文件树（本地 / 远端 / 临时三根并列），中间标签页，草稿自带 `*` 脏标记与独立配色。

捕获：热键唤出的快捷追加窗，标题栏就写着"来自哪个程序"，选个目标笔记按 `Ctrl+Enter` 就进去了。

![快捷追加](docs/images/quick-append.png)

时间轴：一个热键唤出日历，点某天看当天事件，底部一行"记一笔"直接落到选中日。

![日历时间轴](docs/images/calendar-timeline.png)

设置：连接 / 外观 / 编辑 / 追加 / 热键 / 诊断 六页；预览引擎与主题都可换，主题 CSS 只暴露六个变量。

![设置](docs/images/settings-appearance.png)

## 功能

### 捕获：不打断手上的事

- **全局热键摘录**：选中文字按一下，直接追加到你指定的笔记（默认 `Ctrl+Alt+Q`）
- **置顶浮窗**：随手记几条，失焦自动保存（`Ctrl+Shift+T`）
- **日历 + 待办面板**：CalDAV 日历、事件增删改、按天待办（`Ctrl+Alt+C`）
- 托盘常驻，单实例，支持从任何地方唤醒主窗

### 编辑与预览

- AvalonEdit 内核：Markdown 高亮、自动补全、草稿内算式
- **双预览引擎**：原生渲染（MdXaml）或 WebView2 渲染（可换 CSS 主题）
- 图片粘贴/拖拽、远端图片本地缓存、外链 Markdown 打开
- 按类型的标签页配色、草稿与未保存内容独立标记

### 远端与文件安全

- **WebDAV 直连**：群晖、坚果云、Nextcloud 等任何标准 WebDAV 都行
- **文件名索引**：全库按名秒搜，不阻塞界面（远端目录索引本地缓存，4 路并发维护）
- **崩溃恢复**：编辑中的正式文件会实时写本地快照；保存成功后自动清除；异常退出后能在临时树里找回
- 本地 / 远端双栈同构：同一套界面，本地目录与 WebDAV 都能当笔记根

### 工程质量

- **240+ 条回归断言**，`build 0 错误 + 全绿` 才发版
- 每次改动都跑真实 UI 自检（热键、面板、保存、退出、恢复都是被测项）

## 快速开始

1. 到 [Releases](https://github.com/c-dyang/QuickNote/releases) 下载 `QuickNote-v*-win64.zip`，解压到任意目录
2. 运行 `QuickNote.Cs.exe`，打开 **设置 → 本地**
3. 填两项即可开始：
   - **本地目录**（笔记根）
   - **WebDAV**：地址、账号、口令、根路径（可留空，只用本地）
4. 日历面板需要再填 CalDAV（可选）

### 默认热键

| 热键 | 作用 |
|---|---|
| `Ctrl+Alt+Q` | 摘录选中内容 → 追加到目标笔记 |
| `Ctrl+Alt+C` | 日历 / 待办面板 |
| `Ctrl+Shift+T` | 置顶浮窗速记 |
| `Ctrl+Alt+F1` | 唤出主窗口 |
| `Ctrl+P` | 预览当前标签 |
| `Ctrl+Shift+F` | 文件树内搜索 |

全部可在 **设置 → 热键** 里改。

## 系统要求

- Windows 10 / 11 x64
- .NET Framework 4.8（Win10 1903+ 自带）
- WebView2 Runtime（仅当预览引擎选 `web` 时需要；默认原生渲染不依赖）

## 构建与自检

```powershell
dotnet build QuickNote.Cs.sln -c Release

# 全量 UI 自检（需要没有其它实例在跑）
src/QuickNote.Cs/bin/Release/QuickNote.Cs.exe --selftest --ui --batch-z
```

数据层是两个可独立测试的类库：

```powershell
dotnet test tests/CalDavService.Tests/CalDavService.Tests.csproj -c Release   # CalDAV
dotnet test tests/FileStore.Tests/FileStore.Tests.csproj -c Release         # 本地 / WebDAV 同构文件层
```

## 已知边界（先说清楚，免得你试完觉得被骗）

- **仅 Windows**。没有 macOS / Linux 版本。
- **没有移动端**。笔记是纯 md 存在你的 NAS 上，手机上用 Markor / QOwnNotes 之类直接打开即可。
- **只按文件名搜索**，不做全文索引、不做双链图谱 —— 这是刻意的取舍：它是个速记本，不是知识库。
- **没有插件系统**，功能走内置。
- **不做应用内加密**。原因见上面「设计取舍」：远端就是唯一真身，应用层加密会让密钥失效等于全部笔记打不开。需要静态加密请用网盘的加密共享文件夹 / Cryptomator / `rclone crypt`。

### 关于"远端文件"的三条语义，别想当然

这三条是设计本身，不是缺陷：

1. **直接访问 WebDAV ≠ 本地同步盘。** 没有本地库镜像，网络断了就只有已打开的标签页和缓存的文件名可用。要离线编辑请用同步客户端。
2. **手动保存 ≠ 自动同步。** 你不动它，它就一个字节都不往远端写；编辑过程中的内容只落在本机临时快照里，崩溃/误关后可恢复。
3. **服务端版本历史 ≠ 客户端冲突合并。** 同名文件被两处先后写是 last-write-wins；能不能找回取决于你的网盘（如群晖 Drive 版本、回收站）。客户端的立场是"不替你合并，也不偷偷覆盖"。

## 许可证

[MIT](LICENSE) © 2026 c-dyang

---

### English in one paragraph

QuickNote is a small native Windows workspace (WPF, .NET Framework 4.8) that puts two things in one shell: **a WebDAV file workspace** — browse and edit Markdown that lives on your WebDAV server directly, no drive mapping and no full-library sync client — and **a lightweight timeline** — open today's calendar events and add/edit them without launching a calendar suite. Time organizes events, Markdown carries the content, local disk and WebDAV hold the bytes. ~76 MB private memory, single 8 MB exe, 240+ regression assertions gating every release.
