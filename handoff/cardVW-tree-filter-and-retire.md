# HANDOFF — 卡VW（合并 V+W）：树内过滤落地 + 文件搜索弹窗退役

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 基线 = **卡U 交付后**的工作树（已验证：`build` 0 错 0 警告、`SELFTEST PASS 216/216`）。
> 产物写 `card0-skeleton\_cb_out\20261129-cardVW\**`；**哨兵文件名 `VERIFY-cardVW.txt`**。
> 本卡合并了原 cardV（树过滤）与 cardW（搜索弹窗退役）：**同一个能力替换**（一个入口换另一个入口），文件面重叠、顺序强相关，故不拆。

## 一、为什么做

- 树没有过滤能力，找文件要靠独立的「文件搜索」弹窗；而弹窗当年存在的原因就是树不会过滤（py 版在 tkinter Treeview 上写不明白）。用户拍板：**B 方案**——过滤即检索，用结果重建树。
- 树过滤做对之后，独立弹窗就是重复入口，**要连代码一起退役**（用户原话）。
- **保留 Everything**：`Everything64.dll` 与 `EverythingSdk.cs` 都不删 —— 本地根的文件名检索正是靠它（毫秒级、全盘）；树里已存在注入点 `FileTreePane._everythingSearch`（`:610/:660`），本卡直接复用。

## 二、现状事实（已核，别再猜）

| 事实 | 证据 |
|---|---|
| 本地**加载**（展开节点）不走 Everything | `card2-webdav\...\LocalFileStore.cs:45` 用 `DirectoryInfo.EnumerateFileSystemInfos()` |
| 本地**搜索**已有 Everything 通道 | `FileTreePane.xaml.cs:610/660`（`_everythingSearch` 注入点 + `EverythingSdk.SearchAsync`） |
| 独立弹窗只在 Everything 之上包了层 UI | `FileSearchPopup.xaml.cs:96` |
| 搜索弹窗/搜热键有 ~83 处引用、11 个文件 | 见 §2.4 清单 |

## 三、定案

### 3.1 UI（必须坐进树面板）

- `Views\FileTreePane.xaml` 顶部加一行过滤框（`TextBox`，占位「过滤文件名…」），**在树控件上方、同一面板内**，宽度随面板。
- `Esc` 或清空 ⇒ 复位；检索中显「检索中…」；无结果显示「无匹配」。
- **不做视觉断言**（观感由用户实机验），但要断言控件确实存在且是 `FileTreePane` 的后代。

### 3.2 检索后端（按根分流 + **可插拔后端**）

**新增抽象**（本卡必须做，否则没有 Everything 的用户会瞎）：

```csharp
interface ILocalNameSearch {                 // 只在「笔记根之内」按文件名找，不碰全盘
    Task<IReadOnlyList<string>> FindAsync(string keyword, int limit, CancellationToken ct);
}
```

| 实现 | 何时用 | 说明 |
|---|---|---|
| `EverythingNameSearch` | `EverythingSdk.Probe().Available == true` | 复用现有 `EverythingSdk.SearchAsync`，结果按当前本地根过滤 |
| `EnumerationNameSearch` | Everything 不可用（**没有装 Everything 的用户**） | `Directory.EnumerateFiles(root, "*"+kw+"*", AllDirectories)` + 5 分钟结果缓存 + `FileSystemWatcher` 失效；笔记根通常 <2 万文件，冷搜百毫秒级 |

- **所有本地检索入口都走这个接口**：树内过滤（本卡新增）与 `EditorWindow.OpenByFileName`（**日历回查的兜底**，现在 Everything 不可用就直接失败）两处共用一个实现。
- 远端根仍走 `IFileStore` 递归（深度 ≤4、结果 ≤200）；临时根走内存过滤。

| 根 | 后端 | 边界 |
|---|---|---|
| 本地 | `ILocalNameSearch`（Everything 优先，回落枚举） | 结果 ≤200，路径过滤到当前本地根之下 |
| 远端 | `IFileStore` 递归列举 | 深度 ≤4、结果 ≤200，超限截断并提示 |
| 临时 | 只过滤 `temp_cache` + `__unsaved_*` + 活跃临时标签三类已加载项 | 内存过滤，不落盘 |

### 3.3 交互细节

- 300ms 防抖；新检索 `CancellationTokenSource.Cancel()` 旧检索，**只有最后一次结果落地**。
- 结果树复用现有 `NodeContext`（`type` + `path`），保留祖先链、可展开；**不许新建第二套节点类型**。
- 清空过滤 ⇒ 恢复原懒加载树，**不许重新全量拉一次**（远端会卡死）。

### 3.4 删除清单（退役部分）

