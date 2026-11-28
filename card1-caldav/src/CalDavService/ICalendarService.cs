namespace CalDavService;

public record CalendarInfo(string Id, string Href, string DisplayName);

public record CalendarEventDto
{
    public string Uid { get; init; } = "";
    public string Summary { get; init; } = "";
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public bool IsAllDay { get; init; }
    public string? Description { get; init; }
    public string? ETag { get; init; }
}

public interface ICalendarService
{
    Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default);
    Task UpdateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default);
    Task DeleteEventAsync(string calendarId, string uid, CancellationToken ct = default);
}

public interface ICalendarServiceFactory
{
    ICalendarService Create(string baseUrl, string user, string password);
}
