using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CalDAVNet;
using Ical.Net.CalendarComponents;
using CalDavCalendar = CalDAVNet.Model.Public.Calendar;

namespace CalDavService;

/// <summary>
/// CalDAV implementation of <see cref="ICalendarService"/>.
///
/// Discovery, PROPFIND, REPORT, create and delete are done by CalDAVNet. Only the conditional
/// update needs a bare <see cref="HttpClient"/> (see <see cref="ManualRequests"/>).
/// </summary>
internal sealed class CalDavCalendarService : ICalendarService, ICalendarCatalogRefresher
{
    private readonly Uri baseUri;
    private readonly string userName;
    private readonly string password;
    private readonly HttpClient httpClient;

    /// <summary>Maps the public calendar id to the calendar the server named. Guarded by itself.</summary>
    private readonly Dictionary<string, CalDavCalendar> calendarsById = new Dictionary<string, CalDavCalendar>(StringComparer.Ordinal);

    /// <summary>卡X：在途的目录发现任务（单飞）。Guarded by <see cref="calendarsById"/> 的锁。</summary>
    private Task<IReadOnlyList<CalendarInfo>> inflightCatalog;

    public CalDavCalendarService(Uri baseUri, string userName, string password, HttpClient httpClient)
    {
        this.baseUri = baseUri ?? throw new ArgumentNullException(nameof(baseUri));
        this.userName = userName ?? throw new ArgumentNullException(nameof(userName));
        this.password = password ?? throw new ArgumentNullException(nameof(password));
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // 卡X（学 Thunderbird CalCachedCalendar.synchronize 的 mPendingSync）：
        // 多个 GetEvents 并发冷启动时，共享同一个在途发现任务 —— 之前 4 个日历各跑一遍
        // 完整发现（≈28 次 PROPFIND ⇒ 4.8 s），现在只跑一遍。
        lock (this.calendarsById)
        {
            if (this.calendarsById.Count > 0)
            {
                var known = new List<CalendarInfo>(this.calendarsById.Count);
                foreach (KeyValuePair<string, CalDavCalendar> pair in this.calendarsById)
                {
                    known.Add(new CalendarInfo(pair.Key, pair.Value == null ? string.Empty : pair.Value.Uri,
                                               pair.Value == null ? string.Empty : (pair.Value.DisplayName ?? string.Empty)));
                }

                if (known.Count > 0) return Task.FromResult<IReadOnlyList<CalendarInfo>>(known);
            }

            if (this.inflightCatalog == null)
            {
                this.inflightCatalog = this.LoadOrDiscoverCatalogsAsync(ct);
            }

            return this.inflightCatalog;
        }
    }

    /// <summary>
    /// 卡X：界面「刷新日历」按钮的入口 —— 丢掉内存表、在途任务与磁盘缓存，重新发现一次。
    /// </summary>
    public Task<IReadOnlyList<CalendarInfo>> RefreshCalendarsAsync(CancellationToken ct = default)
    {
        lock (this.calendarsById)
        {
            this.calendarsById.Clear();
            this.inflightCatalog = null;
        }

        CalendarCatalogCache.Clear();
        CalDavDiagnostics.I("CalDAV：手动刷新日历目录（已清内存表与磁盘缓存）");
        return this.ListCalendarsAsync(ct);
    }

    /// <summary>
    /// 先看磁盘目录缓存（Thunderbird 的 offlineCachedProperties 思路），未命中才真的去发现，
    /// 发现成功顺手落盘。失败不吞：依旧抛 <see cref="CalDavServiceException"/>。
    /// </summary>
    private async Task<IReadOnlyList<CalendarInfo>> LoadOrDiscoverCatalogsAsync(CancellationToken ct)
    {
        try
        {
            List<CalendarInfo> cached;
            if (CalendarCatalogCache.TryLoad(this.baseUri, out cached))
            {
                lock (this.calendarsById)
                {
                    foreach (CalendarInfo info in cached)
                    {
                        this.calendarsById[info.Id] = new CalDavCalendar
                        {
                            Uri = info.Href,
                            DisplayName = info.DisplayName,
                        };
                    }
                }

                CalDavDiagnostics.I("CalDAV：日历目录命中缓存（" + cached.Count + " 个，跳过发现）");
                return cached;
            }

            var discovered = await this.DiscoverCalendarsAsync(ct).ConfigureAwait(false);
            CalendarCatalogCache.Save(this.baseUri, discovered);
            return discovered;
        }
        finally
        {
            lock (this.calendarsById)
            {
                this.inflightCatalog = null;
            }
        }
    }

