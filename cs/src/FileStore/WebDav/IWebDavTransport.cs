using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FileStore.WebDav;

/// <summary>WebDAV 侧需要的最小动词集。</summary>
public enum WebDavVerb
{
    /// <summary>PROPFIND（Depth: 1）列目录。</summary>
    List,

    /// <summary>GET 读文件。</summary>
    Get,

    /// <summary>PUT 覆盖写文件。</summary>
    Put,

    /// <summary>DELETE 删除资源。</summary>
    Delete,

    /// <summary>MOVE 改名/移动。</summary>
    Move,

    /// <summary>MKCOL 建目录。</summary>
    MkCol,
}

/// <summary>一次 WebDAV 请求。URL 由 <see cref="WebDavUrl"/> 构造（已百分号编码），传输层不得再解码改写。</summary>
public sealed record WebDavRequest(
    WebDavVerb Verb,
    string Url,
    byte[]? Body = null,
    string? DestinationUrl = null);

/// <summary>PROPFIND 里的一个子项。路径由 <see cref="WebDavFileStore"/> 自己拼，避免解析服务器返回的 href。</summary>
public sealed record WebDavChild(
    string Name,
    bool IsDirectory,
    long Size,
    DateTimeOffset Modified);

/// <summary>一次 WebDAV 响应。非 2xx 不抛异常，交给上层按语义映射（404 → false / FileNotFoundException 等）。</summary>
public sealed class WebDavResponse
{
    public WebDavResponse(int statusCode, byte[]? body = null, IReadOnlyList<WebDavChild>? children = null)
    {
        StatusCode = statusCode;
        Body = body;
        Children = children;
    }

    public int StatusCode { get; }

    /// <summary>GET 的响应体（其它动词为 null）。</summary>
    public byte[]? Body { get; }

    /// <summary>PROPFIND 的子项（其它动词为 null）。</summary>
    public IReadOnlyList<WebDavChild>? Children { get; }

    public bool IsSuccess => StatusCode >= 200 && StatusCode < 300;

    public static WebDavResponse Status(int statusCode) => new(statusCode);

    public static WebDavResponse Ok(byte[]? body = null) => new(200, body);
}

/// <summary>
/// 传输层抽象：只负责按动词把请求发到给定 URL，不做路径拼接、不做编码、不做异常语义。
/// 生产实现见 <see cref="WebDavClientTransport"/>；测试用 fake 实现断言 URL 与请求体。
/// </summary>
public interface IWebDavTransport
{
    Task<WebDavResponse> SendAsync(WebDavRequest request, CancellationToken ct = default);
}
