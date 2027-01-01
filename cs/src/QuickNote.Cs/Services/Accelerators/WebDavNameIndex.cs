// ============================================================
// QuickNote.Cs · 远端文件名快照（卡Z）
//
// 全量扫描一次远端（IFileStore.ListAsync，4 并发，深度不设人为上限），
// 把 FileEntry 摊平成一张表存到本地 JSON：
//
//   %LOCALAPPDATA%\QuickNote\remote-name-index.json
//
// 之后搜索只查这张表 —— 零网络。刷新策略是「TTL + 手动刷新」：
//   · TTL 默认 10 分钟；到期后台重建，重建期间搜索照旧用旧表；
//   · 不做 ETag 级增量（定稿 §8 明确不做，避免扩 FileEntry 字段）。
//
// 持久化形状照抄 card1-caldav 的 CalendarCatalogCache：
// DTO + 版本号 + 原子 tmp→move；**写完不回读、不"补全"**。
// ============================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FileStore;

namespace QuickNote.Cs.Services.Accelerators
{
    /// <summary>索引里的一条（目录也收，便于统计与后续扩展；搜索只返回文件）。</summary>
    public sealed record NameIndexHit(string Path, string Name, bool IsDirectory);

    /// <summary>一次全量扫描的统计（selftest 与日志共用）。</summary>
    public sealed record RemoteIndexScanStats(
        int Directories,
        int Files,
        int PeakConcurrency,
        int MaxDepth,
        bool Truncated,
        long ElapsedMs);

    /// <summary>远端文件名快照：扫描 / 持久化 / TTL / 零网络查询。</summary>
    public sealed class WebDavNameIndex
    {
        /// <summary>并发度写死 4：实测 8 并发只再快 25%，对一条 frp 隧道不值当（定稿 §2）。</summary>
        public const int ScanConcurrency = 4;

        private const int CacheVersion = 1;
        private const string CacheFileName = "remote-name-index.json";

        private readonly object _gate = new object();
        private readonly IFileStore _store;

        private NameIndexHit[] _entries = new NameIndexHit[0];
        private bool _ready;
        private bool _building;
        private bool _truncated;
        private DateTimeOffset _savedAt = DateTimeOffset.MinValue;

        public WebDavNameIndex(IFileStore store, string rootKey, string cachePath = null,
                               TimeSpan? ttl = null, int maxEntries = RemoteSearchOptions.DefaultMaxIndexEntries)
        {
            _store = store;
            RootKey = rootKey ?? string.Empty;
            CachePath = string.IsNullOrWhiteSpace(cachePath) ? DefaultCachePath : cachePath;
            Ttl = ttl.HasValue && ttl.Value > TimeSpan.Zero ? ttl.Value : TimeSpan.FromMinutes(RemoteSearchOptions.DefaultIndexTtlMinutes);
            MaxEntries = maxEntries > 0 ? maxEntries : RemoteSearchOptions.DefaultMaxIndexEntries;
        }

