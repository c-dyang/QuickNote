# cardAA · 日记模块（按钮建/开 + 删事件落盘写侧 + 面板只读标记）

## 一、为什么做这件事

QuickNote 现在的「日志落盘」是把**日历事件写成 md**（`MdJournalSource`，675 行，两种命名：`event` 一事件一文件、`day` 一天一文件同日追加）。

用户 2026-11-29 三轮纠正后定性：**这条链整体是跑偏的**——
- 日历事件本来就在日历面板能看，原生事件不归 QuickNote 管，**不是每个事件都该有 md**；
- 真正需要的是「日记 = 一天一个 md，按需创建/打开」，与日历**解耦**；
- 日历侧最多是**只读投影**：本地渲染一个「这天有日记」的标记，点它打开当日 md，**绝不往 CalDAV 写任何东西**。

已核对的事实（不要重新推导）：
- 一天一 md 的底层能力已有：`Services/DailyNoteService.cs`（82 行，`RelativePath` / `EnsureAsync` 幂等建 / `BuildContent` 模板 / `DailyNoteResult`）；
- `MdJournalSource` 里**读侧**（`AddDayEntries` / `ReadUid` / `ReadSummary` / `TryParseDate` / `Weekday` / `ContainsUid`）是面板 `calendar_backend=md` 的数据源，**必须保留**；
- md↔事件的双向跳转**早就存在**（`PanelApiBridge` 的 docs 读写端点 + 编辑器「绑定到日期」），本卡**不做**这部分；
- 日记设置当前在 `Views/SettingsPages/LocalPage.xaml`（`JournalDirBox:90` / `JournalNamingBox:99` / `JournalBodyBox:105`），透传属性在 `SettingsWindow.xaml.cs:272-276/381-383`；
- 面板日期格已有 `Views/CalendarPanelView.xaml.cs` 的 `DayCell`（`:171`）与 `Ellipse Dot`（`:187`），「事件小点：由后端 dots 决定」（`:256`）。

## 二、要做成什么样

1. **「今日日记」按钮**（主窗工具栏，`Views/EditorWindow.xaml` 的工具栏区域 + 代码后置）：
   点击 → 取今日日期 → `DailyNoteService.EnsureAsync(store, JournalDir, 今日)` → 用主窗打开该文件。
   幂等：文件已存在则不重写（mtime 必须不变）。
2. **删掉 `MdJournalSource` 的写侧**（事件→md 落盘整条）：
   `NamingEvent`/`NamingDay` 两套命名分支、`BuildContent`、`BuildDayEntry`、`BuildDayHeader`、`AppendBody`、`AppendLinkLine`、`Slugify`、`BuildLocalPath`，以及它们依赖的 `qn-journal` / `qn-entry` 锚**写入**逻辑。
   **保留** `ReadUid` / `ReadSummary` / `TouchAnchor`（若有读侧调用，先确认再决定）/ `AddDayEntries` / `CompareEvents` / `TryParseDate` / `Weekday` / `NormalizeDir` / `Combine`。
   判断依据：**删完之后 `MdJournalSource` 只剩「md → 事件」一个方向**，任何仍然产出 md 的路径都算没删干净。
3. **配置收敛**：`journal_naming` / `journal_body` 两个键保留在 json 里（旧配置不报错），但**不再影响行为**；读到旧值 `event` 时记一条 `Log.Warn`（例如「journal_naming 已废弃，日记改为一天一文件」）。`LocalPage` 里对应两个下拉框删除，`journal_dir` 改为「日记目录」一项 + 一行说明「点主窗『今日日记』按钮时自动创建」。
4. **面板只读标记**：`CalendarPanelView` 的日期格在「这天有日记」时显示一个标记（复用现有 `Dot` 机制或加一个视觉位；颜色/样式随意，用户本人验收视觉）。点击该日 → 打开当日 md。
   数据来源只允许：`DailyNoteService.RelativePath(JournalDir, date)` 在本地/WebDAV 目录里是否存在（可加一次 `store.ListAsync(dir)` 缓存）。**禁止**写 CalDAV、写 `bindings.json`、写任何远端状态。

## 三、用户已定的决策（不要替他改）

