using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace CalDavService.Tests;

public class CalendarReadTests
{
    private static readonly DateTimeOffset November = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public async Task ListCalendars_ReturnsIdHrefAndDisplayName()
    {
        var calendar = new FakeCalendar("工作", "工作");
        calendar.Events.Add(new FakeEvent("e1", TestIcs.Timed("e1", "周会", new DateTime(2026, 11, 10, 1, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1))));
        var server = new FakeCalDavServer(calendar);

        var calendars = await server.CreateService().ListCalendarsAsync();

        var info = Assert.Single(calendars);
        Assert.Equal("工作", info.Id);
        Assert.Equal("工作", info.DisplayName);
        Assert.EndsWith(Uri.EscapeDataString("工作") + "/", info.Href);
    }

    [Fact]
    public async Task GetEvents_KeepsChineseCalendarIdAndSummary()
    {
        var calendar = new FakeCalendar("工作", "工作");
        calendar.Events.Add(new FakeEvent("e1", TestIcs.Timed("e1", "周会 · 讨论 α 方案", new DateTime(2026, 11, 10, 1, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1))));
        var server = new FakeCalDavServer(calendar);
        var service = server.CreateService();
        await service.ListCalendarsAsync();

        var events = await service.GetEventsAsync("工作", November, November.AddMonths(2));

        var evt = Assert.Single(events);
        Assert.Equal("周会 · 讨论 α 方案", evt.Summary);
        var report = server.Handler.Last("REPORT");
        Assert.Contains(Uri.EscapeDataString("工作"), report.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task GetEvents_ReportAsksForTheRangeInUtc()
    {
        var calendar = new FakeCalendar("工作", "工作");
        var server = new FakeCalDavServer(calendar);
        var service = server.CreateService();
        await service.ListCalendarsAsync();

        var from = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.FromHours(8));
        var to = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(8));
        await service.GetEventsAsync("工作", from, to);

        var report = server.Handler.Last("REPORT");
        Assert.Contains("start=\"20261101T000000Z\"", report.Body);
        Assert.Contains("end=\"20261201T000000Z\"", report.Body);
    }

    [Fact]
    public async Task GetEvents_TimedEventKeepsTheInstantAndDoesNotShift()
    {
        var calendar = new FakeCalendar("工作", "工作");
        calendar.Events.Add(new FakeEvent("e1", TestIcs.Timed("e1", "会议", new DateTime(2026, 11, 26, 1, 30, 0, DateTimeKind.Utc), TimeSpan.FromHours(1))));
        var server = new FakeCalDavServer(calendar);
        var service = server.CreateService();

        var original = new DateTimeOffset(2026, 11, 26, 9, 30, 0, TimeSpan.FromHours(8));
        var events = await service.GetEventsAsync("工作", November, November.AddMonths(2));

        var evt = Assert.Single(events);
        Assert.Equal(original, evt.Start);
        Assert.Equal(original.ToLocalTime(), evt.Start.ToLocalTime());
        Assert.Equal(TimeSpan.Zero, evt.Start.Offset);
    }

    [Fact]
    public async Task GetEvents_AllDayEventIsAllDayAndEndIsExclusive()
    {
        var calendar = new FakeCalendar("工作", "工作");
        calendar.Events.Add(new FakeEvent("e1", TestIcs.AllDay("e1", "年假", new DateTime(2026, 11, 26))));
        var server = new FakeCalDavServer(calendar);

        var events = await server.CreateService().GetEventsAsync("工作", November, November.AddMonths(2));

        var evt = Assert.Single(events);
        Assert.True(evt.IsAllDay);
        Assert.Equal(new DateTime(2026, 11, 26), evt.Start.Date);
        Assert.Equal(new DateTime(2026, 11, 27), evt.End.Date);
        Assert.Equal(evt.Start.AddDays(1), evt.End);
    }

    [Fact]
    public async Task GetEvents_DescriptionIsMappedAndMissingDescriptionStaysNull()
    {
        var calendar = new FakeCalendar("工作", "工作");
        calendar.Events.Add(new FakeEvent("e1", TestIcs.Timed("e1", "有备注", new DateTime(2026, 11, 10, 1, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1), "带我去开会")));
        calendar.Events.Add(new FakeEvent("e2", TestIcs.Timed("e2", "无备注", new DateTime(2026, 11, 11, 1, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1))));
        var server = new FakeCalDavServer(calendar);

        var events = await server.CreateService().GetEventsAsync("工作", November, November.AddMonths(2));

        Assert.Equal("带我去开会", events.Single(x => x.Uid == "e1").Description);
        Assert.Null(events.Single(x => x.Uid == "e2").Description);
    }

    [Fact]
    public async Task GetEvents_EventWithTzidIsConvertedToTheSameInstant()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "PRODID:-//QuickNote tests//EN\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:tz1\r\n" +
            "DTSTAMP:20260101T000000Z\r\n" +
            "DTSTART;TZID=Asia/Shanghai:20261126T093000\r\n" +
            "DTEND;TZID=Asia/Shanghai:20261126T103000\r\n" +
            "SUMMARY:上海时区\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var calendar = new FakeCalendar("工作", "工作");
        calendar.Events.Add(new FakeEvent("tz1", ics));
        var server = new FakeCalDavServer(calendar);

        var events = await server.CreateService().GetEventsAsync("工作", November, November.AddMonths(2));

        var evt = Assert.Single(events);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 9, 30, 0, TimeSpan.FromHours(8)), evt.Start);
        Assert.Equal(new DateTime(2026, 11, 26, 1, 30, 0, DateTimeKind.Utc), evt.Start.UtcDateTime);
    }

    [Fact]
    public async Task GetEvents_UnknownCalendarThrows()
    {
        var server = new FakeCalDavServer(new FakeCalendar("工作", "工作"));

        await Assert.ThrowsAsync<CalendarNotFoundException>(
            () => server.CreateService().GetEventsAsync("不存在", November, November.AddMonths(1)));
    }

    [Fact]
    public async Task GetEvents_EndBeforeStartThrows()
    {
        var server = new FakeCalDavServer(new FakeCalendar("工作", "工作"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => server.CreateService().GetEventsAsync("工作", November, November));
    }

    [Fact]
    public async Task Requests_UseBasicAuthWithUtf8Credentials()
    {
        var server = new FakeCalDavServer(new FakeCalendar("工作", "工作"));

        await server.CreateService().ListCalendarsAsync();

        var authorization = server.Handler.Requests[0].GetHeader("Authorization");
        Assert.NotNull(authorization);
        Assert.StartsWith("Basic ", authorization);
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(authorization!.Substring("Basic ".Length)));
        Assert.Equal("张三:密码123", decoded);
    }
}
