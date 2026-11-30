using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using WebDAVClient;
using WebDAVClient.Helpers;
using WebDAVClient.Model;

namespace FileStore.WebDav;

/// <summary>
/// 生产用传输层：把 <see cref="WebDavRequest"/> 翻译成 WebDAVClient 调用。
/// <para>
/// 职责划分：URL 由 <see cref="WebDavUrl"/> 构造（编码在这里定死、可单测），
/// 本类只把 URL 反解成 WebDAVClient 需要的「相对路径」，实际的 HTTP/XML 全部交给 WebDAVClient。
/// 这样做的好处是编码逻辑只有一处且能被假传输层断言；代价是 URL 要往返一次编解码。
/// </para>
/// WebDAVClient 2.2.1 是最后一个带 netstandard2.0 产物的版本（net48 只能吃 netstandard2.0）。
/// </summary>
public sealed class WebDavClientTransport : IWebDavTransport, IDisposable
{
    /// <summary>
    /// 2026-11-30（卡 20261130-fix-qn mid1）：单次 LIST 的默认上限。
    /// WebDAVClient 自带 HttpClient 的 Timeout 是 100 s，且它在 2.2.1 上没有把 Timeout 暴露到
    /// <c>Client</c> 上（只有上传请求有 set_Timeout）⇒ 公网目录一旦不回话，宿主会被占满 100 s，
    /// 面板就"锁死"。取 12 s：内网实测单次 4.8 s 上下，留 2 倍余量，又远小于 100 s。
    /// </summary>
    internal static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(12);

    private readonly IClient _client;
    private readonly string _basePath;
    private readonly bool _ownsClient;
    private readonly TimeSpan _requestTimeout;

    public WebDavClientTransport(string baseUrl, string user, string password)
        : this(baseUrl, user, password, null)
    {
    }

