// ============================================================
// QuickNote.Cs · 加速层注册表 + 单层执行器（卡Z）
//
// 设计口径（定稿文档第四节）：
//   · 静态登记：新增后端 = 加一个类 + 这里 Register 一行，UI 不改；
//   · 默认全关：只有配置 remote_search.accelerators 里点名的 id 才会被调用；
//   · 每层独立超时；普通错误转 Error，取消（OperationCanceledException）原样抛出；
//   · 合并只按 RelativePath 去重后追加，绝不改主结果集。
//
// 「上一轮状态」只用于设置页展示：它不是接口字段，而是执行器把「本次返回值」
// 原样记下来的 UI 缓存（AcceleratorStatus）。接口本身仍是无共享可变状态的。
// ============================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services.Accelerators
{
    /// <summary>一次加速层调用的执行结果（包含超时 / 失败 / 部分结果）。</summary>
    public sealed record LayerOutcome(
        string Id,
        RemoteNameHit[] Hits,
        string Error,
        long ElapsedMs,
        bool TimedOut,
        bool IsComplete);

    /// <summary>设置页「上次调用」的展示缓存（只由 <see cref="AcceleratorRegistry.RunLayerAsync"/> 写入）。</summary>
    public sealed record AcceleratorLastRun(string Id, string Error, long ElapsedMs, bool TimedOut, DateTimeOffset At);

    public static class AcceleratorStatus
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, AcceleratorLastRun> Last =
            new Dictionary<string, AcceleratorLastRun>(StringComparer.OrdinalIgnoreCase);

        public static void Record(LayerOutcome outcome)
        {
            if (outcome == null || string.IsNullOrEmpty(outcome.Id)) return;
            lock (Gate)
            {
                Last[outcome.Id] = new AcceleratorLastRun(outcome.Id, outcome.Error, outcome.ElapsedMs,
                                                          outcome.TimedOut, DateTimeOffset.Now);
            }
        }

        public static AcceleratorLastRun Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (Gate)
            {
                AcceleratorLastRun run;
                return Last.TryGetValue(id, out run) ? run : null;
            }
        }

        public static void Clear()
        {
            lock (Gate) { Last.Clear(); }
        }
    }

    /// <summary>所有已登记实现的静态表 + 调用 / 合并工具。</summary>
    public static class AcceleratorRegistry
    {
        private static readonly object Gate = new object();
        private static readonly List<IRemoteNameSearch> Implementations = new List<IRemoteNameSearch>();

        static AcceleratorRegistry()
        {
            // 设置页列表用「描述实例」：即使还没填 nas_api_base 也要能列出来（否则用户看不到这个开关）。
            // 真正参与调用的实例由 Enabled(options) 按当前配置现场构造；配置不完整就不产出。
            Register(SynologyFileStationSearch.CreateDescriptor());
        }

        /// <summary>全部已登记实现（设置页遍历这一份生成勾选列表）。</summary>
        public static IReadOnlyList<IRemoteNameSearch> All
        {
            get
            {
                lock (Gate) { return Implementations.ToArray(); }
            }
        }

        /// <summary>登记一个实现（同 id 覆盖；新增后端时在这里加一行）。</summary>
        public static void Register(IRemoteNameSearch implementation)
        {
            if (implementation == null || string.IsNullOrEmpty(implementation.Id)) return;
            lock (Gate)
            {
                for (int i = 0; i < Implementations.Count; i++)
                {
                    if (string.Equals(Implementations[i].Id, implementation.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        Implementations[i] = implementation;
                        return;
                    }
                }
                Implementations.Add(implementation);
            }
        }

        public static IRemoteNameSearch Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (Gate)
            {
                foreach (IRemoteNameSearch impl in Implementations)
                {
                    if (string.Equals(impl.Id, id, StringComparison.OrdinalIgnoreCase)) return impl;
                }
            }
            return null;
        }

        /// <summary>
        /// 按配置挑出要调用的实现；配置不完整（如缺 <c>nas_api_base</c>）的层**不产出**（不伪造可用性），
        /// 未知 id 只 Warn（老配置里留着退役实现不应报错）。
        /// </summary>
        public static IReadOnlyList<IRemoteNameSearch> Enabled(RemoteSearchOptions options)
        {
            var list = new List<IRemoteNameSearch>();
            if (options == null || options.Accelerators == null || options.Accelerators.Length == 0) return list;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in options.Accelerators)
            {
                string key = (id ?? string.Empty).Trim();
                if (key.Length == 0 || !seen.Add(key)) continue;

                IRemoteNameSearch impl = Build(options, key);
                if (impl == null)
                {
                    if (Find(key) == null)
                    {
                        Log.Warn("AcceleratorRegistry：配置里的加速层未实现，已忽略：" + key);
                    }
                    // 已实现但配置不完整：Build 里已经 Warn 过「未配置 …」，这里不重复。
                    continue;
                }
                list.Add(impl);
            }
            return list;
        }

        /// <summary>按配置构造一个可调用的层；配置不完整 / 入口非法 ⇒ null。</summary>
        private static IRemoteNameSearch Build(RemoteSearchOptions options, string id)
        {
            if (string.Equals(id, SynologyFileStationSearch.LayerId, StringComparison.OrdinalIgnoreCase))
            {
                // 入口只认 nas_api_base（DSM 管理入口）；不填就**不创建**，绝不拿 webdav.url 顶替。
                string apiBase = (options.NasApiBase ?? string.Empty).Trim();
                if (apiBase.Length == 0)
                {
                    Log.Warn("AcceleratorRegistry：未配置 nas_api_base（DSM 管理入口，如 http://192.168.0.13:5000），"
                             + "群晖加速层不启用");
                    return null;
                }

                SynologyFileStationSearch search = SynologyFileStationSearch.Create(
                    apiBase, SharedRootOf(options), options.WebDavUser, options.WebDavPassword);
                if (search == null)
                {
                    Log.Warn("AcceleratorRegistry：nas_api_base 非法（需要 http/https 绝对地址）：" + apiBase
                             + "，群晖加速层不启用");
                }
                return search;
            }
            return Find(id);   // 其它层暂无「按配置构造」的实现：沿用已登记实例
        }

        /// <summary>
        /// 共享文件夹根 = <c>webdav.root</c> 的第一段（如 "Webdavmini/Notes" → "/Webdavmini"）。
        /// <c>webdav.url</c> 只是入口地址（常见形态 http://host:port，路径为空），拿它推共享根会退化成 "/"，
        /// 结果 Search.start 建任务失败（taskid 为空）。url 路径仅作兜底，root 为空的旧配置才用得上。
        /// </summary>
        private static string SharedRootOf(RemoteSearchOptions options)
        {
            string root = (options == null ? string.Empty : (options.WebDavRoot ?? string.Empty))
                .Replace('\\', '/').Trim();
            if (root.Length > 0)
            {
                string[] parts = root.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) return "/" + parts[0];
            }

            string webdavUrl = options == null ? string.Empty : options.WebDavUrl;
            Uri uri;
            if (!Uri.TryCreate((webdavUrl ?? string.Empty).Trim(), UriKind.Absolute, out uri)) return string.Empty;
            string path = Uri.UnescapeDataString(uri.AbsolutePath ?? "/");
            return path == "/" ? string.Empty : path;
        }

        /// <summary>
        /// 调一层：每层独立超时，普通错误转 <see cref="LayerOutcome.Error"/>；
        /// 外部取消（<paramref name="ct"/>）原样抛 OperationCanceledException。
        /// </summary>
        public static async Task<LayerOutcome> RunLayerAsync(IRemoteNameSearch layer, string root, string keyword,
                                                            int limit, int timeoutMs, CancellationToken ct)
        {
            if (layer == null)
            {
                return new LayerOutcome(string.Empty, new RemoteNameHit[0], "加速层为空", 0, false, false);
            }

            Stopwatch watch = Stopwatch.StartNew();
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (timeoutMs > 0) timeoutCts.CancelAfter(timeoutMs);

                try
                {
                    RemoteNameSearchResult result = await layer.SearchAsync(root, keyword, limit, timeoutCts.Token)
                        .ConfigureAwait(false);
                    watch.Stop();

                    if (result == null)
                    {
                        return new LayerOutcome(layer.Id, new RemoteNameHit[0], "加速层返回空", watch.ElapsedMilliseconds, false, false);
                    }

                    RemoteNameHit[] hits = result.Hits ?? new RemoteNameHit[0];
                    long elapsed = result.ElapsedMs > 0 ? result.ElapsedMs : watch.ElapsedMilliseconds;
                    return new LayerOutcome(layer.Id, hits, result.Error, elapsed, false, result.IsComplete);
                }
                catch (OperationCanceledException oce)
                {
                    watch.Stop();
                    if (ct.IsCancellationRequested) throw;                    // 用户取消：原样抛
                    if (timeoutCts.IsCancellationRequested && oce.CancellationToken == timeoutCts.Token)
                    {
                        return new LayerOutcome(layer.Id, new RemoteNameHit[0],
                                                "超时（" + timeoutMs + "ms）", watch.ElapsedMilliseconds, true, false);
                    }
                    throw;                                                    // 实现自己抛的取消：同样不许吞
                }
                catch (Exception ex)
                {
                    watch.Stop();
                    Log.Warn("AcceleratorRegistry：" + layer.Id + " 调用失败：" + ex.Message);
                    return new LayerOutcome(layer.Id, new RemoteNameHit[0], ex.Message, watch.ElapsedMilliseconds, false, false);
                }
            }
        }

        /// <summary>按 RelativePath 去重（正斜杠、无前导 /）；已见过的路径不再返回。</summary>
        public static IReadOnlyList<RemoteNameHit> Dedupe(IEnumerable<RemoteNameHit> hits, ISet<string> seen)
        {
            var list = new List<RemoteNameHit>();
            if (hits == null) return list;

            var set = seen ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RemoteNameHit hit in hits)
            {
                if (hit == null) continue;
                string path = NormalizePath(hit.RelativePath);
                if (path.Length == 0) continue;
                if (!set.Add(path)) continue;
                list.Add(new RemoteNameHit(path, hit.IsDirectory, hit.SourceId));
            }
            return list;
        }

        public static string NormalizePath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/').Trim('/');
        }
    }
}
