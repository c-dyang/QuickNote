// ============================================================
// QuickNote.Cs · 本地文件名检索（卡VW）
//
// 一个抽象、两个后端，**只在「笔记根之内」按文件名找，绝不碰全盘**：
//
//   EverythingNameSearch  —— EverythingSdk.Probe().Available == true 时用。
//                           复用 EverythingSdk.SearchAsync（毫秒级、走它自己的索引），
//                           结果再按当前本地根过滤一遍 —— 索引里可能有别的盘的副本。
//   EnumerationNameSearch —— 没装 Everything / 服务没起的用户。
//                           Directory 枚举一次全根（笔记根通常 <2 万文件，冷搜百毫秒级），
//                           结果缓存 5 分钟，FileSystemWatcher 变化即失效。
//
// 为什么要这层：树内过滤（FileTreePane）与日历回查兜底（EditorWindow.OpenByFileName）
// 是同一件事（「给我根下名字含 X 的文件」），各写一套必然一个能用一个瞎。
//
// 为什么不用递归 ListAsync：本地根就是文件系统，枚举比 IFileStore 一层层问便宜得多；
// 远端根没有本地路径，那条路走 IFileStore 递归（见 FileTreePane），不在这里。
// ============================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>cardF3：搜索范围种类。范围只影响这一次检索，不持久化。</summary>
    public enum SearchScopeKind
    {
        /// <summary>默认：当前动态根（当前文档所在文件夹）。</summary>
        CurrentRoot,
        /// <summary>全部：Everything 全盘（本地），不做根过滤。</summary>
        All,
        /// <summary>手选目录：一次性 scope，保留后端身份（本地 / WebDAV）。</summary>
        Directory
    }

    /// <summary>
    /// cardF3：一次搜索的范围。后端身份靠 <see cref="Store"/> / <see cref="Context"/> 区分：
    /// 本地目录走本地路径（Everything 限定或枚举回退），WebDAV 路径只走 IFileStore 递归，绝不送进 Everything。
    /// </summary>
    public sealed class SearchScope
    {
        public SearchScopeKind Kind { get; private set; }

        /// <summary>手选目录时的后端（本地 / WebDAV）；动态根模式为 null（用 Context.Store）。</summary>
        public IFileStore Store { get; private set; }

        /// <summary>本地绝对目录，或 WebDAV 相对后端根的目录（正斜杠、无首尾斜杠）。</summary>
        public string Directory { get; private set; }

        /// <summary>当前动态根上下文（仅 Kind=CurrentRoot）。</summary>
        public DynamicRootContext Context { get; private set; }

        public bool IsRemote
        {
            get
            {
                if (Kind == SearchScopeKind.All) return false;
                if (Kind == SearchScopeKind.CurrentRoot) return Context != null && Context.IsRemote;
                if (Store != null && !string.IsNullOrEmpty(Store.Root ?? string.Empty)
                    && !Path.IsPathRooted(Store.Root))
                {
                    return true;
                }
                return false;
            }
        }

        /// <summary>动态根 → 默认 scope；无根返回 null（调用方必须提示「请选择范围」，不得静默全盘）。</summary>
        public static SearchScope FromDynamicRoot(DynamicRootContext ctx)
        {
            if (ctx == null || !ctx.HasRoot) return null;
            return new SearchScope { Kind = SearchScopeKind.CurrentRoot, Context = ctx };
        }

        /// <summary>显式「全部」= Everything 全盘。</summary>
        public static SearchScope All()
        {
            return new SearchScope { Kind = SearchScopeKind.All };
        }

        /// <summary>手选本地绝对目录。</summary>
        public static SearchScope ForLocalDirectory(string absoluteDirectory)
        {
            string dir = (absoluteDirectory ?? string.Empty).Trim();
            if (dir.Length == 0 || !Path.IsPathRooted(dir)) return null;
            return new SearchScope
            {
                Kind = SearchScopeKind.Directory,
                Directory = LocalNameSearch.NormalizeRoot(dir)
            };
        }

        /// <summary>手选某个后端的目录（本地 store / WebDAV store；folder 相对后端根）。</summary>
        public static SearchScope ForStore(IFileStore store, string folderPath)
        {
            if (store == null) return null;
            string folder = (folderPath ?? string.Empty).Replace('\\', '/').Trim('/');
            return new SearchScope
            {
                Kind = SearchScopeKind.Directory,
                Store = store,
                Directory = folder
            };
        }
    }

    /// <summary>cardF3：一条搜索命中（带完整路径与后端身份）。</summary>
    public sealed class SearchHit
    {
        /// <summary>本地=绝对路径；WebDAV=store.Root + "/" + 相对路径。</summary>
        public string FullPath { get; set; }
        public string RelativePath { get; set; }
        public string Name { get; set; }
        public IFileStore Store { get; set; }
        public bool IsRemote { get; set; }
    }

    /// <summary>
    /// cardF3：后端感知的范围搜索。
    ///   · 本地目录：Everything 限定路径（不可用则枚举回退，封在 <see cref="LocalNameSearch"/> 里）；
    ///   · WebDAV：IFileStore 递归（无本地路径，不进 Everything）；
    ///   · 全部：Everything 全盘，不做根过滤；
    ///   · 无根：scope 为 null → 显式报「请选择搜索范围」，绝不静默全盘。
    /// </summary>
    public static class FileSearchService
    {
        public const string ScopeRequiredMessage = "请选择搜索范围（无当前根）";

        /// <summary>selftest：替换「全部」后端（null = 真 Everything 全盘）。</summary>
        internal static Func<ILocalNameSearch> AllFactory { get; set; }

        public static async Task<IReadOnlyList<SearchHit>> SearchAsync(
            SearchScope scope, string keyword, int limit, CancellationToken ct)
        {
            if (scope == null) throw new InvalidOperationException(ScopeRequiredMessage);
            string word = (keyword ?? string.Empty).Trim();
            if (word.Length == 0) return new List<SearchHit>();
            if (limit <= 0) limit = LocalNameSearch.DefaultLimit;

            if (scope.Kind == SearchScopeKind.All)
            {
                ILocalNameSearch all = LocalNameSearch.CreateAll();
                IReadOnlyList<string> paths = await all.FindAsync(word, limit, ct).ConfigureAwait(false);
                var result = new List<SearchHit>();
                if (paths != null)
                {
                    foreach (string full in paths)
                    {
                        if (string.IsNullOrEmpty(full)) continue;
                        result.Add(new SearchHit
                        {
                            FullPath = full,
                            RelativePath = full,
                            Name = SafeFileName(full),
                            IsRemote = false
                        });
                        if (result.Count >= limit) break;
                    }
                }
                return result;
            }

            if (scope.Kind == SearchScopeKind.CurrentRoot)
            {
                DynamicRootContext ctx = scope.Context;
                if (ctx == null || !ctx.HasRoot) throw new InvalidOperationException(ScopeRequiredMessage);

                if (ctx.IsLocal)
                {
                    return await SearchLocalDirectoryAsync(ctx.LocalDirectory, word, limit, ct).ConfigureAwait(false);
                }
                return await SearchStoreAsync(ctx.Store, ctx.FolderPath, word, limit, ct).ConfigureAwait(false);
            }

            // 手选目录：保留后端身份
            if (scope.IsRemote)
            {
                return await SearchStoreAsync(scope.Store, scope.Directory, word, limit, ct).ConfigureAwait(false);
            }

            string localDir = scope.Directory;
            if (scope.Store != null && Path.IsPathRooted(scope.Store.Root ?? string.Empty))
            {
                string root = scope.Store.Root;
                localDir = string.IsNullOrEmpty(scope.Directory)
                    ? root
                    : Path.Combine(root, scope.Directory.Replace('/', Path.DirectorySeparatorChar));
            }
            if (string.IsNullOrWhiteSpace(localDir) || !Path.IsPathRooted(localDir))
            {
                throw new InvalidOperationException("本地搜索范围不是绝对路径：" + (localDir ?? "<空>"));
            }
            return await SearchLocalDirectoryAsync(localDir, word, limit, ct).ConfigureAwait(false);
        }

        private static async Task<IReadOnlyList<SearchHit>> SearchLocalDirectoryAsync(
            string directory, string word, int limit, CancellationToken ct)
        {
            string dir = LocalNameSearch.NormalizeRoot(Path.GetFullPath(directory));
            ILocalNameSearch search = LocalNameSearch.Create(dir);
            IReadOnlyList<string> paths = await search.FindAsync(word, limit, ct).ConfigureAwait(false);

            var hits = new List<SearchHit>();
            if (paths == null) return hits;
            foreach (string abs in paths)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(abs)) continue;
                // 契约：默认 scope 的结果必须全在当前根下（后端索引里可能有根外副本）
                if (!LocalNameSearch.UnderRoot(dir, abs)) continue;
                hits.Add(new SearchHit
                {
                    FullPath = abs,
                    RelativePath = RelativeTo(dir, abs),
                    Name = SafeFileName(abs),
                    Store = null,
                    IsRemote = false
                });
                if (hits.Count >= limit) break;
            }
            return hits;
        }

        /// <summary>WebDAV / 远端 store：IFileStore 递归（只认相对根的路径，绝不交给 Everything）。</summary>
        private static async Task<IReadOnlyList<SearchHit>> SearchStoreAsync(
            IFileStore store, string folder, string word, int limit, CancellationToken ct)
        {
            var hits = new List<SearchHit>();
            if (store == null) throw new InvalidOperationException("搜索范围缺少后端");

            var pending = new Queue<string>();
            pending.Enqueue((folder ?? string.Empty).Replace('\\', '/').Trim('/'));

            while (pending.Count > 0 && hits.Count < limit)
            {
                ct.ThrowIfCancellationRequested();
                string dir = pending.Dequeue();
                IReadOnlyList<FileEntry> entries;
                try
                {
                    entries = await store.ListAsync(dir).ConfigureAwait(false);
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                if (entries == null) continue;

                foreach (FileEntry entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry == null) continue;
                    if (entry.IsDirectory)
                    {
                        pending.Enqueue(entry.Path);
                        continue;
                    }
                    if ((entry.Name ?? string.Empty).IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hits.Add(new SearchHit
                    {
                        FullPath = JoinRemotePath(store.Root, entry.Path),
                        RelativePath = entry.Path,
                        Name = entry.Name,
                        Store = store,
                        IsRemote = true
                    });
                    if (hits.Count >= limit) break;
                }
            }
            return hits;
        }

        private static string JoinRemotePath(string root, string relative)
        {
            string r = (root ?? string.Empty).TrimEnd('/');
            string p = (relative ?? string.Empty).Replace('\\', '/').TrimStart('/');
            if (r.Length == 0) return p;
            return p.Length == 0 ? r : r + "/" + p;
        }

        private static string RelativeTo(string root, string abs)
        {
            string prefix = LocalNameSearch.NormalizeRoot(root);
            if (!LocalNameSearch.UnderRoot(prefix, abs)) return abs;
            return abs.Substring(prefix.Length).Trim('\\', '/').Replace('\\', '/');
        }

        private static string SafeFileName(string path)
        {
            try { return Path.GetFileName(path); }
            catch { return path ?? string.Empty; }
        }
    }

    /// <summary>按文件名在「一个本地根之内」检索。实现不得越出构造时给的根。</summary>
    public interface ILocalNameSearch
    {
        /// <summary>返回命中文件的**绝对路径**（最多 limit 条）；失败抛异常，由调用方报状态栏。</summary>
        Task<IReadOnlyList<string>> FindAsync(string keyword, int limit, CancellationToken ct);
    }

    /// <summary>
    /// 后端选择器：Everything 可用就用它，否则回落文件枚举。
    /// 三个注入点是给 selftest 用的（假 Everything / 数枚举调用次数 / 强制不可用），
    /// 生产路径全是 null（走真实结论）。
    /// </summary>
    public static class LocalNameSearch
    {
        public const int DefaultLimit = 200;

        /// <summary>selftest：null = 用 <see cref="EverythingSdk.Probe"/> 的真实结论。</summary>
        internal static Func<bool> AvailableProbe { get; set; }

        /// <summary>selftest：假 Everything 后端（参数 = 已归一的根）。</summary>
        internal static Func<string, ILocalNameSearch> EverythingFactory { get; set; }

        /// <summary>selftest：包装枚举后端（数「到底有没有走枚举」）。</summary>
        internal static Func<string, ILocalNameSearch> EnumerationFactory { get; set; }

        public static bool EverythingAvailable
        {
            get
            {
                var probe = AvailableProbe;
                if (probe != null)
                {
                    try { return probe(); }
                    catch { return false; }
                }
                try { return EverythingSdk.Probe().Available; }
                catch { return false; }
            }
        }

        /// <summary>按可用性挑后端。root 为空 / 非文件系统路径时仍返回枚举后端（Find 里会自然落空）。</summary>
        public static ILocalNameSearch Create(string root)
        {
            string normalized = NormalizeRoot(root);

            if (EverythingAvailable)
            {
                var factory = EverythingFactory;
                return factory != null ? factory(normalized) : new EverythingNameSearch(normalized);
            }

            var enumFactory = EnumerationFactory;
            return enumFactory != null ? enumFactory(normalized) : new EnumerationNameSearch(normalized);
        }

        /// <summary>
        /// cardF3：显式「全部」scope 的后端 —— Everything 全盘（无路径限定、无根过滤）。
        /// Everything 不可用 ⇒ 明确报错（不静默变成枚举全盘 / 空结果）。
        /// </summary>
        public static ILocalNameSearch CreateAll()
        {
            if (!EverythingAvailable)
            {
                throw new InvalidOperationException("全部范围需要 Everything（当前不可用）；请改为手选目录");
            }
            var factory = FileSearchService.AllFactory;
            return factory != null ? factory() : new EverythingNameSearch(string.Empty, true);
        }

        /// <summary>去掉尾部斜杠（Everything 的路径范围语法要 "C:\dir\" 这种形式，这里只做归一）。</summary>
        public static string NormalizeRoot(string root)
        {
            string r = (root ?? string.Empty).Trim();
            if (r.Length == 0) return r;
            if (r.Length <= 3 && r.Length > 1) return r;          // "C:\" 这种保原样
            return r.TrimEnd('\\', '/');
        }

        /// <summary>abs 是否在 root 之下（含相等判断里的分隔符口径，大小写不敏感）。</summary>
        internal static bool UnderRoot(string root, string abs)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(abs)) return false;
            string prefix = NormalizeRoot(root);
            if (abs.Length < prefix.Length) return false;
            if (!abs.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (abs.Length == prefix.Length) return true;
            char next = abs[prefix.Length];
            return next == '\\' || next == '/';
        }
    }

    /// <summary>
    /// Everything 后端：查询语法限定到根目录，结果再按根过滤。
    /// 不可用 / 查询失败一律抛 <see cref="InvalidOperationException"/>（调用方报状态栏 + Log.Warn，
    /// 绝不静默变成空树）。
    /// </summary>
    public sealed class EverythingNameSearch : ILocalNameSearch
    {
        private readonly string _root;
        private readonly bool _allDisks;

        public EverythingNameSearch(string root)
            : this(root, false)
        {
        }

        /// <summary>cardF3：allDisks=true 时 root 为空表示「全部（Everything 全盘）」，不做路径限定与根过滤。</summary>
        public EverythingNameSearch(string root, bool allDisks)
        {
            _root = LocalNameSearch.NormalizeRoot(root);
            _allDisks = allDisks;
        }

        public async Task<IReadOnlyList<string>> FindAsync(string keyword, int limit, CancellationToken ct)
        {
            string word = (keyword ?? string.Empty).Trim();
            if (word.Length == 0) return new List<string>();
            if (limit <= 0) limit = LocalNameSearch.DefaultLimit;

            if (!_allDisks && (_root.Length == 0 || !Path.IsPathRooted(_root)))
            {
                throw new InvalidOperationException("本地根不是文件系统路径：" + (_root.Length == 0 ? "<空>" : _root));
            }

            // Everything 的路径范围语法："C:\notes\" 关键字；全部 scope = 只用关键字（不限定路径）
            EverythingSearchResult result = await EverythingSdk
                .SearchScopedAsync(word, _allDisks ? string.Empty : _root, limit)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (result == null || !result.Available)
            {
                string why = result == null ? "查询没有返回结果" : result.Error;
                Log.Warn("EverythingNameSearch：后端不可用（" + (_allDisks ? "<全部>" : _root)
                         + "，关键字「" + word + "」）：" + why);
                throw new InvalidOperationException(string.IsNullOrEmpty(why) ? "Everything 不可用" : why);
            }

            var hits = new List<string>();
            foreach (EverythingHit hit in result.Hits)
            {
                if (!_allDisks && !LocalNameSearch.UnderRoot(_root, hit.FullPath)) continue;   // 索引里可能有根之外的副本
                hits.Add(hit.FullPath);
                if (hits.Count >= limit) break;
            }

            Log.Info("EverythingNameSearch：「" + word + "」→ " + hits.Count + " 条（根="
                     + (_allDisks ? "<全部>" : _root) + "）");
            return hits;
        }
    }

    /// <summary>
    /// 枚举后端（没有 Everything 的用户）：整根枚举一次 + 5 分钟缓存 + 文件系统变化即失效。
    /// 不抛「访问被拒」到上层 —— 单个目录没权限就跳过（Log.Warn 一条），其余照常。
    /// </summary>
    public sealed class EnumerationNameSearch : ILocalNameSearch
    {
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
        private static readonly object CacheGate = new object();
        private static readonly Dictionary<string, CacheEntry> Cache =
            new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        private sealed class CacheEntry
        {
            public string[] Files = new string[0];
            public DateTime BuiltUtc = DateTime.MinValue;
            public bool Built;      // 「空根」也要算已扫过，不能每次都重扫
            public FileSystemWatcher Watcher;
        }

        private readonly string _root;

        public EnumerationNameSearch(string root)
        {
            _root = LocalNameSearch.NormalizeRoot(root);
        }

        public Task<IReadOnlyList<string>> FindAsync(string keyword, int limit, CancellationToken ct)
        {
            string word = (keyword ?? string.Empty).Trim();
            if (limit <= 0) limit = LocalNameSearch.DefaultLimit;

            return Task.Run<IReadOnlyList<string>>(delegate
            {
                if (word.Length == 0) return new List<string>();
                ct.ThrowIfCancellationRequested();

                string[] all = SnapshotFiles(ct);
                var hits = new List<string>();
                for (int i = 0; i < all.Length; i++)
                {
                    if ((i & 0xFF) == 0) ct.ThrowIfCancellationRequested();
                    if (Path.GetFileName(all[i]).IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hits.Add(all[i]);
                    if (hits.Count >= limit) break;
                }

                Log.Info("EnumerationNameSearch：「" + word + "」→ " + hits.Count + " 条（根=" + _root
                         + "，共 " + all.Length + " 个文件）");
                return hits;
            }, ct);
        }

        /// <summary>整根文件列表（带缓存的快照）。缓存过期 / 被 watcher 打脏 / 根换了就重扫。</summary>
        private string[] SnapshotFiles(CancellationToken ct)
        {
            if (_root.Length == 0 || !Path.IsPathRooted(_root)) return new string[0];

            lock (CacheGate)
            {
                CacheEntry entry;
                if (Cache.TryGetValue(_root, out entry) && entry.Built
                    && (DateTime.UtcNow - entry.BuiltUtc) < CacheTtl)
                {
                    return entry.Files;
                }
            }

            string[] files = Scan(_root, ct);

            lock (CacheGate)
            {
                CacheEntry entry;
                if (!Cache.TryGetValue(_root, out entry))
                {
                    entry = new CacheEntry();
                    Cache[_root] = entry;
                    AttachWatcher(_root, entry);
                }
                entry.Files = files;
                entry.BuiltUtc = DateTime.UtcNow;
                entry.Built = true;
            }
            return files;
        }

        /// <summary>广度优先枚举（不用 GetFiles(AllDirectories)：一个没权限的目录会整批炸掉）。</summary>
        private static string[] Scan(string root, CancellationToken ct)
        {
            var files = new List<string>();
            var stack = new Stack<string>();
            stack.Push(root);
            int skipped = 0;

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();

                string[] subDirs;
                try { subDirs = Directory.GetDirectories(dir); }
                catch (Exception ex)
                {
                    skipped++;
                    Log.Warn("EnumerationNameSearch：跳过目录 " + dir + "：" + ex.Message);
                    continue;
                }

                try
                {
                    string[] found = Directory.GetFiles(dir);
                    for (int i = 0; i < found.Length; i++) files.Add(found[i]);
                }
                catch (Exception ex)
                {
                    skipped++;
                    Log.Warn("EnumerationNameSearch：目录读不全 " + dir + "：" + ex.Message);
                }

                for (int i = 0; i < subDirs.Length; i++) stack.Push(subDirs[i]);
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            if (skipped > 0) Log.Warn("EnumerationNameSearch：共 " + skipped + " 处目录不可读（已跳过）");
            return files.ToArray();
        }

        /// <summary>任何一个增删改名都让缓存作废；watcher 建不起来就只靠 5 分钟 TTL（不抛）。</summary>
        private static void AttachWatcher(string root, CacheEntry entry)
        {
            try
            {
                if (!Directory.Exists(root)) return;
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    InternalBufferSize = 64 * 1024
                };
                FileSystemEventHandler invalidate = delegate { entry.BuiltUtc = DateTime.MinValue; };
                watcher.Created += invalidate;
                watcher.Deleted += invalidate;
                watcher.Renamed += delegate { entry.BuiltUtc = DateTime.MinValue; };
                watcher.EnableRaisingEvents = true;
                entry.Watcher = watcher;
            }
            catch (Exception ex)
            {
                Log.Warn("EnumerationNameSearch：目录监视装不上（只靠 5 分钟缓存）：" + ex.Message);
            }
        }
    }
}
