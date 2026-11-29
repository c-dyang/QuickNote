# HANDOFF — 卡Q：日历事件源（CalDAV）+ 时间段事件 + DESCRIPTION 绝对 URL

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 基线 = **当前工作树**（含已验收的卡P2 绑定层：`DayBindingStore` / `DailyNoteService` / `PimBinding` 日期级状态 / `bind-*` 7 条断言，`SELFTEST 189/189`）。
> 产物写 `card0-skeleton\_cb_out\cardQ\**`。

## 一、为什么做

用户要把 QuickNote 做成「简单 Windows 日历的复刻」，日历层必须能：

1. **从 CalDAV 读事件**（现在 `CalDavSource` 两个方法都 `throw NotSupportedException`，只有 md 一路能跑）；
2. **加时间段事件**（现在只能加全天事件，面板里 `allDay: true, start: null` 写死）；
3. **把 md 绑定写进事件详情，且必须是完整绝对 URL** —— 手机只能读日历事件，残缺路径在手机上点不开（这条是用户当场纠正过的）。

参考实现已经固化成 skill：`~/.dsh/skills/caldav-calendar-shell/references/event-time-model.md`（**先读它**，时间段事件的分钟制模型、缺 DTEND 兜底、全天排他 DTEND、带引号 TZID 的坑都在里面，锚点带行号）。

## 二、定案（不要自行改方向）

### 2.1 事件时间模型（与参考实现对齐）

- 统一用「**当天分钟数**」：`startMin` / `endMin`，取值 0–1439；**`-1` = 全天**。
- 全天事件：`allDay=true`、`endMin=-1`；写 ICS 时 `DTEND` 用**次日**（RFC5545 排他）。
- 时间段事件：`allDay=false`、`endMin > startMin`；缺结束时间 ⇒ `startMin + 60`。
- 输入输出一律**本地时间 +08:00**，不做时区换算（拿到什么写什么）。

### 2.2 DESCRIPTION 契约（**本卡最高优先级**）

1. 新增配置键 `calendar_link_base`（字符串）。为空时按序推导：`webdav.public_url` → 外网常量（`cdn.sirenyp.cn:5055`）→ 最后回落 `webdav.url`。
2. 写事件时 DESCRIPTION 里放的链接**必须是完整绝对 URL**：`<base>/<dav_root>/<journal 相对路径>`，例
   `https://cdn.sirenyp.cn:5055/Webdavmini/Notes/journal/2026-11-29.md`
   —— 禁止相对路径、禁止无 scheme。现存的 `"QuickNote md: " + mdPath`（`EditorWindow.xaml.cs:2512`）必须改掉。
3. 写进 VEVENT 的 URL 与 `bindings.json` 里 `dav` 条目的 `url` **逐字相等**（同一个构造点产出，不许两处各拼一遍）。
4. 读回时用 `calendar_link_base` 做前缀剥离得到相对 `path`（走 WebDAV 打开）；剥不掉 ⇒ 该条按 `kind:"url"` 处理（系统浏览器），**不许猜路径**。
5. base 变了只**读时重建**，不批量改写历史文件、不改已写进日历的旧事件。

### 2.3 CalDAV 事件源

- `CalDavSource.ListAsync(from,to)`：走 `ICalendarService.GetEventsAsync`（`card1-caldav`，已 ProjectReference）；多日历用 `MultiCalendarService`，`calendar_enabled_ids` 为空 = 全部；**single-flight + 5 分钟 TTL**（面板打开会拉两次是历史已知问题）。
- `CalDavSource.CreateAsync(...)`：`CreateEventAsync`，时间字段按 2.1；成功后由调用方把 md 绑定写进 `bindings.json`（不要在本方法里建 md）。
- 未配置 / 401 / 超时 ⇒ `configured:false` + hint，**绝不回落 md**，且不改 `bindings.json`。

### 2.4 端点（`Services\PanelApiBridge.cs`）

| 端点 | 变化 |
|---|---|
| `GET /api/panel/bootstrap` | 事件条目增加 `startMin` / `endMin`（`-1` 表全天），保留旧字段兼容 |
| `POST /api/panel/event` | 入参加 `startMin` / `endMin`（可选，缺省全天）；走 2.3 的 CreateAsync |
| `POST /api/panel/bind` | 已有（卡P2）；本卡确保 `dav` 条目的 `url` 用 2.2 的绝对 URL |

