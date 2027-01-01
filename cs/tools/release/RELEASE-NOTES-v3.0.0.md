# QuickNote v3.0.0（C# 重写）发布说明

发布日：2026-11-28
仓库：`c-dyang/QuickNote`
产物：`QuickNote-v3.0.0-win64.zip`（便携，4.66 MB）、`QuickNote-Setup-v3.0.0.exe`（7-Zip SFX 安装器，3.37 MB）

## 这一版是什么

QuickNote 从 Python（tkinter，3980 行单文件）重写成 **C# / .NET Framework 4.8 / WPF**。
不是换皮：编辑器、文件树、预览、标签、热键、摘录追加全部重实现，并对齐了 py 版的可观察行为。

## 主要能力

| 域 | 内容 |
|---|---|
| 编辑 | AvalonEdit 编辑器、Markdown 补全、词法着色、草稿计算预览（`Ctrl+Enter` 定格）、缩放 8~48 |
| 文件树 | 本地 + WebDAV 双后端，三根视图（本地/远端/临时），右键新建/刷新/设为追加目标/删除缓存记录 |
| 标签 | 脏标记投影、TTL 临时缓存条目恢复成灰色标签、关闭前询问、退出回收未保存内容 |
| 预览 | WebView2 内嵌预览（`Ctrl+P`），远端图自动缓存、本地图走虚拟主机映射 |
| 检索 | Everything SDK：文件搜索弹窗（可配热键，默认 `Ctrl+Shift+F`）、临时条目双击定位 |
| 摘录 | 全局热键 `Ctrl+Alt+Q` 抓选中文本（依赖随包的 `getsel-ahk.exe`），按模板追加到目标文件 |
| 悬浮速记 | `Ctrl+Shift+T` 透明置顶窗：编辑**当前标签对应的文件**，`Ctrl+S` / 失焦 / 关闭三条保存路径写回，主窗同步 |
| 日历 / PIM | `Ctrl+Alt+C` 面板窗（按内容定尺寸、跟随光标定位）；面板后端把「记一条」落成 Markdown 日志文件（见下） |
| 外观 | 浅色/深色/跟随系统三态（全 `DynamicResource`）、Acrylic 背景、`float_alpha` 悬浮窗透明度 |
| 系统集成 | 单实例（`Global\` 优先）+ 第二实例经 Named Pipe 唤醒/投递路径、`.md` 关联、开机自启、更新检查 |

## 日历 ↔ Markdown（极简 PIM）

面板不再是死界面：`/api/panel/bootstrap` 与 `POST /api/panel/event` 由本程序用
`WebView2.WebResourceRequested` 就地应答，事件源是 **Markdown 日志目录 + 可插拔日历层**。
**md 永远是内容真源**；日历层只提供时间轴（时间 / 标题 / 归属），格式恒为 ICS。

启用方式（默认**关闭**）：设置 → 本地 → 填「日志目录」`journal_dir`（相对本地根，例如 `journal`），
之后在面板里「记一条」就会生成：

```markdown
# 2026-11-28 周六 · 例会

- 时间：全天
- 日历：例会
- UID：`qn-local:2026-11-28-例会`
- 链接：<webdav.url>/<root>/<journal_dir>/2026-11-28-例会.md

<!-- qn-journal: uid=qn-local:2026-11-28-例会 created=… updated=… -->

## 备注

