using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CalDavService;
using FileStore;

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
    /// 日历面板的后端（卡P）。原来是「WebView2 拦截 /api/panel/* 就地应答」，面板改原生绘制后
    /// **HTTP 外壳已经不需要** —— 现在它只剩两块活的用途：
    ///   ① <see cref="TryResolveSourceForPanel"/>：给原生日历视图挑数据源（本地 md / 远端）；
    ///   ② <see cref="HandleCore"/>：纯函数入口，/api/panel/* 的语义在 selftest 里仍逐条断言。
    ///
    ///   GET  /api/panel/bootstrap?from=YYYY-MM-DD&amp;to=YYYY-MM-DD
    ///   POST /api/panel/event   {calendarId, summary, date, allDay, start}
    ///   POST /api/panel/bind    {date, kind, path?, url?, label?}   （卡P-bindings）
    ///   POST /api/panel/unbind  {date, path?, url?}                 （卡P-bindings）
    ///   POST /api/panel/daily-note {date}                           （卡P-bindings）
    ///
    /// 设计要点：
    ///   · <see cref="HandleCore"/> 是**纯入口**（不碰 UI 线程、不碰任何浏览器对象），selftest 直接调它；
    ///     卡S 把 WebView2 那层薄转发（Attach/OnWebResourceRequested/CreateResponse）整段删掉了。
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

        /// <summary>面板页的虚拟 origin（历史遗留：原 WebView2 拦截用的 URL 前缀，现在只作链接拼装基准）。</summary>
        internal const string PanelOrigin = "https://quicknote.invalid";

        internal const string UnconfiguredHint = "日历后端未启用（未配置 journal_dir）";

        /// <summary>卡P3：backend=webdav 但 url/user/root 缺一 —— 明确报错，绝不静默回落本地。</summary>
        internal const string WebDavUnconfiguredHint = "journal_backend=webdav，但 WebDAV 未配置（未启用）";

        /// <summary>卡T：calendar_backend=caldav 但 url/user/password 缺一 —— configured:false + 这句。</summary>
        internal const string CalendarUnconfiguredHint = "calendar_backend=caldav，但 CalDAV 未配置（未启用）";

        /// <summary>
        /// 卡P-bindings：journal_source=caldav 但 CalDAV 三键缺一 —— configured:false + 这句。
        /// 与"配齐了但还没实现"必须分开报：前者是用户没配，后者是架构还没做，混成一句会误导。
        /// </summary>
        internal const string JournalCalDavUnconfiguredHint = "journal_source=caldav，但 CalDAV 未配置（未启用）";

        /// <summary>
        /// 卡N：calendar_backend=local + calendar_location=webdav，但 webdav 的 url/user/root 缺一。
        /// 明确报错，**绝不偷偷回落本地**（否则 ICS 会撒在错误的位置）。
        /// </summary>
        internal const string LocalCalendarWebDavUnconfiguredHint =
            "calendar_backend=local+webdav，但 WebDAV 未配置（未启用）";

        /// <summary>卡F3：calendar_backend=local + calendar_location=local，但本地日历目录未配置（未启用）。</summary>
        internal const string LocalCalendarRootUnconfiguredHint =
            "calendar_backend=local，但本地日历目录未配置（未启用）";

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

            string calendarDir;
            IFileStore localStore;
            if (!LocalSavePaths.TryResolveCalendarLocal(config, out localStore, out calendarDir))
            {
                throw new InvalidOperationException("calendar_location=local 但本地日历目录未配置（未启用）");
            }
            return LocalCal.LocalCalServiceFactory.Create(localStore);
        }

        private static readonly Regex JsonStringPattern =
            new Regex("\"([^\"\\\\]+)\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.Compiled);

        // 2026-11-28（真机 bug）：这里原来持有的是**启动那一刻的配置快照**（AppShell 里 QuickNoteConfig.Load()），
        // 而设置窗改的是 EditorWindow 自己那份并写盘 —— 两份实例不同步，于是「设置里 CalDAV 明明拉到了 7 个日历，
        // 面板却回落到 webdav.*（63505）报『日历不存在: bfkrxg』」。改成每次用时现取当前配置。
        private readonly Func<QuickNoteConfig> _configSource;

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

                // 卡P-bindings：一天绑多个 md 的读写端点（事件来源与绑定并列、互不覆盖）
                if (path.EndsWith("/api/panel/bind", StringComparison.OrdinalIgnoreCase))
                {
                    if (verb != "POST") return Error(405, "该端点只接受 POST");
                    return HandleBind(body);
                }

                if (path.EndsWith("/api/panel/unbind", StringComparison.OrdinalIgnoreCase))
                {
                    if (verb != "POST") return Error(405, "该端点只接受 POST");
                    return HandleUnbind(body);
                }

                if (path.EndsWith("/api/panel/daily-note", StringComparison.OrdinalIgnoreCase))
                {
                    if (verb != "POST") return Error(405, "该端点只接受 POST");
                    return await HandleDailyNoteAsync(body).ConfigureAwait(true);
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
                // 卡P-bindings：这里**不读** bindings.json（未配置场景要求它的 mtime 一个字节都不变），
                // docs 给空对象保持响应形状稳定。
                return Json(200,
                    "{\"ok\":true,\"configured\":false,\"today\":" + JsonString(today)
                    + ",\"events\":[],\"dots\":{},\"calendars\":[]"
                    + ",\"docs\":{}"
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
                if (result.Docs == null)
                {
                    // calendar_backend=none 时事件源不认绑定表 —— 由后端补，保证 docs 恒在。
                    result.Docs = ReadDocs(from, to);
                }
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

            string dir = LocalSavePaths.JournalRelativeDir(Cfg);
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

            // 卡Q：时间段（可选）。缺省 = 全天（-1）；只给 startMin 时结束按 +60 兜底。
            int startMin = ReadJsonInt(body, "startMin", EventTime.AllDayMinute);
            int endMin = ReadJsonInt(body, "endMin", EventTime.AllDayMinute);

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
                string uid;
                IPanelTimedEventSource timed = source as IPanelTimedEventSource;
                if (timed != null)
                {
                    uid = await timed.CreateAsync(date.Trim(), summary.Trim(), calendarId ?? "journal",
                                                  startMin, endMin).ConfigureAwait(true);
                }
                else
                {
                    // 纯 md 源：没有时间段概念，按全天（与卡P 行为逐字节一致）
                    uid = await source.CreateAsync(date.Trim(), summary.Trim(), calendarId ?? "journal")
                                       .ConfigureAwait(true);
                }
                Log.Info("面板加事件：成功 uid=" + uid + " date=" + date + " cal=" + (calendarId ?? "journal")
                         + " startMin=" + startMin + " endMin=" + endMin + " summary=" + summary);
                return Json(200, "{\"ok\":true,\"uid\":" + JsonString(uid) + "}");
            }
            catch (Exception ex)
            {
                Log.Error("面板加事件：写盘失败 —— " + ex);
                return Error(200, "写入失败：" + ex.Message);
            }
        }

        // ============================================================
        // 卡P-bindings：一天绑多个 md（data\bindings.json）
        //
        //   POST /api/panel/bind        {date, kind, path?, url?, label?} → {ok:true, count}
        //   POST /api/panel/unbind      {date, path?, url?}               → {ok:true, removed}
        //   POST /api/panel/daily-note  {date}                            → {ok:true, path}
        //
        // 未配置（journal_dir 空 / backend 缺键）⇒ {ok:false} + hint，**一个字节都不写 bindings.json**。
        // ============================================================

        /// <summary>当前配置的绑定表。<c>DataDir</c> 与 quicknote_config.json 同目录（默认 &lt;exe&gt;\data）。</summary>
        private DayBindingStore BindingsStore()
        {
            QuickNoteConfig cfg = Cfg;
            if (cfg == null) return null;
            string dataDir = cfg.DataDir;
            return string.IsNullOrEmpty(dataDir) ? null : new DayBindingStore(dataDir);
        }

        /// <summary>读 [from,to] 的 docs（只读，不建文件）。</summary>
        private Dictionary<string, List<DayDoc>> ReadDocs(DateTime from, DateTime to)
        {
            var empty = new Dictionary<string, List<DayDoc>>(StringComparer.Ordinal);
            DayBindingStore store = BindingsStore();
            return store == null ? empty : store.ReadRange(from, to);
        }

        /// <summary>卡Q：journal_naming=day 时 md 文件名是 <c>&lt;date&gt;.md</c>（决定事件指向哪个 md）。</summary>
        private bool IsDayNaming()
        {
            return string.Equals(QuickNoteConfig.NormalizeJournalNaming(Cfg == null ? null : Cfg.JournalNaming),
                                 "day", StringComparison.Ordinal);
        }

        /// <summary>
        /// 由当前 WebDAV 配置拼绝对链接（url + root + 相对路径）；缺键返回 null（不写假链接）。
        /// 卡Q：一律走 <see cref="DayBindingStore.MakeEventUrl"/> —— 与写进日历事件的是同一个构造点。
        /// </summary>
        private string BuildWebDavUrl(string relativePath)
        {
            return EventUrl(relativePath);
        }

        /// <summary>卡Q：当前配置下的绝对链接前缀（含 dav 根；解析不出来时是 null）。</summary>
        internal string LinkBase
        {
            get { return ResolveLinkBase(Cfg); }
        }

        /// <summary>卡Q：store 相对路径 → 写进日历事件的完整绝对 URL（单点构造）。</summary>
        internal string EventUrl(string relativePath)
        {
            return DayBindingStore.MakeEventUrl(LinkBase, relativePath);
        }

        /// <summary>
        /// 卡Q：静态版本（编辑器「绑定到日期」与端点共用同一个构造点）。
        /// </summary>
        internal static string EventUrlFor(QuickNoteConfig config, string relativePath)
        {
            return DayBindingStore.MakeEventUrl(ResolveLinkBase(config), relativePath);
        }

        /// <summary>
        /// 链接前缀：优先 <c>calendar_link_base</c>；没填则回退到 WebDAV 地址（2026-12-01 改）。
        /// 
        /// 旧实现只认 calendar_link_base，理由是「群晖 CalDAV 与 WebDAV 端口不同，借用一定错」。
        /// 但链接指向的是 **md 文件**（住在 WebDAV 上），不是日历界面 —— 用 WebDAV 的
        /// host:port 从语义上才是对的。留空的实际后果是事件里只有相对路径，手机上点不开
        /// （2026-12-01 用户实测），所以改为：显式配置优先、WebDAV 兜底。
        /// 两者都没有 ⇒ 返回 null ⇒ 事件里退回相对路径。
        /// </summary>
        internal static string ResolveLinkBase(QuickNoteConfig config)
        {
            if (config == null) return null;

            string root = (config.WebDavRoot ?? string.Empty).Trim();

            string explicitBase = (config.CalendarLinkBase ?? string.Empty).Trim();
            if (explicitBase.Length > 0) return DayBindingStore.ComposeLinkBase(explicitBase, root);

            string davUrl = (config.WebDavUrl ?? string.Empty).Trim();
            if (davUrl.Length > 0 && DayBindingStore.IsAbsoluteHttpUrl(davUrl))
            {
                return DayBindingStore.ComposeLinkBase(davUrl, root);
            }

            return null;
        }

        private PanelApiResponse HandleBind(string body)
        {
            DateTime day;
            string date = ReadJsonString(body, "date");
            if (!MdJournalSource.TryParseDate(date, out day))
            {
                return Error(200, "date 必须是 yyyy-MM-dd：" + (date ?? "<null>"));
            }

            string kindRaw = ReadJsonString(body, "kind");
            string kind = DayDoc.NormalizeKind(kindRaw);
            if (kind == null)
            {
                return Error(200, "kind 只接受 local / dav / url：" + (kindRaw ?? "<null>"));
            }

            string path = (ReadJsonString(body, "path") ?? string.Empty).Trim();
            string url = (ReadJsonString(body, "url") ?? string.Empty).Trim();
            string label = (ReadJsonString(body, "label") ?? string.Empty).Trim();

            if (kind == DayDoc.KindUrl)
            {
                if (url.Length == 0) return Error(200, "kind=url 需要 url");
                path = string.Empty;
            }
            else
            {
                if (path.Length == 0) return Error(200, "kind=" + kind + " 需要 path");
                if (kind == DayDoc.KindDav)
                {
                    // 没显式给 url 就用 calendar_link_base 拼；两者都没有 ⇒ 只存 path（url 留空）
                    // —— 事件链接前缀独立配置，绝不借 WebDAV 地址充数。
                    url = url.Length > 0 ? url : BuildWebDavUrl(path);
                    if (url != null && url.Length > 0 && url.IndexOf("://", StringComparison.Ordinal) < 0)
                    {
                        return Error(200, "kind=dav 的 url 必须是完整绝对地址：" + url);
                    }
                }
                else
                {
                    url = string.Empty;
                }
            }

            IPanelEventSource ignored;
            IFileStore store;
            string error, hint;
            if (!TryResolveMdSource(out ignored, out store, out error, out hint))
            {
                Log.Warn("面板绑定：未配置，未写 bindings.json —— " + (error ?? hint ?? UnconfiguredHint));
                return Error(200, error ?? hint ?? UnconfiguredHint);
            }

            DayBindingStore bindings = BindingsStore();
            if (bindings == null) return Error(500, "数据目录不可用（data）");

            var doc = new DayDoc
            {
                Kind = kind,
                Path = path.Length == 0 ? null : path,
                Url = url.Length == 0 ? null : url,
                Label = label.Length == 0 ? null : label
            };

            int count;
            try
            {
                count = bindings.Bind(date.Trim(), doc);
            }
            catch (Exception ex)
            {
                Log.Error("面板绑定：写入失败 " + bindings.FilePath + "：" + ex);
                return Error(500, "绑定失败：" + ex.Message);
            }

            Log.Info("面板绑定：date=" + date + " kind=" + kind + " path=" + (doc.Path ?? "-")
                     + " url=" + (doc.Url ?? "-") + " count=" + count);
            return Json(200, "{\"ok\":true,\"count\":" + count.ToString(CultureInfo.InvariantCulture) + "}");
        }

        private PanelApiResponse HandleUnbind(string body)
        {
            DateTime day;
            string date = ReadJsonString(body, "date");
            if (!MdJournalSource.TryParseDate(date, out day))
            {
                return Error(200, "date 必须是 yyyy-MM-dd：" + (date ?? "<null>"));
            }

            string path = (ReadJsonString(body, "path") ?? string.Empty).Trim();
            string url = (ReadJsonString(body, "url") ?? string.Empty).Trim();
            if (path.Length == 0 && url.Length == 0)
            {
                return Error(200, "path 或 url 至少给一个");
            }

            IPanelEventSource ignored;
            IFileStore store;
            string error, hint;
            if (!TryResolveMdSource(out ignored, out store, out error, out hint))
            {
                Log.Warn("面板解绑：未配置，未写 bindings.json —— " + (error ?? hint ?? UnconfiguredHint));
                return Error(200, error ?? hint ?? UnconfiguredHint);
            }

            DayBindingStore bindings = BindingsStore();
            if (bindings == null) return Error(500, "数据目录不可用（data）");

            int removed;
            try
            {
                removed = bindings.Unbind(date.Trim(), path.Length == 0 ? null : path,
                                          url.Length == 0 ? null : url);
            }
            catch (Exception ex)
            {
                Log.Error("面板解绑：写入失败 " + bindings.FilePath + "：" + ex);
                return Error(500, "解绑失败：" + ex.Message);
            }

            Log.Info("面板解绑：date=" + date + " path=" + (path.Length == 0 ? "-" : path)
                     + " url=" + (url.Length == 0 ? "-" : url) + " removed=" + removed);
            return Json(200, "{\"ok\":true,\"removed\":" + removed.ToString(CultureInfo.InvariantCulture) + "}");
        }

        /// <summary>
        /// 「一天一篇日记 md」：生成 <c>&lt;journal_dir&gt;/&lt;date&gt;.md</c>（已存在直接复用），
        /// 并自动 bind 到这一天。生成走 <see cref="DailyNoteService"/>（日记模板 config.diary_template）。
        /// </summary>
        private async Task<PanelApiResponse> HandleDailyNoteAsync(string body)
        {
            DateTime day;
            string date = ReadJsonString(body, "date");
            if (!MdJournalSource.TryParseDate(date, out day))
            {
                return Error(200, "date 必须是 yyyy-MM-dd：" + (date ?? "<null>"));
            }

            IPanelEventSource ignored;
            IFileStore store;
            string error, hint;
            if (!TryResolveMdSource(out ignored, out store, out error, out hint))
            {
                Log.Warn("面板日记：未配置，未写 bindings.json —— " + (error ?? hint ?? UnconfiguredHint));
                return Error(200, error ?? hint ?? UnconfiguredHint);
            }

            DayBindingStore bindings = BindingsStore();
            if (bindings == null) return Error(500, "数据目录不可用（data）");

            string journalDir = LocalSavePaths.JournalRelativeDir(Cfg);
            string dayText = date.Trim();

            DailyNoteResult note;
            try
            {
                // 日记用自己的模板（diary_template），不复用追加模板 template —— 见 DailyNoteService 注释。
                note = await DailyNoteService.EnsureAsync(store, journalDir, dayText, Cfg.DiaryTemplate, day)
                                            .ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error("面板日记：生成失败 date=" + dayText + " dir=" + journalDir + "：" + ex);
                return Error(200, "生成失败：" + ex.Message);
            }

            string backend = (Cfg.JournalBackend ?? MdJournalSource.BackendLocal).Trim().ToLowerInvariant();
            bool dav = backend == MdJournalSource.BackendWebDav;

            var doc = new DayDoc
            {
                Kind = dav ? DayDoc.KindDav : DayDoc.KindLocal,
                Path = note.Path,
                Url = dav ? BuildWebDavUrl(note.Path) : null,
                Label = DayDoc.DefaultLabel(dav ? DayDoc.KindDav : DayDoc.KindLocal, note.Path, null)
            };

            try
            {
                int count = bindings.Bind(dayText, doc);
                Log.Info("面板日记：date=" + dayText + " path=" + note.Path
                         + " created=" + note.Created + " count=" + count);
            }
            catch (Exception ex)
            {
                // 文件已生成、绑定失败：返回 ok 不现实（面板要跳这个文件），报错但文件保留
                Log.Error("面板日记：文件已生成但绑定失败 " + note.Path + "：" + ex);
                return Error(500, "日记已生成但绑定失败：" + ex.Message);
            }

            return Json(200, "{\"ok\":true,\"path\":" + JsonString(note.Path) + "}");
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
                // 卡P-bindings：caldav 当**事件来源**还没实现；但"没配"必须回 configured:false + hint，
                // 不能和"配了但没做"混成一句 —— 前者用户可以自己修，后者只能等架构定稿。
                // 两种都不回落本地 / md（历史明令），也都不碰 bindings.json。
                string calUrl = (Cfg.CalDavUrl ?? string.Empty).Trim();
                string calUser = (Cfg.CalDavUser ?? string.Empty).Trim();
                string calPassword = Cfg.CalDavPassword ?? string.Empty;
                if (calUrl.Length == 0 || calUser.Length == 0 || calPassword.Length == 0)
                {
                    calUrl = (Cfg.WebDavUrl ?? string.Empty).Trim();
                    calUser = (Cfg.WebDavUser ?? string.Empty).Trim();
                    calPassword = Cfg.WebDavPassword ?? string.Empty;
                }

                if (calUrl.Length == 0 || calUser.Length == 0 || calPassword.Length == 0)
                {
                    hint = JournalCalDavUnconfiguredHint;
                    return false;
                }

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

            IFileStore localStore;
            string localRelDir, localBackend;
            if (!LocalSavePaths.TryResolveJournal(Cfg, out localStore, out localRelDir, out localBackend)
                || localStore == null || !string.Equals(localBackend, MdJournalSource.BackendLocal, StringComparison.OrdinalIgnoreCase))
            {
                hint = UnconfiguredHint;
                return false;
            }

            store = localStore;
            md = new MdJournalSource(store, localRelDir, null,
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

            string dir = LocalSavePaths.JournalRelativeDir(Cfg);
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
                    IFileStore calStore;
                    string calDirText;
                    if (!LocalSavePaths.TryResolveCalendarLocal(Cfg, out calStore, out calDirText))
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

                var mergedLocal = new PanelCalendarSource(local, localCalendarId, md,
                                                          delegate { return local != null; }, store, dir);
                mergedLocal.Bindings = BindingsStore();   // 卡P-bindings：docs 与 events 并列
                mergedLocal.LinkBase = LinkBase;          // 卡Q：事件 DESCRIPTION 的绝对链接前缀
                mergedLocal.DayMode = IsDayNaming();      // 卡Q：事件指向哪个 md（event / day 口径）
                source = mergedLocal;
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

                var mergedCalDav = new PanelCalendarSource(cal, calendarId, md, delegate { return true; }, store, dir);
                mergedCalDav.Bindings = BindingsStore();   // 卡P-bindings：docs 与 events 并列
                mergedCalDav.LinkBase = LinkBase;          // 卡Q：事件 DESCRIPTION 的绝对链接前缀
                mergedCalDav.DayMode = IsDayNaming();      // 卡Q：事件指向哪个 md（event / day 口径）
                source = mergedCalDav;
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

        private string BuildBootstrapJson(string today, PanelQueryResult result)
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
                  .Append(",\"start\":").Append(JsonString(e.Start))
                  // 卡Q：当天分钟制（-1 = 全天）。旧字段 start/allDay 原样保留，前端可继续只认它们。
                  .Append(",\"startMin\":").Append(e.StartMin.ToString(CultureInfo.InvariantCulture))
                  .Append(",\"endMin\":").Append(e.EndMin.ToString(CultureInfo.InvariantCulture));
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
            sb.Append(']');

            // 卡P-bindings：docs 与 events 并列（旧字段一个不动，新字段追加在最后）
            AppendDocsJson(sb, result.Docs);
            sb.Append('}');

            return sb.ToString();
        }

        /// <summary>
        /// <c>"docs": {"日期": [{kind, path?, url?, label}]}</c>。
        /// <c>dav</c> 条目的 url 在这里**按当前配置重建**（配置变了立即生效，不改写文件）。
        /// 顺便按天算一次日期级状态（has-docs / docs-missing / no-docs）写进日志 ——
        /// 这是 <see cref="PimBinding.ClassifyDay"/> 的唯一消费者，也是下一张渲染卡的取数口。
        /// </summary>
        private void AppendDocsJson(StringBuilder sb, Dictionary<string, List<DayDoc>> docs)
        {
            sb.Append(",\"docs\":{");
            if (docs != null && docs.Count > 0)
            {
                var dates = new List<string>(docs.Keys);
                dates.Sort(StringComparer.Ordinal);

                bool firstDate = true;
                for (int i = 0; i < dates.Count; i++)
                {
                    List<DayDoc> list = docs[dates[i]];
                    if (list == null || list.Count == 0) continue;

                    if (!firstDate) sb.Append(',');
                    firstDate = false;

                    sb.Append(JsonString(dates[i])).Append(":[");
                    for (int j = 0; j < list.Count; j++)
                    {
                        if (j > 0) sb.Append(',');
                        AppendDocJson(sb, list[j]);
                    }
                    sb.Append(']');

                    LogDocsState(dates[i], list);
                }
            }
            sb.Append('}');
        }

        private void AppendDocJson(StringBuilder sb, DayDoc doc)
        {
            string kind = DayDoc.NormalizeKind(doc.Kind) ?? DayDoc.KindLocal;
            sb.Append("{\"kind\":").Append(JsonString(kind));

            if (!string.IsNullOrEmpty(doc.Path))
            {
                sb.Append(",\"path\":").Append(JsonString(doc.Path));
            }

            string url = doc.Url;
            if (kind == DayDoc.KindDav)
            {
                string rebuilt = BuildWebDavUrl(doc.Path);
                if (rebuilt != null) url = rebuilt;
            }
            if (!string.IsNullOrEmpty(url))
            {
                sb.Append(",\"url\":").Append(JsonString(url));
            }

            string label = string.IsNullOrEmpty(doc.Label)
                ? DayDoc.DefaultLabel(kind, doc.Path, url)
                : doc.Label;
            sb.Append(",\"label\":").Append(JsonString(label)).Append('}');
        }

        /// <summary>日期级状态：local docs 按本地路径验存在（绝对路径直接用；旧相对路径用 legacy 根）；dav / url 不做存在性校验（不做网络探测）。</summary>
        private void LogDocsState(string date, List<DayDoc> docs)
        {
            string localRoot = Cfg == null ? null : Cfg.LocalRoot;
            int existing = 0;

            for (int i = 0; i < docs.Count; i++)
            {
                DayDoc doc = docs[i];
                if (DayDoc.NormalizeKind(doc.Kind) != DayDoc.KindLocal)
                {
                    existing++;   // 远端 / 外部链接：不计入 missing
                    continue;
                }
                if (string.IsNullOrEmpty(localRoot) || string.IsNullOrEmpty(doc.Path)) continue;

                try
                {
                    if (File.Exists(Path.Combine(localRoot, doc.Path.Replace('/', Path.DirectorySeparatorChar))))
                    {
                        existing++;
                    }
                }
                catch (Exception) { }
            }

            BindingState state = PimBinding.ClassifyDay(docs.Count, existing);
            Log.Info("面板 docs：" + date + " n=" + docs.Count + " state=" + PimBinding.TextOf(state));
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

        /// <summary>卡Q：从 JSON 文本里取一个整数字段（取不到 / 不是整数 ⇒ <paramref name="fallback"/>）。</summary>
        internal static int ReadJsonInt(string json, string key, int fallback)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return fallback;

            Match match = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?[0-9]+)");
            if (!match.Success) return fallback;

            int value;
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return fallback;
            }
            return value;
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
        // 卡S：WebView2 接线（Attach / OnWebResourceRequested / CreateResponse / ReadRequestBody）
        // 已整段删除 —— 面板自 2026-11-28 起是 WPF 原生绘制，宿主永远传 null core，
        // 挂不上任何请求拦截，只会在日志里留一条「跳过挂载」。HandleCore 仍是纯入口，selftest 直接调。
    }
}
