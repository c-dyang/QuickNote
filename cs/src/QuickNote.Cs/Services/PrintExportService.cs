using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 卡AE：A4 打印导出。
    ///
    /// 路径（用户已定）：当前活动标签的编辑器文本 → Markdig 生成**完整自包含 HTML** →
    /// 写 %TEMP%\QuickNote\print\print-&lt;时间戳&gt;.html → msedge.exe --app="file:///...?print=1"
    /// → 页面 load + Mermaid 渲染完成后自动 window.print()。
    /// 不走 WebView2 打印 API，不走 FlowDocument，不要求预览面板打开；打印 HTML 不引用
    /// qnpreview.local 等 WebView2 虚拟主机资源（Edge 里打不开）。
    /// </summary>
    public static class PrintExportService
    {
        /// <summary>打印 HTML 里引用的 Mermaid 运行时文件名（与 HTML 同目录）。</summary>
        public const string MermaidFileName = "mermaid.min.js";

        /// <summary>独立打印样式：不依赖主题 CSS；@media print 强制浅色/深字。</summary>
        private const string PrintCss =
            "@page{size:A4;margin:15mm}"
            + "*{box-sizing:border-box}"
            + "html,body{margin:0;padding:0;background:#fff;color:#1f2328}"
            + "body{font-family:'Microsoft YaHei UI','Segoe UI',sans-serif;font-size:14px;line-height:1.7}"
            + "#qn-content{max-width:820px;margin:0 auto;padding:24px 28px 60px;"
            + "overflow-wrap:anywhere;word-break:break-word}"
            + "h1{font-size:24px;border-bottom:2px solid #4F6DF5;padding-bottom:6px}"
            + "h2{font-size:19px;margin-top:24px}h3{font-size:16px}"
            + "code{background:#f4f4f6;padding:1px 5px;border-radius:3px;"
            + "font-family:Consolas,monospace;font-size:0.9em}"
            + "pre{background:#f4f4f6;padding:12px 14px;border-radius:6px;font-size:12.5px;"
            + "line-height:1.5;white-space:pre-wrap;word-break:break-word;overflow-wrap:anywhere}"
            + "pre code{background:none;padding:0;white-space:inherit}"
            + "table{border-collapse:collapse;margin:14px 0;width:100%;table-layout:fixed}"
            + "th,td{border:1px solid #d0d7de;padding:6px 10px;text-align:left;"
            + "overflow-wrap:anywhere;word-break:break-word}"
            + "th{background:#f4f4f6;font-weight:600}"
            + "tr:nth-child(even){background:#fafafa}"
            + "blockquote{border-left:3px solid #4F6DF5;margin:12px 0;padding:4px 16px;"
            + "color:#555;background:#f8f9ff}"
            + "img,svg{max-width:100%;height:auto}"
            + ".mermaid{text-align:center;margin:14px 0;break-inside:avoid;page-break-inside:avoid}"
            + ".mermaid svg{max-width:100%;height:auto}"
            + ".mermaid-error-msg{color:#b42318;font-size:12px;margin:8px 0 2px;white-space:pre-wrap}"
            + "@media print{"
            + "html,body{background:#fff !important;color:#111 !important}"
            + "#qn-content{max-width:none !important;width:auto !important;margin:0 !important;padding:0 !important}"
            + "a{color:inherit;text-decoration:underline}"
            + "pre,table,tr,td,th,img,svg,.mermaid,blockquote{break-inside:avoid;page-break-inside:avoid}"
            + "h1,h2,h3{break-after:avoid;page-break-after:avoid}"
            + "pre,code,td,th{white-space:pre-wrap;word-break:break-word;overflow-wrap:anywhere}"
            + "table{width:100%;table-layout:fixed}"
            + "}";

        /// <summary>只在 URL 带 print=1 时、等 load + Mermaid 完成调一次 window.print()。</summary>
        private const string AutoPrintScript =
              "(function(){"
            + "function hasFlag(){return /[?&]print=1(?:&|#|$)/.test(window.location.search||'');}"
            + "function maybePrint(){"
            + "if(window.__qnPrintCalled)return;"
            + "if(!hasFlag())return;"
            + "if(document.readyState!=='complete'||window.qnMermaidBusy)return;"
            + "window.__qnPrintCalled=true;"
            + "setTimeout(function(){window.print();},80);"
            + "}"
            + "function start(){"
            + "var p=(typeof window.qnMermaidRun==='function')?window.qnMermaidRun():Promise.resolve();"
            + "Promise.resolve(p).then(maybePrint,maybePrint);"
            + "}"
            + "if(document.readyState==='loading'){document.addEventListener('DOMContentLoaded',start);}else{start();}"
            + "window.addEventListener('load',function(){if(!window.qnMermaidBusy)maybePrint();});"
            + "})();";

        /// <summary>
        /// 纯函数：Markdown 文本 → 完整自包含 A4 打印 HTML（不读磁盘、不写磁盘）。
        /// baseHref 为文档目录的 file:/// URL（可空）；带 mermaid 围栏时引用同目录 mermaid.min.js。
        /// </summary>
        public static string BuildHtml(string markdown, string title, string baseHref)
        {
            string bodyHtml = MarkdownRenderer.RenderBody(markdown ?? string.Empty);
            bool hasMermaid = bodyHtml.IndexOf("language-mermaid", StringComparison.OrdinalIgnoreCase) >= 0
                || Regex.IsMatch(markdown ?? string.Empty, @"(?m)^\s*```\s*mermaid\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            var sb = new StringBuilder(bodyHtml.Length + 8192);
            sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            sb.Append("<title>").Append(WebUtility.HtmlEncode(title ?? string.Empty)).Append("</title>");
            if (!string.IsNullOrWhiteSpace(baseHref))
            {
                sb.Append("<base href=\"").Append(WebUtility.HtmlEncode(baseHref)).Append("\">");
            }
            sb.Append("<style>").Append(PrintCss).Append("</style>");
            sb.Append("</head><body><div id=\"qn-content\">");
            sb.Append(bodyHtml);
            sb.Append("</div>");
            if (hasMermaid)
            {
                sb.Append("<script src=\"").Append(MermaidFileName).Append("\"></script>");
            }
            sb.Append("<script>").Append(MarkdownRenderer.MermaidClientScript).Append("</script>");
            sb.Append("<script>").Append(AutoPrintScript).Append("</script>");
            sb.Append("</body></html>");
            return sb.ToString();
        }

        /// <summary>目录 → file:/// URL（补末尾斜杠，空格/中文由 Uri 转义；失败返回空串）。</summary>
        public static string FileUrlForDirectory(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return string.Empty;
                string full = Path.GetFullPath(dir);
                if (!full.EndsWith("\\", StringComparison.Ordinal)
                    && !full.EndsWith("/", StringComparison.Ordinal))
                {
                    full += Path.DirectorySeparatorChar;
                }
                return new Uri(full, UriKind.Absolute).AbsoluteUri;
            }
            catch (Exception ex)
            {
                Log.Warn("打印：目录转 file URL 失败（" + dir + "）：" + ex.Message);
                return string.Empty;
            }
        }

        /// <summary>常见安装位置里找 msedge.exe（找不到返回 null）。</summary>
        public static string FindEdgePath()
        {
            string[] roots =
            {
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramW6432"),
                Environment.GetEnvironmentVariable("LocalAppData")
            };
            for (int i = 0; i < roots.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(roots[i])) continue;
                try
                {
                    string p = Path.Combine(roots[i], "Microsoft", "Edge", "Application", "msedge.exe");
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        public sealed class PrintResult
        {
            public string HtmlPath;
            public string HtmlUrl;
            public bool IncludesMermaid;
            public bool MermaidRuntimeCopied;
            public bool EdgeLaunched;
            public bool ShellFallback;
            public string EdgePath;
            public string Error;
        }

        /// <summary>
        /// 写临时 HTML（+ 需要时拷 mermaid.min.js）并交给 Edge 打开（带 ?print=1）。
        /// 不等待 Edge 退出；失败不抛异常，结果放 <see cref="PrintResult"/>。
        /// </summary>
        public static PrintResult ExportAndOpen(string markdown, string title, string noteDir, string dataDir)
        {
            var result = new PrintResult();
            try
            {
                string baseHref = FileUrlForDirectory(noteDir);
                string html = BuildHtml(markdown, title, baseHref);
                result.IncludesMermaid = html.IndexOf("src=\"" + MermaidFileName + "\"",
                    StringComparison.OrdinalIgnoreCase) >= 0;

                string dir = Path.Combine(Path.GetTempPath(), "QuickNote", "print");
                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                string htmlPath = Path.Combine(dir, "print-" + stamp + ".html");
                File.WriteAllText(htmlPath, html, new UTF8Encoding(false));
                result.HtmlPath = htmlPath;
                result.HtmlUrl = new Uri(htmlPath, UriKind.Absolute).AbsoluteUri;

                if (result.IncludesMermaid)
                {
                    string root = string.IsNullOrWhiteSpace(dataDir)
                        ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data")
                        : dataDir;
                    string src = Path.Combine(root, MarkdownRenderer.RuntimeDirName, MermaidFileName);
                    string dst = Path.Combine(dir, MermaidFileName);
                    try
                    {
                        if (File.Exists(src))
                        {
                            File.Copy(src, dst, true);
                            result.MermaidRuntimeCopied = true;
                        }
                        else
                        {
                            Log.Warn("打印：找不到 Mermaid 运行时 " + src + "（图上将显示原始代码）");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("打印：拷贝 Mermaid 运行时失败：" + ex.Message);
                    }
                }

                string edge = FindEdgePath();
                result.EdgePath = edge;
                if (!string.IsNullOrEmpty(edge))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = edge,
                        Arguments = "--app=\"" + result.HtmlUrl + "?print=1\"",
                        UseShellExecute = false
                    };
                    Process.Start(psi);
                    result.EdgeLaunched = true;
                }
                else
                {
                    Log.Warn("打印：未找到 msedge.exe，退回 ShellExecute 打开 HTML：" + htmlPath);
                    Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true });
                    result.ShellFallback = true;
                }

                Log.Info("打印：HTML=" + htmlPath + " url=" + result.HtmlUrl
                         + " mermaid=" + result.IncludesMermaid
                         + " mermaidCopied=" + result.MermaidRuntimeCopied
                         + " base=" + (string.IsNullOrEmpty(baseHref) ? "<无>" : baseHref)
                         + " edge=" + (edge ?? "<未找到，ShellExecute>"));
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                Log.Error("打印：导出/打开失败：" + ex);
            }
            return result;
        }
    }
}