    /// <param name="requestTimeout">
    /// 单次请求上限；<c>null</c> 用 <see cref="DefaultRequestTimeout"/>（测试会传更短的值）。
    /// </param>
    public WebDavClientTransport(string baseUrl, string user, string password, TimeSpan? requestTimeout)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("baseUrl 不能为空。", nameof(baseUrl));
        }

        var uri = new Uri(baseUrl, UriKind.Absolute);
        var origin = uri.GetLeftPart(UriPartial.Authority);
        var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/');

        var client = new Client(new NetworkCredential(user ?? string.Empty, password ?? string.Empty));
        client.Server = origin;
        client.BasePath = path;

        _client = client;
        _basePath = path;
        _ownsClient = true;
        _requestTimeout = requestTimeout.GetValueOrDefault(DefaultRequestTimeout);
        if (_requestTimeout <= TimeSpan.Zero)
        {
            _requestTimeout = DefaultRequestTimeout;
        }
    }

    public async Task<WebDavResponse> SendAsync(WebDavRequest request, CancellationToken ct = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        try
        {
            switch (request.Verb)
            {
                case WebDavVerb.List:
                    return await ListAsync(request.Url, ct).ConfigureAwait(false);
                case WebDavVerb.Get:
                    return await GetAsync(request.Url, ct).ConfigureAwait(false);
                case WebDavVerb.Put:
                    return await PutAsync(request.Url, request.Body ?? Array.Empty<byte>(), ct).ConfigureAwait(false);
                case WebDavVerb.Delete:
                    return await DeleteAsync(request.Url, ct).ConfigureAwait(false);
                case WebDavVerb.Move:
                    return await MoveAsync(request.Url, request.DestinationUrl, ct).ConfigureAwait(false);
                case WebDavVerb.MkCol:
                    return await MkColAsync(request.Url, ct).ConfigureAwait(false);
                default:
                    throw new ArgumentOutOfRangeException(nameof(request), request.Verb, "未知的 WebDAV 动词。");
            }
        }
        catch (WebDAVException ex)
        {
            // WebDAVClient 用异常表达非 2xx；契约要求把状态码交回上层做语义映射（404 → false 等）。
            return WebDavResponse.Status(ex.ErrorCode > 0 ? ex.ErrorCode : ex.GetHttpCode());
        }
    }

    public void Dispose()
    {
        if (_ownsClient && _client is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private async Task<WebDavResponse> ListAsync(string url, CancellationToken ct)
    {
        var path = ToPath(url);

        // 2026-11-30（卡 20261130-fix-qn mid1）：把「等 WebDAVClient」这件事本身也设上限。
        // 只靠传 ct 不成立 —— 协议层收到 ct 后什么时候真的断开由它自己决定，实测仍会等满 100 s；
        // 这里用 WhenAny 抢跑，到点作废这一轮并返回可识别的 504（上层 EnsureSuccess 会抛
        // WebDavStoreException(504, List, path)，宿主能立刻报错而不是被占住）。
        using (var timeoutCancel = CancellationTokenSource.CreateLinkedTokenSource(ct))
        using (var stopTimer = new CancellationTokenSource())
        {
            var listTask = _client.List(path, 1, timeoutCancel.Token);
            Task timer = Task.Delay(_requestTimeout, stopTimer.Token);
            Task finished = await Task.WhenAny(listTask, timer).ConfigureAwait(false);

            if (!ReferenceEquals(finished, listTask))
            {
                timeoutCancel.Cancel();             // 通知协议层尽量断开（它不守也不影响本层的返回时刻）
                ObserveFault(listTask);             // 迟到的异常不能变成未观察异常
                ct.ThrowIfCancellationRequested();  // 调用方自己取消 ⇒ 保持 OperationCanceledException 语义
                return WebDavResponse.Status(504);
            }

            stopTimer.Cancel();   // 请求已回来：把计时器停掉，别让它在后台白等
            var items = await listTask.ConfigureAwait(false);

            var children = new List<WebDavChild>();
            foreach (var item in items)
            {
                var name = item.DisplayName;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                children.Add(new WebDavChild(
                    name,
                    item.IsCollection,
                    item.ContentLength ?? 0,
                    ToOffset(item.LastModified)));
            }

            return new WebDavResponse(207, children: children);
        }
    }

    /// <summary>迟到的 Task：只把异常标记为已观察，不参与本层返回值。</summary>
    private static void ObserveFault(Task task)
    {
        task.ContinueWith(
            t => { var ignored = t.Exception; },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task<WebDavResponse> GetAsync(string url, CancellationToken ct)
    {
        var path = ToPath(url);

        using (var stream = await _client.Download(path, ct).ConfigureAwait(false))
        using (var buffer = new MemoryStream())
        {
            await stream.CopyToAsync(buffer, 81920, ct).ConfigureAwait(false);
            return WebDavResponse.Ok(buffer.ToArray());
        }
    }

    private async Task<WebDavResponse> PutAsync(string url, byte[] body, CancellationToken ct)
    {
        var path = ToPath(url);
        var name = LastSegment(path);
        var parent = ParentPath(path);

        using (var stream = new MemoryStream(body, writable: false))
        {
            var ok = await _client.Upload(parent, stream, name, ct).ConfigureAwait(false);
            return WebDavResponse.Status(ok ? 201 : 500);
        }
    }

    private async Task<WebDavResponse> DeleteAsync(string url, CancellationToken ct)
    {
        var path = ToPath(url);
        var item = await _client.GetFile(path, ct).ConfigureAwait(false);

        if (item == null)
        {
            return WebDavResponse.Status(404);
        }

        if (item.IsCollection)
        {
            await _client.DeleteFolder(path, ct).ConfigureAwait(false);
        }
        else
        {
            await _client.DeleteFile(path, ct).ConfigureAwait(false);
        }

        return WebDavResponse.Status(204);
    }

    private async Task<WebDavResponse> MoveAsync(string url, string? destinationUrl, CancellationToken ct)
    {
        if (destinationUrl is null || destinationUrl.Length == 0)
        {
            throw new ArgumentException("MOVE 缺少目标地址。", nameof(destinationUrl));
        }

        var source = ToPath(url);
        var destination = ToPath(destinationUrl);
        var item = await _client.GetFile(source, ct).ConfigureAwait(false);

        if (item == null)
        {
            return WebDavResponse.Status(404);
        }

        var ok = item.IsCollection
            ? await _client.MoveFolder(source, destination, ct).ConfigureAwait(false)
            : await _client.MoveFile(source, destination, ct).ConfigureAwait(false);

        return WebDavResponse.Status(ok ? 201 : 409);
    }

    private async Task<WebDavResponse> MkColAsync(string url, CancellationToken ct)
    {
        var path = ToPath(url);
        var ok = await _client.CreateDir(ParentPath(path), LastSegment(path), ct).ConfigureAwait(false);
        return WebDavResponse.Status(ok ? 201 : 405);
    }

    /// <summary>绝对 URL → 相对 BasePath 的解码路径（WebDAVClient 自己负责再编码）。</summary>
    private string ToPath(string url)
    {
        var absolutePath = Uri.UnescapeDataString(new Uri(url, UriKind.Absolute).AbsolutePath);

        if (_basePath.Length > 0 &&
            absolutePath.StartsWith(_basePath, StringComparison.OrdinalIgnoreCase))
        {
            absolutePath = absolutePath.Substring(_basePath.Length);
        }

        return absolutePath.Trim('/');
    }

    private static string ParentPath(string path)
    {
        var index = path.LastIndexOf('/');
        return index < 0 ? string.Empty : path.Substring(0, index);
    }

    private static string LastSegment(string path)
    {
        var index = path.LastIndexOf('/');
        return index < 0 ? path : path.Substring(index + 1);
    }

    private static DateTimeOffset ToOffset(DateTime? value)
    {
        if (!value.HasValue)
        {
            return DateTimeOffset.MinValue;
        }

        return new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc));
    }
}
