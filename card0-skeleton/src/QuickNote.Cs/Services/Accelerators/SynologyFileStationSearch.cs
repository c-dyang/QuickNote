// ============================================================
// QuickNote.Cs · 群晖 File Station 加速层（卡Z，默认不启用）
//
// 只走 SYNO.FileStation.Search / List，不走 SYNO.Finder.*（Universal Search 的索引在本机是空库，
// success=true + 零结果，不可据此判断可用性 —— 2026-11-29 实测，见定稿文档第一节）。
//
// 参数约定（2026-11-29 于本机 MiniServer / DSM 7.4.1 实测；下一个人别重踩）：
//   1. 必须 form-encoded；JSON body 一律返回 code 101。
//   2. Search.list 的 taskid 不能带引号（带引号 5s 后 code 600）。官方文档示例恰好是带引号的。
//   3. Search.list 的 limit 默认 0 = 一条不返回；List.list 的 limit 默认 0 = 全部。语义相反。
//   4. pattern 是大小写不敏感 glob；不含通配符时服务端会自动前后补 * ⇒ 用户关键词必须先把
//      * ? , [ ] 转义成字面量，再拼成 *escaped*，不能直接当表达式用。
//   5. 分页只用 limit/offset；不要用 -1 一次拉回几万条再本地丢。
//   6. 拿到 taskid 即进入清理责任范围：正常完成 clean；超时/取消先 stop 再 clean；
//      清理失败只记日志，不得掩盖原错误。
//   7. 空结果不等于成功：必须区分「成功无命中 / 成功有结果 / task 无效或消失 /
//      API 错误 / 超时或取消」。list 返回 finished=true 但无 total/files 不算成功。
//   8. folder_path 与返回 path 都以共享文件夹为起点，不等于 QuickNote 的 WebDAV 相对路径；
//      必须对远端根做映射 + 前缀校验，根以外一律丢弃。
//   9. 2026-11-29 修设计错：入口地址只能是 remote_search.nas_api_base（DSM 管理入口，5000/5001），
//      **绝不能拿 webdav.url 当 base** —— WebDAV 监听器（常 5005/5006）与 DSM WebAPI 是两套独立服务，
//      请求打到 WebDAV 上必然 401。发现失败就直接失败并给可行动提示，不回落 entry.cgi 继续发请求。
//
// 不做探测、不自动启用：Error 只用于设置页「上次调用」。
// ============================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services.Accelerators
{
    /// <summary>HTTP 传输（selftest 用 fake 记录请求，不发真网络）。</summary>
    public interface ISynologyTransport
    {
        Task<string> GetAsync(Uri uri, CancellationToken ct);

        /// <summary>POST；<paramref name="jsonBody"/> = true 时 body 是 JSON，否则是 form-encoded。</summary>
        Task<string> PostAsync(Uri uri, string body, bool jsonBody, CancellationToken ct);
    }

    /// <summary>默认传输：net48 的 HttpWebRequest。异常向上抛，由适配器归类成 Error。</summary>
    public sealed class HttpSynologyTransport : ISynologyTransport
    {
        public Task<string> GetAsync(Uri uri, CancellationToken ct)
        {
            return SendAsync(uri, null, null, ct);
        }

        public Task<string> PostAsync(Uri uri, string body, bool jsonBody, CancellationToken ct)
        {
            return SendAsync(uri, body ?? string.Empty, jsonBody ? "application/json" : "application/x-www-form-urlencoded", ct);
        }

        private static Task<string> SendAsync(Uri uri, string body, string contentType, CancellationToken ct)
        {
            return Task.Run(delegate
            {
                ct.ThrowIfCancellationRequested();
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = body == null ? "GET" : "POST";
                request.Timeout = 15000;
                request.ReadWriteTimeout = 15000;
                request.UserAgent = "QuickNote.Cs/remote-index";
                // 两条都是「同一台机用别的客户端能发通、本应用被 DSM 回 101 无效参数」的已知成因：
                //   1) 系统代理会把 POST 体转手，DSM 侧解出的参数不完整 → 101；
                //   2) Expect: 100-continue 在 frp/nginx 中转上可能让请求体与头错位。
                request.Proxy = null;
                request.KeepAlive = false;
                request.ServicePoint.Expect100Continue = false;
                if (body != null)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(body);
                    request.ContentType = contentType;
                    request.ContentLength = bytes.Length;
                    using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                }

                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }, ct);
        }
    }

    /// <summary>群晖 File Station 搜索适配器（默认关）。</summary>
    public sealed class SynologyFileStationSearch : IRemoteNameSearch
    {
        /// <summary>层 id（配置 remote_search.accelerators 里点名用）。</summary>
        public const string LayerId = "nas-filestation";

        private const int DefaultTimeoutMs = 3000;
        private const int PageSize = 100;
        private const int MaxPages = 50;

        private static readonly Regex EnvelopeError =
            new Regex("\"error\"\\s*:\\s*\\{[^}]*\"code\"\\s*:\\s*(-?\\d+)", RegexOptions.Compiled);

        private readonly ISynologyTransport _transport;
        private readonly string _baseUrl;      // scheme://host:port
        private readonly string _sharedRoot;   // "/video"：QuickNote 远端根在 NAS 上的共享文件夹路径
        private readonly string _user;
        private readonly string _password;
        private readonly int _timeoutMs;

        private string _sid;
        private Endpoint _searchApi;
        private Endpoint _listApi;
        private Endpoint _authApi;
        private bool _discovered;

        public SynologyFileStationSearch(string baseUrl, string sharedRoot, string user, string password,
                                         ISynologyTransport transport = null, int timeoutMs = DefaultTimeoutMs)
        {
            _baseUrl = (baseUrl ?? string.Empty).TrimEnd('/');
            _sharedRoot = NormalizeSharedRoot(sharedRoot);
            _user = user ?? string.Empty;
            _password = password ?? string.Empty;
            _transport = transport ?? new HttpSynologyTransport();
            _timeoutMs = timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs;
        }

        public string Id { get { return LayerId; } }

        public string DisplayName { get { return "群晖 File Station 搜索"; } }

        public string Describe
        {
            get { return "SYNO.FileStation.Search（任务式）+ List 分页；需要 nas_api_base 指向 DSM 管理入口（不是 WebDAV 地址）。默认关闭。"; }
        }

        /// <summary>设置页列表用的描述实例（不带入口，不参与调用；真正调用的实例由 <see cref="Create"/> 产出）。</summary>
        public static SynologyFileStationSearch CreateDescriptor()
        {
            return new SynologyFileStationSearch(string.Empty, string.Empty, string.Empty, string.Empty);
        }

        /// <summary>
        /// 用显式 DSM 管理入口构造；apiBase 为空 / 非 http(s) 绝对地址 ⇒ null（不猜、不推导、不回落）。
        /// 入口地址只认配置里的 <c>nas_api_base</c>，**绝不从 WebDAV 地址推导**。
        /// </summary>
        public static SynologyFileStationSearch Create(string apiBase, string sharedRoot, string user, string password,
                                                       ISynologyTransport transport = null,
                                                       int timeoutMs = DefaultTimeoutMs)
        {
            Uri uri;
            if (!Uri.TryCreate((apiBase ?? string.Empty).Trim(), UriKind.Absolute, out uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;

            string origin = uri.GetLeftPart(UriPartial.Authority);
            if (string.IsNullOrEmpty(origin)) return null;
            return new SynologyFileStationSearch(origin, sharedRoot, user, password, transport, timeoutMs);
        }

        public async Task<RemoteNameSearchResult> SearchAsync(string root, string keyword, int limit, CancellationToken ct)
        {
            Stopwatch watch = Stopwatch.StartNew();
            string word = (keyword ?? string.Empty).Trim();
            if (limit <= 0) limit = 200;

            if (string.IsNullOrEmpty(_baseUrl))
            {
                return Fail(watch, "未配置 DSM 管理入口（remote_search.nas_api_base，如 http://192.168.0.13:5000）", false);
            }
            if (word.Length == 0)
            {
                return new RemoteNameSearchResult(new RemoteNameHit[0], true, null, watch.ElapsedMilliseconds);
            }

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(_timeoutMs);
                CancellationToken token = timeoutCts.Token;
                string taskId = null;

                try
                {
                    await EnsureDiscoveredAsync(token).ConfigureAwait(false);
                    await EnsureLoginAsync(token).ConfigureAwait(false);

                    string folder = CombineShared(_sharedRoot, root);
                    string pattern = BuildPattern(word);
                    taskId = await StartTaskAsync(folder, pattern, token).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(taskId))
                    {
                        return Fail(watch, "搜索任务创建失败（taskid 为空）", false);
                    }

                    var hits = new List<RemoteNameHit>();
                    int offset = 0;
                    int requests = 0;
                    bool complete = false;
                    string error = null;

                    while (requests < MaxPages)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (timeoutCts.IsCancellationRequested) throw new OperationCanceledException(token);
                        if (hits.Count >= limit) { complete = false; break; }

                        ListPage page = await ListPageAsync(taskId, offset, Math.Min(PageSize, limit), token)
                            .ConfigureAwait(false);
                        requests++;

                        if (!page.Ok)
                        {
                            // 「task 无效或消失」与 API 错误必须分开报：本机坏形态就是 finished=true 且无 total/files。
                            error = page.Error;
                            break;
                        }

                        foreach (ListEntry entry in page.Files)
                        {
                            string relative = MapToRoot(folder, entry.Path);
                            if (relative == null) continue;                 // 根以外一律丢弃
                            if (relative.Length == 0) continue;
                            hits.Add(new RemoteNameHit(relative, entry.IsDirectory, Id));
                            if (hits.Count >= limit) break;
                        }

                        if (page.Finished)
                        {
                            complete = true;
                            break;
                        }

                        if (page.Files.Length == 0)
                        {
                            // 没完成的空页：服务端可能还在建索引，停在这里，标记为部分结果。
                            break;
                        }

                        offset += page.Files.Length;
                    }

                    if (error == null)
                    {
                        await CleanupTaskAsync(taskId, false).ConfigureAwait(false);
                        watch.Stop();
                        return new RemoteNameSearchResult(hits.ToArray(), complete, null, watch.ElapsedMilliseconds);
                    }

                    await CleanupTaskAsync(taskId, false).ConfigureAwait(false);
                    watch.Stop();
                    return new RemoteNameSearchResult(hits.ToArray(), false, error, watch.ElapsedMilliseconds);
                }
                catch (OperationCanceledException)
                {
                    if (taskId != null) await CleanupTaskAsync(taskId, true).ConfigureAwait(false);
                    watch.Stop();
                    if (ct.IsCancellationRequested) throw;                   // 用户取消：原样抛
                    return new RemoteNameSearchResult(new RemoteNameHit[0], false,
                                                      "超时（" + _timeoutMs + "ms）", watch.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    if (taskId != null) await CleanupTaskAsync(taskId, true).ConfigureAwait(false);
                    watch.Stop();
                    Log.Warn("SynologyFileStationSearch：「" + word + "」失败：" + ex.Message);
                    return new RemoteNameSearchResult(new RemoteNameHit[0], false, ex.Message, watch.ElapsedMilliseconds);
                }
            }
        }

        // ---------------------------------------------------------------- pattern / 路径映射

        /// <summary>把用户关键词当字面量：* ? , [ ] 与 \ 全部转义，再前后补 *（FileName 子串语义）。</summary>
        internal static string BuildPattern(string keyword)
        {
            string word = keyword ?? string.Empty;
            var sb = new StringBuilder(word.Length + 4);
            foreach (char c in word)
            {
                if (c == '\\' || c == '*' || c == '?' || c == ',' || c == '[' || c == ']') sb.Append('\\');
                sb.Append(c);
            }
            return "*" + sb + "*";
        }

        internal static string NormalizeSharedRoot(string sharedRoot)
        {
            string value = (sharedRoot ?? string.Empty).Replace('\\', '/').Trim();
            if (value.Length == 0 || value == "/") return string.Empty;
            if (!value.StartsWith("/", StringComparison.Ordinal)) value = "/" + value;
            return value.TrimEnd('/');
        }

        private static string CombineShared(string sharedRoot, string root)
        {
            string rel = (root ?? string.Empty).Replace('\\', '/').Trim('/');
            if (rel.Length == 0) return sharedRoot.Length == 0 ? "/" : sharedRoot;
            return (sharedRoot.Length == 0 ? string.Empty : sharedRoot) + "/" + rel;
        }

        /// <summary>服务端 path → QuickNote 相对路径；不在 folder 之下返回 null，等于 folder 返回空串。</summary>
        internal static string MapToRoot(string folder, string remotePath)
        {
            string f = (folder ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            string p = (remotePath ?? string.Empty).Replace('\\', '/').Trim();
            if (p.Length == 0) return null;
            if (f.Length == 0)
            {
                return p.TrimStart('/');
            }
            if (string.Equals(p, f, StringComparison.OrdinalIgnoreCase)) return string.Empty;
            if (!p.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)) return null;
            return p.Substring(f.Length).Trim('/');
        }

        // ---------------------------------------------------------------- API 发现 / 登录 / 任务

        private sealed class Endpoint
        {
            public string Path;
            public int Version;
            public string RequestFormat;
        }

        private async Task EnsureDiscoveredAsync(CancellationToken ct)
        {
            if (_discovered) return;

            // ★ 不做「失败就回落 entry.cgi/auth.cgi」：入口错了继续发请求只会把 401 重复一遍，
            //   还会让用户以为「地址没错只是没命中」。发现失败 ⇒ 直接抛可行动错误，本层本次就失败。
            string uri = _baseUrl + "/webapi/query.cgi?api=SYNO.API.Info&version=1&method=query"
                         + "&query=" + Uri.EscapeDataString("SYNO.FileStation.Search,SYNO.FileStation.List,SYNO.API.Auth");

            string json;
            try
            {
                json = await _transport.GetAsync(new Uri(uri), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                string message = DescribeDiscoveryFailure(ex);
                Log.Warn("SynologyFileStationSearch：API 发现失败：" + message);
                throw new InvalidOperationException(message, ex);
            }

            Endpoint search = ReadEndpoint(json, "SYNO.FileStation.Search");
            Endpoint list = ReadEndpoint(json, "SYNO.FileStation.List");
            Endpoint auth = ReadEndpoint(json, "SYNO.API.Auth");
            if (search == null || list == null)
            {
                string message = "DSM API 发现失败：/webapi/query.cgi 没有返回 FileStation Search/List（" + _baseUrl
                                 + "），请确认 nas_api_base 指向 DSM 管理入口（5000/5001）而不是 WebDAV（5005/5006）";
                Log.Warn("SynologyFileStationSearch：" + message);
                throw new InvalidOperationException(message);
            }

            _searchApi = search;
            _listApi = list;
            _authApi = auth ?? new Endpoint { Path = "auth.cgi", Version = 3, RequestFormat = "FORM" };
            _discovered = true;
            Log.Info("SynologyFileStationSearch：Search=" + _searchApi.Path + " v" + _searchApi.Version
                     + " " + _searchApi.RequestFormat + "；List=" + _listApi.Path + " v" + _listApi.Version);
        }

        /// <summary>
        /// 把 HTTP 失败翻成「能照着改」的话：401/403 基本都是把 WebDAV 地址填进了 nas_api_base。
        /// </summary>
        private string DescribeDiscoveryFailure(Exception ex)
        {
            int status = StatusCodeOf(ex);
            if (status == 401 || status == 403)
            {
                return "DSM 管理入口返回 " + status + "：nas_api_base 可能填成了 WebDAV 地址或端口"
                       + "（WebDAV 常用 5005/5006，DSM 用 5000/5001）：" + _baseUrl;
            }
            if (status == 404)
            {
                return "该地址上没有 /webapi（不是 DSM 入口）：" + _baseUrl + "，请检查 nas_api_base 的地址与端口";
            }
            return "DSM 管理入口不可达（" + _baseUrl + "）：" + (ex == null ? string.Empty : ex.Message);
        }

        /// <summary>从 WebException 的响应或异常文本里取 HTTP 状态码（文本形态如「…错误: (401) 未经授权」）。</summary>
        private static int StatusCodeOf(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                var web = e as WebException;
                if (web != null && web.Response != null)
                {
                    var response = web.Response as HttpWebResponse;
                    if (response != null) return (int)response.StatusCode;
                }

                Match m = Regex.Match(e.Message ?? string.Empty, @"\((\d{3})\)");
                if (m.Success) return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            return 0;
        }

        private static Endpoint ReadEndpoint(string json, string apiName)
        {
            string block = RemoteSearchOptions.ExtractObject(json, apiName);
            if (string.IsNullOrEmpty(block)) return null;

            string path = RemoteSearchOptions.ReadString(block, "path");
            if (string.IsNullOrWhiteSpace(path)) return null;

            int version = 1;
            // 取服务端支持的**最高**版本：minVersion 往往是最老的那档，实测 DSM 7.4
            // 上 Auth v1/v2 的 login 直接回 103（method 不存在），FileStation.Search v1 回 502。
            Match m = Regex.Match(block, "\"maxVersion\"\\s*:\\s*(\\d+)");
            if (!m.Success) m = Regex.Match(block, "\"minVersion\"\\s*:\\s*(\\d+)");
            if (m.Success) int.TryParse(m.Groups[1].Value, out version);

            string format = RemoteSearchOptions.ReadString(block, "requestFormat");
            return new Endpoint
            {
                Path = path.TrimStart('/'),
                Version = version > 0 ? version : 1,
                RequestFormat = string.IsNullOrWhiteSpace(format) ? "FORM" : format.ToUpperInvariant()
            };
        }

        private async Task EnsureLoginAsync(CancellationToken ct)
        {
            if (!string.IsNullOrEmpty(_sid)) return;
            if (string.IsNullOrEmpty(_user)) return;   // 可能用的是匿名/会话外授权

            var form = new Dictionary<string, string>
            {
                { "api", "SYNO.API.Auth" },
                { "version", _authApi.Version.ToString(CultureInfo.InvariantCulture) },
                { "method", "login" },
                { "account", _user },
                { "passwd", _password },
                { "session", "FileStation" },
                { "format", "sid" }
            };

            string json = await PostAsync(_authApi, form, ct).ConfigureAwait(false);
            string data = RemoteSearchOptions.ExtractObject(json, "data");
            string sid = RemoteSearchOptions.ReadString(data, "sid");
            if (string.IsNullOrEmpty(sid))
            {
                throw new InvalidOperationException("登录失败：" + DescribeError(json));
            }
            _sid = sid;
        }

        private async Task<string> StartTaskAsync(string folder, string pattern, CancellationToken ct)
        {
            var form = new Dictionary<string, string>
            {
                { "api", "SYNO.FileStation.Search" },
                { "version", _searchApi.Version.ToString(CultureInfo.InvariantCulture) },
                { "method", "start" },
                { "folder_path", folder },
                { "pattern", pattern },
                { "recursive", "true" }
            };
            AddSid(form);

            string json = await PostAsync(_searchApi, form, ct).ConfigureAwait(false);
            if (!IsSuccess(json, out int code))
            {
                // 诊断：把请求参数（隐去 _sid）与响应原文一起打出来，便于对账 101 之类"无效参数"。
                Log.Warn("SynologyFileStationSearch：start 失败 code=" + code
                         + " req=" + DescribeForm(form) + " resp=" + Clip(json, 240));
                return null;
            }

            string data = RemoteSearchOptions.ExtractObject(json, "data");
            string taskId = RemoteSearchOptions.ReadString(data, "taskid");
            return (taskId ?? string.Empty).Trim('"', ' ');
        }

        /// <summary>把表单拼成可读串（_sid 只留长度，避免日志里出现会话凭据）。</summary>
        private static string DescribeForm(Dictionary<string, string> form)
        {
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in form)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(kv.Key).Append('=');
                if (string.Equals(kv.Key, "_sid", StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append("<sid len=").Append((kv.Value ?? string.Empty).Length).Append('>');
                }
                else
                {
                    sb.Append(kv.Value);
                }
            }
            return sb.ToString();
        }

        /// <summary>截断日志里的长响应。</summary>
        private static string Clip(string text, int max)
        {
            string value = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            return value.Length <= max ? value : value.Substring(0, max) + "…";
        }
        private sealed class ListPage
        {
            public bool Ok;
            public string Error;
            public bool Finished;
            public ListEntry[] Files = new ListEntry[0];
        }

        private sealed class ListEntry
        {
            public string Path;
            public bool IsDirectory;
        }

        private async Task<ListPage> ListPageAsync(string taskId, int offset, int pageLimit, CancellationToken ct)
        {
            var form = new Dictionary<string, string>
            {
                { "api", "SYNO.FileStation.Search" },
                { "version", _searchApi.Version.ToString(CultureInfo.InvariantCulture) },
                { "method", "list" },
                // ★ 不带引号（带引号 5s 后 code 600，2026-11-29 实测）
                { "taskid", taskId },
                { "offset", offset.ToString(CultureInfo.InvariantCulture) },
                { "limit", pageLimit.ToString(CultureInfo.InvariantCulture) },
                { "sort_by", "name" },
                { "sort_direction", "asc" }
            };
            AddSid(form);

            string json = await PostAsync(_searchApi, form, ct).ConfigureAwait(false);
            if (!IsSuccess(json, out int code))
            {
                return new ListPage { Ok = false, Error = "API 错误 code=" + code };
            }

            string data = RemoteSearchOptions.ExtractObject(json, "data");
            if (string.IsNullOrEmpty(data))
            {
                return new ListPage { Ok = false, Error = "task 无效或消失（无 data）" };
            }

            bool hasFiles = data.IndexOf("\"files\"", StringComparison.Ordinal) >= 0;
            bool hasTotal = data.IndexOf("\"total\"", StringComparison.Ordinal) >= 0;
            bool finished = ReadBool(data, "finished");

            // 本机的坏形态：finished=true 但既无 total 也无 files ⇒ 只有两种可能：
            // task 已消失，或 Universal 索引空库。都不是「搜索成功且无命中」。
            if (!hasFiles && !hasTotal)
            {
                return new ListPage { Ok = false, Error = "task 无效或消失（finished=" + finished + "，无 total/files）" };
            }

            ApiData parsed = Deserialize<ApiData>(data);
            var files = new List<ListEntry>();
            if (parsed != null && parsed.Files != null)
            {
                foreach (ApiFile file in parsed.Files)
                {
                    if (file == null) continue;
                    files.Add(new ListEntry
                    {
                        Path = file.Path ?? file.Name ?? string.Empty,
                        IsDirectory = file.IsDir
                    });
                }
            }

            return new ListPage
            {
                Ok = true,
                Finished = parsed != null && parsed.Finished == true,
                Files = files.ToArray()
            };
        }

        /// <summary>清理：正常 clean；取消/超时 stop→clean。失败只记日志，不抛。</summary>
        private async Task CleanupTaskAsync(string taskId, bool stopFirst)
        {
            if (string.IsNullOrEmpty(taskId)) return;

            using (var cts = new CancellationTokenSource(1500))
            {
                if (stopFirst)
                {
                    await TrySimpleCallAsync("stop", taskId, cts.Token).ConfigureAwait(false);
                }
                await TrySimpleCallAsync("clean", taskId, cts.Token).ConfigureAwait(false);
            }
        }

        private async Task TrySimpleCallAsync(string method, string taskId, CancellationToken ct)
        {
            try
            {
                var form = new Dictionary<string, string>
                {
                    { "api", "SYNO.FileStation.Search" },
                    { "version", _searchApi.Version.ToString(CultureInfo.InvariantCulture) },
                    { "method", method },
                    { "taskid", taskId }
                };
                AddSid(form);

                string json = await PostAsync(_searchApi, form, ct).ConfigureAwait(false);
                if (!IsSuccess(json, out int code))
                {
                    Log.Warn("SynologyFileStationSearch：" + method + " 失败 code=" + code + "（不覆盖原错误）");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("SynologyFileStationSearch：" + method + " 异常（不覆盖原错误）：" + ex.Message);
            }
        }

        // ---------------------------------------------------------------- HTTP 细节

        private Task<string> PostAsync(Endpoint endpoint, Dictionary<string, string> form, CancellationToken ct)
        {
            var uri = new Uri(_baseUrl + "/webapi/" + endpoint.Path.TrimStart('/'));

            if (string.Equals(endpoint.RequestFormat, "JSON", StringComparison.OrdinalIgnoreCase))
            {
                string json = BuildJson(form);
                return _transport.PostAsync(uri, json, true, ct);
            }

            var sb = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in form)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(pair.Key)).Append('=').Append(Uri.EscapeDataString(pair.Value ?? string.Empty));
            }
            return _transport.PostAsync(uri, sb.ToString(), false, ct);
        }

        private void AddSid(Dictionary<string, string> form)
        {
            if (!string.IsNullOrEmpty(_sid)) form["_sid"] = _sid;
        }

        private static string BuildJson(Dictionary<string, string> form)
        {
            var sb = new StringBuilder("{");
            bool first = true;
            foreach (KeyValuePair<string, string> pair in form)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(pair.Key).Append("\":\"")
                  .Append((pair.Value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\""))
                  .Append('"');
            }
            return sb.Append('}').ToString();
        }

        private static bool IsSuccess(string json, out int code)
        {
            code = 0;
            if (string.IsNullOrEmpty(json)) return false;

            bool success = Regex.IsMatch(json, "\"success\"\\s*:\\s*true", RegexOptions.IgnoreCase);
            if (!success)
            {
                Match m = EnvelopeError.Match(json);
                if (m.Success) int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out code);
                else code = -1;
            }
            return success;
        }

        private static string DescribeError(string json)
        {
            Match m = EnvelopeError.Match(json ?? string.Empty);
            return m.Success ? "code " + m.Groups[1].Value : "响应里没有 sid";
        }

        private static bool ReadBool(string json, string key)
        {
            string token = "\"" + key + "\"";
            int at = (json ?? string.Empty).IndexOf(token, StringComparison.Ordinal);
            if (at < 0) return false;
            int colon = json.IndexOf(':', at + token.Length);
            if (colon < 0) return false;
            int i = colon + 1;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            return i + 3 < json.Length && string.Compare(json, i, "true", 0, 4, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static T Deserialize<T>(string json) where T : class
        {
            try
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                {
                    var ser = new DataContractJsonSerializer(typeof(T));
                    return ser.ReadObject(ms) as T;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("SynologyFileStationSearch：解析 data 失败：" + ex.Message);
                return null;
            }
        }

        private static RemoteNameSearchResult Fail(Stopwatch watch, string error, bool complete)
        {
            watch.Stop();
            return new RemoteNameSearchResult(new RemoteNameHit[0], complete, error, watch.ElapsedMilliseconds);
        }

        [DataContract]
        private sealed class ApiData
        {
            [DataMember(Name = "finished")] public bool? Finished;
            [DataMember(Name = "total")] public int? Total;
            [DataMember(Name = "files")] public ApiFile[] Files;
        }

        [DataContract]
        private sealed class ApiFile
        {
            [DataMember(Name = "path")] public string Path;
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "isdir")] public bool IsDir;
        }
    }
}
