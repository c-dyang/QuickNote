# quicknote-cs —— QuickNote 的 C# 重写（进行中）

> 本目录是 py 版 QuickNote（3980 行 tkinter 单文件）的 C# 重写产物。
> **先读行为规格书**：`~/.dsh/docs/2026-11-26-quicknote-behavior-spec.md` —— 21 个配置项、4 个热键、105 个行为（17 域勾选清单）、14 条坑表，全在里面。**不要回去读 py 源码来猜行为**。

## 目录

| 目录 | 是什么 | 状态 |
|---|---|---|
| `card1-caldav/` | CalDAV 服务层（`ICalendarService`）+ vendored `CalDAVNet`（降到 netstandard2.0） | ✅ 23 单测 + 真机建读改删全通 |
| `card2-webdav/` | 文件层（`IFileStore`，本地 + WebDAV 同构） | ✅ 35 单测 + 真机中文路径通 |
| `card3-panel/` | 日历面板（纯 HTML/CSS/JS，无框架无 CDN） | ✅ 16 断言；待 WebView2 宿主 |
| `probe/` | 真机验收探针（只读 + 写操作自清理） | ✅ 可跑 |
| `handoff/` | 三张卡的 CB 派工单（六段上下文） | 存档 |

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

## 下一步

块0 骨架：WPF net48 + 托盘/热键（抄 `runever/TrayApp.cs`）+ WebView2 宿主加载 `card3-panel/panel.html`，然后把 105 个行为按 17 域搬进来。
