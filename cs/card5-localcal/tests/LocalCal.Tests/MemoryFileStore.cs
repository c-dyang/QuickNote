using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileStore;

namespace LocalCal.Tests
{
    /// <summary>
    /// 内存版 <see cref="IFileStore"/>：单测不碰真实 WebDAV，用它验证「同一份代码换存储也能跑」。
    ///
    /// 故意按 <c>LocalFileStore</c> 的严格语义实现（缺目录就抛），这样如果实现忘了 MkDir，
    /// 两种后端会一起失败，而不是被 fake 悄悄兜住。
    /// </summary>
    internal sealed class MemoryFileStore : IFileStore
    {
        private static readonly DateTimeOffset Stamp = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);

        private readonly Dictionary<string, string> files = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> directories = new HashSet<string>(StringComparer.Ordinal) { string.Empty };

        public string Root
        {
            get { return "memory://localcal"; }
        }

        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var dir = Clean(path);
            if (!this.directories.Contains(dir))
            {
                throw new DirectoryNotFoundException("目录不存在：" + dir);
            }

            var prefix = dir.Length == 0 ? string.Empty : dir + "/";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<FileEntry>();

            foreach (var pair in this.files)
            {
                if (!pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var rest = pair.Key.Substring(prefix.Length);
                var slash = rest.IndexOf('/');
                var name = slash < 0 ? rest : rest.Substring(0, slash);
                if (name.Length == 0 || !seen.Add(name))
                {
                    continue;
                }

                var isDirectory = slash >= 0;
                result.Add(new FileEntry(
                    name, prefix + name, isDirectory, isDirectory ? 0 : pair.Value.Length, Stamp));
            }

            foreach (var existing in this.directories)
            {
                if (existing.Length == 0 || !existing.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var rest = existing.Substring(prefix.Length);
                var slash = rest.IndexOf('/');
                var name = slash < 0 ? rest : rest.Substring(0, slash);
                if (name.Length == 0 || !seen.Add(name))
                {
                    continue;
                }

                result.Add(new FileEntry(name, prefix + name, true, 0, Stamp));
            }

            result.Sort(Compare);
            return Task.FromResult<IReadOnlyList<FileEntry>>(result);
        }

        public Task<string> ReadTextAsync(string path, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var file = Clean(path);
            string content;
            if (!this.files.TryGetValue(file, out content))
            {
                throw new FileNotFoundException("文件不存在：" + file, file);
            }

            return Task.FromResult(content);
        }

        public Task WriteTextAsync(string path, string content, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var file = Clean(path);
            EnsureParent(file);
            this.files[file] = content ?? string.Empty;
            return Task.CompletedTask;
        }

        public Task AppendTextAsync(string path, string content, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var file = Clean(path);
            EnsureParent(file);
            string existing;
            this.files.TryGetValue(file, out existing);
            this.files[file] = (existing ?? string.Empty) + (content ?? string.Empty);
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string path, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var target = Clean(path);
            if (target.Length == 0)
            {
                return Task.FromResult(false);
            }

            if (this.files.Remove(target))
            {
                return Task.FromResult(true);
            }

            if (!this.directories.Contains(target))
            {
                return Task.FromResult(false);
            }

            var prefix = target + "/";
            var orphans = new List<string>();
            foreach (var file in this.files.Keys)
            {
                if (file.StartsWith(prefix, StringComparison.Ordinal))
                {
                    orphans.Add(file);
                }
            }

            foreach (var orphan in orphans)
            {
                this.files.Remove(orphan);
            }

            var emptyDirs = new List<string>();
            foreach (var dir in this.directories)
            {
                if (dir == target || dir.StartsWith(prefix, StringComparison.Ordinal))
                {
                    emptyDirs.Add(dir);
                }
            }

            foreach (var dir in emptyDirs)
            {
                this.directories.Remove(dir);
            }

            return Task.FromResult(true);
        }

        public Task<bool> RenameAsync(string from, string to, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var source = Clean(from);
            var target = Clean(to);
            if (source.Length == 0 || target.Length == 0)
            {
                return Task.FromResult(false);
            }

            string content;
            if (this.files.TryGetValue(source, out content))
            {
                EnsureParent(target);
                this.files.Remove(source);
                this.files[target] = content;
                return Task.FromResult(true);
            }

            // 目录改名本卡的用例用不到，明确返回 false 而不是半吊子实现。
            return Task.FromResult(false);
        }

        public Task<bool> MkDirAsync(string path, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var dir = Clean(path);
            if (this.files.ContainsKey(dir))
            {
                return Task.FromResult(false);
            }

            EnsureDirectory(dir);
            return Task.FromResult(true);
        }

        private static int Compare(FileEntry a, FileEntry b)
        {
            if (a.IsDirectory != b.IsDirectory)
            {
                return a.IsDirectory ? -1 : 1;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        }

        private static string Clean(string path)
        {
            var text = (path ?? string.Empty).Replace('\\', '/').Trim('/');
            while (text.StartsWith("./", StringComparison.Ordinal))
            {
                text = text.Substring(2);
            }

            return text;
        }

        private static string Parent(string path)
        {
            var slash = path.LastIndexOf('/');
            return slash < 0 ? string.Empty : path.Substring(0, slash);
        }

        private void EnsureParent(string file)
        {
            var parent = Parent(file);
            if (!this.directories.Contains(parent))
            {
                throw new DirectoryNotFoundException("目录不存在：" + parent);
            }
        }

        private void EnsureDirectory(string dir)
        {
            if (dir.Length == 0)
            {
                return;
            }

            var segments = dir.Split('/');
            var current = string.Empty;
            for (var i = 0; i < segments.Length; i++)
            {
                current = current.Length == 0 ? segments[i] : current + "/" + segments[i];
                this.directories.Add(current);
            }
        }
    }
}
