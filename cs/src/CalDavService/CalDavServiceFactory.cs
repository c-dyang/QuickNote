using System;
using System.Net.Http;

namespace CalDavService;

/// <summary>Creates <see cref="ICalendarService"/> instances for one server.</summary>
public sealed class CalDavServiceFactory : ICalendarServiceFactory
{
    private readonly Func<HttpClient> httpClientFactory;

    public CalDavServiceFactory()
        : this(() => new HttpClient())
    {
    }

    /// <summary>Used by the tests to hand in an <see cref="HttpClient"/> with a mock handler.</summary>
    internal CalDavServiceFactory(Func<HttpClient> httpClientFactory)
    {
        this.httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
    }

    public ICalendarService Create(string baseUrl, string user, string password)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("baseUrl 不能为空。", nameof(baseUrl));
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"baseUrl 不是绝对地址: {baseUrl}", nameof(baseUrl));
        }

        return new CalDavCalendarService(uri, user ?? string.Empty, password ?? string.Empty, this.httpClientFactory());
    }
}
