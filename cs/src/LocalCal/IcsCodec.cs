using System;
using System.Collections.Generic;
using CalDavService;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;

namespace LocalCal
{
    /// <summary>
    /// <see cref="CalendarEventDto"/> ↔ 单事件 VCALENDAR 文本（RFC 5545）。
    ///
    /// 取舍：定时事件一律写成 UTC（DTSTART/DTEND 带 Z 后缀），读回时再换成本机偏移。
    /// 这样文件内容不依赖写入方的时区，换设备/换时区读同一份 ics 都是同一时刻；
    /// 而 DTO 交给上层时带本机偏移，界面直接显示本地时间。
    /// 全天事件写 DATE（VALUE=DATE，DTEND 是排他的次日），读回锚在当天本机 00:00。
    /// </summary>
    internal static class IcsCodec
    {
        /// <summary>把 DTO 序列化成一份只含单个 VEVENT 的 VCALENDAR。</summary>
        public static string Serialize(CalendarEventDto dto)
        {
            if (dto == null)
            {
                throw new ArgumentNullException("dto");
            }

            var calendarEvent = new CalendarEvent
            {
                Uid = dto.Uid ?? string.Empty,
                Summary = dto.Summary ?? string.Empty
            };

            if (!string.IsNullOrEmpty(dto.Description))
            {
                calendarEvent.Description = dto.Description;
            }

            if (dto.IsAllDay)
            {
                var startDay = dto.Start.Date;
                var endDay = dto.End.Date;
                if (endDay <= startDay)
                {
                    endDay = startDay.AddDays(1);
                }

                calendarEvent.DtStart = new CalDateTime(startDay, false);
                calendarEvent.DtEnd = new CalDateTime(endDay, false);
            }
            else
            {
                var startUtc = DateTime.SpecifyKind(dto.Start.UtcDateTime, DateTimeKind.Utc);
                var endUtc = DateTime.SpecifyKind(dto.End.UtcDateTime, DateTimeKind.Utc);
                if (endUtc <= startUtc)
                {
                    endUtc = startUtc.AddHours(1);
                }

                calendarEvent.DtStart = new CalDateTime(startUtc, true);
                calendarEvent.DtEnd = new CalDateTime(endUtc, true);
            }

            var calendar = new Calendar();
            calendar.Events.Add(calendarEvent);

            // 每次新建序列化器，不能做成静态字段：Ical.Net 的 CalendarSerializer 内部维护一个
            // SerializationContext 栈，多线程（面板后台任务 / xunit 并行）共用一份静态实例会在 Pop() 里 NRE。
            var serializer = new CalendarSerializer();
            return serializer.SerializeToString(calendar) ?? string.Empty;
        }

        /// <summary>
        /// 解析一份 ics 文本，返回其中第一个 VEVENT。没有可用事件时返回 null（不抛）。
        /// </summary>
        public static CalendarEventDto Deserialize(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // Ical.Net 的 Load<T> 返回 IList<T>：一份文本理论上可以带多个 VCALENDAR，取第一个。
            var calendars = Calendar.Load<Calendar>(text);
            if (calendars == null || calendars.Count == 0)
            {
                return null;
            }

            var calendar = calendars[0];
            if (calendar == null || calendar.Events == null || calendar.Events.Count == 0)
            {
                return null;
            }

            CalendarEvent calendarEvent = null;
            for (var i = 0; i < calendar.Events.Count; i++)
            {
                if (calendar.Events[i] != null && calendar.Events[i].DtStart != null)
                {
                    calendarEvent = calendar.Events[i];
                    break;
                }
            }

            if (calendarEvent == null)
            {
                return null;
            }

            var isAllDay = calendarEvent.IsAllDay;
            var start = ToOffset(calendarEvent.DtStart, isAllDay);
            var end = calendarEvent.DtEnd == null
                ? DefaultEnd(start, isAllDay)
                : ToOffset(calendarEvent.DtEnd, isAllDay);

            return CalDtoFactory.FromOffsets(
                calendarEvent.Uid ?? string.Empty,
                calendarEvent.Summary ?? string.Empty,
                start,
                end,
                isAllDay,
                string.IsNullOrEmpty(calendarEvent.Description) ? null : calendarEvent.Description);
        }

        /// <summary>解析多份文本，跳过坏文件（一条坏 ics 不该让整月列表变空）。</summary>
        public static CalendarEventDto TryDeserialize(string text)
        {
            try
            {
                return Deserialize(text);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                return null;
            }
        }

        private static DateTimeOffset DefaultEnd(DateTimeOffset start, bool isAllDay)
        {
            return isAllDay ? start.AddDays(1) : start.AddHours(1);
        }

        private static DateTimeOffset ToOffset(CalDateTime value, bool isAllDay)
        {
            if (isAllDay || !value.HasTime)
            {
                // DATE 值是一个墙钟日期而不是时刻：锚在当天本机 00:00，DTO 的 .Date 仍指向原日。
                var date = DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Unspecified);
                return new DateTimeOffset(date, TimeZoneInfo.Local.GetUtcOffset(date));
            }

            var utc = DateTime.SpecifyKind(value.AsUtc, DateTimeKind.Utc);
            return TimeZoneInfo.ConvertTime(new DateTimeOffset(utc), TimeZoneInfo.Local);
        }
    }
}
