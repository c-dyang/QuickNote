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
    internal sealed class PanelCalendarSource : IPanelEventSource, IPanelTimedEventSource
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

        /// <summary>
        /// 卡X：界面「刷新日历」入口 —— 清掉目录缓存重新发现。返回 false 表示当前日历层不支持刷新
        /// （本地 md 源 / 测试假实现没有目录缓存这回事）。
        /// </summary>
        internal async Task<bool> RefreshCalendarsAsync()
        {
            var refresher = _cal as CalDavService.ICalendarCatalogRefresher;
            if (refresher == null) return false;
            await refresher.RefreshCalendarsAsync().ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// A4：日记配置变了（换目录 / 换后端）⇒ 让 md 层的目录缓存失效。
        /// 不失效也不会错，只是最多滞后 <see cref="MdJournalSource.DirCacheTtlMs"/>。
        /// 只在 md 源恰是 <see cref="MdJournalSource"/> 时有效（测试假实现没有缓存这回事）。
        /// </summary>
        internal void InvalidateMdCache()
        {
            var md = _md as MdJournalSource;
            if (md != null) md.InvalidateCache();
        }

        /// <summary>
        /// 卡P-bindings：日期 → docs 的绑定表。非 null 时 <see cref="ListAsync"/> 会把 [from,to] 的 docs
        /// 一并填进 <see cref="PanelQueryResult.Docs"/>（与 events 并列，互不覆盖）。
        /// 后端（<see cref="PanelApiBridge"/>）统一注入；为 null 时由后端自己补，行为不变。
        /// </summary>
        internal DayBindingStore Bindings { get; set; }

        /// <summary>
        /// 卡Q：写进日历 DESCRIPTION 的绝对链接前缀（含 dav 根）。由后端按
        /// <c>calendar_link_base</c> 解析后注入；为 null ⇒ 不写链接（宁可空着，不写相对路径）。
        /// </summary>
        internal string LinkBase { get; set; }

        /// <summary>
        /// 卡Q：md 命名口径（journal_naming=day 时文件名是 <c>&lt;date&gt;.md</c>）。只影响「事件 DESCRIPTION 指向哪个 md」，
        /// 默认 false = event 口径（与卡P2 默认一致）。
        /// </summary>
        internal bool DayMode { get; set; }

        /// <summary>
        /// 2026-11-30（卡 qn-panel A1）：md 层的兜底超时（毫秒）。
        /// 取 4 s 而不是日历层的 8 s —— md 只是「补充内容」，它挂住时宁可直接给空，
        /// 也不让面板等。用户实测的「连续记一笔后永久卡死」就是这条链挂住 100 s 造成的
        /// （100 s = HttpClient 默认超时，不是网络慢：同一条链路单独测 51 ms）。
        /// </summary>
        internal const int MdLayerTimeoutMs = 4000;

        /// <summary>
        /// 点击某条事件时探「这条 md 在不在」的上限。2026-12-01：这个探测已从展开路径
        /// 挪到点击路径，但即便在点击路径也必须封顶 —— 群晖 WebDAV 对不存在/畸形路径
        /// 可能几十秒不返回（历史上 100 s 那条就是这么来的）。
        /// </summary>
        internal const int ExistenceProbeTimeoutMs = 3000;

        // ============================================================
        // 列表：日历为主，md 补 orphan
        // ============================================================
        public async Task<PanelQueryResult> ListAsync(DateTime from, DateTime to)
        {
            // A1：md 层（公网 WebDAV 的目录扫描）**可能整段挂起**。以前这里是裸 await，
            // 一挂就顶住整条面板加载链（单飞 Task 永不结束 ⇒ 面板自锁，只能重启）。
            // 现在与日历层同等对待：超时 / 抛异常 ⇒ 退回「空的 md 结果」，只 Warn，绝不外抛。
            PanelQueryResult mdResult = await ListMdSafeAsync(from, to).ConfigureAwait(true);
            if (mdResult == null) mdResult = EmptyMdResult();          // 理论不可达，兜一层
            Log.Info("面板事件源：md 条数=" + (mdResult.Events == null ? -1 : mdResult.Events.Count)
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

                int startMin, endMin;
                EventTime.Read(ev, out startMin, out endMin);

                PanelEventItem item = new PanelEventItem
                {
                    Uid = uid,
                    CalendarId = CalendarIdOrDefault(),
                    Summary = ev.Summary,
                    Date = DateTextOf(ev),
                    AllDay = ev.IsAllDay,
                    Start = ev.IsAllDay ? null : EventTime.TextOf(startMin),
                    StartMin = startMin,
                    EndMin = endMin
                };

                bool mdExists = uid.Length > 0 && mdUids.Contains(uid);

                // 2026-11-28（真机反馈）：日历事件的 md 路径本来就写在 DESCRIPTION 里
                // （TryCreateCalendarEventAsync 写的是 "QuickNote md: <path>"），以前只拿它判
                // mdExists、**没有落到 item.Path**，于是面板点日历条目永远「条目没有 md 路径」。
                // 这里把解析出的路径直接塞进 item，点击即可打开。
                //
                // 2026-12-01：展开面板**只解事件级字段**，不解算「这条 md 到底在不在」。
                // 原来这里会对每条事件 await MdFileExistsAsync(...) —— 那是一次 WebDAV 请求，
                // 无超时；撞上不存在的路径/慢响应就挂死整个 ListAsync，面板永久「日历加载中」。
                // 现在：只做字符串剥离（微秒级、零网络）；存在性校验推迟到点击
                // （PanelApiBridge 的 /api/panel/open 带超时探一次）。
                // 徽标(dots)不受影响 —— 它在下面按 events[].Date 无条件计数，本来就不读备注。
                string descriptionPath;
                if (PimBinding.TryStripLinkBase(ev.Description, LinkBase, out descriptionPath)
                    || PimBinding.TryGetMdPath(ev.Description, _dir, out descriptionPath))
                {
                    item.Path = descriptionPath;
                    item.RelPath = descriptionPath;
                    item.Backend = "webdav";
                }
                else if (PimBinding.TryGetHttpUrl(ev.Description, out string absoluteUrl))
                {
                    item.Path = absoluteUrl;
                    item.Backend = "url";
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

            // 卡P-bindings：docs 与 events 并列（同一天可以 0 个事件 + 多个 md）。空表也要给（非 null）。
            if (Bindings != null)
            {
                result.Docs = Bindings.ReadRange(from, to);
            }

            return result;
        }

        /// <summary>
        /// 新建：md 仍是内容真源（先写 md，拿到 uid），成功后往日历层补一条**同 uid 的时间轴条目**。
        /// 日历写失败只 Warn，不抛、不回滚 md —— 面板「记一条」在任何后端下都必须成功。
        /// 这不是双向同步：回写只有 <see cref="UpdateFromCalendar"/> 那一条窄路径。
        /// </summary>
        public Task<string> CreateAsync(string date, string summary, string calendarId)
        {
            // 卡Q：不带时间的调用 = 全天（-1/-1），行为与卡T 完全一致
            return CreateAsync(date, summary, calendarId, EventTime.AllDayMinute, EventTime.AllDayMinute);
        }

        /// <summary>
        /// 卡Q：带时间段的新建。时间按「当天分钟」解释（<c>-1</c> = 全天），
        /// 写进日历的 DESCRIPTION 是 md 的**完整绝对 URL**（单点构造，与 bindings.json 的 dav.url 逐字相等），
        /// 同一条 dav 绑定顺手写进 <c>bindings.json</c>（本方法**不**建 md，md 由 md 源建）。
        /// </summary>
        public async Task<string> CreateAsync(string date, string summary, string calendarId,
                                              int startMin, int endMin)
        {
            string uid = await _md.CreateAsync(date, summary, calendarId).ConfigureAwait(true);

            if (!CalendarActive || string.IsNullOrEmpty(uid)) return uid;

            DateTimeOffset start, end;
            bool allDay;
            EventTime.Apply(date, startMin, endMin, out start, out end, out allDay);

            string relPath = JournalRelPath(date, summary);
            string url = relPath == null ? null : DayBindingStore.MakeEventUrl(LinkBase, relPath);

            try
            {
                var dto = new CalendarEventDto
                {
                    Uid = uid,
                    Summary = summary ?? string.Empty,
                    Start = start,
                    End = end,
                    IsAllDay = allDay,
                    Description = url
                };
                await _cal.CreateEventAsync(_calendarId, dto).ConfigureAwait(true);

                if (Bindings != null && url != null && relPath != null)
                {
                    const string kind = DayDoc.KindDav;
                    int count = Bindings.Bind(date.Trim(), new DayDoc
                    {
                        Kind = kind,
                        Path = relPath,
                        Url = url,
                        Label = DayDoc.DefaultLabel(kind, relPath, url)
                    });
                    Log.Info("面板日历层：dav 已绑定 date=" + date + " path=" + relPath
                             + " url=" + url + " count=" + count);
                }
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

        /// <summary>
        /// md 的 journal 相对路径（与 <see cref="MdJournalSource"/> 的命名规则同源）：
        /// event ⇒ <c>&lt;date&gt;-&lt;slug&gt;.md</c>；day ⇒ <c>&lt;date&gt;.md</c>。
        /// 拿不到日期 ⇒ null（调用方据此不写链接、不绑定）。
        /// </summary>
        internal string JournalRelPath(string date, string summary)
        {
            DateTime day;
            if (!DateTime.TryParseExact((date ?? string.Empty).Trim(), "yyyy-MM-dd",
                                        CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                return null;
            }

            string dateText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string fileName;
            if (DayMode)
            {
                fileName = dateText + ".md";
            }
            else
            {
                string title = (summary ?? string.Empty).Trim();
                if (title.Length == 0) title = MdJournalSource.EmptySlug;
                fileName = dateText + "-" + MdJournalSource.Slugify(title) + ".md";
            }

            return _dir.Length == 0 ? fileName : _dir + "/" + fileName;
        }

        // ============================================================
        // 卡Y：面板的「编辑 / 删除」—— 单纯转发给日历层
        // ============================================================

        /// <summary>
        /// 卡Y：编辑一条事件（标题 / 全天 / 时间段 / 日期）→ <see cref="ICalendarService.UpdateEventAsync"/>。
        ///
        /// 与 <see cref="UpdateFromCalendar"/> 的区别：那条是「日历 → md 的窄回写」，
        /// 这条是「面板用户改日历」，**不碰 md**（避免同一次操作改两处、又没人负责一致性）。
        /// 失败直接抛：面板把它转成状态栏一行 + Log.Error，不许吞。
        /// </summary>
        internal async Task UpdateAsync(string uid, string date, string summary,
                                        bool allDay, int startMin, int endMin)
        {
            if (string.IsNullOrEmpty(uid)) throw new ArgumentException("事件没有 uid，不能更新", "uid");
            if (_cal == null || (_enabled != null && !_enabled()))
            {
                throw new InvalidOperationException("日历层未启用，改不了这条事件");
            }

            DateTimeOffset start, end;
            bool isAllDay;
            EventTime.Apply(date,
                            allDay ? EventTime.AllDayMinute : startMin,
                            allDay ? EventTime.AllDayMinute : endMin,
                            out start, out end, out isAllDay);

            var dto = new CalendarEventDto
            {
                Uid = uid,
                Summary = summary ?? string.Empty,
                Start = start,
                End = end,
                IsAllDay = allDay || isAllDay
            };

            await _cal.UpdateEventAsync(_calendarId, dto).ConfigureAwait(true);
            Log.Info("面板日历层：已更新事件 uid=" + uid + " cal=" + CalendarIdOrDefault()
                     + " allDay=" + dto.IsAllDay + " startMin=" + startMin + " endMin=" + endMin);
        }

        /// <summary>卡Y：删除一条事件（uid 由条目带过来）→ <see cref="ICalendarService.DeleteEventAsync"/>。</summary>
        internal async Task DeleteAsync(string uid)
        {
            if (string.IsNullOrEmpty(uid)) throw new ArgumentException("事件没有 uid，不能删除", "uid");
            if (_cal == null || (_enabled != null && !_enabled()))
            {
                throw new InvalidOperationException("日历层未启用，删不了这条事件");
            }

            await _cal.DeleteEventAsync(_calendarId, uid).ConfigureAwait(true);
            Log.Info("面板日历层：已删除事件 uid=" + uid + " cal=" + CalendarIdOrDefault());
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

        /// <summary>
        /// 空 md 结果：<c>Configured=true</c>、事件表为空**但非 null**、日历表保留 journal 一项。
        /// 与 <see cref="MdJournalSource"/> 正常返回的形状同构 —— 上层（合成 / 渲染）不必判空。
        /// </summary>
        private static PanelQueryResult EmptyMdResult()
        {
            var empty = new PanelQueryResult { Configured = true };
            empty.Calendars.Add(new PanelCalendar { Id = "journal", Name = "md 日志" });
            return empty;
        }

        /// <summary>
        /// md 层带护栏的调用：<see cref="MdLayerTimeoutMs"/> 超时 + 吞异常 + 空结果兜底。
        /// **本方法不抛** —— <see cref="ListAsync"/> 依赖这一点继续走日历层（降级不缺功能）。
        /// </summary>
        private async Task<PanelQueryResult> ListMdSafeAsync(DateTime from, DateTime to)
        {
            Task<PanelQueryResult> task;
            try
            {
                task = _md.ListAsync(from, to);
            }
            catch (Exception ex)
            {
                Log.Warn("面板事件源：md 层调用即失败，按空 md 结果继续：" + ex.Message);
                return EmptyMdResult();
            }
            if (task == null) return EmptyMdResult();

            try
            {
                Task finished = await Task.WhenAny(task, Task.Delay(MdLayerTimeoutMs)).ConfigureAwait(true);
                if (!ReferenceEquals(finished, task))
                {
                    ObserveLateResult(task);
                    Log.Warn("面板事件源：md 层超时（>" + MdLayerTimeoutMs
                             + "ms 没返回），本轮按空 md 结果继续（面板不再等它）");
                    return EmptyMdResult();
                }

                PanelQueryResult result = await task.ConfigureAwait(true);
                return result ?? EmptyMdResult();
            }
            catch (Exception ex)
            {
                Log.Warn("面板事件源：md 层失败，按空 md 结果继续：" + ex.Message);
                return EmptyMdResult();
            }
        }

        /// <summary>
        /// 超时放弃之后，迟到的那个 Task 仍会结束 —— 异常得有人收，
        /// 否则会变成 UnobservedTaskException 打到宿主的未处理异常日志里（排障时像"另一个 bug"）。
        /// 结果本身丢弃（这一轮的 generation 已经和界面脱钩）。
        /// </summary>
        private static void ObserveLateResult(Task<PanelQueryResult> task)
        {
            task.ContinueWith(
                delegate(Task<PanelQueryResult> t)
                {
                    if (t.Exception != null)
                    {
                        Log.Warn("面板事件源：md 层迟到失败（结果已丢弃）："
                                 + t.Exception.GetBaseException().Message);
                    }
                },
                TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>
        /// 这条 md 在不在。2026-12-01：**不再出现在展开路径上**（那会挂死面板），
        /// 只在点击某条事件时调用；并且**必须带超时** —— WebDAV 对不存在/畸形路径
        /// 可能长时间不返回，没有上限就等于把 UI 交出去。
        /// </summary>
        private async Task<bool> MdFileExistsAsync(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            // 绝对 http(s) 地址永远不是本机路径，直接否定（防止把 URL 当文件路径去探）
            if (path.IndexOf("://", StringComparison.Ordinal) >= 0) return false;

            if (Path.IsPathRooted(path))
            {
                try { return File.Exists(path); }
                catch (Exception) { return false; }
            }

            if (_store == null) return false;
            try
            {
                Task<string> read = _store.ReadTextAsync(string.IsNullOrEmpty(_dir) ? path : _dir + "/" + path);
                Task done = await Task.WhenAny(read, Task.Delay(ExistenceProbeTimeoutMs)).ConfigureAwait(true);
                if (done != read)
                {
                    Log.Warn("面板：探存在性超时（" + ExistenceProbeTimeoutMs + "ms），按「不在」处理：" + path);
                    return false;
                }
                await read.ConfigureAwait(true);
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
