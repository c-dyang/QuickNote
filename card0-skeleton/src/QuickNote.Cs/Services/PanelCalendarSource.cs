using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using CalDavService;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 卡T：面板事件源的**合成实现** —— 日历层（<see cref="ICalendarService"/>）为主，
    /// md 层（<see cref="IPanelEventSource"/>，实际就是 <see cref="MdJournalSource"/>）为内容真源。
    ///
    /// 用户 2026-11-28 拍板的四条，逐条落在这里：
    ///   1. <b>md = 内容真源</b>：写文件仍走 md 侧（<see cref="CreateAsync"/> 原样委托）；
    ///   2. <b>绑定只靠路径</b>：条目 ↔ md 用 uid 或 Description 里的 md 路径对上，**不建索引文件**；
    ///   3. <b>不是双向同步</b>：只有 <see cref="UpdateFromCalendar"/> 这一条窄回写（日历改标题/时间 → 改 md 元信息）；
    ///   4. <b>降级不缺功能</b>：<c>calendarEnabled()==false</c>、<c>cal==null</c>、<c>cal</c> 抛异常
    ///      —— 三种情况都原样退回 md 源（零行为变化），异常只 Warn 一次，绝不把空面板/异常丢给 UI。
    ///
    /// 条目上的 binding 直接写 <see cref="PanelEventItem.Binding"/>（显式字段，非旁表）；
    /// 该字段默认 null，所以只有日历层参与时 JSON 才多出 <c>"binding"</c>。
    /// </summary>
    internal sealed class PanelCalendarSource : IPanelEventSource
    {
        private readonly ICalendarService _cal;
        private readonly string _calendarId;
        private readonly IPanelEventSource _md;
        private readonly Func<bool> _enabled;
        private readonly IFileStore _store;
        private readonly string _dir;

        /// <summary>需求形状的构造：没有 md 落盘句柄 ⇒ 窄回写只做日历那半截，md 那半截跳过。</summary>
        public PanelCalendarSource(ICalendarService cal, string calendarId,
                                   IPanelEventSource mdFallback, Func<bool> calendarEnabled)
            : this(cal, calendarId, mdFallback, calendarEnabled, null, null)
        {
        }

        /// <param name="store">md 所在 store（与 md 源同一个），窄回写要读改写它的文件。</param>
        /// <param name="journalDir">相对 store 根的日志目录（与 md 源同一个）。</param>
        public PanelCalendarSource(ICalendarService cal, string calendarId,
                                   IPanelEventSource mdFallback, Func<bool> calendarEnabled,
                                   IFileStore store, string journalDir)
        {
            if (mdFallback == null) throw new ArgumentNullException("mdFallback");

            _cal = cal;
            _calendarId = (calendarId ?? string.Empty).Trim();
            _md = mdFallback;
            _enabled = calendarEnabled;
            _store = store;
            _dir = MdJournalSource.NormalizeDir(journalDir);
        }

        /// <summary>日历层当前是否真的可用（selftest / 诊断用）。</summary>
        internal bool CalendarActive
        {
            get { return _cal != null && (_enabled == null || _enabled()); }
        }

        // ============================================================
        // 列表：日历为主，md 补 orphan
        // ============================================================
        public async Task<PanelQueryResult> ListAsync(DateTime from, DateTime to)
        {
            PanelQueryResult mdResult = await _md.ListAsync(from, to).ConfigureAwait(true);
            Log.Info("面板事件源：md 条数=" + (mdResult == null || mdResult.Events == null ? -1 : mdResult.Events.Count)
                     + " 区间=" + from.ToString("yyyy-MM-dd") + "~" + to.ToString("yyyy-MM-dd"));

            // 降级路径 1/2：日历层没启用或压根没注入 ⇒ 原样返回 md 结果（逐字节同卡P）
            if (!CalendarActive) return mdResult;

            IReadOnlyList<CalendarEventDto> calEvents;
            try
            {
                // 面板传的是「日期区间」（两端都含）。日历层的契约是 [from,to] 半开时刻区间，
                // 且严格实现（LocalCal / CalDAV）在 to <= from 时直接抛 —— 单日查询就会踩到，
                // 所以把 to 扩到当天 23:59:59.999，既保住「含当天」又不会把次日算进来。
                DateTimeOffset fromOffset = ToOffset(from);
                DateTimeOffset toOffset = ToOffset(to).AddDays(1).AddTicks(-1);
                Log.Info("面板事件源：准备拉 CalDAV calendar=" + _calendarId);
                calEvents = await _cal.GetEventsAsync(_calendarId, fromOffset, toOffset)
                                       .ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                // 降级路径 3：日历层抛异常 ⇒ 退回 md，Warn 一次（只记 calendarId，不记任何口令）
                Log.Warn("面板日历层不可用，退回 md 源：calendarId=" + (_calendarId.Length == 0 ? "<空>" : _calendarId)
                         + "：" + ex.Message);
                return mdResult;
            }
            if (calEvents == null) return mdResult;

            var mdUids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < mdResult.Events.Count; i++)
            {
                PanelEventItem mdItem = mdResult.Events[i];
                if (mdItem == null || string.IsNullOrEmpty(mdItem.Uid)) continue;
                mdUids.Add(mdItem.Uid);
            }

            var calUids = new HashSet<string>(StringComparer.Ordinal);
            var events = new List<PanelEventItem>();

            for (int i = 0; i < calEvents.Count; i++)
            {
                CalendarEventDto ev = calEvents[i];
                if (ev == null) continue;

                string uid = ev.Uid ?? string.Empty;
                if (uid.Length > 0) calUids.Add(uid);

                PanelEventItem item = new PanelEventItem
                {
                    Uid = uid,
                    CalendarId = CalendarIdOrDefault(),
                    Summary = ev.Summary,
                    Date = DateTextOf(ev),
                    AllDay = ev.IsAllDay,
                    Start = ev.IsAllDay ? null : ev.Start.ToString("HH:mm", CultureInfo.InvariantCulture)
                };

                bool mdExists = uid.Length > 0 && mdUids.Contains(uid);

                // 2026-11-28（真机反馈）：日历事件的 md 路径本来就写在 DESCRIPTION 里
                // （TryCreateCalendarEventAsync 写的是 "QuickNote md: <path>"），以前只拿它判
                // mdExists、**没有落到 item.Path**，于是面板点日历条目永远「条目没有 md 路径」。
                // 这里把解析出的路径直接塞进 item，点击即可打开。
                string descriptionPath;
                if (PimBinding.TryGetMdPath(ev.Description, _dir, out descriptionPath))
                {
                    item.Path = descriptionPath;
                    if (!mdExists)
                    {
                        mdExists = await MdFileExistsAsync(descriptionPath).ConfigureAwait(true);
                    }
                }

                item.Binding = PimBinding.TextOf(PimBinding.Classify(mdExists, true));
                events.Add(item);
            }

            // 2026-11-28：日历事件本身没有 md 路径 —— 用 md 侧的 uid→Path 反查补上，
            // 这样面板点日历条目也能直接打开对应 md（以前只能跳 md 源条目）。
            var mdPathByUid = new Dictionary<string, string>(StringComparer.Ordinal);
            var mdBackendByUid = new Dictionary<string, string>(StringComparer.Ordinal);
            if (mdResult != null && mdResult.Events != null)
            {
                for (int i = 0; i < mdResult.Events.Count; i++)
                {
                    PanelEventItem mi = mdResult.Events[i];
                    if (mi == null || string.IsNullOrEmpty(mi.Uid)) continue;
                    if (string.IsNullOrEmpty(mi.RelPath) && string.IsNullOrEmpty(mi.Path)) continue;
                    mdPathByUid[mi.Uid] = string.IsNullOrEmpty(mi.RelPath) ? mi.Path : mi.RelPath;
                    if (!string.IsNullOrEmpty(mi.Backend)) mdBackendByUid[mi.Uid] = mi.Backend;
                }
            }
            if (events != null)
            {
                for (int i = 0; i < events.Count; i++)
                {
                    PanelEventItem ci = events[i];
                    if (ci == null || string.IsNullOrEmpty(ci.Uid)) continue;
                    string p, bk;
                    if (mdPathByUid.TryGetValue(ci.Uid, out p))
                    {
                        ci.Path = p;
                        ci.RelPath = p;
                        ci.Backend = mdBackendByUid.TryGetValue(ci.Uid, out bk) ? bk : "local";
                    }
                }
            }

            // md 里有、日历里没有 ⇒ orphan（内容不丢，仍出现在结果里）
            for (int i = 0; i < mdResult.Events.Count; i++)
            {
                PanelEventItem mdItem = mdResult.Events[i];
                if (mdItem == null) continue;
                if (!string.IsNullOrEmpty(mdItem.Uid) && calUids.Contains(mdItem.Uid)) continue;

                PanelEventItem orphan = new PanelEventItem
                {
                    Uid = mdItem.Uid,
                    CalendarId = string.IsNullOrEmpty(mdItem.CalendarId) ? "journal" : mdItem.CalendarId,
                    Summary = mdItem.Summary,
                    Date = mdItem.Date,
                    AllDay = mdItem.AllDay,
                    Start = mdItem.Start
                };
                orphan.Path = mdItem.Path;
                orphan.RelPath = string.IsNullOrEmpty(mdItem.RelPath) ? mdItem.Path : mdItem.RelPath;
                orphan.Backend = mdItem.Backend;   // 2026-11-28：orphan 也保住 md 路径，面板可点开
                orphan.Binding = PimBinding.TextOf(BindingState.Orphan);
                events.Add(orphan);
            }

            events.Sort(CompareEvents);

            PanelQueryResult result = new PanelQueryResult();
            result.Configured = mdResult.Configured;

            PanelCalendar calEntry = new PanelCalendar { Id = CalendarIdOrDefault(), Name = CalendarIdOrDefault() };
            result.Calendars.Add(calEntry);
            for (int i = 0; i < mdResult.Calendars.Count; i++)
            {
                PanelCalendar c = mdResult.Calendars[i];
                if (c == null) continue;
                if (string.Equals(c.Id, calEntry.Id, StringComparison.Ordinal)) continue;
                result.Calendars.Add(c);
            }

            result.Events.AddRange(events);
            for (int i = 0; i < events.Count; i++)
            {
                string d = events[i].Date;
                if (string.IsNullOrEmpty(d)) continue;
                int n;
                result.Dots.TryGetValue(d, out n);
                result.Dots[d] = n + 1;
            }

            return result;
        }

        /// <summary>
        /// 新建：md 仍是内容真源（先写 md，拿到 uid），成功后往日历层补一条**同 uid 的时间轴条目**。
        /// 日历写失败只 Warn，不抛、不回滚 md —— 面板「记一条」在任何后端下都必须成功。
        /// 这不是双向同步：回写只有 <see cref="UpdateFromCalendar"/> 那一条窄路径。
        /// </summary>
        public async Task<string> CreateAsync(string date, string summary, string calendarId)
        {
            string uid = await _md.CreateAsync(date, summary, calendarId).ConfigureAwait(true);

            if (!CalendarActive || string.IsNullOrEmpty(uid)) return uid;

            try
            {
                DateTime day;
                if (!DateTime.TryParseExact(date ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                            DateTimeStyles.None, out day))
                {
                    day = DateTime.Today;
                }

                DateTimeOffset start = new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day));
                var dto = new CalendarEventDto
                {
                    Uid = uid,
                    Summary = summary ?? string.Empty,
                    Start = start,
                    End = start.AddDays(1),
                    IsAllDay = true
                };
                await _cal.CreateEventAsync(_calendarId, dto).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                // 日历层不可用：md 已落盘，条目仍在（ListAsync 会把它当 orphan 带出来）
                Log.Warn("面板日历层：新建日历条目失败（md 已写，不退）：calendarId="
                         + (_calendarId.Length == 0 ? "<空>" : _calendarId) + " uid=" + uid
                         + "：" + ex.Message);
            }

            return uid;
        }

        // ============================================================
        // 窄回写：日历改标题/时间 → 改 md 元信息（正文不动）
        // ============================================================

        /// <summary>
        /// 用户/上级定下的窄回写：先 <c>cal.UpdateEventAsync</c>，成功后再改 md 的元信息两处。
        /// 日历那半截失败 ⇒ 返回 false 且 **md 一个字节都不动**（不制造半截状态）。
        /// </summary>
        public async Task<bool> UpdateFromCalendar(string uid, string summary,
                                                   DateTimeOffset start, DateTimeOffset end)
        {
            if (!CalendarActive || string.IsNullOrEmpty(uid)) return false;

            try
            {
                var dto = new CalendarEventDto
                {
                    Uid = uid,
                    Summary = summary ?? string.Empty,
                    Start = start,
                    End = end,
                    IsAllDay = false
                };
                await _cal.UpdateEventAsync(_calendarId, dto).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Warn("日历回写失败（md 未改动）：calendarId=" + (_calendarId.Length == 0 ? "<空>" : _calendarId)
                         + " uid=" + uid + "：" + ex.Message);
                return false;
            }

            return await TouchMetaAsync(uid, summary, start, end, false).ConfigureAwait(true);
        }

        /// <summary>只改 md（不动日历）：按 uid 找文件 → 重写标题行 + 时间行 → 原路写回。</summary>
        public async Task<bool> TouchMetaAsync(string uid, string summary,
                                               DateTimeOffset start, DateTimeOffset end, bool allDay)
        {
            if (_store == null || string.IsNullOrEmpty(uid) || _dir == null) return false;

            IReadOnlyList<FileEntry> entries;
            try
            {
                entries = await _store.ListAsync(_dir).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Warn("md 元信息回写：列目录失败 " + _dir + "：" + ex.Message);
                return false;
            }
            if (entries == null) return false;

            for (int i = 0; i < entries.Count; i++)
            {
                FileEntry entry = entries[i];
                if (entry == null || entry.IsDirectory) continue;

                string text;
                try
                {
                    text = await _store.ReadTextAsync(entry.Path).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    Log.Warn("md 元信息回写：读取失败 " + entry.Path + "：" + ex.Message);
                    continue;
                }

                if (!string.Equals(PimBinding.ReadUid(text), uid, StringComparison.Ordinal)) continue;

                bool changed;
                string updated = PimBinding.TouchMeta(text, summary, start, end, allDay, out changed);
                if (!changed) return true;

                try
                {
                    await _store.WriteTextAsync(entry.Path, updated).ConfigureAwait(true);
                    Log.Info("md 元信息回写：" + entry.Path + " uid=" + uid);
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Warn("md 元信息回写：写入失败 " + entry.Path + "：" + ex.Message);
                    return false;
                }
            }

            Log.Warn("md 元信息回写：md 里没有 uid=" + uid + " 的文件（未改动任何文件）");
            return false;
        }

        // ============================================================
        // 小工具
        // ============================================================

        private string CalendarIdOrDefault()
        {
            return _calendarId.Length == 0 ? "journal" : _calendarId;
        }

        private static DateTimeOffset ToOffset(DateTime value)
        {
            return new DateTimeOffset(value.Date, TimeZoneInfo.Local.GetUtcOffset(value.Date));
        }

        private static string DateTextOf(CalendarEventDto ev)
        {
            return ev.Start.DateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private async Task<bool> MdFileExistsAsync(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            if (Path.IsPathRooted(path))
            {
                try { return File.Exists(path); }
                catch (Exception) { return false; }
            }

            if (_store == null) return false;
            try
            {
                await _store.ReadTextAsync(string.IsNullOrEmpty(_dir) ? path : _dir + "/" + path)
                            .ConfigureAwait(true);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static int CompareEvents(PanelEventItem a, PanelEventItem b)
        {
            int byDate = string.CompareOrdinal(a.Date, b.Date);
            if (byDate != 0) return byDate;
            return string.Compare(a.Summary ?? string.Empty, b.Summary ?? string.Empty,
                                  StringComparison.CurrentCulture);
        }
    }
}
