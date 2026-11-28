using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CalDavService;
using FileStore;
using Microsoft.Web.WebView2.Core;

namespace QuickNote.Cs.Services
{
    /// <summary>面板后端的一条 HTTP 响应（只含 WebView2 需要的三样：状态码 / 头 / 正文）。</summary>
    internal sealed class PanelApiResponse
    {
        public PanelApiResponse()
        {
            ContentType = "application/json; charset=utf-8";
            ReasonPhrase = "OK";
            Body = string.Empty;
        }

        public int StatusCode { get; set; }
        public string ReasonPhrase { get; set; }
        public string ContentType { get; set; }
        public string Body { get; set; }
        /// <summary>CORS 预检（OPTIONS）要多带 Allow-* 头。</summary>
        public bool IsPreflight { get; set; }
    }

    /// <summary>
    /// 日历面板的 HTTP 后端（卡P）。面板是 <c>NavigateToString</c> 加载的，没有真正的 HTTP 服务，
    /// 所以两个端点靠 WebView2 的 <see cref="CoreWebView2.WebResourceRequested"/> 拦下来就地应答：
    ///
    ///   GET  /api/panel/bootstrap?from=YYYY-MM-DD&amp;to=YYYY-MM-DD
    ///   POST /api/panel/event   {calendarId, summary, date, allDay, start}
    ///
    /// 设计要点：
    ///   · <see cref="HandleCore"/> 是**纯入口**（不碰 WebView2、不碰 UI 线程），selftest 直接调它；
    ///     真正的浏览器接线在 <see cref="Attach"/> 里，只有薄薄一层转发。
    ///   · journal_dir 为空 ⇒ 一律 <c>configured:false</c> + hint，**不建目录、不写文件**（默认关闭）。
    ///   · 卡P3：<c>journal_backend</c> 选 <c>local</c>（默认，本地 store）或 <c>webdav</c>（远端 store）；
    ///     选 webdav 但 url/user/root 缺一 ⇒ 也是 <c>configured:false</c> + 专门 hint，**不回落本地**。
    ///   · 任何异常都转成 <c>{ok:false,error}</c>，日志记原文，绝不把异常抛进 WebView2。
    ///   · 事件源走 <see cref="IPanelEventSource"/> 接缝：本卡只有 md（<see cref="MdJournalSource"/>），
    ///     将来选架构 A 时换一个实现即可，这里与面板前端都不用改。
    /// </summary>
    internal sealed class PanelApiBridge
    {
        /// <summary>2026-11-28：面板里点事件要「跳到对应 md」——宿主（AppShell）接这个回调打开文件。</summary>
        public Action<string> OpenMdRequested { get; set; }

        /// <summary>面板页的虚拟 origin。panel.html 里的 &lt;base href&gt; 必须和它一致。</summary>
        internal const string PanelOrigin = "https://quicknote.invalid";

        /// <summary>WebView2 的拦截模式（只拦面板这一个端点的路径）。</summary>
        internal const string FilterPattern = PanelOrigin + "/api/panel/*";

        internal const string UnconfiguredHint = "日历后端未配置：到 设置 → 本地 填 journal_dir";

        /// <summary>卡P3：backend=webdav 但 url/user/root 缺一 —— 明确报错，绝不静默回落本地。</summary>
        internal const string WebDavUnconfiguredHint = "journal_backend=webdav，但 WebDAV 未配置（设置 → 本地）";

        /// <summary>卡T：calendar_backend=caldav 但 url/user/password 缺一 —— configured:false + 这句。</summary>
        internal const string CalendarUnconfiguredHint = "calendar_backend=caldav，但 CalDAV 未配置（设置 → 本地）";

        /// <summary>
        /// 卡N：calendar_backend=local + calendar_location=webdav，但 webdav 的 url/user/root 缺一。
        /// 明确报错，**绝不偷偷回落本地**（否则 ICS 会撒在错误的位置）。
        /// </summary>
        internal const string LocalCalendarWebDavUnconfiguredHint =
            "calendar_backend=local+webdav，但 WebDAV 未配置（设置 → 本地）";

        /// <summary>卡N：calendar_backend=local + calendar_location=local，但 local_root 为空。</summary>
        internal const string LocalCalendarRootUnconfiguredHint =
            "calendar_backend=local，但 local_root 未配置（设置 → 本地）";

        /// <summary>卡N：本机日历层未指定 calendar_id 时用的日历目录名（与 md 的 journal 并列）。</summary>
        internal const string DefaultLocalCalendarId = "local";