例会
```

两个可选开关（设置 → 本地）：
- `journal_naming`：`event`（默认，`<日期>-<slug>.md` 一事件一文件）/ `day`（`<日期>.md` 一天一文件，条目用 `---` 分隔）
- `journal_body`：`note`（默认，内容进「## 备注」）/ `body`（直接作为正文）

`journal_dir` 为空时面板显示「日历后端未配置」提示，不写任何文件。

### 日历层（可插拔：none / local / caldav）

设置 → 本地 →「日历层」选择后端。三个档位都**不缺功能**：任何一档都能新建/查看，
日历层不可用时自动退回 md（面板不空、不抛），条目上仍标出绑定状态（`bound` / `missing` / `orphan`）。

- **`calendar_backend = none`**（默认）：只扫 md，行为与之前逐字节一致。
- **`calendar_backend = local`**：本机 ICS 日历库。事件 = `<日历目录>/<日历 id>/<uid>.ics`，
  一事件一文件；事件目录不存在时首次「记一条」自动建。
  - **`calendar_location = local`**（默认）：ICS 放 `local_root/calendar_dir`（本机）。
  - **`calendar_location = webdav`**：同一套 ICS 放 `webdav.root/calendar_dir`（跨设备），
    要求 WebDAV 的 url / 账号 / 根路径都填好；缺键时 `configured:false` + 提示，**不会偷偷回落本地**。
- **`calendar_backend = caldav`**：沿用 `webdav.*` 的 url / 账号 / 密码连 CalDAV（日历 id 选 `calendar_id`，
  留空 = `journal`）。已在真机 Synology Calendar 上验证：面板「记一条」→ 事件写入 CalDAV →
  `card1-caldav` 客户端读回同 uid / 标题 / 时间。
- **`calendar_dir`**（默认 `calendar`）：相对 store 根的日历目录，其下每个子目录是一个日历。

**不是双向同步**：新建时 md 与日历各写一份（md 为真源）；之后只有一条窄回写
（日历改标题/时间 → 只改 md 的标题行与时间行，正文一字不动）。不建任何索引文件 / 本地缓存库，
md 与条目的绑定只靠 uid 与文件路径。

## 相对 py 版的变化

- **配置文件不共用**：C# 版读 `<exe 目录>\data\quicknote_config.json`（键名与 py 一致），py 版那份不动。
- **`.md` 关联复用同一个 ProgID**：两者都叫 `QuickNote.md`，安装时只改它的 `shell\open\command` 与 `DefaultIcon`；
  `--unregister-md` 会按安装前的 `.reg` 备份原样还原，py 版关联随之回来。
- 行为对账表（28 条缺口 + 3 条计划内差异）见仓库 `cs/docs` 与各卡 `VERIFY.txt`。

## 已知限制

1. **日历面板的 CalDAV 已接线，但依赖你的服务器**：本机 / WebDAV 两档离线可用；
   CalDAV 档需要 `webdav.*` 里的 url / 账号 / 密码能连上服务器（已在 Synology Calendar 实测通过）。
   服务器不通时面板退回 md 源，条目不丢；提示文案会指出是哪一档没配好。
2. **个别机器的 WPF 硬件呈现会整块不绘制**（窗口在、内容全白，`RenderCapability.Tier` 还可能自报满血）。
   处理：`--software-render`，或在 `data\quicknote_config.json` 里设 `"software_render": true`。
   程序检测到 `Tier == 0` 时会自动降级（`"auto_software_render": false` 可关）。
3. **Acrylic 在某些驱动/远程桌面下会让客户区不上屏** → `--no-acrylic` 关掉即可。
4. **安装器是 7-Zip SFX，不是 Inno Setup**：只写 `HKCU`（不需要管理员），
   **默认不写「应用和功能」卸载项**；要卸载项需手动跑 `Register-Uninstall.ps1`（见安装目录）。
5. 依赖 **.NET Framework 4.8**（Win10 1903+ 自带）与 **WebView2 Runtime**（预览与面板需要）；
   Everything 服务可选（没有则搜索相关功能提示不可用）。

## 安装 / 卸载

便携：解压 zip，双击 `QuickNote.Cs.exe`。首次运行会在同目录生成 `data\quicknote_config.json` 与 `data\notes\`。

安装器：双击 `QuickNote-Setup-v3.0.0.exe` →
装到 `%LOCALAPPDATA%\Programs\QuickNote.Cs`（免 UAC）→ 建桌面/开始菜单快捷方式 → 调 `--register-md` 接 `.md`。

卸载：安装目录里的 `Uninstall.cmd`（会先备份配置到 `%LOCALAPPDATA%\QuickNote\backup\`，再还原 `.md` 关联、删快捷方式与目录）。

## 默认热键

| 键 | 动作 |
|---|---|
| `Ctrl+Alt+Q` | 摘录选中文本 |
| `Ctrl+Shift+F` | 搜索文件（Everything） |
| `Ctrl+P` | 预览当前标签 |
| `Ctrl+Alt+C` | 日历面板 |
| `Ctrl+Alt+F1` | 唤醒主窗口 |
| `Ctrl+Shift+T` | 悬浮速记 |

六个都可改（设置 → 热键），留空即禁用（文件搜索留空回落 `Ctrl+Shift+F`）。

## 质量状态

十一批自检全绿，共 **182 条**断言：

```
--selftest 6/6   --ui 15/15   --batch-r 105/105   --batch-s 110/110
--batch-t 117/117 --batch-u 124/124 --batch-v 133/133 --batch-w 144/144
--batch-x 147/147 --batch-y 166/166 --batch-z 182/182
```

发布前额外跑过：包内 exe 的 `--version` / `--selftest` / `--batch-x`（147/147）/ `--batch-y`（166/166）、
随包依赖完整性（含 `LocalCal.dll` 与 ICS 依赖闭包）、
以及「包里不含用户凭据」扫描（0 命中）。真机另跑了四档降级矩阵（local / local+webdav / caldav / none）。

## 命令行

```
--version / -v            打印版本
--check-update            检查更新（0=有新版 1=已最新 2=检查失败）
--register-md             把 .md 关联指向本程序（写 HKCU，写前自动导出 .reg 备份）
--unregister-md           按最近一次备份还原 .md 关联
--software-render        强制软件呈现
--no-acrylic             跳过 Acrylic 背景
--autostart              开机自启模式（只出托盘）
--selftest [--ui] [--batch-r|s|t|u|v|w|x|y|z]   自检
```
