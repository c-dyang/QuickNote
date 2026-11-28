using System;
using System.Collections.Generic;

namespace FileStore.Internal;

/// <summary>
/// 相对根路径的规范化工具。契约：正斜杠、无前导 /、根为空字符串 ""。
/// </summary>
internal static class RelativePath
{
    public static string Normalize(string? path, string paramName = "path")
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var segments = path!.Replace('\\', '/').Split('/');
        var result = new List<string>(segments.Length);

        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                throw new ArgumentException(
                    "路径必须相对于存储根，不允许包含 \"..\" 段。", paramName);
            }

            if (segment.IndexOf(':') >= 0)
            {
                throw new ArgumentException(
                    $"非法的路径段 \"{segment}\"：不允许包含冒号。", paramName);
            }

            result.Add(segment);
        }

        return string.Join("/", result);
    }

    public static string Combine(string left, string right)
    {
        if (left.Length == 0)
        {
            return right;
        }

        if (right.Length == 0)
        {
            return left;
        }

        return left + "/" + right;
    }

    /// <summary>父目录，根（""）的父目录仍是 ""。</summary>
    public static string Parent(string path)
    {
        var index = path.LastIndexOf('/');
        return index < 0 ? string.Empty : path.Substring(0, index);
    }

    /// <summary>最后一段名称，根（""）返回 ""。</summary>
    public static string Name(string path)
    {
        var index = path.LastIndexOf('/');
        return index < 0 ? path : path.Substring(index + 1);
    }
}
