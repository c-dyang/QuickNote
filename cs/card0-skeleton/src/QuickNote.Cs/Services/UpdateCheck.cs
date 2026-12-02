using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// GitHub「最新 release」的最小投影（卡R0）。只取 UI 与命令行真正要用的三样东西：
    /// 版本标签、下载页地址、更新说明。
    /// </summary>
    public sealed class LatestRelease
    {
        public LatestRelease(string tagName, string htmlUrl, string body)
        {
            TagName = tagName ?? string.Empty;
            HtmlUrl = htmlUrl ?? string.Empty;
            Body = body ?? string.Empty;
        }

        /// <summary>原始 tag，例如 <c>v3.0.1</c>（可能带 v 前缀）。</summary>
        public string TagName { get; private set; }

        /// <summary>release 页地址，供「打开下载页」用。</summary>
        public string HtmlUrl { get; private set; }

        /// <summary>release 正文（Markdown 原文）。</summary>
        public string Body { get; private set; }

        /// <summary>去掉 v 前缀后的版本串（<c>v3.0.1</c> → <c>3.0.1</c>）。</summary>
        public string Version
        {
            get
            {
                string s = (TagName ?? string.Empty).Trim();
                if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V')) s = s.Substring(1).Trim();
                return s;
            }
        }

        /// <summary>更新说明前 <paramref name="maxChars"/> 字（超长截断加省略号）。</summary>
        public string Summary(int maxChars)
        {
            string s = (Body ?? string.Empty).Trim();
            if (maxChars <= 0 || s.Length <= maxChars) return s;
            return s.Substring(0, maxChars).TrimEnd() + "…";
        }
    }

    /// <summary>
    /// 更新检查（卡R0）。分两层：
    ///   · <see cref="IsNewer"/> —— 纯函数，不发网络，自检只测这一段；
    ///   · <see cref="FetchLatestAsync"/> —— 打 GitHub API 拿最新 release。
    ///
    /// 语义约定（调用方都依赖这三条）：
    ///   · 失败一律返回 <c>null</c>，并且 <see cref="LastError"/> 一定有可读原因 ——
    ///     **绝不能把「查不到」当成「已是最新」**，那会让用户永远收不到更新；
    ///   · 版本比较按 major.minor.patch 逐段**数值**比（3.0.10 &gt; 3.0.9，字符串比会判反）；
    ///   · 任一侧解析失败 → false + Log.Warn，不抛。
    /// </summary>
    internal static class UpdateCheck
    {
        /// <summary>GitHub 的 latest release 端点（仓库固定，不做配置项）。</summary>
        public const string LatestReleaseApi =
            "https://api.github.com/repos/c-dyang/QuickNote/releases/latest";

        /// <summary>GitHub API 强制要求带 User-Agent，否则直接 403。</summary>
        public const string UserAgent = "QuickNote.Cs";

        /// <summary>默认超时（毫秒）。设置页点一下不该让界面僵太久。</summary>
        public const int DefaultTimeoutMs = 8000;

        static UpdateCheck()
        {
            // net48 在老机器上默认协议可能是 TLS1.0，GitHub 早已拒绝；显式补上 TLS1.2。
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { /* 补不上就按系统默认，后面失败会走「返回 null + 原因」 */ }
        }

        /// <summary>最近一次失败的机器可读原因（成功时为 null）。</summary>
        public static string LastError { get; private set; }

        // ---------------------------------------------------------------- 版本比较

        /// <summary>
        /// <paramref name="latestTag"/> 是否比 <paramref name="localVersion"/> 新。
        /// v 前缀可有可无；段数不足按 0 补齐；任一侧解析失败返回 false 并记一条 Warn。
        /// </summary>
        public static bool IsNewer(string latestTag, string localVersion)
        {
            int[] latest;
            if (!TryParseVersion(latestTag, out latest))
            {
                Log.Warn("检查更新：最新版本号无法解析（'" + (latestTag ?? "<null>") + "'），按「不是新版」处理");
                return false;
            }

            int[] local;
            if (!TryParseVersion(localVersion, out local))
            {
                Log.Warn("检查更新：本地版本号无法解析（'" + (localVersion ?? "<null>") + "'），按「不是新版」处理");
                return false;
            }

            // 至少比 3 段（major.minor.patch），多出来的段也照比 —— 3.0.1.2 应比 3.0.1 新。
            int count = Math.Max(3, Math.Max(latest.Length, local.Length));
            for (int i = 0; i < count; i++)
            {
                // 2026-11-30 修：混合线 tag 的第 5 段是「线号」（v3-2026-11-30 → [2026,11,30,0,3]），
                // 而 csproj 的 InformationalVersion 只有 3 段（2026.11.30）。按「缺段补 0」比，
                // 线号 3 永远大于 0 ⇒ 每次发版都误报「发现新版本」。
                // 线号只是「同日同序」时的 tiebreaker —— 本地版本没有这一段时不参与比较。
                if (i >= 4 && i >= local.Length) continue;
                int a = i < latest.Length ? latest[i] : 0;
                int b = i < local.Length ? local[i] : 0;
                if (a != b) return a > b;
            }
            return false;
        }

        /// <summary>
        /// "v3.0.10" → [3,0,10]；日期线标签 "2026-11-29" / "v2026.11.29" / "2026_11_29" → [2026,11,29]。
        /// 只认「点/横线/下划线分隔的非负整数」，出现别的字符（含 -beta）即失败。
        /// </summary>
        private static bool TryParseVersion(string text, out int[] parts)
        {
            parts = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string s = text.Trim();
            if (s[0] == 'v' || s[0] == 'V') s = s.Substring(1).Trim();
            if (s.Length == 0) return false;

            // 日期线 tag：发布用日期打标签，必须和 semver 一样可比较（2026-11-30 > 2026-11-29）
            Match dateLike = Regex.Match(s, @"^(\d{4})[-._](\d{1,2})[-._](\d{1,2})$");
            if (dateLike.Success)
            {
                int y, mo, d;
                if (!int.TryParse(dateLike.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out y)
                    || !int.TryParse(dateLike.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out mo)
                    || !int.TryParse(dateLike.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out d))
                {
                    return false;
                }
                if (mo < 1 || mo > 12 || d < 1 || d > 31) return false;
                parts = new[] { y, mo, d };
                return true;
            }

            // 混合线 tag：<线号>-<YYYY-MM-DD>[.<序号>]，例如 v3-2026-11-28.3（本仓库实际用的发布标签）
            Match mixed = Regex.Match(s, @"^(\d{1,3})[-._](\d{4})[-._](\d{1,2})[-._](\d{1,2})(?:[-._](\d{1,4}))?$");
            if (mixed.Success)
            {
                int line, y, mo, d, seq = 0;
                if (!int.TryParse(mixed.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out line)
                    || !int.TryParse(mixed.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out y)
                    || !int.TryParse(mixed.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out mo)
                    || !int.TryParse(mixed.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out d))
                {
                    return false;
                }
                if (mo < 1 || mo > 12 || d < 1 || d > 31) return false;
                if (mixed.Groups[5].Success
                    && !int.TryParse(mixed.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out seq)) return false;
                // 比较口径：日期为主、同日按序号；线号只在完全同日同序时才起作用（放最后）
                parts = new[] { y, mo, d, seq, line };
                return true;
            }

            string[] segments = s.Split('.');
            var parsed = new int[segments.Length];
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i].Trim();
                if (seg.Length == 0) return false;

                int value;
                // NumberStyles.None：不认符号、不认空白、不认千分位 —— "-1"/"1a" 都在这里被拦
                if (!int.TryParse(seg, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                {
                    return false;
                }
                parsed[i] = value;
            }

            parts = parsed;
            return true;
        }

        // ---------------------------------------------------------------- 网络

        /// <summary>
        /// 拉 GitHub 最新 release。成功返回对象；非 200 / 超时 / 任何异常返回 <c>null</c>，
        /// 原因写在 <see cref="LastError"/> 并同步记 Warn（设置页与 --check-update 都靠它出文案）。
        /// </summary>
        public static async Task<LatestRelease> FetchLatestAsync(int timeoutMs = DefaultTimeoutMs)
        {
            LastError = null;
            if (timeoutMs <= 0) timeoutMs = DefaultTimeoutMs;

            HttpClient client = null;
            CancellationTokenSource cts = null;
            try
            {
                client = new HttpClient
                {
                    // 比外层的 CT 稍宽，让「超时」由 CT 先触发，文案才精确到毫秒
                    Timeout = TimeSpan.FromMilliseconds(timeoutMs + 2000)
                };
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
                client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                cts = new CancellationTokenSource(timeoutMs);

                using (HttpResponseMessage resp = await client
                           .GetAsync(LatestReleaseApi, cts.Token)
                           .ConfigureAwait(false))
                {
                    if (resp.StatusCode != HttpStatusCode.OK)
                    {
                        return Fail("HTTP " + (int)resp.StatusCode + " " + (resp.ReasonPhrase ?? string.Empty));
                    }

                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    string tag = ReadJsonString(json, "tag_name");
                    string url = ReadJsonString(json, "html_url");

                    if (string.IsNullOrEmpty(tag)) return Fail("响应里没有 tag_name");
                    if (string.IsNullOrEmpty(url)) return Fail("响应里没有 html_url");

                    return new LatestRelease(tag, url, ReadJsonString(json, "body"));
                }
            }
            catch (OperationCanceledException)
            {
                return Fail("超时（" + timeoutMs + "ms）");
            }
            catch (Exception ex)
            {
                return Fail(ex.GetType().Name + "：" + ex.Message);
            }
            finally
            {
                if (cts != null) cts.Dispose();
                if (client != null) client.Dispose();
            }
        }

        private static LatestRelease Fail(string reason)
        {
            LastError = string.IsNullOrWhiteSpace(reason) ? "未知原因" : reason.Trim();
            Log.Warn("检查更新：失败 — " + LastError);
            return null;
        }

        /// <summary>
        /// 从 GitHub 的 JSON 里取一个字符串字段。刻意不引 Newtonsoft（工程里没有），
        /// 只认「"name": "value"」这种平坦字段，够用且不会引入新的依赖面。
        /// </summary>
        private static string ReadJsonString(string json, string name)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(name)) return null;

            // 值里允许出现转义（\" \\ \n …），所以用 (?:[^"\\]|\\.)* 而不是 [^"]*
            Match m = Regex.Match(json,
                "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"",
                RegexOptions.Singleline);
            if (!m.Success) return null;

            return UnescapeJson(m.Groups[1].Value);
        }

        /// <summary>JSON 字符串转义还原（说明文字里的换行/引号要能正常显示）。</summary>
        private static string UnescapeJson(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\\') < 0) return s ?? string.Empty;

            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length)
                {
                    sb.Append(c);
                    continue;
                }

                char next = s[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'u':
                        if (i + 4 < s.Length)
                        {
                            int code;
                            if (int.TryParse(s.Substring(i + 1, 4), NumberStyles.HexNumber,
                                             CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                                break;
                            }
                        }
                        sb.Append("\\u");
                        break;
                    default:
                        // 不认识的转义原样保留，别把说明文字吃掉
                        sb.Append('\\').Append(next);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
