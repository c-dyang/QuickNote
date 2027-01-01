using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CalDavService.Tests;

/// <summary>A request as it was seen by the mock, captured before the message is disposed.</summary>
internal sealed class CapturedRequest
{
    public CapturedRequest(HttpMethod method, Uri uri, string? body, IDictionary<string, string[]> headers, IDictionary<string, string[]> contentHeaders)
    {
        Method = method;
        Uri = uri;
        Body = body;
        Headers = headers;
        ContentHeaders = contentHeaders;
    }

    public HttpMethod Method { get; }

    public Uri Uri { get; }

    public string? Body { get; }

    public IDictionary<string, string[]> Headers { get; }

    public IDictionary<string, string[]> ContentHeaders { get; }

    public string? GetHeader(string name)
    {
        return Headers.TryGetValue(name, out var values) ? string.Join(", ", values) : null;
    }

    public override string ToString()
    {
        return Method + " " + Uri;
    }
}

/// <summary>
/// Answers every request itself and records it. No socket is ever opened.
/// </summary>
internal sealed class MockHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<CapturedRequest, HttpResponseMessage> responder;

    public MockHttpMessageHandler(Func<CapturedRequest, HttpResponseMessage> responder)
    {
        this.responder = responder;
    }

    public List<CapturedRequest> Requests { get; } = new List<CapturedRequest>();

    public IEnumerable<CapturedRequest> RequestsOf(string method)
    {
        return Requests.Where(x => string.Equals(x.Method.Method, method, StringComparison.OrdinalIgnoreCase));
    }

    public CapturedRequest Single(string method)
    {
        return RequestsOf(method).Single();
    }

    public CapturedRequest Last(string method)
    {
        return RequestsOf(method).Last();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync().ConfigureAwait(false);

        var headers = request.Headers.ToDictionary(x => x.Key, x => x.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
        var contentHeaders = request.Content is null
            ? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            : request.Content.Headers.ToDictionary(x => x.Key, x => x.Value.ToArray(), StringComparer.OrdinalIgnoreCase);

        var captured = new CapturedRequest(request.Method, request.RequestUri!, body, headers, contentHeaders);
        Requests.Add(captured);

        return responder(captured);
    }
}
