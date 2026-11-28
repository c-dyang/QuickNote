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
            var merged = new List<CalendarEventDto>();
            foreach (string id in _syncIds)
            {
                try
                {
                    IReadOnlyList<CalendarEventDto> part = await _inner
                        .GetEventsAsync(id, from, to, ct).ConfigureAwait(false);
                    if (part != null) merged.AddRange(part);
                }
                catch (Exception ex)
                {
                    // 单个日历失败不拖垮整体：面板仍显示其它日历 + md
                    Log.Warn("多日历：读取 " + id + " 失败：" + ex.Message);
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
