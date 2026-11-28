using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace CalDavService.Tests;

public class CalendarWriteTests
{
    private const string CalendarId = "工作";

    private static readonly DateTimeOffset Start = new DateTimeOffset(2026, 11, 26, 9, 30, 0, TimeSpan.FromHours(8));

    private static FakeCalDavServer CreateServer(out ICalendarService service)
    {
        var calendar = new FakeCalendar(CalendarId, CalendarId);
        calendar.Events.Add(new FakeEvent("existing", TestIcs.Timed("existing", "旧标题", new DateTime(2026, 11, 26, 1, 30, 0, DateTimeKind.Utc), TimeSpan.FromHours(1)), "\"server-v1\""));
        var server = new FakeCalDavServer(calendar);
        service = server.CreateService();
        service.ListCalendarsAsync().GetAwaiter().GetResult();
        return server;
    }

    [Fact]
    public async Task CreateEvent_AllDayWritesValueDateAndNextDayAsEnd()
    {
        var server = CreateServer(out var service);

        var uid = await service.CreateEventAsync(CalendarId, new CalendarEventDto
        {
            Summary = "年假",
            Start = new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.FromHours(8)),
            End = new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.FromHours(8)),
            IsAllDay = true
        });

        var put = server.Handler.Single("PUT");
        Assert.Contains("DTSTART;VALUE=DATE:20261126", put.Body);
        Assert.Contains("DTEND;VALUE=DATE:20261127", put.Body);
        Assert.DoesNotContain("TZID", put.Body);
        Assert.Contains(uid, put.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task CreateEvent_MultiDayAllDayKeepsTheExclusiveEnd()
    {
        var server = CreateServer(out var service);

        await service.CreateEventAsync(CalendarId, new CalendarEventDto
        {
            Summary = "出差",
            Start = new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.FromHours(8)),
            End = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.FromHours(8)),
            IsAllDay = true
        });

        var put = server.Handler.Single("PUT");
        Assert.Contains("DTSTART;VALUE=DATE:20261126", put.Body);
        Assert.Contains("DTEND;VALUE=DATE:20261128", put.Body);
    }

    [Fact]
    public async Task CreateEvent_TimedEventIsSerializedAsUtc()
    {
        var server = CreateServer(out var service);

        await service.CreateEventAsync(CalendarId, new CalendarEventDto
        {
            Summary = "评审",
            Start = Start,
            End = Start.AddHours(2)
        });

        var put = server.Handler.Single("PUT");
        Assert.Contains("DTSTART:20261126T013000Z", put.Body);
        Assert.Contains("DTEND:20261126T033000Z", put.Body);
        Assert.DoesNotContain("TZID", put.Body);
    }

    [Fact]
    public async Task CreateEvent_GeneratesAUidAndPutsToUidIcs()
    {
        var server = CreateServer(out var service);

        var uid = await service.CreateEventAsync(CalendarId, new CalendarEventDto
        {
            Summary = "临时会议",
            Start = Start,
            End = Start.AddHours(1)
        });

        Assert.False(string.IsNullOrWhiteSpace(uid));
        var put = server.Handler.Single("PUT");
        Assert.EndsWith("/" + uid + ".ics", put.Uri.AbsolutePath);
        Assert.Contains("UID:" + uid, put.Body);
        Assert.Contains(Uri.EscapeDataString(CalendarId), put.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task CreateEvent_KeepsTheGivenUidAndDescription()
    {
        var server = CreateServer(out var service);

        var uid = await service.CreateEventAsync(CalendarId, new CalendarEventDto
        {
            Uid = "fixed-uid-1",
            Summary = "固定 UID",
            Description = "备注：带中文",
            Start = Start,
            End = Start.AddHours(1)
        });

        Assert.Equal("fixed-uid-1", uid);
        var put = server.Handler.Single("PUT");
        Assert.Contains("UID:fixed-uid-1", put.Body);
        Assert.Contains("DESCRIPTION:备注：带中文", put.Body);
    }

    [Fact]
    public async Task CreateEvent_ServerRejectsRequestThrows()
    {
        var server = CreateServer(out var service);
        server.PutStatus = HttpStatusCode.Forbidden;

        await Assert.ThrowsAsync<CalDavServiceException>(() => service.CreateEventAsync(CalendarId, new CalendarEventDto
        {
            Summary = "会被拒绝",
            Start = Start,
            End = Start.AddHours(1)
        }));
    }

    [Fact]
    public async Task UpdateEvent_SendsIfMatchFromTheDto()
    {
        var server = CreateServer(out var service);

        await service.UpdateEventAsync(CalendarId, new CalendarEventDto
        {
            Uid = "existing",
            Summary = "新标题",
            Start = Start,
            End = Start.AddHours(1),
            ETag = "\"v7\""
        });

        var put = server.Handler.Single("PUT");
        Assert.Equal("\"v7\"", put.GetHeader("If-Match"));
        Assert.Empty(server.Handler.RequestsOf("GET"));
        Assert.Contains("SUMMARY:新标题", put.Body);
        Assert.Contains("UID:existing", put.Body);
        Assert.EndsWith("/existing.ics", put.Uri.AbsolutePath);
    }

    [Fact]
    public async Task UpdateEvent_WithoutETagReadsItFirstThenSendsIfMatch()
    {
        var server = CreateServer(out var service);

        await service.UpdateEventAsync(CalendarId, new CalendarEventDto
        {
            Uid = "existing",
            Summary = "换标题",
            Start = Start,
            End = Start.AddHours(1)
        });

        var requests = server.Handler.Requests;
        var getIndex = requests.FindIndex(x => x.Method.Method == "GET");
        var putIndex = requests.FindIndex(x => x.Method.Method == "PUT");

        Assert.True(getIndex >= 0, "更新前应先 GET 事件以取得 ETag");
        Assert.True(putIndex > getIndex, "PUT 必须在 GET 之后");
        Assert.Equal("\"server-v1\"", requests[putIndex].GetHeader("If-Match"));
    }

    [Fact]
    public async Task UpdateEvent_QuotesAnUnquotedETag()
    {
        var server = CreateServer(out var service);

        await service.UpdateEventAsync(CalendarId, new CalendarEventDto
        {
            Uid = "existing",
            Summary = "无引号 ETag",
            Start = Start,
            End = Start.AddHours(1),
            ETag = "v9"
        });

        Assert.Equal("\"v9\"", server.Handler.Single("PUT").GetHeader("If-Match"));
    }

    [Fact]
    public async Task UpdateEvent_PreconditionFailedThrows()
    {
        var server = CreateServer(out var service);
        server.PutStatus = HttpStatusCode.PreconditionFailed;

        await Assert.ThrowsAsync<CalDavPreconditionFailedException>(() => service.UpdateEventAsync(CalendarId, new CalendarEventDto
        {
            Uid = "existing",
            Summary = "冲突",
            Start = Start,
            End = Start.AddHours(1),
            ETag = "\"old\""
        }));
    }

    [Fact]
    public async Task UpdateEvent_RequiresUid()
    {
        var server = CreateServer(out var service);

        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateEventAsync(CalendarId, new CalendarEventDto
        {
            Uid = "",
            Summary = "没有 UID",
            Start = Start,
            End = Start.AddHours(1)
        }));
    }

    [Fact]
    public async Task DeleteEvent_SendsDeleteToTheEventUrl()
    {
        var server = CreateServer(out var service);

        await service.DeleteEventAsync(CalendarId, "existing");

        var delete = server.Handler.Single("DELETE");
        Assert.EndsWith("/existing.ics", delete.Uri.AbsolutePath);
        Assert.Contains(Uri.EscapeDataString(CalendarId), delete.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task DeleteEvent_RequiresUid()
    {
        var server = CreateServer(out var service);

        await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteEventAsync(CalendarId, " "));
    }
}
