# quicknote-cs —— QuickNote 的 C# 重写（进行中）

> 本目录是 py 版 QuickNote（3980 行 tkinter 单文件）的 C# 重写产物。
> **先读行为规格书**：`~/.dsh/docs/2026-11-26-quicknote-behavior-spec.md` —— 21 个配置项、4 个热键、105 个行为（17 域勾选清单）、14 条坑表，全在里面。**不要回去读 py 源码来猜行为**。

## 目录

**当前版本：`2026.11.29`（`--version` 可读）；自检 `SELFTEST PASS 229/229`。**

| 目录 | 是什么 | 状态 |
|---|---|---|
| `card0-skeleton/` | 主程序（WPF net48 + WPF-UI 4.0.2 + AvalonEdit + Markdig，预览可选 WebView2/MdXaml） | ✅ 229 段自检全绿 |
| `card1-caldav/` | CalDAV 服务层（`ICalendarService`）+ vendored `CalDAVNet`（netstandard2.0），含目录缓存与单飞发现 | ✅ 单测 + 真机建读改删全通 |
| `card2-webdav/` | 文件层（`IFileStore`，本地 + WebDAV 同构） | ✅ 35 单测 + 真机中文路径通 |
| `card3-panel/` | 旧 HTML 面板（已被 WPF 原生日历面板取代，仅留作对照/回归素材） | 存档 |
| `card5-localcal/` | 本地日历后端（ICS 落盘，与 CalDAV 同构） | ✅ 单测全绿 |
| `handoff/` | 逐卡 CB 派工单（卡0 → 卡Y，含语义表/判据/白名单/护栏） | 存档（可复现每个改动） |

## 真机端点（2026-11-26 实测）

| 服务 | 地址 | 账号 |
|---|---|---|
| CalDAV | `http://192.168.0.13:5000/caldav.php/423cdy/` | `423cdy`（= DSM 账号） |
| WebDAV | `http://192.168.0.13:5005`，root `Webdavmini/Notes` | `driveto`（**≠ DSM 账号**） |

> ⚠ **5005=WebDAV，5000=CalDAV**。5000 同时是 DSM 管理界面，在 5000 上找 WebDAV 会拿到 405。

## 复现命令

```powershell
# 单测
dotnet test card1-caldav/CalDavService.sln -c Release
dotnet test card2-webdav/FileStore.sln -c Release

# 面板自检
node card3-panel/verify.js

# 真机探针（凭据走环境变量，不落盘）
#   QN_CALDAV_URL QN_CAL_USER QN_CAL_PASS
#   QN_WEBDAV_URL QN_WD_USER QN_WD_PASS QN_WD_ROOT
#   QN_MODE=read|write   QN_CAL_NAME=AI
dotnet build probe/probe.csproj -c Release
probe/bin/Release/net48/probe.exe
```

## 已知缺口

见 `card1-caldav/TODO.md`（6 条，其中两条要紧）：
1. `GetEvents` 的 REPORT 丢 `getetag` ⇒ `CalendarEventDto.ETag` 读取后恒为 null，更新时靠额外 GET 补 ETag（多一次往返）。
2. 库把 `PROPFIND` 的 401 吞成空集合 ⇒ **凭据错误会显示成"没有日历"**，配置向导必须自己先探测一次。

## 2026-11-29 这一版做了什么

| 方向 | 变更 |
|---|---|
| 标签 | 三态收口（常驻草稿不可关 / 临时标签退出静默存档 / 本地远端脏标签关闭与退出都要提示），临时树显示活跃标签·存档·缓存三类 |
| 文件树 | 树内过滤（过滤即检索，结果重建树，300ms 防抖、200 条上限、可取消）；本地检索 Everything 优先、无 Everything 时回落枚举 |
| 文件搜索弹窗 | **退役**：`Ctrl+Shift+F` 与「查找文件」菜单项已移除（树过滤替代），旧配置键 `search_hotkey` 只读不报错 |
| 日历 | 记一笔支持时间段与目标日历；面板月历行加 ⟳ 重新发现日历；目录缓存（`data\caldav-cache.json`，7 天 TTL）+ 并发发现单飞 |
| 日历面板 | 加载不再阻塞 UI（先出界面、数据后台补）；热键回调去抖合并；事件右键**编辑/删除**（多选 + 二次确认） |
| 稳定性 | 修复「关掉面板再按热键必闪退」：对已 Close 的窗口不再 `Show()`，宿主判活重建，`DispatcherUnhandledException` 兜底不再整进程退出 |

## 已知缺口

- CalDAV 仍是「每次全量拉窗口」：`sync-token` / `ctag` / etag 两级尚未接（学 Thunderbird 的 `CalDavEtagsHandler` 是下一步，参考 `handoff/` 里的诊断记录）。
- 目录缓存 7 天内不会自动发现「服务器上新增/改名的日历」，用面板 ⟳ 或删 `data\caldav-cache.json` 手动刷新。
- `GetEvents` 的 REPORT 丢 `getetag`（见 `card1-caldav/TODO.md`）。