| # | 对象 | 处置 |
|---|---|---|
| 1 | `Views\FileSearchPopup.xaml(.cs)` | **整文件删** |
| 2 | `EditorWindow`：`OpenFileSearch()` / `OnSearchFileClick` / `IsSearchHotkey` / `RebuildWindowHotkeys` 的 search 分支 / `PreviewKeyDown` 搜索兜底 / 菜单「查找文件」/ 启动气泡里的 `Ctrl+Shift+F 搜索文件` 文案 | 删 |
| 3 | `AppShell.ResolveSearchSpec` 及搜索规格解析 | 删 |
| 4 | `HotkeyPage`「文件搜索热键」整行 + `SearchHotkeyEntry` | 删 |
| 5 | `SettingsWindow`：`SearchHotkeyBox` 属性、`InvalidInput` 绑定、校验数组那项、`SetFieldValue` 的 `search_hotkey` 分支 | 删 |
| 6 | `MenuCommands`「查找文件」命令 | 删 |
| 7 | 配置键 `search_hotkey` | **保留读取**：旧配置里有它，读了不许崩、`Log.Warn("已退役，忽略")` 一条；不再注册热键 |
| 8 | `Services\EverythingSdk.cs` + `bin\Release\Everything64.dll` | **保留**（树过滤的本地后端，见 §3.2） |
| 9 | `Views\SearchBar.xaml`（编辑区内查找） | **保留**，与文件搜索无关 |
| 10 | `SelfTestRunner` 里搜索弹窗/搜热键专属断言 | 删（列清单，见 §四） |

### 3.5 可改文件（白名单）

**新增** `Services\LocalNameSearch.cs`（`ILocalNameSearch` + 两个实现）。
改：`Views\FileTreePane.xaml(.cs)`、`Views\EditorWindow.xaml(.cs)`、`AppShell.cs`、`Views\SettingsPages\HotkeyPage.*`、`Views\SettingsWindow.xaml.cs`、`MenuCommands.cs`、`SelfTestRunner.cs`（加断言 + 删专属断言）、`Views\FileSearchPopup.*`（删）。
**禁改**：`Services\EverythingSdk.cs`、`Services\TabManager.cs`、`Services\UpdateCheck.cs`、`Services\Panel*`、`Views\SettingsPages\AppearancePage.*`、`card5-localcal\**`、py 版、`~/.dsh\**`。

## 四、验收（机械判据，8 条；不做 UI 视觉判断）

```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release    # ① : error = 0
QuickNote.Cs.exe --selftest --ui --batch-z                                     # ② 全绿；分母 = 卡U 基线 − 删除数 + 7，逐条不降
```

| # | 断言 | 判据 |
|---|---|---|
| 1 | `filter-ui-present` | 树面板内有过滤 `TextBox`（`FileTreePane` 后代，按逻辑树找），且 `Esc` 后 `Text == ""` |
| 2 | `filter-local-backend` | **双后端**：注入假 Everything ⇒ 结果树 3 个节点、祖先链完整、**未调用文件枚举**；再把 Everything 置为不可用 ⇒ 同一关键字用枚举后端仍命中 3 个节点（同一入口、同一结果形状） |
| 3 | `filter-remote-store` | 假 store 返 500 条 ⇒ 节点 ≤200、状态栏出现「已截断」；深度 >4 的分支不进入 |
| 4 | `filter-debounce-race` | 连打 5 次（间隔 <300ms）⇒ 检索调用 = 1；检索中再输入 ⇒ 只有最后一次结果落地 |
| 5 | `filter-reset` | 过滤后清空 ⇒ `Tree.Items.Count` 回到根节点数，且**不再新增检索调用** |
| 6 | `retire-surface-clean` | 退役面一次验完：全仓 `FileSearchPopup` / `OpenFileSearch` 命中 = **0**（排除 obj）；启动后注册热键数 = **5**；配置仍写 `search_hotkey="ctrl+shift+f"` ⇒ 不崩 + `Log.Warn` 含「已退役」 |
| 7 | `filename-recall-fallback` | **日历回查兜底**：`OpenByFileName("2026-11-27-例会.md")` 在 Everything 不可用时，仍通过枚举后端命中并打开（断言打开路径 = 假根下那个文件的绝对路径） |
| 8 | `selftest-removal-listed` | `VERIFY-cardVW.txt` 列出：删除的断言名清单 + 分母 before/after + 保留断言逐条 ok |

**分母豁免**：功能退役允许分母下降，但必须 ① 删的都是搜索专属断言；② 其余一条不少且全绿；③ 清单可核对。

交付物：`VERIFY-cardVW.txt`（哨兵）、`NOTES.txt`、`DIFF.txt`、`build.log`、`selftest-batch-z-*.txt`、`grep-before-after.txt`。

## 五、护栏（违反即打回）

1. **不做 UI 视觉判断**：不截图、不看观感。
2. **删除前先列清单**（完整路径 + 引用点 + grep 前后计数，写 `NOTES.txt`）。
3. **不许顺手删**：`EverythingSdk.cs` / `Everything64.dll` / `SearchBar` / `FileTreePane` 本体一律保留。
4. **不许吞异常**：检索失败要状态栏 + `Log.Warn`，不许静默变空树。
5. **不许**在清空过滤时重新全量拉。
6. 每文件一次写成；产物只落 `_cb_out\20261129-cardVW\`；不整目录覆盖、不改版本号、不打包。

## 六、判断权

- 允许：§3.4 清单内的删除 + §3.5 白名单内的实现 + 7 条新断言。
- 拿不准 ⇒ `defer` + 理由写 `NOTES.txt`，宁可少删一处。
- 时间盒 60 分钟（合并卡）。
