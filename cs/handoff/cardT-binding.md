# HANDOFF — 卡T：面板日历层接线 + md↔条目绑定 + 窄回写（card0-skeleton）

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 本卡只改 `card0-skeleton/src/QuickNote.Cs/**` 的 7 个文件（见 §6），产物写 `card0-skeleton\_cb_out\cardT\**`。
> **同时另有一张卡在并行写 `card5-localcal/`（本机 ICS 日历服务），那条链你不要碰。**

## 一、为什么做这件事

QuickNote C# 版日历面板（`Ctrl+Alt+C`）后端是卡P 交付的：`Services/PanelApiBridge.cs` 拦 `https://quicknote.invalid/api/panel/*` 就地应答，事件源唯一实现是 `Services/MdJournalSource.cs`（扫 `journal_dir` 下 md 文件，文件名即日期）。三个病：

1. **没有日历层**：条目只有文件名日期，没有真实起止时间；`ICalendarService`（`card1-caldav`，5 方法已就绪）在 app 里零调用。
2. **md 与条目没有绑定**：md 头里有 `<!-- qn-journal: uid=... -->` 锚，日历条目里的路径没人读，两边各说各话。
3. **降级即缺功能**：日历层一旦不可用，面板就只剩 md 扫描这一条路，且没有"这个文件绑没绑日历"的任何提示。

用户 2026-11-28 08:46 / 08:51 拍板：**md 绑定日历（md = 内容真源，日历层 = 时间轴）**；日历层可插拔（CalDAV / 本机）；**绑定只靠一个路径/URL，不许新建索引文件**；**不是双向同步**，只做"日历侧改标题/时间 → 回写 md 元信息"的窄回写；**任何降级都不许缺功能**。

本卡做的是"接线 + 绑定 + 窄回写"这一层。本机 ICS 实现由并行的卡Q 交付，本卡**只依赖 `ICalendarService` 接口**，自检里注入 fake。

## 二、要做成什么样

**新增 1：`Services/PimBinding.cs`**

- `internal static string ReadUid(string mdText)` → 复用 `MdJournalSource.ReadUid`
- `internal static bool TryGetMdPath(string description, string journalDir, out string relativePath)`
  - 条目侧约定：`Description` 里出现 md 路径（可以是绝对路径，也可以是相对 `journal_dir` 的 `YYYY-MM-DD-<slug>.md`）
  - 抽路径时容忍前后空白、`file://` 前缀、`http(s)://<webdav>/<root>/<journal_dir>/` 前缀（取最后一段相对路径）
- `internal enum BindingState { Bound, Missing, Orphan }`
- `internal static BindingState Classify(bool mdExists, bool calHasEntry)`

**新增 2：`Services/PanelCalendarSource.cs`（`IPanelEventSource` 的合成实现）**

```csharp
public PanelCalendarSource(ICalendarService cal, string calendarId,
                           IPanelEventSource mdFallback, Func<bool> calendarEnabled)
```

- `ListAsync(from, to)`：
  1. `calendarEnabled()==false` 或 `cal==null` ⇒ **原样返回 `mdFallback.ListAsync`**（零行为变化）
  2. 否则 `cal.GetEventsAsync(calendarId, from, to)` → 每条事件与 md 配对（uid 双向：md 头锚 ↔ 文件名）
  3. 合成 `PanelQueryResult`：日历事件为主，`binding` 状态随条目带出；md 里有锚但日历无条目的 ⇒ 追加为 `orphan` 条目（不丢内容）
  4. **`cal` 抛异常 ⇒ try/catch 全包，退回 `mdFallback`，`Log.Warn` 一次**（绝不空面板、不抛到 UI）
- `CreateAsync` / `TouchMetaAsync` 等委托给 md 侧（落文件仍走 `MdJournalSource`）

**新增 3：窄回写 `UpdateFromCalendar(uid, summary, start, end)`**

- `cal.UpdateEventAsync` → 成功后再改 md：**只改元信息块**（`- 时间：` / `# <日期> · <标题>` 两处），正文与备注节逐字节不动
- 复用 `MdJournalSource` 里的锚/元信息解析思路，新增 `TouchMeta`；正文比对必须在自检里断言

**配置项（`QuickNoteConfig`）**

| 键 | 取值 | 默认 | 语义 |
|---|---|---|---|
| `calendar_backend` | `none` / `local` / `caldav` | `none` | `none` = 现状（md 即源）；`local` = 本机 ICS（本卡只留注入点，由集成卡接 `LocalCalService`）；`caldav` = 用 `caldav.*` 构造 `CalDavCalendarService` |
| `calendar_id` | 字符串 | 空 | `caldav`/`local` 用的日历 id |

- 非法值 ⇒ 回落 `none` + `Log.Warn`
- 设置页：`Views/SettingsPages/LocalPage.xaml` 在「日志后端」下方加一行下拉（无 / 本机 / CalDAV），照卡P3 的写法（索引即取值）
- `calendar_backend=caldav` 但 url/user/password 任一为空 ⇒ `configured:false` + hint「calendar_backend=caldav，但 CalDAV 未配置」

**自检：新增 `--batch-z`**

- 累加语义：`--batch-z` 必须让 r..z 全跑；**每条前置批次的执行条件都要加 `|| batchZ`**（卡L NOTES 记过这个坑：只改 total 不够，会掉到 72）
- 既有十一批条数不得降：`6/6 15/15 105/105 110/110 117/117 124/124 133/133 144/144 147/147 160/160 166/166`