| 决策 | 内容 |
|---|---|
| 日记与日历 | **解耦**。日历只做本地只读标记，不写 CalDAV、不写 bindings |
| 触发方式 | 就一个按钮，**不要定时器**、不要开机补建 |
| 事件落盘 | **删掉**（event 与 day 两种 naming 的写入都属于要删的写侧） |
| 原子写 / 并发加固 | **不做**。我们本来就是 WebDAV 直读直写，群晖/坚果云有多版本，错了回滚即可 |
| 已生成的历史事件 md | 磁盘上不删、不迁，只是不再新增；设置页给一行说明 |
| 视觉验收 | 用户本人做；本卡**禁止**截图或肉眼判断 UI |

## 四、常见失败长什么样

1. **删不干净**：留下某个写入路径（例如 `TouchFileAnchor` 仍被写侧调用），结果跑一遍还产出 `-<标题>.md`。判据见断言 `journal-event-write-gone`。
2. **顺手动了读侧**：把 `AddDayEntries` 之类删了 → 面板 md 后端直接空掉。删之前先确认调用方。
3. **`EnsureAsync` 覆盖已有文件** → 幂等断言会红，且用户丢内容。
4. **面板标记去写远端**（为了"有日记"去 PUT 一条 CalDAV 事件）—— 明令禁止。
5. **三处字面量只改一处** → 自检必红。`SelfTestRunner.cs:419`（`total = 242`）、`:740`（`batchZOk != 52`）、`:11022`（`Fail()` 兜底 `total = 242`）三处必须同步。
6. **改到别的既有断言**：除 `pim-naming-default`（期望 `event` → `day`，本卡语义变更导致）之外，其它断言期望一个字都不许动。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton
dotnet build QuickNote.Cs.sln -c Release          # 期望 0 个错误
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_aa.txt" -RedirectStandardError "$env:TEMP\st_aa_err.txt" -Wait
Get-Content "$env:TEMP\st_aa.txt" -Tail 15
```

- **通过条件（缺一不可）**
  1. `dotnet build` → `0 个错误`
  2. 末行 `SELFTEST PASS 248/248`（242 + 6）
  3. 下列 6 条断言 `ok=true`：
     - `journal-today-create`（无当日文件 → 建出 `<YYYY-MM-DD>.md`，内容含日期标题）
     - `journal-today-open-idempotent`（已存在 → 打开且文件 mtime 与内容不变）
     - `journal-event-write-gone`（构造一次"从事件生成"的调用路径不存在/无效：以扫描日记目录前后文件数不变为准，且不存在 `-<标题>.md` 形态文件）
     - `journal-legacy-naming-warns`（配置 `journal_naming=event` 时行为等同 `day`，且日志出现废弃 WARN）
     - `journal-day-marker`（面板该日标记可见的数据判定为 true，无该日 md 时为 false）
     - `journal-marker-no-calendar-write`（标记渲染过程中，日历后端写方法调用次数 = 0，用现有 fake 源计数）
  4. `pim-naming-default` 的期望改为 `day`
- 交付物：`VERIFY-diary.txt`，内容 = build 尾 3 行 + 自检末 12 行 + 6 条断言原样行 + 改动文件清单（各 +/- 行数）+ 你认为需要 `defer` 的点。

## 六、你的判断权与边界

- 规范没写到的细节按「五年后还成立吗」判断；拿不准标 `defer` 写进 VERIFY，宁可少改一处。
- 时间盒 **60 分钟**。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`；不做原子写/并发改造。
- **本次只碰这些文件**（清单外一律不改，需要时先问）：
  - `src\QuickNote.Cs\Services\MdJournalSource.cs`（删写侧，保读侧）
  - `src\QuickNote.Cs\Services\DailyNoteService.cs`（如需小幅补 API）
  - `src\QuickNote.Cs\Views\EditorWindow.xaml` / `.xaml.cs`（工具栏按钮）
  - `src\QuickNote.Cs\Views\CalendarPanelView.xaml` / `.xaml.cs`（只读标记）
  - `src\QuickNote.Cs\Views\SettingsPages\LocalPage.xaml` / `.xaml.cs`（去掉两个下拉框 + 说明文字）
  - `src\QuickNote.Cs\Views\SettingsWindow.xaml.cs`（透传属性同步删除）
  - `src\QuickNote.Cs\SelfTestRunner.cs`（6 条新断言 + `pim-naming-default` 期望 + 三处字面量）