        /// <summary>卡N：已确认存在的日历根（WebDAV MKCOL 不建中间层，每个根只补一次）。</summary>
        private static readonly HashSet<string> EnsuredCalendarRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 卡N：WebDAV 的 MKCOL 不会替我们建中间层（父目录不在就 404/409），而 LocalCalService
        /// 只对 calendarId 建一层目录。所以第一次用到这个根时先 MKCOL 一下日历根（calendar_dir）。
        /// 只对 webdav 生效；本地 Directory.CreateDirectory 本来就会建整条路径，不必多此一举。
        /// 失败只 Warn：后续 Create 该失败还是失败，照既有路径退回 md。
        /// </summary>
        private static void EnsureWebDavCalendarRoot(IFileStore store, string url, string remoteRoot)
        {
            string key = url + "|" + remoteRoot;
            lock (EnsuredCalendarRoots)
            {
                if (EnsuredCalendarRoots.Contains(key)) return;
            }

            try
            {
                // 不能在这条（WebView2/UI）线程上直接等 Task：跑在线程池上再等，避免死锁。
                bool created = Task.Run(delegate { return store.MkDirAsync(string.Empty); })
                                   .GetAwaiter().GetResult();

                lock (EnsuredCalendarRoots) { EnsuredCalendarRoots.Add(key); }
                Log.Info("面板后端：WebDAV 日历根已就绪 dir=" + remoteRoot + " mkcol=" + created);
            }
            catch (Exception ex)
            {
                Log.Warn("面板后端：WebDAV 日历根创建失败（沿用既有退路）dir=" + remoteRoot + "：" + ex.Message);
            }
        }

        /// <summary>
        /// 卡T：本机日历（<c>calendar_backend=local</c>）的注入点。卡N 起由
        /// <see cref="InstallLocalCalendarFactory"/> 在启动装配时接成真实现（<see cref="LocalCal.LocalCalService"/>）。
        /// 为 null 时（未装配 / selftest 的降级段）面板原样退回 md 源，不缺功能。
        /// </summary>
        internal static Func<QuickNoteConfig, ICalendarService> LocalCalendarFactory { get; set; }

        /// <summary>
        /// 卡N：把注入点接到真实现（本机 ICS 日历库）。由启动装配调用一次；selftest 里也可临时装/卸。
        /// 只做赋值，不构造任何 store —— 真正的构造在每次 <see cref="TryWrapCalendarSource"/> 里按配置决定
        /// （local / webdav），失败走既有的「退回 md」try/catch 路径。
        /// </summary>
        internal static void InstallLocalCalendarFactory()
        {
            LocalCalendarFactory = CreateLocalCalendarService;
        }

        /// <summary>
        /// 卡N：本机日历库的工厂实现。
        ///   · <c>calendar_location=local</c> ⇒ store 根 = local_root/calendar_dir（本机日历库）；
        ///   · <c>calendar_location=webdav</c> ⇒ store 根 = webdav.root/calendar_dir（跨设备）。
        /// 两种情况拿到的是同一个 <see cref="ICalendarService"/>，格式恒为 ICS。
        /// 前置条件（键齐不齐）由调用方先校验；这里缺键直接抛，由调用方退回 md。
        /// </summary>
        internal static ICalendarService CreateLocalCalendarService(QuickNoteConfig config)
        {
            if (config == null) throw new ArgumentNullException("config");

            string dir = QuickNoteConfig.NormalizeCalendarDir(config.CalendarDir);
            string location = QuickNoteConfig.NormalizeCalendarLocation(config.CalendarLocation);

            if (location == "webdav")
            {
                string url = (config.WebDavUrl ?? string.Empty).Trim();
                string user = (config.WebDavUser ?? string.Empty).Trim();
                string root = (config.WebDavRoot ?? string.Empty).Trim();
                if (url.Length == 0 || user.Length == 0 || root.Length == 0)
                {
                    throw new InvalidOperationException("calendar_location=webdav 但 WebDAV url/user/root 不全");
                }

                string remoteRoot = root.Trim('/') + "/" + dir;
                IFileStore remoteStore = new FileStoreFactory()
                    .CreateWebDav(url, user, config.WebDavPassword ?? string.Empty, remoteRoot);
                EnsureWebDavCalendarRoot(remoteStore, url, remoteRoot);
                return LocalCal.LocalCalServiceFactory.Create(remoteStore);
            }

            string localRoot = config.LocalRoot;
            if (string.IsNullOrWhiteSpace(localRoot))
            {
                throw new InvalidOperationException("calendar_location=local 但 local_root 为空");
            }

            string calendarRoot = Path.Combine(localRoot, dir.Replace('/', Path.DirectorySeparatorChar));
            IFileStore localStore = new FileStoreFactory().CreateLocal(calendarRoot);
            return LocalCal.LocalCalServiceFactory.Create(localStore);
        }

