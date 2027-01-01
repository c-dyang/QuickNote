using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FileStore.Internal;

namespace FileStore.WebDav;

/// <summary>
/// WebDAV 后端。所有路径参数都是相对根的路径；URL 一律经 <see cref="WebDavUrl"/> 构造。
/// </summary>
public sealed class WebDavFileStore : IFileStore
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IWebDavTransport _transport;
    private readonly string _baseUrl;
    private readonly string _rootPath;

    public WebDavFileStore(IWebDavTransport transport, string baseUrl, string rootPath)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("baseUrl 不能为空。", nameof(baseUrl));
        }

        _baseUrl = baseUrl.TrimEnd('/');
        _rootPath = RelativePath.Normalize(rootPath, nameof(rootPath));
    }

    /// <summary>根对应的绝对 URL（不含尾斜杠）。</summary>
    public string Root => _rootPath.Length == 0 ? _baseUrl : _baseUrl + "/" + _rootPath;

    public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);
        var url = WebDavUrl.Build(_baseUrl, _rootPath, relative, isCollection: true);

        var response = await _transport
            .SendAsync(new WebDavRequest(WebDavVerb.List, url), ct)
            .ConfigureAwait(false);

        if (response.StatusCode == 404)
        {
            throw new DirectoryNotFoundException($"远端目录不存在：\"{relative}\"");
        }

        EnsureSuccess(response, WebDavVerb.List, relative);

        var entries = new List<FileEntry>();

        // Depth: 1 的 PROPFIND 有时会把目录自身也带回来；自身名 = 远端全路径的最后一段。
        var selfName = RelativePath.Name(RelativePath.Combine(_rootPath, relative));

        foreach (var child in response.Children ?? Array.Empty<WebDavChild>())
        {
            if (string.IsNullOrEmpty(child.Name))
            {
                continue;
            }

            if (child.IsDirectory && !string.IsNullOrEmpty(selfName) &&
                string.Equals(child.Name, selfName, StringComparison.Ordinal))
            {
                continue;
            }

            entries.Add(new FileEntry(
                child.Name,
                RelativePath.Combine(relative, child.Name),
                child.IsDirectory,
                child.IsDirectory ? 0 : child.Size,
                child.Modified));
        }

        entries.Sort(CompareEntries);
        return entries;
    }

    public async Task<string> ReadTextAsync(string path, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);
        var url = WebDavUrl.Build(_baseUrl, _rootPath, relative);

        var response = await _transport
            .SendAsync(new WebDavRequest(WebDavVerb.Get, url), ct)
            .ConfigureAwait(false);

        // 远端 404 映射成本地契约里的 FileNotFoundException。
        if (response.StatusCode == 404)
        {
            throw new FileNotFoundException($"远端文件不存在：\"{relative}\"", relative);
        }

        EnsureSuccess(response, WebDavVerb.Get, relative);
        return Utf8NoBom.GetString(response.Body ?? Array.Empty<byte>());
    }

    public async Task WriteTextAsync(string path, string content, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);
        var url = WebDavUrl.Build(_baseUrl, _rootPath, relative);
        var body = Utf8NoBom.GetBytes(content ?? string.Empty);

        var response = await _transport
            .SendAsync(new WebDavRequest(WebDavVerb.Put, url, body), ct)
            .ConfigureAwait(false);

        EnsureSuccess(response, WebDavVerb.Put, relative);
    }

    public async Task AppendTextAsync(string path, string content, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);

        // 取舍说明：WebDAV 没有 POSIX 那样的 O_APPEND，也没有原生的 "追加" 方法，
        // 所以这里实现为「读 → 拼 → 覆盖写」。它不是原子的：两个客户端并发追加时，
        // 后写的一方会把先写的内容整体覆盖。QuickNote 是单用户单客户端场景，接受这个取舍；
        // 若将来需要并发安全，应改用 WebDAV LOCK + If 条件写。
        var existing = string.Empty;
        try
        {
            existing = await ReadTextAsync(relative, ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            // 文件还不存在：追加等于新建。
        }

        await WriteTextAsync(relative, existing + (content ?? string.Empty), ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(string path, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);

        if (relative.Length == 0)
        {
            // 根不允许删；与本地后端一致返回 false 而不是抛异常。
            return false;
        }

        var url = WebDavUrl.Build(_baseUrl, _rootPath, relative);

        var response = await _transport
            .SendAsync(new WebDavRequest(WebDavVerb.Delete, url), ct)
            .ConfigureAwait(false);

        if (response.StatusCode == 404)
        {
            return false;
        }

        EnsureSuccess(response, WebDavVerb.Delete, relative);
        return true;
    }

    public async Task<bool> RenameAsync(string from, string to, CancellationToken ct = default)
    {
        var sourceRelative = RelativePath.Normalize(from, nameof(from));
        var targetRelative = RelativePath.Normalize(to, nameof(to));

        if (sourceRelative.Length == 0 || targetRelative.Length == 0)
        {
            throw new ArgumentException("不能对根执行改名。");
        }

        var sourceUrl = WebDavUrl.Build(_baseUrl, _rootPath, sourceRelative);
        var targetUrl = WebDavUrl.Build(_baseUrl, _rootPath, targetRelative);

        var response = await _transport
            .SendAsync(new WebDavRequest(WebDavVerb.Move, sourceUrl, DestinationUrl: targetUrl), ct)
            .ConfigureAwait(false);

        if (response.StatusCode == 404)
        {
            return false;
        }

        EnsureSuccess(response, WebDavVerb.Move, sourceRelative);
        return true;
    }

    public async Task<bool> MkDirAsync(string path, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);
        var url = WebDavUrl.Build(_baseUrl, _rootPath, relative, isCollection: true);

        var response = await _transport
            .SendAsync(new WebDavRequest(WebDavVerb.MkCol, url), ct)
            .ConfigureAwait(false);

        if (response.IsSuccess)
        {
            return true;
        }

        // 405 Method Not Allowed：目录已经存在 —— 幂等地视为成功。
        if (response.StatusCode == 405)
        {
            return true;
        }

        // 404/409：父目录不存在，MKCOL 不会替你建中间层（本地后端会，这里明确返回 false）。
        if (response.StatusCode == 404 || response.StatusCode == 409)
        {
            return false;
        }

        throw new WebDavStoreException(response.StatusCode, WebDavVerb.MkCol, relative);
    }

    private static void EnsureSuccess(WebDavResponse response, WebDavVerb verb, string path)
    {
        if (!response.IsSuccess)
        {
            throw new WebDavStoreException(response.StatusCode, verb, path);
        }
    }

    private static int CompareEntries(FileEntry a, FileEntry b)
    {
        if (a.IsDirectory != b.IsDirectory)
        {
            return a.IsDirectory ? -1 : 1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }
}

/// <summary>远端返回了契约未定义的状态码时抛出（404 等已在上层映射为返回值/FileNotFoundException）。</summary>
public sealed class WebDavStoreException : IOException
{
    public WebDavStoreException(int statusCode, WebDavVerb verb, string path)
        : base($"WebDAV {verb} 失败：HTTP {statusCode}（路径 \"{path}\"）")
    {
        StatusCode = statusCode;
        Verb = verb;
        Path = path;
    }

    public int StatusCode { get; }

    public WebDavVerb Verb { get; }

    public string Path { get; }
}
