using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CalDavService;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 2026-11-28：多日历聚合（「同步的日历」是列表，不是单选）。
    /// 读：把勾选的每个日历的事件合起来（按开始时间排序）；
    /// 写：新建 / 修改 / 删除一律落到「默认日历」（defaultId），没设就取列表第一个。
    /// 这样面板不用关心"当前显示哪个日历"，用户体验与系统日历一致。
    /// </summary>
    internal sealed class MultiCalendarService : ICalendarService
    {
        private readonly ICalendarService _inner;
        private readonly List<string> _syncIds;
        private readonly string _defaultId;

        public MultiCalendarService(ICalendarService inner, IEnumerable<string> syncIds, string defaultId)
        {
            if (inner == null) throw new ArgumentNullException("inner");
            _inner = inner;
            _syncIds = (syncIds ?? Enumerable.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            _defaultId = string.IsNullOrWhiteSpace(defaultId) ? string.Empty : defaultId.Trim();
        }

        /// <summary>实际写入口（默认日历；未配置则第一个勾选的）。</summary>
        private string WriteTarget
        {
            get
            {
                if (_defaultId.Length > 0) return _defaultId;
                return _syncIds.Count > 0 ? _syncIds[0] : string.Empty;
            }
        }

        public Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken ct = default)
        {
            return _inner.ListCalendarsAsync(ct);
        }

        public async Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(
            string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
        {
            // 2026-11-28（②）：原来 4 个日历**串行**拉，一个卡住全体等 —— 实测 coemih 30s 超时
            // 把首屏拖到 34s。改成并行 + 单日历超时（8s），先到的先显示。
            const int PerCalendarTimeoutMs = 8000;

            var ids = _syncIds != null && _syncIds.Count > 0
                ? _syncIds.ToList()
                : new List<string> { WriteTarget };

            var tasks = new List<Task<IReadOnlyList<CalendarEventDto>>>(ids.Count);
            foreach (string id in ids)
            {
                string cal = id;
                tasks.Add(Task.Run(async delegate
                {
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        cts.CancelAfter(PerCalendarTimeoutMs);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        try
                        {
                            IReadOnlyList<CalendarEventDto> part = await _inner
                                .GetEventsAsync(cal, from, to, cts.Token).ConfigureAwait(false);
                            Log.Info("多日历：读取 " + cal + " 完成 条数=" + (part == null ? 0 : part.Count)
                                     + " 耗时=" + sw.ElapsedMilliseconds + "ms");
                            return part;
                        }
                        catch (OperationCanceledException)
                        {
                            Log.Warn("多日历：读取 " + cal + " 超时（>" + PerCalendarTimeoutMs + "ms），跳过");
                            return null;
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("多日历：读取 " + cal + " 失败（" + sw.ElapsedMilliseconds + "ms）：" + ex.Message);
                            return null;
                        }
                    }
                }));
            }

            IReadOnlyList<CalendarEventDto>[] parts = await Task.WhenAll(tasks).ConfigureAwait(false);

            var merged = new List<CalendarEventDto>();
            for (int i = 0; i < parts.Length; i++)
            {
                IReadOnlyList<CalendarEventDto> part = parts[i];
                if (part == null) continue;

                // 2026-11-30（卡 20261130-fix-qn low6）：底层日历可能把 null 混在表里，
                // AddRange 会把它带进来，下面 OrderBy(e => e.Start) 就 NRE。
                // 口径与 PanelCalendarSource 一致：逐条判空，坏条目跳过、不整批失败。
                for (int j = 0; j < part.Count; j++)
                {
                    if (part[j] != null) merged.Add(part[j]);
                }
            }
            return merged.OrderBy(e => e.Start).ToList();
        }

        public Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default)
        {
            return _inner.CreateEventAsync(WriteTarget, ev, ct);
        }

        public Task UpdateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default)
        {
            return _inner.UpdateEventAsync(WriteTarget, ev, ct);
        }

        public async Task DeleteEventAsync(string calendarId, string uid, CancellationToken ct = default)
        {
            // 不知道事件落在哪个同步日历：按顺序试，第一个成功即止
            Exception last = null;
            foreach (string id in _syncIds.Count > 0 ? _syncIds : new List<string> { WriteTarget })
            {
                try
                {
                    await _inner.DeleteEventAsync(id, uid, ct).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) { last = ex; }
            }
            if (last != null) throw last;
        }
    }
}
