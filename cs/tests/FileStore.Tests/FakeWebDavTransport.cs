using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileStore.WebDav;

namespace FileStore.Tests;

/// <summary>
/// 远端后端的假传输层：记录全部请求，按 (动词, URL) 返回预置响应。
/// 不触网，URL 断言就在这一层做。
/// </summary>
internal sealed class FakeWebDavTransport : IWebDavTransport
{
    private readonly Dictionary<string, WebDavResponse> _responses =
        new Dictionary<string, WebDavResponse>(StringComparer.Ordinal);

    public List<WebDavRequest> Requests { get; } = new List<WebDavRequest>();

    /// <summary>没有预置响应时返回什么，默认 404。</summary>
    public WebDavResponse DefaultResponse { get; set; } = WebDavResponse.Status(404);

    public FakeWebDavTransport Setup(WebDavVerb verb, string url, WebDavResponse response)
    {
        _responses[Key(verb, url)] = response;
        return this;
    }

    public FakeWebDavTransport Setup(WebDavVerb verb, string url, int statusCode)
        => Setup(verb, url, WebDavResponse.Status(statusCode));

    public FakeWebDavTransport SetupText(string url, string content)
        => Setup(WebDavVerb.Get, url, WebDavResponse.Ok(System.Text.Encoding.UTF8.GetBytes(content)));

    public Task<WebDavResponse> SendAsync(WebDavRequest request, CancellationToken ct = default)
    {
        Requests.Add(request);

        if (_responses.TryGetValue(Key(request.Verb, request.Url), out var response))
        {
            return Task.FromResult(response);
        }

        return Task.FromResult(DefaultResponse);
    }

    public IReadOnlyList<WebDavRequest> All(WebDavVerb verb)
        => Requests.Where(r => r.Verb == verb).ToList();

    public WebDavRequest Single(WebDavVerb verb)
    {
        var matching = All(verb);
        if (matching.Count != 1)
        {
            throw new InvalidOperationException(
                $"期望恰好 1 个 {verb} 请求，实际 {matching.Count} 个：" +
                string.Join(", ", Requests.Select(r => r.Verb + " " + r.Url)));
        }

        return matching[0];
    }

    private static string Key(WebDavVerb verb, string url) => verb + " " + url;
}
