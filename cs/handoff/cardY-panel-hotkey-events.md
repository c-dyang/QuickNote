# HANDOFF — 卡Y：面板热键去抖 + 日历加载不阻塞 UI + 事件编辑/删除

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 基线 = 当前工作树（`SELFTEST PASS 223/223`，exe 851456 字节，已验证部署到 D:\Tools\QuickNote）。
> 产物写 `card0-skeleton\_cb_out\20261129-cardY\**`；**哨兵文件名 `VERIFY-cardY.txt`**（交付物第一项必须同名）。

## 一、为什么做（用户实测现象）

1. **面板迟迟不出现**：按 `alt+c`（面板热键）后窗口要 4–5 秒才出来，期间再按没有任何反应；日志里 16 秒内 7 次触发，每次只到「面板后端：calendar_backend=caldav…」就断，**没有**「面板宿主初始化 OK / ShowPanel 完成 loaded=True」。
2. **重复按会叠加**：`RegisterHotKey` 的 `WM_HOTKEY` 投递到注册线程（=WPF UI 线程）队列；UI 线程被 `await ReloadAsync()` 的 CalDAV 拉取扣住，按键全在队列里堆着，松手后一次性涌出 → 每次又各自拉一遍 4.8 秒的日历。
3. **缺少事件维护**：面板只能新建（记一笔）、点开 md，**不能编辑/删除事件**。

用户定调：「快捷键和计算别绑一个线程」（现象判断），修法按下面第三节，**不要跨进程**。

## 二、允许联网抄思路（不许抄代码）

允许并鼓励先查开源项目怎么做的，**但只借鉴交互与架构思路，不要复制源码**：

- 参考方向：Thunderbird 的 CalDAV 日历（`CalDavCalendar.sys.mjs` / `CalCachedCalendar.sys.mjs` 的缓存优先、`sync-collection` 增量）、DAVx5、Evolution、GNOME Calendar、以及 WPF 日历控件 Demo 的「事件编辑对话框」形态。
- **许可证纪律**：Thunderbird 是 MPL-2.0，其他项目多为 GPL/LGPL —— **一行代码都不许抄**，只许写「它们是这么做的」并自己实现。
- **不许新增 NuGet/第三方依赖**（项目是 net48 + WPF-UI 4.0.2 + AvalonEdit + Markdig/MdXaml，网络不可用时也要能编）。
- 联网查到的结论写进 `NOTES.txt`（带链接），不要写进代码注释里当权威。

## 三、定案（四件事，按此顺序做）

### 3.1 日历加载不阻塞 UI（最重要）

现在：`PanelWindow.NavigateAsync`（`PanelWindow.xaml.cs:150`）→ `await PanelView.ReloadAsync()` → `IPanelEventSource.ListAsync` → CalDAV 4.8 s。窗口在这条链完成前不显示。

改成：
- 面板**先显示**（月历骨架 + md/绑定数据 + 上一次的内存结果）；
- 日历数据在后台任务里拉，回来后 `Dispatcher.BeginInvoke` 刷新列表；
- 加载中在月历下方显示一行「日历加载中…」，完成后消失；
- **单飞**：上一轮还没回来时再次触发，不启动第二轮（复用同一个 Task）。

### 3.2 热键回调去抖 + 重入合并

- 面板热键回调里不许直接 `await` 任何数据操作；只 `Dispatcher.BeginInvoke` 排队。
- 合并规则：若面板正在加载中（3.1 的单飞 Task 未完成）或窗口已可见，**只把窗口置前 + 恢复上次内容**，不再触发新加载。
- 建议在 AppShell 的面板热键处理处加一个「最近一次 show 的时间戳 + 进行中标志」。

### 3.3 事件编辑（参考日历壳 `ShowEventDialog(parent, isEdit)`）

- 面板条目**右键菜单**：「编辑…」「删除」。
- 编辑弹一个对话框（标题 / 全天 / 开始 HH:mm / 结束 HH:mm / 日历），预填当前事件值；确定 → `ICalendarService.UpdateEventAsync(calendarId, dto)`；取消 → 不动。
- 需要给 `PanelCalendarSource` 加 `UpdateAsync(...)` / `DeleteAsync(...)` 转发（接口方法已存在，别改 `ICalendarService`）。
- 失败：状态栏一行 + `Log.Error`，**不弹窗**（面板风格）。