        private static readonly Regex JsonStringPattern =
            new Regex("\"([^\"\\\\]+)\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.Compiled);

        // 2026-11-28（真机 bug）：这里原来持有的是**启动那一刻的配置快照**（AppShell 里 QuickNoteConfig.Load()），
        // 而设置窗改的是 EditorWindow 自己那份并写盘 —— 两份实例不同步，于是「设置里 CalDAV 明明拉到了 7 个日历，
        // 面板却回落到 webdav.*（63505）报『日历不存在: bfkrxg』」。改成每次用时现取当前配置。
        private readonly Func<QuickNoteConfig> _configSource;
        private CoreWebView2 _core;
        private bool _attached;

        /// <summary>兼容入口：传固定实例（自检/单测用），内部包成一个常量取值函数。</summary>
        public PanelApiBridge(QuickNoteConfig config)
            : this((Func<QuickNoteConfig>)(() => config))
        {
        }

        /// <summary>正式入口：传取值函数，保证每次解析都用**当前**配置（设置保存后即生效）。</summary>
        public PanelApiBridge(Func<QuickNoteConfig> configSource)
        {
            _configSource = configSource ?? (() => null);
            InitCore();
        }

        /// <summary>当前配置（可能为 null）。所有读取都走它，禁止再缓存实例。</summary>
        private QuickNoteConfig Cfg { get { return _configSource(); } }

        /// <summary>保留空实现：早期 ctor 里的初始化已合并进两个构造函数。</summary>
        private void InitCore()
        {
        }

        /// <summary>selftest 用：当前配置是否启用了面板后端（journal_dir 非空且值合法）。</summary>
        internal bool IsConfigured
        {
            get
            {
                IPanelEventSource ignoredSource;
                string error, hint;
                return TryResolveSource(out ignoredSource, out error, out hint);
            }
        }

        // ============================================================
        // 纯入口（selftest 直接调）
        // ============================================================

        /// <summary>
        /// 处理一条面板请求。**不抛异常**：任何失败都变成 <c>{ok:false,error}</c> 响应。
        /// </summary>
        public async Task<PanelApiResponse> HandleCore(string method, string url, string body)
        {
            try
            {
                string verb = (method ?? "GET").Trim().ToUpperInvariant();

                Uri uri;
                if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out uri))
                {
                    return Error(400, "url 非法：" + (url ?? "<null>"));
                }

                string path = uri.AbsolutePath ?? string.Empty;

                if (verb == "OPTIONS")
                {
                    return new PanelApiResponse
                    {
                        StatusCode = 204,
                        ReasonPhrase = "No Content",
                        Body = string.Empty,
                        IsPreflight = true
                    };
                }

                if (path.EndsWith("/api/panel/bootstrap", StringComparison.OrdinalIgnoreCase))
                {
                    return await HandleBootstrapAsync(uri.Query).ConfigureAwait(true);
                }

                if (path.EndsWith("/api/panel/event", StringComparison.OrdinalIgnoreCase))
                {
                    if (verb != "POST") return Error(405, "该端点只接受 POST");
                    return await HandleCreateAsync(body).ConfigureAwait(true);
                }

                if (path.EndsWith("/api/panel/open", StringComparison.OrdinalIgnoreCase))
                {
                    return HandleOpenRequest(body, uri.Query);
                }

                return Error(404, "未知的面板端点：" + path);
            }
            catch (Exception ex)
            {
                Log.Error("面板后端异常：" + ex);
                return Error(500, ex.Message);
            }
        }

        private async Task<PanelApiResponse> HandleBootstrapAsync(string query)
        {
            string fromText = QueryValue(query, "from");
            string toText = QueryValue(query, "to");

            DateTime from, to;
            if (!MdJournalSource.TryParseDate(fromText, out from) || !MdJournalSource.TryParseDate(toText, out to))
            {
                return Error(400, "from/to 必须是 yyyy-MM-dd（收到 from=" + (fromText ?? "<null>")
                                   + " to=" + (toText ?? "<null>") + "）");
            }
            if (from > to)
            {
                return Error(400, "from 不能晚于 to（" + fromText + " > " + toText + "）");
            }

            string today = TodayText();

            IPanelEventSource source;
            string error, hint;
            if (!TryResolveSource(out source, out error, out hint))
            {
                if (error != null) return Error(200, error);

                // 未配置（journal_dir 空 / webdav 缺键）：给前端 hint，绝不建目录
                return Json(200,
                    "{\"ok\":true,\"configured\":false,\"today\":" + JsonString(today)
                    + ",\"events\":[],\"dots\":{},\"calendars\":[]"
                    + ",\"hint\":" + JsonString(hint ?? UnconfiguredHint) + "}");
            }

            // 2026-11-28：先给缓存（stale-while-revalidate）——面板打开立即有内容，网络回来再刷新。
            if (QueryValue(query, "cached") == "1")
            {
                string only = ReadBootstrapCache(fromText, toText);
                if (only != null)
                {
                    Log.Info("面板后端：cached=1 命中缓存 " + fromText + "~" + toText);
                    return Json(200, only);
                }
                return Json(200, "{\"cached\":false,\"events\":[]}");
            }

            try
            {
                PanelQueryResult result = await source.ListAsync(from, to).ConfigureAwait(true);
                string payload = BuildBootstrapJson(today, result);
                WriteBootstrapCache(fromText, toText, payload);
                return Json(200, payload);
            }
            catch (Exception ex)
            {
                Log.Warn("面板后端：bootstrap 失败，尝试离线缓存 —— " + ex.Message);
                string cached = ReadBootstrapCache(fromText, toText);
                if (cached != null)
                {
                    Log.Info("面板后端：使用离线缓存 " + fromText + "~" + toText + "（长度 " + cached.Length + "）");
                    return Json(200, cached);
                }
                throw;
            }
        }

