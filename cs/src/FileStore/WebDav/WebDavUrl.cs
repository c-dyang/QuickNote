using System;
using System.Collections.Generic;
using System.Text;
using FileStore.Internal;

namespace FileStore.WebDav;

/// <summary>
/// 相对路径 → 绝对 URL 的唯一入口。
/// Python 版用 <c>quote(path, safe='/')</c>；这里等价地按路径段 <see cref="Uri.EscapeDataString"/>，
/// 段与段之间的 "/" 由代码补回，因此中文/空格会被编码而分隔符绝不会变成 %2F。
/// </summary>
public static class WebDavUrl
{
    public static string Build(string baseUrl, string rootPath, string relativePath, bool isCollection = false)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("baseUrl 不能为空。", nameof(baseUrl));
        }

        var normalizedBase = baseUrl.TrimEnd('/');
        var root = RelativePath.Normalize(rootPath, nameof(rootPath));
        var relative = RelativePath.Normalize(relativePath);

        var segments = new List<string>();
        if (root.Length > 0)
        {
            segments.AddRange(root.Split('/'));
        }

        if (relative.Length > 0)
        {
            segments.AddRange(relative.Split('/'));
        }

        var builder = new StringBuilder(normalizedBase);
        builder.Append('/');

        for (var i = 0; i < segments.Count; i++)
        {
            if (i > 0)
            {
                builder.Append('/');
            }

            builder.Append(Uri.EscapeDataString(segments[i]));
        }

        var url = builder.ToString();

        // 目录类资源补尾斜杠：部分服务器对不带尾斜杠的 PROPFIND 回 301，
        // 而 HttpClient 跟随 301 时会把请求方法改掉。
        if (isCollection && !url.EndsWith("/", StringComparison.Ordinal))
        {
            url += "/";
        }

        return url;
    }
}