### 3.4 事件删除（参考日历壳的多选 + 二次确认）

- 单条：右键「删除」→ 确认「确定删除该事件？」→ `DeleteEventAsync`。
- 多条：支持 Ctrl/Shift 多选（若成本高可退化为「只做单条」，但要在 NOTES 里写明并说明原因）→ 确认「确定删除选中的 N 个事件？」。
- 删除成功后刷新列表；失败同 3.3。

## 四、可改文件（白名单）

`Views\CalendarPanelView.xaml(.cs)`、`PanelWindow.xaml.cs`、`Services\PanelCalendarSource.cs`、`Services\WebHostService.cs`、`AppShell.cs`（仅面板热键处理与装配）、`Services\HotkeyService.cs`（仅在确实需要时，且**不改**公开签名）、`SelfTestRunner.cs`（只加断言）。
**禁改**：`Services\UpdateCheck.cs`、`Views\SettingsWindow.xaml.cs`、`Views\SettingsPages\**`、`Services\TabManager.cs`、`card1-caldav\**`（日历层归我）、`card5-localcal\**`、py 版、`~/.dsh\**`。
新增文件只能落在 `Views\`（对话框）或 `Services\`（桥接），命名以 `Cal` 开头。

## 五、验收（机械判据，6 条；不做 UI 视觉判断）

```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release    # ① : error = 0
QuickNote.Cs.exe --selftest --ui --batch-z                                     # ② PASS n/n，n = 229，逐条不降
```

| # | 断言 | 判据 |
|---|---|---|
| 1 | `panel-lazy-calendar` | 假源 ListAsync 延迟 3 s ⇒ `ShowPanelAsync` 300 ms 内返回 true 且 `IsVisible=true`；3 s 后事件列表已填充 |
| 2 | `panel-hotkey-coalesce` | 连续触发面板热键 5 次（间隔 50 ms）⇒ `ListAsync` 只被调用 **1** 次 |
| 3 | `panel-event-edit` | 改标题+时间 → `UpdateEventAsync` 调用 1 次，`Summary`/`Start`/`End` 与输入一致 |
| 4 | `panel-event-delete` | 未确认时不调用；确认后 `DeleteEventAsync` 调用 1 次、参数 uid 正确 |
| 5 | `panel-event-edit-fail` | 假源抛异常 ⇒ 状态栏文案非空 + `Log.Error` 至少 1 条，且面板不崩（仍 IsVisible） |
| 6 | `panel-event-delete-multi` | 选 3 条删除 ⇒ `DeleteEventAsync` 调用 3 次、只确认 1 次；若退化为单条必须在 NOTES 说明并让本断言 `ok=skip`（skip 计入通过但要在 VERIFY 里标注） |

分母：223 → **229**；同时把 `SelfTestRunner` 里 `batchZOk != 33` 改成 `!= 39`、`total = 223` 改 `229`（`Fail()` 里的兜底同理）。

交付物：`VERIFY-cardY.txt`（哨兵）、`NOTES.txt`（含联网查到的开源做法 + 链接 + 许可证说明）、`DIFF.txt`、`build.log`、`selftest-batch-z-*.txt`。

## 六、护栏（违反即打回）

1. **不做 UI 视觉判断**：不截图、不评价观感；判据全是可枚举量。
2. **不许改既有断言**的数值或语义；新增只能加。
3. **不许吞异常**：任何失败必须 `Log.Error` + 状态栏。
4. **不许引入新依赖**、不许跨进程、不许改 `ICalendarService` 公开签名。
5. **不抄开源代码**（只借鉴思路），联网结论写 NOTES。
6. 每文件一次写成；产物只落 `_cb_out\20261129-cardY\`；不整目录覆盖、不改版本号、不打包、不部署。

## 七、判断权

- 允许：白名单内实现 + 6 条新断言。
- 拿不准 ⇒ `defer` + 理由写 `NOTES.txt`（多选删除允许退化，其他三条不许）。
- 时间盒 90 分钟；到点先交现状，`VERIFY-cardY.txt` 写清做到哪一步。