### 2.5 可改文件（白名单）

- `Services\PanelEventSource.cs`、`Services\MultiCalendarService.cs`、`Services\PanelApiBridge.cs`、`Services\PimBinding.cs`（仅 URL 反解相关）、`Services\DayBindingStore.cs`（仅 url 构造相关）、`Services\PanelCalendarSource.cs`
- `EditorWindow.xaml.cs`（**只允许**动写事件的 `Description` 一处与配置读取，别碰布局）
- `card5-localcal\src\LocalCal\**`（仅 ICS 的 DTSTART/DTEND 与全天排他；**必须保持它的 31 个测试全绿**）
- `QuickNoteConfig`（新增 `calendar_link_base`）与设置页 `Views\SettingsPages\CalendarPage.*`（只加一个输入框，不做重排）
- **禁改**：渲染层 `Views\PreviewPane*`、`MarkdownRenderer`、`Views\SettingsPages\AppearancePage`、`EditorPane.xaml`、`TabManager.cs`、py 版、`~/.dsh\docs\**`、`~/.dsh\skills\**`

## 三、决策表

| 项 | 决定 |
|---|---|
| 时间单位 | 当天分钟（`-1` 全天） |
| 缺 endMin | `startMin + 60` |
| 全天 DTEND | 次日（排他） |
| URL 构造点 | 单点：`DayBindingStore` 的 `dav` 条目，`MakeEvent`/`CreateAsync` 复用它 |
| 缓存 | single-flight + 5 分钟 TTL，key = (from,to,enabledIds) |
| 配置项 | `calendar_link_base`（空则按 2.2 推导） |

## 四、上次怎么挂的（别重犯）

- **不许把 caldav/webdav 未配置偷偷回落**到 md 或本地（会撒错地方）。
- **不许改既有 selftest 判据数值**，也不许删断言；新增断言只能加。
- **不许边写边回读自己的产物再补全**；每文件一次写成。
- **口令不进日志**（只允许 user/url/path）。
- **不许做 UI 视觉验证**：不截图、不起窗口做视觉判断、不写视觉断言 —— 代码对了就交，UI 由主 agent 的用户实机验。
- 不整目录覆盖；产物只落 `_cb_out\cardQ\`。

## 五、验收（机械判据，必须自己跑通并贴原始输出）

```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release      # ① : error 计数 = 0
dotnet test  card5-localcal\LocalCal.sln -c Release                              # ② 31/31 全绿
QuickNote.Cs.exe --selftest --ui --batch-z                                       # ③ SELFTEST PASS n/n，n ≥ 189，批次逐条不降
```

新增断言（名称固定，≥6 条）：

| 断言 | 判据 |
|---|---|
| `caldav-list-window` | 造 2 个日历 × 3 天事件，`ListAsync(from,to)` 只返回窗口内条数 |
| `caldav-create-url-absolute` | 创建后 DESCRIPTION 文本 **以 `https://` 开头**，且与 `bindings.json` 该条的 `url` **逐字相等** |
| `caldav-timespan-roundtrip` | `startMin=870,endMin=930` 写出再读回，两者相等（分钟制不丢精度） |
| `caldav-allday-exclusive` | 全天事件 ICS 的 `DTEND` = 次日 |
| `caldav-missing-dtend` | 只有 `DTSTART` 的事件读回 `endMin == startMin + 60` |
| `caldav-cache-hit` | 同窗口连续两次 `ListAsync` ⇒ 底层 `GetEventsAsync` 只被调 1 次（TTL 内） |
| `caldav-unconfigured` | 未配置 ⇒ `configured:false` + hint，且 `bindings.json` mtime 不变 |

交付物：`VERIFY-CALENDAR.txt`（出现即算交付）、`NOTES.txt`、`DIFF.txt`、`build.log`、`selftest-batch-z-*.txt`、`localcal-test.txt`。

## 六、判断权与边界

- 允许：2.5 白名单内的实现 + 加 7 条断言 + 加 `calendar_link_base` 输入框。
- 不允许：改判据数值、动禁改清单、改版本号、打包发布、做 UI 验证。
- 拿不准 ⇒ `defer` + 理由写 `NOTES.txt`，别自己发明 schema。
- 时间盒 45 分钟；到点先交现状（`VERIFY-CALENDAR.txt` 写清做到哪一步）。
