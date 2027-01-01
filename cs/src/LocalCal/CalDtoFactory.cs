using System;
using CalDavService;

namespace LocalCal
{
    /// <summary>
    /// <see cref="CalendarEventDto"/> 的唯一构造入口。
    ///
    /// DTO 的成员是 C# 9 的 <c>init</c>-only：调用方（例如 card0-skeleton）需要自己提供
    /// <c>System.Runtime.CompilerServices.IsExternalInit</c> 才能写对象初始化器。让每个调用方
    /// 都去补一份 shim 是重复劳动，所以构造集中到本工厂，调用方只碰方法。
    ///
    /// 归一化规则（与 ICalendarService 的 CalDAV 实现保持一致）：
    /// 全天事件按「当天 00:00 → 次日 00:00」对齐，结束不晚于开始时补一天；
    /// 定时事件的结束不晚于开始时补一小时。时间一律按本机时区解释。
    /// </summary>
    public static class CalDtoFactory
    {
        /// <summary>构造一个事件 DTO。<paramref name="start"/> / <paramref name="end"/> 是墙钟时间。</summary>
        public static CalendarEventDto CreateEvent(
            string uid,
            string summary,
            DateTime start,
            DateTime end,
            bool isAllDay,
            string description)
        {
            // 全天事件只取日期那一段（时间部分丢弃），定时事件把墙钟时间换成本机偏移。
            var startOffset = isAllDay ? AtLocalMidnight(start.Date) : ToOffset(start);
            var endOffset = isAllDay ? AtLocalMidnight(end.Date) : ToOffset(end);

            return FromOffsets(uid, summary, startOffset, endOffset, isAllDay, description);
        }

        /// <summary>
        /// 已经是带偏移的时刻（例如从 ics 读回来的值）：只做全天对齐/结束兜底，不重新解释时区。
        /// 供 <see cref="IcsCodec"/> 使用，保证 DTO 的构造点仍然只有本工厂一处。
        /// </summary>
        internal static CalendarEventDto FromOffsets(
            string uid,
            string summary,
            DateTimeOffset start,
            DateTimeOffset end,
            bool isAllDay,
            string description)
        {
            if (isAllDay)
            {
                var startDay = start.Date;
                var endDay = end.Date;
                if (endDay <= startDay)
                {
                    endDay = startDay.AddDays(1);
                }

                return new CalendarEventDto
                {
                    Uid = uid ?? string.Empty,
                    Summary = summary ?? string.Empty,
                    Start = AtLocalMidnight(startDay),
                    End = AtLocalMidnight(endDay),
                    IsAllDay = true,
                    Description = description
                };
            }

            if (end <= start)
            {
                end = start.AddHours(1);
            }

            return new CalendarEventDto
            {
                Uid = uid ?? string.Empty,
                Summary = summary ?? string.Empty,
                Start = start,
                End = end,
                IsAllDay = false,
                Description = description
            };
        }

        /// <summary>
        /// 复制一份 DTO，只换 Uid（DTO 是 record 但成员 init-only，<c>with</c> 表达式在
        /// 没有 IsExternalInit 的工程里不可用，所以走工厂）。
        /// </summary>
        public static CalendarEventDto WithUid(CalendarEventDto source, string uid)
        {
            if (source == null)
            {
                throw new ArgumentNullException("source");
            }

            return new CalendarEventDto
            {
                Uid = uid ?? string.Empty,
                Summary = source.Summary ?? string.Empty,
                Start = source.Start,
                End = source.End,
                IsAllDay = source.IsAllDay,
                Description = source.Description,
                ETag = source.ETag
            };
        }

        /// <summary>把墙钟时间当作本机时间转成带本机偏移的 <see cref="DateTimeOffset"/>。</summary>
        public static DateTimeOffset ToOffset(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc)
            {
                return new DateTimeOffset(value);
            }

            // Local 与 Unspecified 都按本机墙钟处理：GetUtcOffset 会对 Unspecified 用本机时区。
            var wall = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
            return new DateTimeOffset(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
        }

        private static DateTimeOffset AtLocalMidnight(DateTime day)
        {
            var wall = DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified);
            return new DateTimeOffset(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
        }
    }
}
