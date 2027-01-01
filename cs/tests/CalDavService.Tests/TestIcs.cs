using System;
using System.Text;

namespace CalDavService.Tests;

/// <summary>Builds iCalendar documents for the fake server.</summary>
internal static class TestIcs
{
    public static string Timed(string uid, string summary, DateTime utcStart, TimeSpan duration, string? description = null)
    {
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//QuickNote tests//EN\r\n");
        sb.Append("BEGIN:VEVENT\r\n");
        sb.Append("UID:").Append(uid).Append("\r\n");
        sb.Append("DTSTAMP:20260101T000000Z\r\n");
        sb.Append("DTSTART:").Append(utcStart.ToString("yyyyMMdd'T'HHmmss'Z'")).Append("\r\n");
        sb.Append("DTEND:").Append(utcStart.Add(duration).ToString("yyyyMMdd'T'HHmmss'Z'")).Append("\r\n");
        sb.Append("SUMMARY:").Append(summary).Append("\r\n");
        if (description is not null)
        {
            sb.Append("DESCRIPTION:").Append(description).Append("\r\n");
        }

        sb.Append("END:VEVENT\r\n");
        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }

    public static string AllDay(string uid, string summary, DateTime startDate, int days = 1, string? description = null)
    {
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//QuickNote tests//EN\r\n");
        sb.Append("BEGIN:VEVENT\r\n");
        sb.Append("UID:").Append(uid).Append("\r\n");
        sb.Append("DTSTAMP:20260101T000000Z\r\n");
        sb.Append("DTSTART;VALUE=DATE:").Append(startDate.ToString("yyyyMMdd")).Append("\r\n");
        sb.Append("DTEND;VALUE=DATE:").Append(startDate.AddDays(days).ToString("yyyyMMdd")).Append("\r\n");
        sb.Append("SUMMARY:").Append(summary).Append("\r\n");
        if (description is not null)
        {
            sb.Append("DESCRIPTION:").Append(description).Append("\r\n");
        }

        sb.Append("END:VEVENT\r\n");
        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }
}
