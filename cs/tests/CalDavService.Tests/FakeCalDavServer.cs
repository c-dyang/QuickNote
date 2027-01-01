using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;

namespace CalDavService.Tests;

internal sealed class FakeEvent
{
    public FakeEvent(string uid, string iCalendar, string eTag = "\"v1\"")
    {
        Uid = uid;
        ICalendar = iCalendar;
        ETag = eTag;
    }

    public string Uid { get; }

    public string ICalendar { get; }

    public string ETag { get; }
}

internal sealed class FakeCalendar
{
    public FakeCalendar(string id, string displayName)
    {
        Id = id;
        DisplayName = displayName;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public List<FakeEvent> Events { get; } = new List<FakeEvent>();

    public string Href => FakeCalDavServer.HomeHref + Uri.EscapeDataString(Id) + "/";
}

/// <summary>
/// In-memory CalDAV server: principal discovery, calendar-home-set, PROPFIND on the home,
/// PROPFIND on a calendar, REPORT with calendar-data, PUT, GET and DELETE.
/// </summary>
internal sealed class FakeCalDavServer
{
    public const string BaseUrl = "https://cal.example.com/dav/";
    public const string PrincipalHref = "/principals/alice/";
    public const string HomeHref = "/calendars/alice/";

    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";

    public FakeCalDavServer(params FakeCalendar[] calendars)
    {
        Calendars.AddRange(calendars);
        Handler = new MockHttpMessageHandler(Respond);
    }

    public List<FakeCalendar> Calendars { get; } = new List<FakeCalendar>();

    public MockHttpMessageHandler Handler { get; }

    /// <summary>Status the next PUT is answered with.</summary>
    public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.Created;

    public ICalendarService CreateService()
    {
        var factory = new CalDavServiceFactory(() => new HttpClient(Handler));
        return factory.Create(BaseUrl, "张三", "密码123");
    }

    public HttpResponseMessage Respond(CapturedRequest request)
    {
        var path = Normalize(request.Uri.AbsolutePath);
        var method = request.Method.Method.ToUpperInvariant();

        switch (method)
        {
            case "PROPFIND":
                return RespondPropFind(request, path);
            case "REPORT":
                return RespondReport(path);
            case "GET":
                return RespondGet(path);
            case "PUT":
                return RespondPut(request);
            case "DELETE":
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            default:
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }
    }

    private HttpResponseMessage RespondPropFind(CapturedRequest request, string path)
    {
        var body = request.Body ?? string.Empty;

        if (body.IndexOf("current-user-principal", StringComparison.Ordinal) >= 0)
        {
            return MultiStatus(new XElement(
                Dav + "response",
                new XElement(Dav + "href", PrincipalHref),
                PropStat(new XElement(
                    Dav + "current-user-principal",
                    new XElement(Dav + "href", PrincipalHref)))));
        }

        if (body.IndexOf("calendar-home-set", StringComparison.Ordinal) >= 0)
        {
            return MultiStatus(new XElement(
                Dav + "response",
                new XElement(Dav + "href", PrincipalHref),
                PropStat(new XElement(
                    Cal + "calendar-home-set",
                    new XElement(Dav + "href", HomeHref)))));
        }

        if (string.Equals(path, HomeHref, StringComparison.Ordinal))
        {
            var responses = new List<XElement>
            {
                new XElement(
                    Dav + "response",
                    new XElement(Dav + "href", HomeHref),
                    PropStat(
                        new XElement(Dav + "resourcetype", new XElement(Dav + "collection")),
                        new XElement(Dav + "displayname", "日历")))
            };

            foreach (var calendar in Calendars)
            {
                responses.Add(new XElement(
                    Dav + "response",
                    new XElement(Dav + "href", calendar.Href),
                    PropStat(
                        new XElement(
                            Dav + "resourcetype",
                            new XElement(Dav + "collection"),
                            new XElement(Cal + "calendar")),
                        new XElement(Dav + "displayname", calendar.DisplayName))));
            }

            return MultiStatus(responses.ToArray());
        }

        var match = FindCalendar(path);
        if (match is not null)
        {
            return MultiStatus(new XElement(
                Dav + "response",
                new XElement(Dav + "href", match.Href),
                PropStat(
                    new XElement(
                        Dav + "resourcetype",
                        new XElement(Dav + "collection"),
                        new XElement(Cal + "calendar")),
                    new XElement(Dav + "displayname", match.DisplayName),
                    new XElement(Dav + "owner", new XElement(Dav + "href", HomeHref)),
                    new XElement(Dav + "getetag", "\"calendar-etag\""))));
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage RespondReport(string path)
    {
        var calendar = FindCalendar(path);
        if (calendar is null)
        {
            return MultiStatus();
        }

        var responses = calendar.Events.Select(evt => new XElement(
            Dav + "response",
            new XElement(Dav + "href", calendar.Href + evt.Uid + ".ics"),
            PropStat(
                new XElement(Dav + "getetag", evt.ETag),
                new XElement(Cal + "calendar-data", evt.ICalendar))));

        return MultiStatus(responses.ToArray());
    }

    private HttpResponseMessage RespondGet(string path)
    {
        var match = FindEvent(path);
        if (match is null)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(match.Value.Event.ICalendar, Encoding.UTF8, "text/calendar")
        };
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(match.Value.Event.ETag);
        return response;
    }

    private HttpResponseMessage RespondPut(CapturedRequest request)
    {
        if (PutStatus == HttpStatusCode.PreconditionFailed)
        {
            return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        }

        return new HttpResponseMessage(PutStatus);
    }

    private FakeCalendar? FindCalendar(string path)
    {
        return Calendars.FirstOrDefault(x => string.Equals(Normalize(x.Href), path, StringComparison.Ordinal));
    }

    private (FakeCalendar Calendar, FakeEvent Event)? FindEvent(string path)
    {
        foreach (var calendar in Calendars)
        {
            foreach (var evt in calendar.Events)
            {
                var eventPath = Normalize(calendar.Href + evt.Uid + ".ics");
                if (string.Equals(eventPath, path, StringComparison.Ordinal))
                {
                    return (calendar, evt);
                }
            }
        }

        return null;
    }

    private static string Normalize(string path)
    {
        var decoded = Uri.UnescapeDataString(path);
        return decoded.EndsWith("/", StringComparison.Ordinal) ? decoded : decoded + "/";
    }

    private static XElement PropStat(params object[] properties)
    {
        return new XElement(
            Dav + "propstat",
            new XElement(Dav + "prop", properties),
            new XElement(Dav + "status", "HTTP/1.1 200 OK"));
    }

    private static HttpResponseMessage MultiStatus(params XElement[] responses)
    {
        var document = new XDocument(
            new XElement(
                Dav + "multistatus",
                new XAttribute(XNamespace.Xmlns + "d", Dav.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "c", Cal.NamespaceName),
                responses));

        return new HttpResponseMessage((HttpStatusCode)207)
        {
            Content = new StringContent(document.ToString(), Encoding.UTF8, "application/xml")
        };
    }
}