        /// <summary>%LOCALAPPDATA%\QuickNote\remote-name-index.json</summary>
        public static string DefaultCachePath
        {
            get
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(dir))
                {
                    dir = Path.Combine(Path.GetTempPath(), "QuickNote");
                }
                return Path.Combine(dir, "QuickNote", CacheFileName);
            }
        }

        public string RootKey { get; private set; }

        public string CachePath { get; private set; }

        public TimeSpan Ttl { get; private set; }

        public int MaxEntries { get; private set; }

        public bool IsReady { get { lock (_gate) { return _ready; } } }

        public bool IsBuilding { get { lock (_gate) { return _building; } } }

        public bool Truncated { get { lock (_gate) { return _truncated; } } }

        public int Count { get { lock (_gate) { return _entries.Length; } } }

        public DateTimeOffset SavedAt { get { lock (_gate) { return _savedAt; } } }

        /// <summary>表可用但已过 TTL ⇒ 调用方应后台重建（本次仍用旧表）。</summary>
        public bool IsStale
        {
            get
            {
                lock (_gate)
                {
                    if (!_ready) return true;
                    return (DateTimeOffset.Now - _savedAt) > Ttl;
                }
            }
        }

        /// <summary>零网络查询：按文件名（大小写不敏感）找文件，最多 limit 条。</summary>
        public IReadOnlyList<NameIndexHit> Search(string keyword, int limit)
        {
            string word = (keyword ?? string.Empty).Trim();
            var hits = new List<NameIndexHit>();
            if (word.Length == 0) return hits;
            if (limit <= 0) limit = 200;

            NameIndexHit[] snapshot;
            lock (_gate) { snapshot = _entries; }

            for (int i = 0; i < snapshot.Length; i++)
            {
                NameIndexHit entry = snapshot[i];
                if (entry.IsDirectory) continue;
                if (entry.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) continue;
                hits.Add(entry);
                if (hits.Count >= limit) break;
            }
            return hits;
        }

        /// <summary>读缓存；命中返回 true。任何异常 / 版本不符 / 根不符都返回 false（调用方回落扫描）。</summary>
        public bool TryLoadCache(out string error)
        {
            error = null;
            string path = CachePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

            try
            {
                IndexFile file;
                using (var fs = File.OpenRead(path))
                {
                    var ser = new DataContractJsonSerializer(typeof(IndexFile));
                    file = ser.ReadObject(fs) as IndexFile;
                }

                if (file == null || file.Entries == null) return false;
                if (file.Version != CacheVersion) return false;
                if (!string.Equals(file.Root ?? string.Empty, RootKey, StringComparison.OrdinalIgnoreCase)) return false;

                DateTimeOffset saved;
                if (!DateTimeOffset.TryParse(file.SavedAt ?? string.Empty, CultureInfo.InvariantCulture,
                                              DateTimeStyles.RoundtripKind, out saved))
                {
                    return false;
                }

                var list = new List<NameIndexHit>(file.Entries.Length);
                foreach (IndexEntry e in file.Entries)
                {
                    if (e == null) continue;
                    string p = (e.Path ?? string.Empty).Replace('\\', '/').Trim('/');
                    if (p.Length == 0) continue;
                    list.Add(new NameIndexHit(p, e.Name ?? FileNameOf(p), e.IsDirectory));
                }

                list.Sort(delegate(NameIndexHit a, NameIndexHit b) { return string.CompareOrdinal(a.Path, b.Path); });

                lock (_gate)
                {
                    _entries = list.ToArray();
                    _truncated = file.Truncated;
                    _savedAt = saved;
                    _ready = true;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warn("WebDavNameIndex：缓存读取失败（回落扫描）：" + ex.Message);
                return false;
            }
        }

        /// <summary>写缓存（原子 tmp→move）。失败只记日志，不影响内存里的表。</summary>
        public bool SaveCache()
        {
            string path = CachePath;
            if (string.IsNullOrWhiteSpace(path)) return false;

            try
            {
                IndexFile file;
                lock (_gate)
                {
                    var entries = new IndexEntry[_entries.Length];
                    for (int i = 0; i < _entries.Length; i++)
                    {
                        NameIndexHit e = _entries[i];
                        entries[i] = new IndexEntry { Path = e.Path, Name = e.Name, IsDirectory = e.IsDirectory };
                    }
                    file = new IndexFile
                    {
                        Version = CacheVersion,
                        Root = RootKey,
                        SavedAt = _savedAt.ToString("o", CultureInfo.InvariantCulture),
                        Truncated = _truncated,
                        Entries = entries
                    };
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string tmp = path + ".tmp";
                using (var fs = File.Create(tmp))
                {
                    var ser = new DataContractJsonSerializer(typeof(IndexFile));
                    ser.WriteObject(fs, file);
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("WebDavNameIndex：缓存写入失败（不影响本次搜索）：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 全量重建：4 并发逐层扫描 + 落盘。取消原样抛 OperationCanceledException。
        /// 单目录失败只 Warn（其余照常），不把整张表打空。
        /// </summary>
        public async Task<RemoteIndexScanStats> RefreshAsync(CancellationToken ct)
        {
            Stopwatch watch = Stopwatch.StartNew();
            var list = new List<NameIndexHit>();
            var pending = new List<KeyValuePair<string, int>>();
            pending.Add(new KeyValuePair<string, int>(string.Empty, 0));

            int peak = 0;
            int active = 0;
            int directories = 0;
            int files = 0;
            int maxDepth = 0;
            bool truncated = false;

            lock (_gate) { _building = true; }

            try
            {
                while (pending.Count > 0 && !truncated)
                {
                    ct.ThrowIfCancellationRequested();

                    int take = Math.Min(ScanConcurrency, pending.Count);
                    var batch = new List<KeyValuePair<string, int>>(take);
                    for (int i = 0; i < take; i++) batch.Add(pending[i]);
                    pending.RemoveRange(0, take);

                    var results = new IReadOnlyList<FileEntry>[take];
                    var tasks = new Task[take];
                    for (int i = 0; i < take; i++)
                    {
                        int slot = i;
                        KeyValuePair<string, int> item = batch[i];
                        if (item.Value > maxDepth) maxDepth = item.Value;

                        tasks[i] = Task.Run(async delegate
                        {
                            int now = Interlocked.Increment(ref active);
                            int observed;
                            while (now > (observed = Volatile.Read(ref peak))
                                   && Interlocked.CompareExchange(ref peak, now, observed) != observed)
                            {
                            }

                            try
                            {
                                results[slot] = await _store.ListAsync(item.Key, ct).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex)
                            {
                                Log.Warn("WebDavNameIndex：列目录失败 " + (item.Key.Length == 0 ? "<root>" : item.Key) + "：" + ex.Message);
                                results[slot] = null;
                            }
                            finally
                            {
                                Interlocked.Decrement(ref active);
                            }
                        }, ct);
                    }

                    await Task.WhenAll(tasks).ConfigureAwait(false);

                    for (int i = 0; i < take; i++)
                    {
                        IReadOnlyList<FileEntry> entries = results[i];
                        if (entries == null) continue;
                        if (!string.IsNullOrEmpty(batch[i].Key) || batch[i].Value > 0) directories++;

                        foreach (FileEntry entry in entries)
                        {
                            if (entry == null) continue;
                            string path = (entry.Path ?? string.Empty).Replace('\\', '/').Trim('/');
                            if (path.Length == 0) continue;
                            string name = string.IsNullOrEmpty(entry.Name) ? FileNameOf(path) : entry.Name;
                            if (name.Length == 0) continue;

                            if (list.Count >= MaxEntries)
                            {
                                truncated = true;
                                break;
                            }

                            list.Add(new NameIndexHit(path, name, entry.IsDirectory));
                            if (entry.IsDirectory)
                            {
                                pending.Add(new KeyValuePair<string, int>(path, batch[i].Value + 1));
                            }
                            else
                            {
                                files++;
                            }
                        }
                    }
                }

                ct.ThrowIfCancellationRequested();

                list.Sort(delegate(NameIndexHit a, NameIndexHit b) { return string.CompareOrdinal(a.Path, b.Path); });
                DateTimeOffset stamp = DateTimeOffset.Now;
                lock (_gate)
                {
                    _entries = list.ToArray();
                    _truncated = truncated;
                    _savedAt = stamp;
                    _ready = true;
                }

                watch.Stop();
                var stats = new RemoteIndexScanStats(directories, files, peak, maxDepth, truncated, watch.ElapsedMilliseconds);
                Log.Info("WebDavNameIndex：扫描完成 目录=" + directories + " 文件=" + files
                         + " 峰值并发=" + peak + " 最深=" + maxDepth
                         + " 截断=" + truncated + " 用时=" + stats.ElapsedMs + "ms");
                SaveCache();
                return stats;
            }
            finally
            {
                lock (_gate) { _building = false; }
            }
        }

        /// <summary>后台重建（幂等）。失败只记日志，旧表继续用。</summary>
        public void StartBackgroundBuild()
        {
            lock (_gate)
            {
                if (_building) return;
                _building = true;
            }

            Task.Run(async delegate
            {
                try
                {
                    await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Warn("WebDavNameIndex：后台重建失败（继续用旧表）：" + ex.Message);
                }
                finally
                {
                    lock (_gate) { _building = false; }
                }
            });
        }

        private static string FileNameOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        // ---------------------------------------------------------------- 缓存 DTO（照 CalendarCatalogCache 的形状）

        [DataContract]
        private sealed class IndexFile
        {
            [DataMember(Name = "version", Order = 0)] public int Version;
            [DataMember(Name = "root", Order = 1)] public string Root;
            [DataMember(Name = "savedAt", Order = 2)] public string SavedAt;
            [DataMember(Name = "truncated", Order = 3)] public bool Truncated;
            [DataMember(Name = "entries", Order = 4)] public IndexEntry[] Entries;
        }

        [DataContract]
        private sealed class IndexEntry
        {
            [DataMember(Name = "path", Order = 0)] public string Path;
            [DataMember(Name = "name", Order = 1)] public string Name;
            [DataMember(Name = "dir", Order = 2)] public bool IsDirectory;
        }
    }
}
