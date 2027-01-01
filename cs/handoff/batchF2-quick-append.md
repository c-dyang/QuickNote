# HANDOFF — 批F2：快捷追加摘录（域 15）

## 1 为什么做

域 15（追加摘录，8+2 行为）完全没做（grep `QuickAppend|AppendService|GetSelection` **0 处**）。这是 QuickNote 的核心价值之一：**任意窗口选中一段文字 → 热键 → 落到笔记目标文件**。

配套的 AHK 采集器**已经编译好、契约已定稿**，不用你写采集逻辑：
- 源码：`claw-tools\quicknote\getsel.ahk`（6774 B，182 行）
- 可执行：`claw-tools\quicknote\getsel-ahk.exe`（1,272,832 B）—— **用这个**

## 2 定案（不许改）

允许修改：
- `AppShell.cs`（热键重映射 + 接线）
- `EditorWindow.xaml.cs`
- `SelfTestRunner.cs`
- `Services/QuickNoteConfig.cs`（或等价的配置读取类，**只加字段**）

**允许新增**：
- `Services/AppendService.cs`（调 AHK + 渲染 + 写文件）
- `Views/QuickAppendDialog.xaml(.cs)`

**不许碰**：`Views/CodeEditor.*`、`Views/SearchBar.*`、`Views/FileTreePane.*`、`Services/TabManager.cs`、`UiTheme.cs`、csproj、`core/`、`card1~3/`、`getsel.ahk`（只调用，不改）

## 3 热键重映射（本卡的核心动作之一）

现在的映射与 py 版**全错位**（块0 占位遗留）：

| 键 | py 版语义 | 现在 | 本卡处理后 |
|---|---|---|---|
| `ctrl+alt+q` | **摘录** | 日历面板 | **→ 摘录**（本卡） |
| `ctrl+alt+f1` | 唤醒 | 占位 | 批E2 已改，**本卡别动** |
| `ctrl+p` | 预览 | 暂停 | 批G2 会改，**本卡别动** |
| `ctrl+shift+t` | 置顶悬浮 | 打日志 | 批E2 已改，**本卡别动** |
| （日历面板） | — | `ctrl+alt+q` | **→ 改 `ctrl+alt+c`** |

"暂停"功能只保留托盘菜单项，不占全局热键（py 版也是如此）。

## 4 AHK 调用契约（已定稿，照做）

`getsel-ahk.exe` 的被调方式有硬约束：

```csharp
var psi = new ProcessStartInfo {
    FileName = "getsel-ahk.exe 的绝对路径",
    UseShellExecute = false,
    RedirectStandardOutput = true,   // ← 关键
    CreateNoWindow = true,
    StandardOutputEncoding = Encoding.UTF8,
};
```

**为什么必须 `RedirectStandardOutput = true`**：脚本里有 `AttachConsole(ATTACH_PARENT_PROCESS)`，若子进程继承真控制台就会 `AllocConsole()` 弹黑框。重定向后它拿到的是 pipe，`GetStdHandle(-11)` 非空，不会弹窗。

**stdout 格式**：

```
<选中文本>
---URL---
<url>            ← 仅当取到浏览器 URL 时才追加这最后一段
```

退出码：`0` = 有文本；`1` = 没抓到（**此时不弹窗、只 SetStatus**，py 版行为就是静默）。

## 5 功能规格

### 5.1 快捷键触发

`ctrl+alt+q` → 后台调 `getsel-ahk.exe`（**异步，不阻塞 UI 线程**，约 100~300ms）→ 拿到文本后弹 `QuickAppendDialog`。

### 5.2 弹窗（QuickAppendDialog）

- 预填：选中文本（**可编辑**）
- 顶部显示来源信息（有则显示 `> 来自 <进程名> | <标题>` 和 URL）
- 目标选择：下拉框列出 `append_targets`（配置里的多目标）；无配置时只有一个默认目标
- 按钮：**追加**（`Ctrl+Enter`）、取消（`Esc`）
- 关闭成本为零：`Esc` 立即关，不二次确认
- **没选目标时**：提示 `未选择追加目标`，不要静默

### 5.3 渲染与写入

模板（py 版默认值，逐字对齐）：

```
────────── %date% %time% ──────────
%content%%meta%
```

替换规则（`render_note`，py `quicknote.py` 同名函数）：
- `%date%` = `yyyy-MM-dd`
- `%time%` = `HH:mm:ss`
- `%content%` = 编辑框内容
- `%meta%` = 有 source 时 = `"> 来自 " + source + (" | " + title) + "\n" + ("> " + url + "\n")`；无 source 时为空串
- 结果**不以换行结尾时补一个 `\n`**
- 追加时**先确保目标文件以换行结尾**（避免粘连上一段）

写入走现成的 `IFileStore`（`FileStoreFactory`），**不要自己 File.AppendAllText**——WebDAV 目标也要能追加（先读全文再写回）。

### 5.4 配置字段（加到现有配置读取器）

```json
{
  "append_targets": [ { "name": "默认", "type": "local", "path": "notes/inbox.md" } ],
  "append_target":  { "type": "", "path": "" },
  "template": "────────── %date% %time% ──────────\n%content%%meta%",
  "hotkey": "ctrl+alt+q"
}
```

缺省时用上面的默认值（**不要因为配置缺失就不工作**）。

## 6 必须扩展的 selftest（`--batch-f2`）

⚠ 加一批要**同时改 5 处**（批次字母 `F2`，旗标 `--batch-f2`，方法 `HasBatchF2Flag`），漏一处新段永远走不到。现有批次：`batchb / batchE / batchC / batchD / batchE2`。

在现有 40 段后追加 5 段：

```
UI capture ok=true        ← 不测真 AHK（会抢焦点）：把 AppendService 的采集委托注入一个假实现，返回 "hello"
UI append-dialog ok=true  ← 弹窗出现，预填 "hello"，且有目标下拉
UI append-render ok=true  ← render_note 输出以 "────────── " 开头且含 "hello" 与结尾换行
UI append-write ok=true   ← 追加后目标文件内容包含新段，且**原内容未被覆盖**（先有 "PRE" 再追加，读回仍在）
UI hotkey-map ok=true     ← ctrl+alt+q 绑到摘录、面板改到 ctrl+alt+c、ctrl+p 与 ctrl+shift+t 仍是批E2 的（这四条断言一次验完）
SELFTEST PASS 45/45
```

- `--selftest --ui --batch-f2` → 退出码 0 且 `PASS 45/45`
- **七套历史判据全部照旧**（`6/15/20/25/30/35/40`）

## 7 验收

- build 0 错误（**先杀运行中的 QuickNote.Cs**，否则 MSB3026 连续重试）
- `BATCH_F2_OK.txt`，九行：`BUILD=ok` + 七套历史 + `BATCH_F2=45/45`

## 8 判断权

- **不可改**：热键字符串、AHK 的调用方式（`RedirectStandardOutput`）、模板逐字内容、stdout 解析格式
- **可自主**：弹窗布局、目标下拉的展示方式、错误提示措辞

## 9 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`
只读参考：`claw-tools\quicknote\quicknote.py`（`render_note` / `do_append`）、`claw-tools\quicknote\getsel.ahk`
