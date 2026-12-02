using System;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;

namespace CalDavService;

/// <summary>
/// Translates between <see cref="CalendarEventDto"/> and Ical.Net objects.
/// </summary>
internal static class EventMapper
{
    private static readonly CalendarSerializer Serializer = new();

    /// <summary>Creates the VEVENT for a DTO.</summary>
    public static CalendarEvent ToCalendarEvent(CalendarEventDto dto)
    {
        if (dto is null)
        {
            throw new ArgumentNullException(nameof(dto));
        }

        var calendarEvent = new CalendarEvent
        {
            Uid = dto.Uid,
            Summary = dto.Summary ?? string.Empty
        };

        if (dto.Description is not null)
        {
            calendarEvent.Description = dto.Description;
        }

        if (dto.IsAllDay)
        {
            // RFC 5545, section 3.6.1: an all-day event uses VALUE=DATE and DTEND is exclusive,
            // i.e. it must point at the day after the last day of the event.
            var startDate = dto.Start.Date;
            var endDate = dto.End.Date;
            if (endDate <= startDate)
            {
                endDate = startDate.AddDays(1);
            }

            calendarEvent.DtStart = new CalDateTime(startDate, false);
            calendarEvent.DtEnd = new CalDateTime(endDate, false);
        }
        else
        {
            // Everything is sent as UTC so the value does not depend on the server's or the
            // reader's time zone (the DTO keeps the instant, the offset is presentation only).
            var start = dto.Start.UtcDateTime;
            var end = dto.End.UtcDateTime;
            if (end <= start)
            {
                end = start.AddHours(1);
            }

            calendarEvent.DtStart = new CalDateTime(start, true);
            calendarEvent.DtEnd = new CalDateTime(end, true);
        }

        return calendarEvent;
    }

    /// <summary>Wraps a VEVENT into a serializable VCALENDAR.</summary>
    public static Calendar ToCalendar(CalendarEvent calendarEvent)
    {
        var calendar = new Calendar();
        calendar.Events.Add(calendarEvent);
        return calendar;
    }

    /// <summary>Serializes a DTO to an iCalendar document (CRLF line endings, UTF-8 content).</summary>
    public static string Serialize(CalendarEventDto dto)
    {
        return Serializer.SerializeToString(ToCalendar(ToCalendarEvent(dto))) ?? string.Empty;
    }

    /// <summary>Converts a parsed VEVENT into a DTO.</summary>
    public static CalendarEventDto ToDto(CalendarEvent calendarEvent)
    {
        var isAllDay = calendarEvent.IsAllDay;
        var start = calendarEvent.DtStart is null ? default(DateTimeOffset) : ToOffset(calendarEvent.DtStart);
        var end = calendarEvent.DtEnd is null ? DefaultEnd(start, isAllDay) : ToOffset(calendarEvent.DtEnd);

        return new CalendarEventDto
        {
            Uid = calendarEvent.Uid ?? string.Empty,
            Summary = calendarEvent.Summary ?? string.Empty,
            Start = start,
            End = end,
            IsAllDay = isAllDay,
            Description = string.IsNullOrEmpty(calendarEvent.Description) ? null : calendarEvent.Description
        };
    }

    private static DateTimeOffset DefaultEnd(DateTimeOffset start, bool isAllDay)
    {
        return isAllDay ? start.AddDays(1) : start.AddHours(1);
    }

    /// <summary>
    /// Converts a CalDateTime to a DateTimeOffset. Timed values are returned as UTC (offset 0), so the
    /// instant survives the round trip unchanged no matter which TZID the server used.
    /// </summary>
    private static DateTimeOffset ToOffset(CalDateTime value)
    {
        if (!value.HasTime)
        {
            // An all-day date is a wall-clock date, not an instant: anchor it at local midnight so
            // that .Date of the DTO still names the day the server stored.
            var date = DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Unspecified);
            return new DateTimeOffset(date, TimeZoneInfo.Local.GetUtcOffset(date));
        }

        var utc = DateTime.SpecifyKind(value.AsUtc, DateTimeKind.Utc);
        return new DateTimeOffset(utc);
    }
}