        // ---- 2026-11-28：面板 bootstrap 缓存（离线/断网也能看上次的数据） --------------
        private static string CacheDir()
        {
            try
            {
                string root = QuickNoteConfig.DefaultConfigPath();
                string dir = Path.Combine(Path.GetDirectoryName(root) ?? ".", "panel-cache");
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { return null; }
        }

        private static string CacheFile(string from, string to)
        {
            string dir = CacheDir();
            if (dir == null) return null;
            return Path.Combine(dir, "bootstrap-" + (from ?? "x") + "_" + (to ?? "x") + ".json");
        }

        private void WriteBootstrapCache(string from, string to, string payload)
        {
            try
            {
                string path = CacheFile(from, to);
                if (path == null || payload == null) return;
                File.WriteAllText(path, payload, new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Warn("面板缓存：写入失败：" + ex.Message); }
        }

        private string ReadBootstrapCache(string from, string to)
        {
            try
            {
                string path = CacheFile(from, to);
                if (path == null || !File.Exists(path)) return null;
                return File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex) { Log.Warn("面板缓存：读取失败：" + ex.Message); return null; }
        }
        /// <summary>面板点事件 → 打开对应 md。优先用 body/path，其次由 uid 推路径，最后按 date+summary 猜。</summary>
        private PanelApiResponse HandleOpenRequest(string body, string query)
        {
            string wanted = ReadJsonString(body, "path");
            if (string.IsNullOrWhiteSpace(wanted)) wanted = QueryValue(query, "path");
            string uid = ReadJsonString(body, "uid");
            if (string.IsNullOrWhiteSpace(uid)) uid = QueryValue(query, "uid");

            string path = ResolveMdPath(wanted, uid);
            if (string.IsNullOrWhiteSpace(path))
            {
                Log.Warn("面板跳 md：无法解析路径（path=" + (wanted ?? "<空>") + " uid=" + (uid ?? "<空>") + "）");
                return Error(200, "找不到对应的 md（uid=" + (uid ?? "?") + "）");
            }

            if (OpenMdRequested == null)
            {
                Log.Warn("面板跳 md：宿主未接线 path=" + path);
                return Error(200, "宿主未接线");
            }

            try
            {
                OpenMdRequested(path);
                Log.Info("面板跳 md：已请求打开 " + path + "（uid=" + (uid ?? "-") + "）");
                return Json(200, "{\"ok\":true}");
            }
            catch (Exception ex)
            {
                Log.Error("面板跳 md：打开失败 " + path + "：" + ex);
                return Error(500, ex.Message);
            }
        }

        /// <summary>uid / 显式路径 → journal 目录下的绝对或相对路径（相对 = 交给 store 解析）。</summary>
        private string ResolveMdPath(string explicitPath, string uid)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath)) return explicitPath.Trim();

            string u = (uid ?? string.Empty).Trim();
            if (u.Length == 0) return null;
            int at = u.IndexOf('@');
            if (at > 0) u = u.Substring(0, at);           // 去掉展开后缀 @yyyymmdd or @host

