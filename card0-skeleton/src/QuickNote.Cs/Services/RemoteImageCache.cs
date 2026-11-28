using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 预览里的图片改写（域 12 最硬的一块）。
    ///
    /// 问题：预览走 WebView2 的 <c>NavigateToString</c>，页面 origin 是 about:blank ——
    /// 直接 &lt;img src="http://192.168.0.13:5005/...png"&gt; 会被跨域 + 混合内容策略拦掉。
    ///
    /// 做法：
    ///   · 远端图片（host = 配置里的 WebDAV 主机）→ 下载到本地缓存，src 换成
    ///     <c>https://qnimg/&lt;sha1&gt;.&lt;ext&gt;</c>，由预览窗用 SetVirtualHostNameToFolderMapping 兜住；
    ///   · 本地相对路径 → 按笔记所在目录解析，src 换成 <c>https://qnsrc/&lt;相对路径&gt;</c>
    ///     （同样走虚拟主机 —— 裸 file:// 在 about:blank origin 下策略不稳定，handoff 明令不用）。
    ///
    /// 失败的图片**保持原 src**，只记一条日志：一张图挂了不能拖垮整篇预览。
    /// </summary>
    public sealed class RemoteImageCache
    {
        /// <summary>缓存目录的虚拟主机名（远端图 / 下载后的图）。</summary>
        public const string RemoteHost = "qnimg";

        /// <summary>笔记所在目录的虚拟主机名（本地相对图）。</summary>
        public const string LocalHost = "qnsrc";

        private static readonly Regex ImgSrcPattern = new Regex(
            "(<img\\b[^>]*?\\bsrc\\s*=\\s*)([\"'])(?<src>[^\"']*)\\2",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] ImageExtensions =
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico"
        };

        private static readonly HttpClient Http = CreateHttpClient();

        public RemoteImageCache(string cacheDir = null)
        {
            CacheDir = string.IsNullOrWhiteSpace(cacheDir)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickNote", "imgcache")
                : cacheDir;
        }

        /// <summary>缓存目录（%LOCALAPPDATA%\QuickNote\imgcache 或注入的测试目录）。</summary>
        public string CacheDir { get; private set; }

        /// <summary>
        /// 允许下载的 WebDAV 主机（"192.168.0.13:5005" / "192.168.0.13"）。
        /// 留空 = 不限制 host（配置里没有 WebDAV 时仍然能让外链图显示出来）。
        /// </summary>
        public string WebDavHost { get; set; }

        /// <summary>真正落盘的下载次数（缓存命中不计）。</summary>
        public int DownloadCount { get; private set; }

        /// <summary>缓存命中次数（不发网络请求）。</summary>
        public int CacheHitCount { get; private set; }

        /// <summary>下载器注入点：selftest 用假实现，避免依赖真实 WebDAV 服务。</summary>
        public Func<string, Task<byte[]>> DownloadOverride { get; set; }

        /// <summary>把一段渲染后的 HTML 里的 &lt;img src&gt; 全部本地化。</summary>
        public async Task<string> RewriteAsync(string html, string noteDir)
        {
            if (string.IsNullOrEmpty(html)) return html;

            MatchCollection matches = ImgSrcPattern.Matches(html);
            if (matches.Count == 0) return html;

            var sb = new StringBuilder(html.Length + 256);
            int cursor = 0;

            foreach (Match match in matches)
            {
                string src = match.Groups["src"].Value;
                string rewritten = await RewriteOneAsync(src, noteDir).ConfigureAwait(true);

                sb.Append(html, cursor, match.Index - cursor);
                sb.Append(match.Groups[1].Value);      // "<img ... src="
                sb.Append('"').Append(rewritten).Append('"');
                cursor = match.Index + match.Length;
            }

            sb.Append(html, cursor, html.Length - cursor);
            return sb.ToString();
        }

        /// <summary>某条远端 URL 会落到哪个缓存文件（selftest 与排障共用）。</summary>
        public string ResolveCachePath(string url)
        {
            return Path.Combine(CacheDir, FileNameFor(url));
        }

        // ---------------------------------------------------------------- 单条改写

        private async Task<string> RewriteOneAsync(string src, string noteDir)
        {
            if (string.IsNullOrWhiteSpace(src)) return src;

            // data: / blob: 原样保留（已经是内联资源）
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return src;

            Uri uri;
            if (Uri.TryCreate(src, UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                if (!IsAllowedHost(uri)) return src;

                string cachePath = ResolveCachePath(src);
                if (File.Exists(cachePath))
                {
                    CacheHitCount++;
                    return RemoteUrlFor(cachePath);
                }

                byte[] data = await DownloadAsync(src).ConfigureAwait(true);
                if (data == null || data.Length == 0)
                {
                    Log.Warn("预览图片：下载失败，保留原 src = " + src);
                    return src;
                }

                try
                {
                    Directory.CreateDirectory(CacheDir);
                    File.WriteAllBytes(cachePath, data);
                }
                catch (Exception ex)
                {
                    Log.Error("预览图片：写缓存失败 " + cachePath + "：" + ex.Message);
                    return src;
                }

                DownloadCount++;
                Log.Info("预览图片：已缓存 " + src + " → " + Path.GetFileName(cachePath)
                         + "（" + data.Length + " 字节）");
                return RemoteUrlFor(cachePath);
            }

            return RewriteLocal(src, noteDir);
        }

        /// <summary>本地相对路径 → https://qnsrc/&lt;相对 noteDir 的路径&gt;。</summary>
        private string RewriteLocal(string src, string noteDir)
        {
            if (string.IsNullOrEmpty(noteDir)) return src;                 // 草稿：无基准目录，跳过
            if (src.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return src;
            if (src.StartsWith("//", StringComparison.Ordinal)) return src; // 协议相对，属于远端
            if (src.IndexOf("://", StringComparison.Ordinal) > 0) return src; // 其它协议（ftp: 等）不碰
            if (Path.IsPathRooted(src)) return src;

            string path = src;
            int cut = path.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) path = path.Substring(0, cut);
            if (path.Length == 0) return src;

            string noteRoot;
            string full;
            try
            {
                noteRoot = Path.GetFullPath(noteDir).TrimEnd('\\', '/');
                full = Path.GetFullPath(Path.Combine(noteRoot, path.Replace('/', '\\')));
            }
            catch (Exception ex)
            {
                Log.Warn("预览图片：相对路径解析失败 " + src + "：" + ex.Message);
                return src;
            }

            if (!full.StartsWith(noteRoot + "\\", StringComparison.OrdinalIgnoreCase)) return src;
            if (!File.Exists(full)) return src;    // 文件不在就保持原样，交给 WebView2 自己报错

            string relative = full.Substring(noteRoot.Length + 1).Replace('\\', '/');
            return "https://" + LocalHost + "/" + EscapePath(relative);
        }

        // ---------------------------------------------------------------- 下载 / 命名

        private async Task<byte[]> DownloadAsync(string src)
        {
            Func<string, Task<byte[]>> overrideDownload = DownloadOverride;
            if (overrideDownload != null)
            {
                try { return await overrideDownload(src).ConfigureAwait(true); }
                catch (Exception ex)
                {
                    Log.Warn("预览图片：注入下载器抛异常（" + src + "）：" + ex.Message);
                    return null;
                }
            }

            try
            {
                return await Http.GetByteArrayAsync(src).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Warn("预览图片：HTTP 失败（" + src + "）：" + ex.Message);
                return null;
            }
        }

        private bool IsAllowedHost(Uri uri)
        {
            if (string.IsNullOrWhiteSpace(WebDavHost)) return true;

            string allowed = WebDavHost.Trim();
            if (allowed.IndexOf(':') >= 0)
            {
                return string.Equals(uri.Authority, allowed, StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(uri.Host, allowed, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>sha1(url) 作为文件名，扩展名沿用 URL 的（不认识就 .png）。</summary>
        private static string FileNameFor(string url)
        {
            string hash;
            using (var sha1 = SHA1.Create())
            {
                byte[] bytes = sha1.ComputeHash(Encoding.UTF8.GetBytes(url));
                var sb = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
                hash = sb.ToString();
            }

            string ext = ExtensionFor(url);
            return hash + ext;
        }

        private static string ExtensionFor(string url)
        {
            string path = url;
            int cut = path.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) path = path.Substring(0, cut);

            string ext = Path.GetExtension(path) ?? string.Empty;
            for (int i = 0; i < ImageExtensions.Length; i++)
            {
                if (string.Equals(ext, ImageExtensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    return ImageExtensions[i];
                }
            }
            return ".png";
        }

        private static string RemoteUrlFor(string cachePath)
        {
            return "https://" + RemoteHost + "/" + Path.GetFileName(cachePath);
        }

        private static string EscapePath(string relative)
        {
            string[] parts = relative.Split('/');
            for (int i = 0; i < parts.Length; i++) parts[i] = Uri.EscapeDataString(parts[i]);
            return string.Join("/", parts);
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            try
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "QuickNote/2.1");
            }
            catch { }
            return client;
        }
    }
}
