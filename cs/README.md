# QuickNote（C# 重写版）源码

QuickNote 的 C# 重写实现：**.NET Framework 4.8 + WPF + WPF-UI 4.0.2 + AvalonEdit + WebView2**，
替代原来的 Python/tkinter 单文件版本（仍在仓库根目录）。发布产物（便携 zip / 安装器）见 Releases，
本目录只放源码与工程。

## 目录

| 目录 | 内容 |
|---|---|
| `card0-skeleton/` | 主程序 `QuickNote.Cs`（WPF 应用）+ `QuickNote.Cs.sln`；各卡验收记录见其 `_cb_out/` |
| `card1-caldav/` | CalDAV 客户端：vendored `CalDAVNet`（MIT，含 LICENSE）+ `CalDavService`（`ICalendarService` 门面）+ 单测 |
| `card2-webdav/` | `FileStore`：本地文件系统与 WebDAV 的统一抽象（`IFileStore`） |
| `core/` | `QuickNote.Core`：与 UI 无关的纯逻辑 |
| `card3-panel/` | 日历面板前端 `panel.html`（WebView2 内嵌；**后端未实现，见下**） |

## 构建

前置：Windows 10 1809+ / 11（x64）、.NET SDK 6.0+（仅构建用；产物是 net48，运行只需 .NET Framework 4.8）。

```powershell
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release
# 产物：card0-skeleton\src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe
```

运行时约定（无需安装）：

- 配置与数据都在 **exe 同目录的 `data\`**：`data\quicknote_config.json`、`data\notes\`、`data\__scratch.md`
- `card3-panel\panel.html` 要能被找到（打包时放 exe 同级 `card3-panel\`）
- `Everything64.dll`、`getsel-ahk.exe` 放 exe 同级即被加载（后者是摘录功能依赖）
- 可选环境变量：`QUICKNOTE_EVDLL`、`QN_SOFTWARE_RENDER=1`、`QN_NO_ACRYLIC=1`

## 自检

```powershell
QuickNote.Cs.exe --selftest                     # 6/6    基础：热键/WebView2/面板/隐藏
QuickNote.Cs.exe --selftest --ui                # 15/15  主窗骨架
QuickNote.Cs.exe --selftest --ui --batch-r      # 105    标签、打开保存、TTL、配置接线
QuickNote.Cs.exe --selftest --ui --batch-s      # 110    + 文件通道（Named Pipe / 文件队列）
QuickNote.Cs.exe --selftest --ui --batch-t      # 117    + 单实例/唤醒/钳屏/托盘/菜单退出
QuickNote.Cs.exe --selftest --ui --batch-u      # 124    + 搜索热键/投递 e2e/窗口几何/面板跟随/输入框自适应
QuickNote.Cs.exe --selftest --ui --batch-v      # 133    + 悬浮窗绑定/加载/保存/同步/回落
QuickNote.Cs.exe --selftest --ui --batch-w      # 144    + 空态/树右键/缓存删除/临时条目/灰标签/计算预览/配置健壮性/热键暂停
QuickNote.Cs.exe --selftest --ui --batch-x      # 147    + 版本/更新比较/getsel 解析优先级
```

批次是**累加**语义。跑之前先 `taskkill /IM QuickNote.Cs.exe /F` 并等 2 秒
（残留实例占着全局热键会让 `HOTKEY ok=false` 产生假失败）。

## 已知限制

1. **日历面板没有后端**：`panel.html` 会请求 `/api/panel/bootstrap` 与 `POST /api/panel/event`，
   这两条在 py 版与本版**都没有实现过**；`card1-caldav` 的 `ICalendarService` 已写好且被引用，只是还没接到面板上。
   日历↔Markdown 的 PIM 属后续版本。
2. 个别机器 WPF 硬件呈现通道异常（客户区整块不上屏，`RenderCapability.Tier` 不可信）⇒ `--software-render`
   或配置 `"software_render": true`；检测到 `Tier == 0` 会自动降级（`"auto_software_render": false` 可关）。
3. Acrylic 在部分驱动/远程桌面下会让客户区不上屏 ⇒ `--no-acrylic`。

## 验收记录

`card0-skeleton/_cb_out/<卡名>/` 里有每张卡的 `VERIFY.txt`（交付结论）、`DIFF.txt`、`NOTES.txt` 与真机截图；
`card0-skeleton/_cb_out/main-verify*/` 是主验收方独立复跑的结果。
py↔C# 的 28 条行为缺口对账表见 `card0-skeleton/_cb_out/cardD/MISSING.md`。

> 注：本仓库中的主机名 / 账号 / 口令示例均已替换为 `REDACTED-*` 占位符。