## 三、用户/上级已定的决策（不要替他改）

| 决策 | 内容 |
|---|---|
| md = 内容真源 | 日历层只提供时间/标题/日历归属；正文永远在 md |
| 绑定只靠路径 | **禁止**新建 `pim_cache.json` 之类索引（用户明确否掉）；代码里不得出现该文件名 |
| 不是双向同步 | 不做 CalDAV 双向、不做冲突合并 UI；只做元信息窄回写 |
| 降级不缺功能 | cal 不可用一律退 md 源，面板不空、不抛错、有 hint |
| 不碰并行卡 | 不改 `card5-localcal/**`、`card1-caldav/**`、`card2-webdav/**`、`_refs-20261128/**` |
| 语法 | 与既有卡一致：不用 `using var` / `string?` / `is not` / target-typed new。**若要构造 `CalendarEventDto`（`init`-only）而编译报错，允许新增 `Compat/IsExternalInit.cs` shim 并在 NOTES 记一笔** |
| 真实配置只读 | 不得改 `src/QuickNote.Cs/bin/Release/data/quicknote_config.json`；自检与真机全用临时配置 |

## 四、上一轮/常见失败长什么样

- **整份重写配置文件** → 必挂：必须用现有"外科手术"写法（只替换单个键块，别的不动，参考 `SaveAppendTargets` / `SaveTempCache`）。
- **累加批次只改 total** → 前置批次不跑，passed 掉到 72/144。改 14 处条件 + 早退链 + `Fail()` 分母。
- **面板空数据当成功** → `configured:false` 必须显式带 hint 文案。
- **异常吞掉不记日志** → 降级路径必须 `Log.Warn` 一次，且只记 user/url，**绝不记口令**。
- **改完不跑全量回归** → 只跑 `--batch-z` 不算验完，十一批全跑。

## 五、验收标准与工具（你自己验，验到 PASS 再交）

- 构建：`dotnet build card0-skeleton/src/QuickNote.Cs/QuickNote.Cs.csproj -c Release`（0 错误）
- 自检：`src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe --selftest --batch-z`，并逐条复跑 `--selftest` / `--ui` / `--batch-r|s|t|u|v|w|x|y`
- 通过条件：**BATCH_Z 断言 ≥ 12 条、全部 `ok=true`；十一批条数不降（上表列出）；0 个 fail 行**
- BATCH_Z 必测（逐条给 ok 行）：
  1. `UI cal-backend-default ok=true value=none`（缺键 ⇒ none）
  2. `UI cal-backend-invalid ok=true value=none`（写 `bogus` ⇒ 回落 + warn）
  3. `UI pim-binding-bound ok=true`（fake cal 1 条 + md 存在 ⇒ 合成 1 条，binding=bound）
  4. `UI pim-binding-missing ok=true`（cal 有事件、md 不存在 ⇒ binding=missing，不抛）
  5. `UI pim-binding-orphan ok=true`（md 有 uid、cal 无条目 ⇒ 条目仍出现在结果里，binding=orphan）
  6. `UI pim-fallback-on-error ok=true events>=1`（fake cal 抛异常 ⇒ 退 md 源，结果非空）
  7. `UI pim-meta-rewrite ok=true body_unchanged=true`（窄回写：改 summary ⇒ 标题行变、正文逐字节相同）
  8. `UI pim-no-cache ok=true`（工程内不存在 `pim_cache` 引用）
  9. `UI cal-caldav-unconfigured ok=true configured=false`（backend=caldav 但 url 空 ⇒ configured:false + hint）
  10. `UI cal-settings-roundtrip ok=true value=caldav`（设置页索引 ↔ 配置键往返）
  11. `UI pim-none-identical ok=true events=N`（backend=none 时结果与纯 md 源逐条一致）
- 交付物（落 `card0-skeleton\_cb_out\cardT\`）：`VERIFY.txt`（**出现即算交付**）、`NOTES.txt`、`DIFF.txt`、`verify_batchz.txt`（自检原文）

## 六、你的判断权与边界

- 本次**只碰这些文件**（清单外一律不改，需要时先停下来在 NOTES 里写 `defer`）：
  - 新增：`src/QuickNote.Cs/Services/PanelCalendarSource.cs`、`src/QuickNote.Cs/Services/PimBinding.cs`、`src/QuickNote.Cs/Compat/IsExternalInit.cs`（仅编译确实需要时）
  - 修改：`src/QuickNote.Cs/Services/PanelApiBridge.cs`、`src/QuickNote.Cs/EditorWindow.xaml.cs`、`src/QuickNote.Cs/SelfTestRunner.cs`、`src/QuickNote.Cs/Views/SettingsPages/LocalPage.xaml`（+ `.cs` 若存在）、`src/QuickNote.Cs/Views/SettingsWindow.xaml.cs`
- 被改文件先备份 `*.bak-20261128-cardT`（同目录）。
- 跑自检前 `taskkill /IM QuickNote.Cs.exe /F` 并等 2 秒。
- 不打包、不发版、不改版本号、不写注册表、不装软件。
- 不确定的接口形态：按 `card1-caldav/src/CalDavService/ICalendarService.cs` 与 `card2-webdav/src/FileStore/IFileStore.cs` 的现行契约走，不要猜。
