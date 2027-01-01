# HANDOFF — 批E2：唤醒/悬浮 + Everything 文件搜索

## 1 为什么做

批D 之后剩两个"部分完成"域：

- **域 16 唤醒悬浮**：4 个全局热键都注册成功了，但 `ctrl+alt+f1` 与 `ctrl+shift+t` 的**行为是占位**（`AppShell.RegisterHotkeys` 里一个打日志、一个只弹气泡）。grep 实测 `WakeHotkey|BringToFront|Float` 相关行为 **0 处**。
- **域 7 Everything 搜索**：完全没做（grep 0 处）。但 RunEver 项目里有一份**现成可抄**的互操作实现，见 §4。

## 2 定案（不许改）

允许修改：
- `AppShell.cs`（热键行为接线）
- `EditorWindow.xaml.cs`、`EditorWindow.xaml`（服务"显示/搜索"入口）
- `Views/FileTreePane.xaml(.cs)`（搜索结果弹窗，如你需要）
- `SelfTestRunner.cs`

**允许新增**：
- `Services/EverythingSdk.cs`（见 §4，照抄后改命名）
- `Views/FileSearchPopup.xaml(.cs)`（如果决定用弹窗）

**不许碰**：`Views/CodeEditor.*`、`Views/SearchBar.*`、`Services/TabManager.cs`、`UiTheme.cs`、csproj、`core/`、`card1~3/`

> ⚠ **热键归属边界（重要）**：目前 `AppShell.RegisterHotkeys` 里四个热键全是块0 的占位，且**与 py 版错位**：
> | 键 | py 版语义 | 现在 |
> |---|---|---|
> | `ctrl+alt+q` | 摘录 | 日历面板 ← **批F2 抢回，本卡别动** |
> | `ctrl+alt+f1` | 唤醒 | 占位 ← **本卡做** |
> | `ctrl+p` | 预览 | 暂停 ← **批G2 抢回，本卡别动** |
> | `ctrl+shift+t` | 置顶悬浮 | 打日志 ← **本卡做** |
>
> 本卡**只动后两个**，前两个留给后续批次，避免三批抢同一个键。

## 3 功能规格

### 3.1 唤醒（`ctrl+alt+f1`）

- 主窗被隐藏（点 × 后隐藏到托盘）或最小化时，按热键 → **显示、恢复、置前、激活**
- 已在最前时不闪烁、不重新 Create
- 用 `ShowEditorWindow()`（`AppShell.cs:96` 已存在）实现，**不要重写一套**

### 3.2 置顶悬浮（`ctrl+shift+t`）

- 切换 `EditorWindow.Topmost`（true ↔ false）
- 状态栏提示 `置顶已开` / `置顶已关`
- 重启后不持久化（归域 17）

### 3.3 Everything 文件搜索（域 7）

- 入口：`视图 → 搜索文件...`（`F3` 当前被文本搜索占用，**不要抢**；菜单项的 `InputGestureText="F3"` 请改成 `Ctrl+Shift+F` 并在 `EditorWindow` 里绑这个键）
- 行为：弹一个输入框 → 调 `EverythingSdk.SearchAsync(query, limit)` → 列表显示 **文件名 + 完整路径**
- 双击结果 → 用现有 `TabManager` 打开该文件（**复用批C 的打开链路，不要新写一套**）
- 超过 50 条时只显示前 50 并标注 `... 还有 N 条`
- **Everything 不可用时**（服务没起 / IPC 失败）：弹一个明确提示 `Everything 未运行`，**不许静默失败**

## 4 Everything 互操作：照抄现成实现

`C:\Users\HTPC\WorkBuddy\Claw\claw-tools\runever\cs\Services\EverythingSdk.cs` 已在本机跑通（RunEver 在用），直接参考它的 IPC 协议（`EVERYTHING_IPC` 窗口消息 + `WM_COPYDATA`）。**不要自己重新发明协议**。

先确认服务在跑：
```
tasklist | findstr /i everything
```
若 `Everything.exe` 不在进程列表，则本卡的 `UI evi-search` 段应输出 `SKIP`（不算失败），但 `UI everything-sdk ok` 仍须验证 SDK 能正确报告"服务不可用"。

## 5 必须扩展的 selftest（`--batche2`）

⚠ 加一批要**同时改 5 处**，漏一处新段就永远走不到（详见批D HANDOFF §4 的清单）。本卡的批次字母是 **E2**（避开已有的 `--batche`），`HasBatchE2Flag()` 匹配 `--batch-e2`。

在现有 35 段后追加 5 段：

```
UI wake ok=true              ← 窗口 Hide() 后调用唤醒 → IsVisible=true 且 WindowState!=Minimized
UI float-toggle ok=true      ← Topmost false→true→false 各一次，读回一致
UI evi-sdk ok=true           ← EverythingSdk 能加载并给出明确"可用/不可用"判定（不可用也算 true）
UI evi-search ok=<true|skip> ← 服务可用时：搜 "quicknote" 有结果；不可用时 SKIP
UI evi-open ok=<true|skip>   ← 服务可用时：打开第一条结果 → Tab 出现；不可用时 SKIP
SELFTEST PASS 40/40
```

- `--selftest --ui --batch-e2` → 退出码 0 且 `PASS 40/40`
- **六套历史判据全部照旧**（`6/15/20/25/30/35`）

## 6 验收

- build 0 错误（**先杀运行中的 QuickNote.Cs，否则 MSB3026 重试**）
- `BATCH_E2_OK.txt`，八行：`BUILD=ok` + 六套历史 + `BATCH_E2=40/40`

## 7 判断权

- **不可改**：热键字符串（`ctrl+alt+f1` / `ctrl+shift+t` 必须保持）、`ShowEditorWindow` 的复用要求、打开链路复用 `TabManager`
- **可自主**：搜索弹窗的 UI、结果条数、Everything 的排序方式

## 8 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`、`runever\`（只读参考）