    private async Task<IReadOnlyList<CalendarInfo>> DiscoverCalendarsAsync(CancellationToken ct)
    {
        var client = CreateClient(this.baseUri);
        IEnumerable<CalDavCalendar> found;
        try
        {
            found = await client.GetAllCalendars().ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            throw new CalDavServiceException("读取日历列表失败。", ex);
        }

        ct.ThrowIfCancellationRequested();

        var result = new List<CalendarInfo>();
        foreach (var calendar in found)
        {
            var id = GetCalendarId(calendar);
            if (id.Length == 0)
            {
                continue;
            }

            lock (this.calendarsById)
            {
                this.calendarsById[id] = calendar;
            }

            result.Add(new CalendarInfo(id, calendar.Uri, calendar.DisplayName ?? string.Empty));
        }

        return result;
    }

    public async Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(
        string calendarId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct = default)
    {
        if (to <= from)
        {
            throw new ArgumentException("时间范围的结束必须晚于开始。", nameof(to));
        }

        ct.ThrowIfCancellationRequested();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        CalDavDiagnostics.I("CalDAV：GetEvents 开始 calendar=" + calendarId + " from=" + from.ToString("yyyy-MM-dd")
                 + " to=" + to.ToString("yyyy-MM-dd") + " base=" + this.baseUri);
        var calendar = await this.ResolveCalendarAsync(calendarId, ct).ConfigureAwait(false);
        CalDavDiagnostics.I("CalDAV：日历解析耗时 " + sw.ElapsedMilliseconds + "ms（display=" + (calendar == null ? "<null>" : calendar.DisplayName) + "）");
        var client = CreateClient(this.baseUri);

        IEnumerable<CalendarEvent> events;
        try
        {
            events = await client.GetEvents(calendar, from, to).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            CalDavDiagnostics.E("CalDAV：GetEvents 失败 calendar=" + calendarId + " 耗时=" + sw.ElapsedMilliseconds + "ms：" + ex);
            throw new CalDavServiceException($"读取日历「{calendarId}」的事件失败。", ex);
        }

        ct.ThrowIfCancellationRequested();

        var list = events.ToList();
        CalDavDiagnostics.I("CalDAV：GetEvents 完成 calendar=" + calendarId + " 原始=" + list.Count + " 条 耗时=" + sw.ElapsedMilliseconds + "ms");

        // 2026-11-28：RRULE 循环事件用**自己移植的展开器**（RruleExpander，来自 C++ 日历壳项目）。
        // 不用 Ical.Net 的 GetOccurrences：v5 API 在群晖事件上实测只出首日（14 资源仍回 14 条）。
        var expanded = new List<CalendarEventDto>();
        foreach (var src in list)
        {
            if (src == null) continue;
            try
            {
                var baseDto = EventMapper.ToDto(src);
                string rrule = (src.RecurrenceRules != null && src.RecurrenceRules.Count > 0)
                    ? src.RecurrenceRules[0].ToString()
                    : null;
                if (string.IsNullOrWhiteSpace(rrule))
                {
                    expanded.Add(baseDto);
                    continue;
                }

                DateTime startLocal = baseDto.Start.LocalDateTime;
                TimeSpan duration = baseDto.End - baseDto.Start;
                int startYmd = startLocal.Year * 10000 + startLocal.Month * 100 + startLocal.Day;
                List<int> days = RruleExpander.Expand(startYmd, rrule);
                foreach (int ymd in days)
                {
                    DateTime d0 = RruleExpander.FromYmd(ymd);
                    var occStart = new DateTimeOffset(d0.Add(startLocal.TimeOfDay), baseDto.Start.Offset);
                    if (occStart < from || occStart >= to) continue;
                    expanded.Add(baseDto with
                    {
                        Start = occStart,
                        End = occStart + duration,
                        Uid = (baseDto.Uid ?? string.Empty) + "@" + ymd.ToString("yyyyMMdd")
                    });
                }
            }
            catch (Exception ex)
            {
                CalDavDiagnostics.E("CalDAV：展开单条失败 uid=" + (src.Uid ?? "?") + "：" + ex.Message);
                expanded.Add(EventMapper.ToDto(src));
            }
        }
        CalDavDiagnostics.I("CalDAV：RRULE 展开 " + list.Count + " 个资源 → " + expanded.Count + " 条实例（区间 "
                             + from.ToString("yyyy-MM-dd") + "~" + to.ToString("yyyy-MM-dd") + "）");        return expanded
            .OrderBy(x => x.Start)
            .ToList();
    }

