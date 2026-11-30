using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CalDavService;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 面板日历的一个事件（前端契约 <c>panel.html</c> 的 events[] 元素）。
    /// 日期一律用 <c>yyyy-MM-dd</c> 字符串：日历面板只按「天」渲染，不碰时区换算。
    /// </summary>
    internal sealed class PanelEventItem
    {
        internal PanelEventItem()
        {
            // 卡Q：缺省 = 全天（-1）。md 源不写这两个字段，所以面板 JSON 里它就是 -1/-1。
            StartMin = EventTime.AllDayMinute;
            EndMin = EventTime.AllDayMinute;
        }

        public string Uid { get; set; }
        public string CalendarId { get; set; }
        public string Summary { get; set; }
        /// <summary>yyyy-MM-dd（前端按它和选中日比对）。</summary>
        public string Date { get; set; }
        public bool AllDay { get; set; }
        /// <summary>非全天事件的开始时间（本卡的 md 源恒为 null）。</summary>
        public string Start { get; set; }

        /// <summary>
        /// 卡Q：开始 / 结束时间的「当天分钟数」（0–1439；<c>-1</c> = 全天）。
        /// 与 <see cref="EventTime"/> 的换算口径一致：不做时区换算，拿到什么写什么。
        /// </summary>
        public int StartMin { get; set; }
        public int EndMin { get; set; }

        /// <summary>
        /// 卡T：条目与 md 的绑定状态（bound / missing / orphan），默认 null（= 不出这个字段）。
        /// 由日历层（<see cref="PanelCalendarSource"/>）填充；md 源不写它，所以
        /// calendar_backend=none 时 JSON 与本字段引入前逐字节一致。
        /// </summary>
        public string Binding { get; set; }

        /// <summary>
        /// 2026-11-28：条目对应的 md（本地绝对路径优先；跨设备时是 WebDAV URL）。
        /// md 源直接填；日历源按 front matter 的 qn-event 反查后填。空 = 这条没有 md。
        /// </summary>
        public string Path { get; set; }

        /// <summary>
        /// 2026-11-28：md 后端（local / webdav / url）。点击时按它选 store ——
        /// 之前只拼本机路径，WebDAV 上的 md 根本打不开。
        /// 卡Q：<c>url</c> = 事件里的链接剥不掉 base，交给系统浏览器（不许猜路径）。
        /// </summary>
        public string Backend { get; set; }

        /// <summary>store 相对路径（如 calendar/2026-11-28-测试.md），与 <see cref="Backend"/> 配对使用。</summary>
        public string RelPath { get; set; }
    }

    /// <summary>面板的日历条目（前端 calendars[]）。</summary>
    internal sealed class PanelCalendar
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    /// <summary>
    /// <see cref="IPanelEventSource.ListAsync"/> 的结果。
    /// <c>Configured=false</c> 表示「后端没启用」（journal_dir 为空），前端据此显示提示文案。
    /// </summary>
    internal sealed class PanelQueryResult
    {
        public PanelQueryResult()
        {
            Events = new List<PanelEventItem>();
            Dots = new Dictionary<string, int>(StringComparer.Ordinal);
            Calendars = new List<PanelCalendar>();
        }

        public bool Configured { get; set; }
        public List<PanelEventItem> Events { get; private set; }
        /// <summary>date → 当天事件数（前端日期格下面的小点）。</summary>
        public Dictionary<string, int> Dots { get; private set; }
        public List<PanelCalendar> Calendars { get; private set; }

        /// <summary>
        /// 卡P-bindings：date → 这一天绑定的 docs（来自 <c>data\bindings.json</c>，与事件**并列、互不覆盖**）。
        /// 语义上「有值」= 源已经填过（哪怕空表）；<c>null</c> = 这个源不管绑定表，由后端自己补。
        /// 不序列化进 events[] —— 它只出现在 bootstrap 的 <c>docs</c> 字段里。
        /// </summary>
        public Dictionary<string, List<DayDoc>> Docs { get; set; }

        /// <summary>深拷贝（缓存交出副本，调用方改不动缓存里的那份）。</summary>
        internal PanelQueryResult Clone()
        {
            var copy = new PanelQueryResult();
            copy.Configured = Configured;
            for (int i = 0; i < Events.Count; i++)
            {
                PanelEventItem e = Events[i];
                copy.Events.Add(new PanelEventItem
                {
                    Uid = e.Uid,
                    CalendarId = e.CalendarId,
                    Summary = e.Summary,
                    Date = e.Date,
                    AllDay = e.AllDay,
                    Start = e.Start,
                    StartMin = e.StartMin,
                    EndMin = e.EndMin,
                    Binding = e.Binding,
                    Path = e.Path,
                    Backend = e.Backend,
                    RelPath = e.RelPath
                });
            }
            foreach (KeyValuePair<string, int> kv in Dots) copy.Dots[kv.Key] = kv.Value;
            for (int i = 0; i < Calendars.Count; i++)
            {
                PanelCalendar c = Calendars[i];
                copy.Calendars.Add(new PanelCalendar { Id = c.Id, Name = c.Name });
            }
            return copy;
        }
    }

    /// <summary>
    /// 卡Q：事件时间的唯一换算口 —— 内部统一「当天分钟数」。
    ///
    ///   · 全天：<c>startMin = endMin = -1</c>；
    ///   · 时间段：0–1439，且 <c>endMin &gt; startMin</c>；
    ///   · 缺结束时间（只有 DTSTART）：<c>startMin + 60</c> 兜底。
    ///
    /// 口径是「拿到什么写什么」：直接取 <see cref="DateTimeOffset.DateTime"/> 的墙钟，
    /// 不做时区换算（本地日历给的就是本地墙钟，CalDAV 给的偏移由库自己处理）。
    /// 参考实现：<c>~/.dsh/skills/caldav-calendar-shell/references/event-time-model.md</c>。
    /// </summary>
    internal static class EventTime
    {
        /// <summary><c>-1</c> = 全天（与参考实现的 CalEvent 一致）。</summary>
        internal const int AllDayMinute = -1;

        internal const int MinutesPerDay = 1440;

        /// <summary>缺 DTEND / 零时长时的兜底时长（分钟）。</summary>
        internal const int DefaultDurationMinutes = 60;

        internal static int MinuteOf(DateTime when)
        {
            return when.Hour * 60 + when.Minute;
        }

        /// <summary>日期的 <c>HH:mm</c>（结束时间用；越界按 23:59 收口）。</summary>
        internal static string TextOf(int minute)
        {
            if (minute < 0) return null;
            int m = minute > MinutesPerDay - 1 ? MinutesPerDay - 1 : minute;
            return (m / 60).ToString("00", CultureInfo.InvariantCulture)
                   + ":" + (m % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>把 DTO 的时间拆成分钟制（读入口）。</summary>
        internal static void Read(CalendarEventDto ev, out int startMin, out int endMin)
        {
            if (ev == null)
            {
                startMin = AllDayMinute;
                endMin = AllDayMinute;
                return;
            }
            if (ev.IsAllDay)
            {
                startMin = AllDayMinute;
                endMin = AllDayMinute;
                return;
            }

            int start = MinuteOf(ev.Start.DateTime);
            int end = MinuteOf(ev.End.DateTime);
            if (end <= start) end = start + DefaultDurationMinutes;
            if (end > MinutesPerDay - 1) end = MinutesPerDay - 1;
            if (end <= start) start = end - DefaultDurationMinutes;   // 23:30 起的短事件：往前收口

            startMin = start;
            endMin = end;
        }

        /// <summary>
        /// 把分钟制装成日历层要的 DTO 时间（写出口）。全天事件的 DTEND 由日历层写成次日（RFC5545 排他）。
        /// </summary>
        internal static void Apply(string date, int startMin, int endMin,
                                   out DateTimeOffset start, out DateTimeOffset end, out bool allDay)
        {
            DateTime day;
            if (!DateTime.TryParseExact((date ?? string.Empty).Trim(), "yyyy-MM-dd",
                                        CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                day = DateTime.Today;
            }

            TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(day);

            if (startMin <= AllDayMinute)
            {
                // 全天：调用方没给开始时间（-1）。DTEND 由日历层写成次日（RFC5545 排他）。
                allDay = true;
                start = new DateTimeOffset(day.Date, offset);
                end = start.AddDays(1);
                return;
            }

            // 只给了开始没给结束（endMin <= startMin）⇒ 兜底 +60 分钟，绝不留负时长
            //
            // 2026-11-30（卡 20261130-fix-qn low3）：兜底出来的 `s + 60` 也必须**收口在当天**。
            // 以前 23:00 起的短事件会得到 1499 分钟 ⇒ DTEND 落到次日，面板画成跨天。
            // 顺序不能反：先夹上限，再保证 e > s（23:59 起时只能把开始往前收，不能越日）。
            allDay = false;
            int s = Clamp(startMin);
            int e = endMin <= s ? s + DefaultDurationMinutes : Clamp(endMin);
            if (e > MinutesPerDay - 1) e = MinutesPerDay - 1;
            if (e <= s) e = Math.Min(s + DefaultDurationMinutes, MinutesPerDay - 1);
            if (e <= s) s = Math.Max(0, e - DefaultDurationMinutes);

            start = new DateTimeOffset(day.Date, offset).AddMinutes(s);
            end = new DateTimeOffset(day.Date, offset).AddMinutes(e);
        }

        private static int Clamp(int minute)
        {
            if (minute < 0) return 0;
            if (minute > MinutesPerDay - 1) return MinutesPerDay - 1;
            return minute;
        }
    }

    /// <summary>
    /// 面板事件的「源」接缝（卡P）。
    ///
    /// 日历 ↔ md 的最终架构还没定：
    ///   · 方案 B（md 即日程）：<see cref="MdJournalSource"/>；
    ///   · 方案 A（CalDAV 为源）：<see cref="CalDavSource"/>（卡Q 起已实现）。
    ///
    /// 卡Q 刻意**不**改这张接口的方法签名：md 源在禁改清单里，加一个可选参数会波及它。
    /// 需要时间段建事件的调用方改用 <see cref="IPanelTimedEventSource"/>（能力接口）。
    /// </summary>
    internal interface IPanelEventSource
    {
        /// <summary>列出 [from, to]（含端点，按天）内的事件 + 每天计数 + 日历清单。</summary>
        Task<PanelQueryResult> ListAsync(DateTime from, DateTime to);

        /// <summary>新建一条（date = yyyy-MM-dd）。返回事件 uid；失败直接抛，由后端转成 {ok:false,error}。</summary>
        Task<string> CreateAsync(string date, string summary, string calendarId);
    }

    /// <summary>
    /// 卡Q：可选能力 —— 带时间段建事件。只有日历层实现它；实现者收到 <c>-1</c> 即按全天处理。
    /// 后端用 <c>as</c> 探测，不实现就退回 <see cref="IPanelEventSource.CreateAsync"/>（零行为变化）。
    /// </summary>
    internal interface IPanelTimedEventSource
    {
        Task<string> CreateAsync(string date, string summary, string calendarId, int startMin, int endMin);
    }

    /// <summary>
    /// 卡Q：CalDAV 事件源 —— 直接把 card1-caldav 的 <see cref="ICalendarService"/> 当事件来源。
    ///
    /// 三条硬约束（都是历史踩过的坑）：
    ///   · <b>窗口**由本类兜底过滤**</b>：服务器各自的「含不含端点」不一致，假实现也可能返回全量；
    ///   · <b>single-flight + 5 分钟 TTL</b>：面板打开会连拉两次（历史已知问题），
    ///     同一窗口并发只发一次，5 分钟内重入走缓存；
    ///   · <b>绝不回落 md</b>：本类不认识 md，失败就往上抛，由后端转 configured:false / error。
    /// </summary>
    internal sealed class CalDavSource : IPanelEventSource, IPanelTimedEventSource
    {
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

        private readonly ICalendarService _cal;
        private readonly List<string> _enabledIds;
        private readonly string _writeId;
        private readonly string _linkBase;
        private readonly string _journalDir;
        private readonly object _gate = new object();

        private string _cacheKey;
        private DateTime _cacheAtUtc;
        private PanelQueryResult _cacheResult;
        private string _inflightKey;
        private Task<PanelQueryResult> _inflight;

        /// <param name="cal">已装好的日历服务（多日历请先包 <see cref="MultiCalendarService"/>）。</param>
        /// <param name="enabledIds">参与同步的日历 id（空 = 由 <see cref="MultiCalendarService"/> 自己决定）。</param>
        /// <param name="writeId">新建事件落到哪个日历（空 = 第一个）。</param>
        /// <param name="linkBase">事件 DESCRIPTION 用的绝对链接前缀（含 dav root；空 = 只写相对路径？不写 —— 见 NOTES）。</param>
        /// <param name="journalDir">md 相对目录（只用于反解，本类不建 md）。</param>
        internal CalDavSource(ICalendarService cal, IEnumerable<string> enabledIds, string writeId,
                              string linkBase, string journalDir)
        {
            if (cal == null) throw new ArgumentNullException("cal");
            _cal = cal;
            _enabledIds = (enabledIds ?? Enumerable.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            _writeId = (writeId ?? string.Empty).Trim();
            _linkBase = (linkBase ?? string.Empty).Trim().TrimEnd('/');
            _journalDir = MdJournalSource.NormalizeDir(journalDir);
        }

        /// <summary>底层日历服务被真正调用过几次（selftest 的 cache-hit 断言只看这个）。</summary>
        internal int FetchCount { get; private set; }

        internal string LinkBase { get { return _linkBase; } }

        private string WriteTarget
        {
            get
            {
                if (_writeId.Length > 0) return _writeId;
                return _enabledIds.Count > 0 ? _enabledIds[0] : string.Empty;
            }
        }

        // ============================================================
        // 读
        // ============================================================

        public async Task<PanelQueryResult> ListAsync(DateTime from, DateTime to)
        {
            string key = CacheKeyOf(from, to);

            Task<PanelQueryResult> pending;
            lock (_gate)
            {
                if (_cacheResult != null && string.Equals(_cacheKey, key, StringComparison.Ordinal)
                    && DateTime.UtcNow - _cacheAtUtc < CacheTtl)
                {
                    Log.Info("CalDAV 源：命中缓存 " + key);
                    return _cacheResult.Clone();
                }

                if (_inflight != null && string.Equals(_inflightKey, key, StringComparison.Ordinal))
                {
                    pending = _inflight;   // single-flight：同一窗口并发只发一次
                }
                else
                {
                    pending = LoadAsync(from, to, key);
                    _inflight = pending;
                    _inflightKey = key;
                }
            }

            PanelQueryResult fresh;
            try
            {
                fresh = await pending.ConfigureAwait(true);
            }
            finally
            {
                // 2026-11-30（卡 qn-panel 收尾）：失败也必须复位 single-flight。
                // 否则一次瞬时失败（超时 / 网络抖动）会把 faulted Task 留在 _inflight，
                // 同一窗口此后每次读取都复用它 ⇒ 面板永远秒失败，只有写操作或重启才清。
                lock (_gate)
                {
                    if (ReferenceEquals(_inflight, pending))
                    {
                        _inflight = null;
                        _inflightKey = null;
                    }
                }
            }
            return fresh.Clone();
        }

        private async Task<PanelQueryResult> LoadAsync(DateTime from, DateTime to, string key)
        {
            DateTimeOffset fromOffset = ToOffset(from);
            DateTimeOffset toOffset = ToOffset(to).AddDays(1).AddTicks(-1);   // 两端都含

            FetchCount++;
            Log.Info("CalDAV 源：拉取 " + key + " 第 " + FetchCount + " 次");

            IReadOnlyList<CalendarEventDto> raw = await _cal.GetEventsAsync(WriteTarget, fromOffset, toOffset)
                                                         .ConfigureAwait(true);

            var result = new PanelQueryResult { Configured = true };
            if (raw != null)
            {
                for (int i = 0; i < raw.Count; i++)
                {
                    CalendarEventDto ev = raw[i];
                    if (ev == null) continue;
                    if (!InWindow(ev, from, to)) continue;

                    int startMin, endMin;
                    EventTime.Read(ev, out startMin, out endMin);

                    result.Events.Add(new PanelEventItem
                    {
                        Uid = ev.Uid ?? string.Empty,
                        CalendarId = CalendarIdOf(ev),
                        Summary = ev.Summary,
                        Date = ev.Start.DateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        AllDay = ev.IsAllDay,
                        Start = ev.IsAllDay ? null : EventTime.TextOf(startMin),
                        StartMin = startMin,
                        EndMin = endMin
                    });
                }
            }

            result.Events.Sort(CompareEvents);
            for (int i = 0; i < result.Events.Count; i++)
            {
                string d = result.Events[i].Date;
                if (string.IsNullOrEmpty(d)) continue;
                int n;
                result.Dots.TryGetValue(d, out n);
                result.Dots[d] = n + 1;
            }

            var ids = _enabledIds.Count > 0 ? _enabledIds : new List<string> { WriteTarget };
            for (int i = 0; i < ids.Count; i++)
            {
                if (string.IsNullOrEmpty(ids[i])) continue;
                result.Calendars.Add(new PanelCalendar { Id = ids[i], Name = ids[i] });
            }

            lock (_gate)
            {
                _cacheKey = key;
                _cacheAtUtc = DateTime.UtcNow;
                _cacheResult = result.Clone();
            }
            return result;
        }

        /// <summary>同窗口 key = (from, to, enabledIds)。</summary>
        private string CacheKeyOf(DateTime from, DateTime to)
        {
            return from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                   + "~" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                   + "|" + (_writeId.Length == 0 ? "-" : _writeId)
                   + "|" + string.Join(",", _enabledIds);
        }

        private string CalendarIdOf(CalendarEventDto ev)
        {
            // DTO 不带日历归属：单日历就是写入口，多日历由 MultiCalendarService 合并后也只有一个写入口
            return WriteTarget.Length == 0 ? "journal" : WriteTarget;
        }

        private static bool InWindow(CalendarEventDto ev, DateTime from, DateTime to)
        {
            DateTime start = ev.Start.DateTime.Date;
            if (start > to.Date) return false;
            if (start < from.Date) return false;
            return true;
        }

        // ============================================================
        // 写
        // ============================================================

        public Task<string> CreateAsync(string date, string summary, string calendarId)
        {
            return CreateAsync(date, summary, calendarId, EventTime.AllDayMinute, EventTime.AllDayMinute);
        }

        public async Task<string> CreateAsync(string date, string summary, string calendarId,
                                              int startMin, int endMin)
        {
            DateTimeOffset start, end;
            bool allDay;
            EventTime.Apply(date, startMin, endMin, out start, out end, out allDay);

            var dto = new CalendarEventDto
            {
                Uid = NewUid(date),
                Summary = summary ?? string.Empty,
                Start = start,
                End = end,
                IsAllDay = allDay,
                Description = DescriptionFor(date, summary)
            };

            string target = string.IsNullOrWhiteSpace(calendarId)
                ? WriteTarget
                : calendarId.Trim();

            string uid = await _cal.CreateEventAsync(target, dto).ConfigureAwait(true);
            Invalidate();

            Log.Info("CalDAV 源：已建事件 uid=" + uid + " cal=" + target + " allDay=" + allDay
                     + " startMin=" + startMin + " endMin=" + endMin);
            return uid;
        }

        /// <summary>
        /// DESCRIPTION = md 的**完整绝对链接**（手机只能读事件详情，相对路径点不开）。
        /// base 没配 ⇒ 不写链接（宁可空着，也不写相对路径 —— 那会让人以为是有效地址）。
        /// </summary>
        private string DescriptionFor(string date, string summary)
        {
            string rel = JournalRelPath(date, summary);
            if (rel == null) return null;
            return DayBindingStore.MakeEventUrl(_linkBase, rel);
        }

        /// <summary>md 的 journal 相对路径（与 MdJournalSource 的命名规则同源）。</summary>
        private string JournalRelPath(string date, string summary)
        {
            DateTime day;
            if (!DateTime.TryParseExact((date ?? string.Empty).Trim(), "yyyy-MM-dd",
                                        CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                return null;
            }

            string title = (summary ?? string.Empty).Trim();
            if (title.Length == 0) title = MdJournalSource.EmptySlug;
            string file = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                          + "-" + MdJournalSource.Slugify(title) + ".md";

            return _journalDir.Length == 0 ? file : _journalDir + "/" + file;
        }

        internal static string NewUid(string date)
        {
            DateTime day;
            if (!DateTime.TryParseExact((date ?? string.Empty).Trim(), "yyyy-MM-dd",
                                        CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                day = DateTime.Today;
            }
            return "qn-event:" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                   + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private void Invalidate()
        {
            lock (_gate)
            {
                _cacheResult = null;
                _cacheKey = null;
                _inflight = null;
                _inflightKey = null;
            }
        }

        private static DateTimeOffset ToOffset(DateTime value)
        {
            return new DateTimeOffset(value.Date, TimeZoneInfo.Local.GetUtcOffset(value.Date));
        }

        private static int CompareEvents(PanelEventItem a, PanelEventItem b)
        {
            int byDate = string.CompareOrdinal(a.Date, b.Date);
            if (byDate != 0) return byDate;

            int byTime = a.StartMin.CompareTo(b.StartMin);   // 全天（-1）排在最前
            if (byTime != 0) return byTime;

            return string.Compare(a.Summary ?? string.Empty, b.Summary ?? string.Empty,
                                  StringComparison.CurrentCulture);
        }
    }
}
