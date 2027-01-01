using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CalDavService;

/// <summary>
/// The only place that talks to the server without CalDAVNet.
///
/// Reason: CalDAVNet 1.x sends its PUT without <c>If-Match</c>, i.e. it cannot do an optimistic
/// update. Everything else (discovery, PROPFIND, REPORT, create, delete) goes through the library.
/// The two requests needed to close that gap are isolated here on purpose.
/// </summary>
internal static class ManualRequests
{
    private const string CalendarContentType = "text/calendar";

    /// <summary>
    /// Reads the current ETag of an event resource. Used when the caller has no ETag, so that the
    /// following PUT can still be conditional.
    /// </summary>
    public static async Task<string> GetETagAsync(
        HttpClient httpClient,
        Uri eventUri,
        string userName,
        string password,
        CancellationToken ct)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Get, eventUri))
        {
            request.Headers.Authorization = CreateAuthorization(userName, password);

            using (var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new CalDavServiceException(
                        $"读取事件 ETag 失败: GET {eventUri} 返回 {(int)response.StatusCode}。",
                        (int)response.StatusCode);
                }

                var etag = response.Headers.ETag?.ToString();
                if (string.IsNullOrWhiteSpace(etag))
                {
                    throw new CalDavServiceException($"服务器未返回 ETag，无法执行 If-Match 更新: {eventUri}");
                }

                return etag!;
            }
        }
    }

    /// <summary>
    /// PUTs an event with <c>If-Match</c>. A 412 means someone else changed the event in between.
    /// </summary>
    public static async Task PutEventAsync(
        HttpClient httpClient,
        Uri eventUri,
        string userName,
        string password,
        string iCalendar,
        string eTag,
        CancellationToken ct)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Put, eventUri))
        {
            request.Headers.Authorization = CreateAuthorization(userName, password);
            request.Headers.TryAddWithoutValidation("If-Match", NormalizeETag(eTag));
            request.Content = new StringContent(iCalendar, Encoding.UTF8, CalendarContentType);

            using (var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false))
            {
                if (response.StatusCode == System.Net.HttpStatusCode.PreconditionFailed)
                {
                    throw new CalDavPreconditionFailedException(
                        $"事件已在服务器上被修改，更新被拒绝 (412 Precondition Failed): {eventUri}");
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new CalDavServiceException(
                        $"更新事件失败: PUT {eventUri} 返回 {(int)response.StatusCode}。",
                        (int)response.StatusCode);
                }
            }
        }
    }

    /// <summary>An ETag must be quoted, some servers hand it out without the quotes.</summary>
    internal static string NormalizeETag(string eTag)
    {
        var value = (eTag ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            throw new ArgumentException("ETag 不能为空。", nameof(eTag));
        }

        if (value == "*" || value.StartsWith("\"", StringComparison.Ordinal) || value.StartsWith("W/\"", StringComparison.Ordinal))
        {
            return value;
        }

        return "\"" + value.Trim('"') + "\"";
    }

    private static AuthenticationHeaderValue CreateAuthorization(string userName, string password)
    {
        // UTF-8, because user names and passwords may contain non-ASCII characters.
        var raw = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{password}"));
        return new AuthenticationHeaderValue("Basic", raw);
    }
}
