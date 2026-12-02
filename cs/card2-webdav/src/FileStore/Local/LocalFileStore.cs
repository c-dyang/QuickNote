using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FileStore.Internal;

namespace FileStore.Local;

/// <summary>
/// 基于 <see cref="System.IO"/> 的本地后端。所有路径参数都是相对根的路径。
/// </summary>
public sealed class LocalFileStore : IFileStore
{
    // 统一 UTF-8 无 BOM：Windows 记事本/Python 版都能直接读，且不会给纯文本塞 BOM。
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public LocalFileStore(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("根目录不能为空。", nameof(rootPath));
        }

        Root = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);
        var full = FullPath(relative);

        ct.ThrowIfCancellationRequested();

        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"目录不存在：\"{relative}\"");
        }

        var entries = new List<FileEntry>();
        foreach (var info in new DirectoryInfo(full).EnumerateFileSystemInfos())
        {
            var isDirectory = info is DirectoryInfo;
            entries.Add(new FileEntry(
                info.Name,
                RelativePath.Combine(relative, info.Name),
                isDirectory,
                isDirectory ? 0 : ((FileInfo)info).Length,
                ToOffset(info.LastWriteTimeUtc)));
        }

        entries.Sort(CompareEntries);
        return Task.FromResult<IReadOnlyList<FileEntry>>(entries);
    }

    public async Task<string> ReadTextAsync(string path, CancellationToken ct = default)
    {
        var full = FullPath(RelativePath.Normalize(path));
        ct.ThrowIfCancellationRequested();

        // FileStream 找不到文件时抛 FileNotFoundException，正是契约要求的行为。
        using (var stream = new FileStream(
                   full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                   bufferSize: 4096, options: FileOptions.Asynchronous | FileOptions.SequentialScan))
        using (var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true))
        {
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }
    }

    public async Task WriteTextAsync(string path, string content, CancellationToken ct = default)
    {
        var full = FullPath(RelativePath.Normalize(path));
        ct.ThrowIfCancellationRequested();

        using (var stream = new FileStream(
                   full, FileMode.Create, FileAccess.Write, FileShare.None,
                   bufferSize: 4096, options: FileOptions.Asynchronous))
        using (var writer = new StreamWriter(stream, Utf8NoBom))
        {
            await writer.WriteAsync(content ?? string.Empty).ConfigureAwait(false);
        }
    }

    public async Task AppendTextAsync(string path, string content, CancellationToken ct = default)
    {
        var full = FullPath(RelativePath.Normalize(path));
        ct.ThrowIfCancellationRequested();

        using (var stream = new FileStream(
                   full, FileMode.Append, FileAccess.Write, FileShare.None,
                   bufferSize: 4096, options: FileOptions.Asynchronous))
        using (var writer = new StreamWriter(stream, Utf8NoBom))
        {
            await writer.WriteAsync(content ?? string.Empty).ConfigureAwait(false);
        }
    }

    public Task<bool> DeleteAsync(string path, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);

        // 根不能被删：返回 false 而不是抛异常（契约要求 Delete 不抛）。
        if (relative.Length == 0)
        {
            return Task.FromResult(false);
        }

        var full = FullPath(relative);
        ct.ThrowIfCancellationRequested();

        if (File.Exists(full))
        {
            File.Delete(full);
            return Task.FromResult(true);
        }

        if (Directory.Exists(full))
        {
            Directory.Delete(full, recursive: true);
            return Task.FromResult(true);
        }

        return Task.FromResult(false);
    }

    public Task<bool> RenameAsync(string from, string to, CancellationToken ct = default)
    {
        var fromRelative = RelativePath.Normalize(from, nameof(from));
        var toRelative = RelativePath.Normalize(to, nameof(to));

        if (fromRelative.Length == 0 || toRelative.Length == 0)
        {
            throw new ArgumentException("不能对根执行改名。");
        }

        ct.ThrowIfCancellationRequested();

        var source = FullPath(fromRelative);
        var target = FullPath(toRelative);

        if (fromRelative == toRelative)
        {
            var selfExists = File.Exists(source) || Directory.Exists(source);
            return Task.FromResult(selfExists);
        }

        var sourceIsDirectory = Directory.Exists(source);
        if (!sourceIsDirectory && !File.Exists(source))
        {
            return Task.FromResult(false);
        }

        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            // 只差大小写：Windows 上需要中转一步。
            var temp = target + ".rename-" + Guid.NewGuid().ToString("N");
            Move(source, temp, sourceIsDirectory);
            Move(temp, target, sourceIsDirectory);
            return Task.FromResult(true);
        }

        // 目标已存在时覆盖，与 WebDAV MOVE 默认的 Overwrite: T 语义保持一致。
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
        else if (File.Exists(target))
        {
            File.Delete(target);
        }

        Move(source, target, sourceIsDirectory);
        return Task.FromResult(true);
    }

    public Task<bool> MkDirAsync(string path, CancellationToken ct = default)
    {
        var relative = RelativePath.Normalize(path);
        ct.ThrowIfCancellationRequested();

        var full = FullPath(relative);

        if (Directory.Exists(full))
        {
            return Task.FromResult(true);
        }

        if (File.Exists(full))
        {
            return Task.FromResult(false);
        }

        Directory.CreateDirectory(full);
        return Task.FromResult(true);
    }

    private string FullPath(string relativePath)
    {
        if (relativePath.Length == 0)
        {
            return Root;
        }

        return Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static void Move(string source, string target, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.Move(source, target);
        }
        else
        {
            File.Move(source, target);
        }
    }

    private static DateTimeOffset ToOffset(DateTime utc)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }

    private static int CompareEntries(FileEntry a, FileEntry b)
    {
        // 目录在前，其次按名称（忽略大小写的序数比较，中英文都稳定）。
        if (a.IsDirectory != b.IsDirectory)
        {
            return a.IsDirectory ? -1 : 1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }
}
