# TODO / 已知缺口

## 1. CalDAVNet 的引用方式（重要）

官方包 `HaemmerElectronics.SeppPenner.CalDAVNet`（1.1.0）只包含 `net7.0 / net8.0 / net10.0 / net11.0`
程序集，`Semisoft.CalDAVNet` 只有 `net10.0`，**都无法被 net48 引用**。本卡对目标框架的要求是 net48，
所以把 `SeppPenner/CalDAVNet`（MIT，v1.1.0 源码，2026-11-25 的 master）原样放进 `src/CalDAVNet/`，
只做降 TFM 到 `netstandard2.0` 的机械修补（见 `src/CalDAVNet/README.vendor.md`，改动共 6 处，均与
CalDAV 协议无关）。协议逻辑（PROPFIND / calendar-home-set / REPORT / Depth / getetag）全部仍是库代码。

若将来 WPF 壳升级到 net8.0+，可删除 `src/CalDAVNet/`，改用官方 NuGet 包，服务层代码无需改动
（唯一依赖是 `Client(Uri, user, password, HttpClient)` 这个 internal 构造函数）。

## 2. If-Match（本卡重点，已补）

`CalDAVNet` 的 `AddOrUpdateEvent` / `DeleteEvent` 都不发 `If-Match`。更新走
`src/CalDavService/ManualRequests.cs` 里的裸 `HttpClient` PUT，头里必定带 `If-Match`。
该文件是唯一绕过库的代码，且只做「取 ETag」与「带 If-Match 的 PUT」两件事。

## 3. 事件级 ETag 拿不到（后续可优化）

`Client.GetEvents` 的 REPORT 只取 `calendar-data`，把响应里的 `getetag` 丢掉了，因此
`CalendarEventDto.ETag` 在 `GetEventsAsync` 之后恒为 null。当前 `UpdateEventAsync` 在 ETag 为空时
先 `GET` 该 `.ics`（1 次额外请求）拿到 ETag，再带 `If-Match` PUT —— 结果正确，但不是零成本。

要做到「读列表时就带 ETag」，需要自己发 REPORT 并解析 `getetag`，属于复制协议逻辑，按分工要求没做。
建议给 CalDAVNet 上游提 PR：`GetEvents` 返回 ETag，或给 `AddOrUpdateEvent` 加 `ifMatch` 参数。

## 4. ListCalendarsAsync 会顺带拉全部事件

`Client.GetAllCalendars()` 内部对每个日历都发一次不带时间范围的 REPORT（库的 `DeserializeCalendarResource`
行为），因此列日历比预期重。日历数量少、事件多时会有可感知延迟。属于库的限制，未绕过。

## 5. 认证失败与「没有日历」无法区分

库在 PROPFIND 非 2xx 时返回空集合，服务层只能得到空列表。真正的 401 会表现为「没有日历」。
如果需要区分，应在 `ListCalendarsAsync` 前加一次探测请求（属于新增行为，未做）。

## 6. 事件 URL 不做百分号编码

URL 形如 `{calendarHref}/{uid}.ics`，与 CalDAVNet 的 create/delete 完全一致（它也不编码）。
正常 UID（GUID）不受影响；若调用方传入含 `/`、空格等字符的 UID，需要自行保证合法。
