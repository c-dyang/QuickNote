# HANDOFF — 卡1：CalDAV 服务层（C# 类库）

## 1 为什么做

QuickNote 是 Python 3.9 + tkinter 的单文件程序（3980 行），要迁到 C#/WPF。日历功能是**新增**的，用来替代已停用的 Windows 右下角日历（微软「邮件和日历」UWP 已于 2024-12-31 停止支持，其继任者新版 Outlook 不支持填写 CalDAV 服务器地址）。

本卡只做**数据层**，不碰任何 UI：把「CalDAV 日历的读写」封装成一个可单测的 .NET 类库，供后续 WPF 壳调用。

## 2 定案（不许改）

- 目标框架：**net48**（与现有 WPF 项目一致）；可加 `netstandard2.0` 多目标
- 库：`CalDAVNet`（GitHub `SeppPenner/CalDAVNet`，MIT；**NuGet 包名请自己用 `dotnet package search caldav` 确认**，可能是 `CalDAVNet` 或 `Semisoft.CalDAVNet`）+ `Ical.Net`（5.x）
- 测试：xunit，**用 mock HttpMessageHandler，禁止连真服务器**
- **接口签名由甲方给定，不得修改**（见第 3 段）

已核事实（甲方读过源码，可直接依赖）：`SeppPenner/CalDAVNet` 已实现 `calendar-home-set` 发现、`calendar-query` REPORT、`getetag`、`Depth` 头、`GetAllCalendars()`、`GetEvents(start,end)`、`DeleteEvent()`、`AddOrUpdateEvent(CalendarEvent, Ical.Net.Calendar)`。
**已知缺口：它不使用 `If-Match`**，更新时不带乐观锁 —— 这是本卡必须补齐的重点。

## 3 接口（落盘为 `src/CalDavService/ICalendarService.cs`，逐字照抄）

```csharp
namespace CalDavService;

public record CalendarInfo(string Id, string Href, string DisplayName);

public record CalendarEventDto
{
    public string Uid { get; init; } = "";
    public string Summary { get; init; } = "";
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public bool IsAllDay { get; init; }
    public string? Description { get; init; }
    public string? ETag { get; init; }
}

public interface ICalendarService
{
    Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default);
    Task UpdateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default);
    Task DeleteEventAsync(string calendarId, string uid, CancellationToken ct = default);
}

public interface ICalendarServiceFactory
{
    ICalendarService Create(string baseUrl, string user, string password);
}
```

## 4 上次怎么挂的

无，这是本仓库第一次派卡。

## 5 验收与工具（机械判据，必须自己跑过）

- `dotnet build` 退出码 0
- `dotnet test` 全绿，且**测试条数 ≥ 12**（报告写实际条数，不许含糊）
- 必测四类，缺一不可：
  1. **全天事件往返**：`IsAllDay=true` 时 `DTSTART` 用 `VALUE=DATE`，`DTEND` 必须 = 次日（RFC5545 排他）
  2. **`If-Match` 存在性**：更新请求的头里**必须**含 `If-Match`（用 mock handler 捕获 HttpRequestMessage 的 Headers 断言）
  3. **时区**：`DateTimeOffset` 序列化为 UTC、解析回本地不偏移
  4. **中文路径/标题**：含中文的 calendarId 与 summary 往返不丢字
- 低层 XML/HTTP 一律走 mock；**禁止** `HttpClient` 真发外网
- 交付物三个：`src/CalDavService/`、`tests/CalDavService.Tests/`、根目录 `CALDAV_OK.txt`
- `CALDAV_OK.txt` 恰好三行：
  ```
  BUILD=ok
  TESTS=<实际通过条数>
  NOTE=<一句话，写明 If-Match 是怎么补的>
  ```

## 6 判断权

- **不可改**：接口签名、net48 目标、库选型、`CALDAV_OK.txt` 的三行格式
- **可自主**：内部分层、DTO 辅助字段、异常类型、测试组织
- **遇 CalDAVNet 缺能力**（例如它不支持自定义头）：记 `TODO.md`，**不要重写 CalDAV 协议**；若必须绕过，用裸 `HttpClient` 发请求，并把该代码**隔离在单独文件** `ManualRequests.cs` 内
- 不确定 NuGet 包名时，宁可 `dotnet package search` 查两遍，也不要猜一个装上

## 7 目录

你的工作目录就是 `TempSave\qn-rewrite\card1-caldav\`，只在该目录内建工程、放产物。**禁止读写 `C:\Users\HTPC\WorkBuddy\Claw\` 下的任何文件**（生产代码，只读都不必）。