    public async Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default)
    {
        if (ev is null)
        {
            throw new ArgumentNullException(nameof(ev));
        }

        ct.ThrowIfCancellationRequested();

        var calendar = await this.ResolveCalendarAsync(calendarId, ct).ConfigureAwait(false);
        var uid = string.IsNullOrWhiteSpace(ev.Uid) ? Guid.NewGuid().ToString("D") : ev.Uid;
        var dto = ev.Uid == uid ? ev : ev with { Uid = uid };

        var calendarEvent = EventMapper.ToCalendarEvent(dto);
        var ical = EventMapper.ToCalendar(calendarEvent);
        var client = CreateClient(GetCalendarUri(calendar));

        bool created;
        try
        {
            created = await client.AddOrUpdateEvent(calendarEvent, ical).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            throw new CalDavServiceException($"在日历「{calendarId}」中创建事件失败。", ex);
        }

        if (!created)
        {
            throw new CalDavServiceException($"在日历「{calendarId}」中创建事件失败（服务器拒绝了请求）。");
        }

        return uid;
    }

    public async Task UpdateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default)
    {
        if (ev is null)
        {
            throw new ArgumentNullException(nameof(ev));
        }

        if (string.IsNullOrWhiteSpace(ev.Uid))
        {
            throw new ArgumentException("更新事件必须带 Uid。", nameof(ev));
        }

        ct.ThrowIfCancellationRequested();

        var calendar = await this.ResolveCalendarAsync(calendarId, ct).ConfigureAwait(false);
        var eventUri = GetEventUri(calendar, ev.Uid);
        var ical = EventMapper.Serialize(ev);

        var eTag = ev.ETag;
        if (string.IsNullOrWhiteSpace(eTag))
        {
            // The caller did not keep the ETag: read it first, so the PUT is still conditional.
            eTag = await ManualRequests
                .GetETagAsync(this.httpClient, eventUri, this.userName, this.password, ct)
                .ConfigureAwait(false);
        }

        await ManualRequests
            .PutEventAsync(this.httpClient, eventUri, this.userName, this.password, ical, eTag!, ct)
            .ConfigureAwait(false);
    }

    public async Task DeleteEventAsync(string calendarId, string uid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(uid))
        {
            throw new ArgumentException("删除事件必须带 Uid。", nameof(uid));
        }

        ct.ThrowIfCancellationRequested();

        var calendar = await this.ResolveCalendarAsync(calendarId, ct).ConfigureAwait(false);
        var client = CreateClient(GetCalendarUri(calendar));

        var deleted = await client.DeleteEvent(new CalendarEvent { Uid = uid }).ConfigureAwait(false);
        if (!deleted)
        {
            throw new CalDavServiceException($"删除事件「{uid}」失败（服务器拒绝了请求）。");
        }
    }

    private Client CreateClient(Uri uri)
    {
        return new Client(uri, this.userName, this.password, this.httpClient);
    }

    /// <summary>
    /// Finds the calendar for an id, discovering the calendars first if the id is not known yet.
    /// </summary>
    private async Task<CalDavCalendar> ResolveCalendarAsync(string calendarId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(calendarId))
        {
            throw new ArgumentException("calendarId 不能为空。", nameof(calendarId));
        }

        lock (this.calendarsById)
        {
            if (this.calendarsById.TryGetValue(calendarId, out var known))
            {
                return known;
            }
        }

        await this.ListCalendarsAsync(ct).ConfigureAwait(false);

        lock (this.calendarsById)
        {
            if (this.calendarsById.TryGetValue(calendarId, out var known))
            {
                return known;
            }
        }

        throw new CalendarNotFoundException(calendarId);
    }

    /// <summary>
    /// The public id is the last path segment of the href, percent-decoded: the library's own
    /// "uid" strips the owner in a way that depends on the server answering an owner property.
    /// </summary>
    internal static string GetCalendarId(CalDavCalendar calendar)
    {
        var href = calendar.Uri ?? string.Empty;
        if (href.Length == 0)
        {
            return string.Empty;
        }

        var query = href.IndexOf('?');
        if (query >= 0)
        {
            href = href.Substring(0, query);
        }

        var trimmed = href.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        var segment = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
        return Uri.UnescapeDataString(segment);
    }

    private Uri GetCalendarUri(CalDavCalendar calendar)
    {
        return new Uri(this.baseUri, calendar.Uri);
    }

    private Uri GetEventUri(CalDavCalendar calendar, string uid)
    {
        // Same URL shape CalDAVNet uses for create and delete: {calendar}/{uid}.ics
        var calendarUri = GetCalendarUri(calendar).ToString().TrimEnd('/');
        return new Uri(calendarUri + "/" + uid + ".ics", UriKind.Absolute);
    }
}