            string dir = MdJournalSource.NormalizeDir(Cfg.JournalDir);
            if (u.StartsWith("qn-local:", StringComparison.OrdinalIgnoreCase))
            {
                string slug = u.Substring("qn-local:".Length);
                return dir.Length == 0 ? slug + ".md" : dir + "/" + slug + ".md";
            }
            // 日历事件 uid：没有直接映射，交给上层用 store 搜索（返回 uid 本身，宿主会提示）
            return null;
        }
        /// <summary>2026-11-28：给原生日历面板取当前事件源（与 HTTP 端点共用同一套解析）。</summary>
        internal bool TryResolveSourceForPanel(out IPanelEventSource source, out string error, out string hint)
        {
            return TryResolveSource(out source, out error, out hint);
        }

        private async Task<PanelApiResponse> HandleCreateAsync(string body)
        {
            // 2026-11-28：加事件必须留痕 —— 面板"记一笔"没反应时，靠这条日志区分
            // 「后端没装配（no backend）」「日期/标题非法」「写盘失败」三种情况。
            Log.Info("面板加事件：请求 body=" + (body ?? "<空>").Replace("\r", " ").Replace("\n", " "));

            IPanelEventSource source;
            string error, hint;
            if (!TryResolveSource(out source, out error, out hint))
            {
                Log.Warn("面板加事件：事件源未装配 —— " + (error ?? hint ?? "journal_dir 未配置"));
                return Error(200, error ?? hint ?? "journal_dir 未配置");
            }

            string date = ReadJsonString(body, "date");
            string summary = ReadJsonString(body, "summary");
            string calendarId = ReadJsonString(body, "calendarId");

            if (string.IsNullOrWhiteSpace(summary))
            {
                Log.Warn("面板加事件：summary 为空，拒绝");
                return Error(200, "summary 不能为空");
            }

            DateTime parsed;
            if (!MdJournalSource.TryParseDate(date, out parsed))
            {
                Log.Warn("面板加事件：date 非法 —— " + (date ?? "<null>"));
                return Error(200, "date 必须是 yyyy-MM-dd：" + (date ?? "<null>"));
            }

            try
            {
                string uid = await source.CreateAsync(date.Trim(), summary.Trim(), calendarId ?? "journal")
                                           .ConfigureAwait(true);
                Log.Info("面板加事件：成功 uid=" + uid + " date=" + date + " cal=" + (calendarId ?? "journal")
                         + " summary=" + summary);
                return Json(200, "{\"ok\":true,\"uid\":" + JsonString(uid) + "}");
            }
            catch (Exception ex)
            {
                Log.Error("面板加事件：写盘失败 —— " + ex);
                return Error(200, "写入失败：" + ex.Message);
            }
        }

        // ============================================================
        // 事件源装配
        // ============================================================

        /// <summary>
        /// 按配置挑事件源。返回 false 时：
        ///   · <paramref name="error"/> != null ⇒ 配置写错了（caldav 未实现 / 值非法 / 后端建不起来），走 {ok:false}；
        ///   · <paramref name="hint"/> != null   ⇒ 没配置（journal_dir 空 / backend=webdav 但 webdav 缺键），
        ///     走 configured:false + hint，**不建目录、不写文件**。
        /// </summary>
        private bool TryResolveSource(out IPanelEventSource source, out string error, out string hint)
        {
            source = null;
            error = null;
            hint = null;

            IPanelEventSource md;
            IFileStore store;
            if (!TryResolveMdSource(out md, out store, out error, out hint)) return false;

            return TryWrapCalendarSource(md, store, out source, out error, out hint);
        }

        /// <summary>
        /// md 那一半（卡P / P2 / P3 的全部既有逻辑，一字不动）：journal_dir / journal_source /
        /// journal_backend / webdav 四键怎么校验、怎么建 store，都还在这里。
        /// </summary>
        private bool TryResolveMdSource(out IPanelEventSource md, out IFileStore store,
                                        out string error, out string hint)
        {
            md = null;
            store = null;
            error = null;
            hint = null;

            string dir = MdJournalSource.NormalizeDir(Cfg.JournalDir);
            if (dir.Length == 0)                              // 默认关闭
            {
                hint = UnconfiguredHint;
                return false;
            }

            string kind = (Cfg.JournalSource ?? "md").Trim().ToLowerInvariant();
            if (kind.Length == 0) kind = "md";

            if (kind == "caldav")
            {
                error = "journal_source=caldav 未实现（架构 A 待定，本卡只做 md）";
                return false;
            }
            if (kind != "md")
            {
                error = "journal_source 取值非法：" + kind + "（只接受 md / caldav）";
                return false;
            }

            // 卡P3：落盘后端。非法值配置层已 Warn 并回落 local，这里只做防御
            string backend = (Cfg.JournalBackend ?? MdJournalSource.BackendLocal).Trim().ToLowerInvariant();
            if (backend.Length == 0) backend = MdJournalSource.BackendLocal;
            if (backend != MdJournalSource.BackendLocal && backend != MdJournalSource.BackendWebDav)
            {
                error = "journal_backend 取值非法：" + backend + "（只接受 local / webdav）";
                return false;
            }

            // 卡P2：命名 / 正文两个契约开关随配置传给事件源（缺键 = 默认 = 卡P 现状）
            if (backend == MdJournalSource.BackendWebDav)
            {
                return TryResolveWebDavSource(dir, out store, out md, out error, out hint);
            }

            if (Cfg.LocalStore == null)
            {
                error = "本地根不可用（检查 local_root）";
                return false;
            }

            store = Cfg.LocalStore;
            md = new MdJournalSource(store, dir, null,
                                     Cfg.JournalNaming, Cfg.JournalBody,
                                     MdJournalSource.BackendLocal);
            return true;
        }

        /// <summary>
        /// 卡T：把日历层套在 md 源外面（<see cref="PanelCalendarSource"/>）。
        ///   · <c>none</c>（默认）⇒ 原样返回 md 源，面板行为与卡P/P3 逐字节一致；
        ///   · <c>local</c> ⇒ 走注入点 <see cref="LocalCalendarFactory"/>；没注入 = cal 为 null，
        ///     合成源自己退回 md（不缺功能）；
        ///   · <c>caldav</c> ⇒ 用 webdav 的 url/user/password 建 <see cref="CalDavCalendarService"/>；
        ///     三键缺一 ⇒ configured:false + 专门 hint，不假装成功。
        /// </summary>
        private bool TryWrapCalendarSource(IPanelEventSource md, IFileStore store,
                                           out IPanelEventSource source, out string error, out string hint)
        {
            source = md;
            error = null;
            hint = null;

            string backend = QuickNoteConfig.NormalizeCalendarBackend(Cfg.CalendarBackend);
            if (backend == "none") return true;

            string dir = MdJournalSource.NormalizeDir(Cfg.JournalDir);
            string calendarId = (Cfg.CalendarId ?? string.Empty).Trim();

            if (backend == "local")
            {
                // 卡N：先按 calendar_location 校验「ICS 放哪」，缺键一律 configured:false + hint，
                // 绝不偷偷回落本地（会撒错地方，链接与落点又对不上）。
                string location = QuickNoteConfig.NormalizeCalendarLocation(Cfg.CalendarLocation);
                if (location == "webdav")
                {
                    string davUrl = (Cfg.WebDavUrl ?? string.Empty).Trim();
                    string davUser = (Cfg.WebDavUser ?? string.Empty).Trim();
                    string davRoot = (Cfg.WebDavRoot ?? string.Empty).Trim();
                    if (davUrl.Length == 0 || davUser.Length == 0 || davRoot.Length == 0)
                    {
                        hint = LocalCalendarWebDavUnconfiguredHint;
                        return false;
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(Cfg.LocalRootRaw) || Cfg.LocalStore == null)
                    {
                        hint = LocalCalendarRootUnconfiguredHint;
                        return false;
                    }
                }

                // 卡N：calendar_id 空 ⇒ 用 "local"（本机日历库的默认日历目录）
                string localCalendarId = calendarId.Length == 0 ? DefaultLocalCalendarId : calendarId;

                ICalendarService local = null;
                if (LocalCalendarFactory != null)
                {
                    try
                    {
                        local = LocalCalendarFactory(Cfg);
                    }
                    catch (Exception ex)
                    {
                        // 构造失败 / store 抛异常 ⇒ 退回 md 源（不把异常丢给 UI）；口令不进日志
                        Log.Warn("面板后端：本机日历层创建失败（退回 md）：location=" + location
                                 + " dir=" + QuickNoteConfig.NormalizeCalendarDir(Cfg.CalendarDir)
                                 + "：" + ex.Message);
                    }
                }

                if (local != null)
                {
                    // 口令一个字节都不落盘：日志只到位置 / 目录 / 日历 id
                    Log.Info("面板后端：calendar_backend=local location=" + location
                             + " dir=" + QuickNoteConfig.NormalizeCalendarDir(Cfg.CalendarDir)
                             + " calendar=" + localCalendarId);
                }

                source = new PanelCalendarSource(local, localCalendarId, md,
                                                 delegate { return local != null; }, store, dir);
                return true;
            }

            // backend == caldav
            // 2026-11-28：优先用 caldav.* 独立三键；任一为空 ⇒ 回落 webdav.*（兼容只配了 WebDAV 的旧配置）。
            string url = (Cfg.CalDavUrl ?? string.Empty).Trim();
            string user = (Cfg.CalDavUser ?? string.Empty).Trim();
            string password = Cfg.CalDavPassword ?? string.Empty;
            bool caldavOwn = url.Length > 0 && user.Length > 0 && password.Length > 0;
            if (!caldavOwn)
            {
                url = (Cfg.WebDavUrl ?? string.Empty).Trim();
                user = (Cfg.WebDavUser ?? string.Empty).Trim();
                password = Cfg.WebDavPassword ?? string.Empty;
            }

            if (url.Length == 0 || user.Length == 0 || password.Length == 0)
            {
                hint = CalendarUnconfiguredHint;
                return false;
            }

            try
            {
                ICalendarService cal = new CalDavServiceFactory().Create(url, user, password);

                // 2026-11-28：同步日历是**列表**（勾选的都显示），写落到默认日历。
                // 旧配置只有一个 calendar_id：把它当唯一同步项，行为不变。
                IList<string> syncIds = Cfg.CalDavSyncIds;
                Log.Info("面板后端：配置 sync=" + (syncIds == null ? 0 : syncIds.Count) + " 个["
                         + (syncIds == null ? string.Empty : string.Join(",", syncIds)) + "] default="
                         + ((Cfg.CalDavDefaultId ?? string.Empty).Length == 0 ? "<空>" : Cfg.CalDavDefaultId)
                         + " calendar_id=" + (calendarId.Length == 0 ? "<空>" : calendarId));
                string defaultId = (Cfg.CalDavDefaultId ?? string.Empty).Trim();
                if (syncIds != null && syncIds.Count > 0)
                {
                    cal = new MultiCalendarService(cal, syncIds, defaultId);
                    calendarId = defaultId.Length > 0 ? defaultId : syncIds[0];
                    Log.Info("面板后端：同步日历 " + syncIds.Count + " 个（默认写 " + calendarId + "）");
                }
                else if (calendarId.Length == 0)
                {
                    hint = "日历层选了 CalDAV，但没有勾选任何日历（设置 → 日历 → 连接并拉取日历列表）";
                    return false;
                }

                source = new PanelCalendarSource(cal, calendarId, md, delegate { return true; }, store, dir);
                // 口令一个字节都不落盘：日志只到 url / user / 日历 id
                Log.Info("面板后端：calendar_backend=caldav(" + (caldavOwn ? "caldav.*" : "webdav.*回落") + ") url=" + url + " user=" + user
                         + " calendar=" + (calendarId.Length == 0 ? "journal" : calendarId));
                return true;
            }
            catch (Exception ex)
            {
                error = "CalDAV 日历层创建失败（" + url + "）：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 卡P3：webdav 后端。url / user / root 缺一 ⇒ configured:false + hint，
        /// **不回落本地**（否则文件会撒错地方，链接与落点又对不上）。
        /// 日志只出现 url 与 user，口令一个字节都不落盘。
        /// </summary>
        private bool TryResolveWebDavSource(string dir, out IFileStore store, out IPanelEventSource source,
                                            out string error, out string hint)
        {
            store = null;
            source = null;
            error = null;
            hint = null;

            string url = (Cfg.WebDavUrl ?? string.Empty).Trim();
            string user = (Cfg.WebDavUser ?? string.Empty).Trim();
            string root = (Cfg.WebDavRoot ?? string.Empty).Trim();

            if (url.Length == 0 || user.Length == 0 || root.Length == 0)
            {
                hint = WebDavUnconfiguredHint;
                return false;
            }

            try
            {
                IFileStore webdavStore = new FileStoreFactory()
                    .CreateWebDav(url, user, Cfg.WebDavPassword ?? string.Empty, root);
                store = webdavStore;

                source = new MdJournalSource(webdavStore, dir, BuildLinkBase(dir),
                                             Cfg.JournalNaming, Cfg.JournalBody,
                                             MdJournalSource.BackendWebDav);
                Log.Info("面板后端：journal_backend=webdav url=" + url + " user=" + user
                         + " root=" + root + " dir=" + dir);
                return true;
            }
            catch (Exception ex)
            {
                // ex.Message 里只有 url / 路径，不含口令（WebDavClientTransport 的校验文案如此）
                error = "WebDAV 后端创建失败（" + url + "）：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 链接前缀 = webdav.url + / + webdav.root + / + journal_dir（设计稿 §2「直接拼，不加新字段」）。
        /// 只有 backend=webdav 会用到它（那时 url/root 已校验过，拼得出来）；返回 null 时
        /// MdJournalSource 会整行省略链接，不写假链接。
        /// </summary>
        private string BuildLinkBase(string dir)
        {
            string url = (Cfg.WebDavUrl ?? string.Empty).Trim();
            string root = (Cfg.WebDavRoot ?? string.Empty).Trim();
            if (url.Length == 0 || root.Length == 0) return null;

            return url.TrimEnd('/') + "/" + root.Trim('/') + "/" + dir;
        }

        // ============================================================
        // JSON（手写，够用就好：不引 JSON 库，net48 上少一层依赖）
        // ============================================================

        private static string BuildBootstrapJson(string today, PanelQueryResult result)
        {
            var sb = new StringBuilder();
            sb.Append("{\"ok\":true,\"configured\":").Append(result.Configured ? "true" : "false");
            sb.Append(",\"today\":").Append(JsonString(today));

            sb.Append(",\"events\":[");
            for (int i = 0; i < result.Events.Count; i++)
            {
                PanelEventItem e = result.Events[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"uid\":").Append(JsonString(e.Uid))
                  .Append(",\"calendarId\":").Append(JsonString(e.CalendarId ?? "journal"))
                  .Append(",\"summary\":").Append(JsonString(e.Summary))
                  .Append(",\"date\":").Append(JsonString(e.Date))
                  .Append(",\"allDay\":").Append(e.AllDay ? "true" : "false")
                  .Append(",\"start\":").Append(JsonString(e.Start));
                // 卡T：只有日历层参与时才带 binding（calendar_backend=none 时 JSON 与卡P/P3 逐字节一致）
                string binding = e.Binding;
                if (binding != null) sb.Append(",\"binding\":").Append(JsonString(binding));
                sb.Append('}');
            }
            sb.Append(']');

            sb.Append(",\"dots\":{");
            var dates = new List<string>(result.Dots.Keys);
            dates.Sort(StringComparer.Ordinal);
            for (int i = 0; i < dates.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(JsonString(dates[i])).Append(':')
                  .Append(result.Dots[dates[i]].ToString(CultureInfo.InvariantCulture));
            }
            sb.Append('}');

            sb.Append(",\"calendars\":[");
            for (int i = 0; i < result.Calendars.Count; i++)
            {
                PanelCalendar c = result.Calendars[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":").Append(JsonString(c.Id))
                  .Append(",\"name\":").Append(JsonString(c.Name))
                  .Append('}');
            }
            sb.Append("]}");

            return sb.ToString();
        }

        private static PanelApiResponse Json(int status, string body)
        {
            return new PanelApiResponse
            {
                StatusCode = status,
                ReasonPhrase = ReasonOf(status),
                Body = body ?? string.Empty
            };
        }

        private static PanelApiResponse Error(int status, string message)
        {
            return Json(status, "{\"ok\":false,\"error\":" + JsonString(message) + "}");
        }

        private static string ReasonOf(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                default: return "Internal Server Error";
            }
        }

        internal static string JsonString(string value)
        {
            if (value == null) return "null";

            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < (char)0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>从 JSON 文本里取一个字符串字段（取不到返回 null）。</summary>
        internal static string ReadJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return null;
            if (json.IndexOf("\"" + key + "\"", StringComparison.Ordinal) < 0) return null;

            Match match = JsonStringPattern.Match(json);
            while (match.Success)
            {
                if (string.Equals(match.Groups[1].Value, key, StringComparison.Ordinal))
                {
                    return UnescapeJson(match.Groups[2].Value);
                }
                match = match.NextMatch();
            }
            return null;
        }

        internal static string UnescapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return value ?? string.Empty;
            if (value.IndexOf('\\') < 0) return value;

            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c != '\\' || i == value.Length - 1)
                {
                    sb.Append(c);
                    continue;
                }

                char n = value[++i];
                switch (n)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        {
                            int code;
                            if (i + 4 < value.Length
                                && int.TryParse(value.Substring(i + 1, 4), NumberStyles.HexNumber,
                                                CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        }
                    default: sb.Append(n); break;
                }
            }
            return sb.ToString();
        }

        internal static string QueryValue(string query, string key)
        {
            string q = (query ?? string.Empty).Trim();
            if (q.StartsWith("?", StringComparison.Ordinal)) q = q.Substring(1);

            string[] parts = q.Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0) continue;

                int eq = part.IndexOf('=');
                string name = eq < 0 ? part : part.Substring(0, eq);
                if (!string.Equals(Uri.UnescapeDataString(name), key, StringComparison.OrdinalIgnoreCase)) continue;

                return eq < 0 ? string.Empty : Uri.UnescapeDataString(part.Substring(eq + 1));
            }
            return null;
        }

        private static string TodayText()
        {
            return DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // ============================================================
        // WebView2 接线（薄转发）
        // ============================================================

        /// <summary>把面板后端挂到 CoreWebView2。必须在面板导航之前调用。</summary>
        public void Attach(CoreWebView2 core)
        {
            if (core == null)
            {
                Log.Info("面板后端：原生日历视图没有 WebView2，跳过 bridge 挂载（正常，非错误）");
                return;
            }
            if (_attached && ReferenceEquals(_core, core)) return;

            try
            {
                _core = core;
                core.AddWebResourceRequestedFilter(FilterPattern, CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += OnWebResourceRequested;
                _attached = true;
                Log.Info("面板后端已挂载：" + FilterPattern);
            }
            catch (Exception ex)
            {
                Log.Error("面板后端挂载失败：" + ex);
            }
        }

        /// <summary>判断这条 URL 是不是面板后端（selftest 也用）。</summary>
        internal static bool IsPanelApiUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            return url.IndexOf("/api/panel/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private async void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            CoreWebView2Deferral deferral = null;
            try
            {
                string url = e.Request == null ? null : e.Request.Uri;
                if (!IsPanelApiUrl(url)) return;
                if (_core == null) return;

                deferral = e.GetDeferral();

                string method = e.Request.Method ?? "GET";
                string body = ReadRequestBody(e.Request.Content);
                PanelApiResponse response = await HandleCore(method, url, body).ConfigureAwait(true);

                e.Response = CreateResponse(response);
            }
            catch (Exception ex)
            {
                Log.Error("面板请求处理异常（回 500）：" + ex);
                try
                {
                    e.Response = CreateResponse(Error(500, ex.Message));
                }
                catch (Exception inner)
                {
                    Log.Error("面板请求 500 兜底也失败：" + inner.Message);
                }
            }
            finally
            {
                if (deferral != null)
                {
                    try { deferral.Complete(); } catch { }
                }
            }
        }

        private CoreWebView2WebResourceResponse CreateResponse(PanelApiResponse response)
        {
            var headers = new StringBuilder();
            headers.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
            headers.Append("Cache-Control: no-store\r\n");
            // 面板页是 NavigateToString 的（origin=null），fetch 属于跨域 ⇒ 必须放行
            headers.Append("Access-Control-Allow-Origin: *\r\n");
            if (response.IsPreflight)
            {
                headers.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
                headers.Append("Access-Control-Allow-Headers: content-type\r\n");
                headers.Append("Access-Control-Max-Age: 600\r\n");
            }

            byte[] bytes = Encoding.UTF8.GetBytes(response.Body ?? string.Empty);
            var stream = new MemoryStream(bytes, false);
            return _core.Environment.CreateWebResourceResponse(
                stream, response.StatusCode, response.ReasonPhrase, headers.ToString());
        }

        private static string ReadRequestBody(Stream content)
        {
            if (content == null) return null;

            try
            {
                if (content.CanSeek) content.Position = 0;
                using (var reader = new StreamReader(content, Encoding.UTF8, true, 1024, true))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("面板请求体读取失败：" + ex.Message);
                return null;
            }
        }
    }
}
