# QuickNote 速记工具

本地/WebDAV 双栈 Markdown 编辑器 · 全局热键摘录 · 日历面板 · Markdown 预览。

> **主链 = C#（WPF / .NET Framework 4.8）**，源码在本仓根目录，`main` 分支即主链。
> **Python 版已归档**：原 3980 行 tkinter 单文件实现移到 [`archive/python/`](archive/python/)，只作历史参考，**不再维护、不再修 bug**。

---

## 目录

| 路径 | 是什么 | 状态 |
|---|---|---|
| `card0-skeleton/src/QuickNote.Cs/` | 主程序（WPF，编辑器/文件树/搜索/面板/设置/预览） | ✅ 主链 |
| `card1-caldav/` | CalDAV 服务层（`ICalendarService`）+ vendored `CalDAVNet`；含 `RruleExpander`（群晖 RRULE 客户端展开） | ✅ 单测 + 真机全通 |
| `card2-webdav/` | 文件层（`IFileStore`，本地 + WebDAV 同构） | ✅ 单测 + 真机中文路径通 |
| `card3-panel/` | 日历面板（纯 HTML/CSS/JS，无框架无 CDN） | ✅ 直接读缓存 + 后台刷新 |
| `card5-localcal/` | 本地日历库（`LocalCalService`，无 CalDAV 时的落地层） | ✅ 单测 |
| `handoff/` | 各卡 CB 派工单（六段上下文） | 存档 |
| `preview-native/` | 预览重构派工单 | 存档 |
| `PREVIEW-ISSUE-HANDOFF.md` | 预览面板「纵向不铺满」问题交接与根因复盘 | 文档 |
| `archive/python/` | **旧 Python 版（tkinter 单文件）** | 🗄 归档，不再维护 |

## 构建与运行

```powershell
# 需要 .NET SDK 8+（编译 .NET Framework 4.8 目标）+ Windows 10/11 x64
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release
.\card0-skeleton\src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe
```

## 自检与打包

```powershell
# 全量自检（GUI 子系统程序，需重定向 stdout 取结果）
Start-Process .\card0-skeleton\src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe `
  -ArgumentList '--selftest','--ui','--batch-z' -NoNewWindow -Wait `
  -RedirectStandardOutput selftest.txt
# 期望最后一行：SELFTEST PASS 182/182

# 产物：便携 zip + SFX 安装包（版本号用日期）
cd card0-skeleton\_release
.\package.ps1   -Version '3.0.0-2026-11-28'
.\make-sfx.ps1  -Version '3.0.0-2026-11-28'
.\verify-artifacts.ps1 -Version '3.0.0-2026-11-28'   # 期望 TOTAL PASS
```

## 版本与 tag 约定

- Git tag 一律 **`v3-YYYY-MM-DD`**（例：`v3-2026-11-28`），**不再推算语义化版本号**。
- 产物文件名带同一日期：`QuickNote-v3.0.0-<日期>-win64.zip`、`QuickNote-Setup-v3.0.0-<日期>.exe`；
  程序自身的 `AssemblyVersion` 仍是 `3.0.0`，校验脚本按「基础版本号」比对。

## 行为规格

改行为前先读规格：21 个配置项、4 个全局热键、17 域 105 条行为、14 条坑表。

- 本地：`~/.dsh/docs/2026-11-26-quicknote-behavior-spec.md`
- 预览面板排障复盘：`~/.dsh/docs/2026-11-28-quicknote-preview-vertical-fill.md` 与仓内 `PREVIEW-ISSUE-HANDOFF.md`

## 核心功能（C# 主链）

- **多标签编辑**：本地 + WebDAV 双栈文件树，双击打开、新建/删除/重命名，右键设为追加目标
- **永久草稿**：启动即建草稿标签，输入即存；`= 100+200` 行内计算
- **全局摘录**：`Ctrl+Alt+Q`（可改）取当前选中文本，浏览器窗口自动带标题与 URL
- **日历面板**：`Ctrl+Alt+C`，先读本地缓存立刻出画面，再后台拉 CalDAV 刷新
- **CalDAV/本地日历**：绑定 md 到日期即建日历事件，`qn-event` 回写 front matter
- **Markdown 预览**：`Ctrl+P`，MdXaml（FlowDocument）渲染，零浏览器依赖
- **文件搜索**：`Ctrl+Shift+F` 借 Everything 引擎秒搜；`F3` 标签内文本搜索
- **悬浮速记**：`Ctrl+Shift+T` 半透明置顶小窗
- **热键分层**：全局只有 抓取 / 日历 / 唤醒 三条；预览 / 查找 / 悬浮 为窗口级，不占系统热键

## 归档说明（Python 版）

`archive/python/` 内是 2026-08 之前的 tkinter 实现，保留原因只有「行为对照」：

```powershell
cd archive\python
python quicknote.py        # 能在旧环境跑起来，但不再接受 bug 修复与功能改动
```

对应依赖（Everything64.dll、getsel.ahk、图标）一并归档在该目录下。
