using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 卡R §2.1：预览宿主的最小契约。
    ///
    /// 为什么要有它：native（MdXaml，<see cref="PreviewPane"/>）与 web（<see cref="PreviewPaneWeb"/>）
    /// 两个实现要能被 <c>EditorWindow.ShowPreviewPane/ClosePreviewPane</c> 用同一份代码接管 ——
    /// 宿主只认这个接口，不认具体控件类型。
    ///
    /// 放在本文件而不是单开一个文件：卡R 的新增文件白名单只有
    /// PreviewPaneWeb / SettingRow / data\preview-themes，接口跟着实现走不额外开文件。
    /// </summary>
    public interface IPreviewPane : IDisposable
    {
        /// <summary>面板标题（宿主用于状态栏/日志）。</summary>
        string Title { get; set; }

        /// <summary>控件是否可用（selftest 判据）。</summary>
        bool IsReady { get; }

        /// <summary>内核是否就绪（web = WebView2 起来；native = 控件可用）。</summary>
        bool CoreReady { get; }

        /// <summary>内核错误（web = Runtime 缺失等；native 恒为 null）。</summary>
        string CoreError { get; }

        /// <summary>最近一次渲染出来的 HTML（诊断/断言用）。</summary>
        string LastRenderedHtml { get; }

        /// <summary>历史开关（native 走 preview.exe 壳；web 忽略）。</summary>
        bool UseShellPreviewer { get; set; }

        /// <summary>渲染一段 Markdown（noteDir = 相对图片基准目录，docPath = 文档绝对路径）。</summary>
        Task<bool> RenderAsync(string markdown, string noteDir, string docPath);
    }

    /// <summary>
    /// 卡R：CSS 可编辑的预览宿主（<c>preview_engine = web</c> 时才创建）。
    ///
    /// 三条硬约束（都来自 handoff §2.1，别改）：
    ///   ① 懒加载：不打开预览 ⇒ 不 new WebView2、不起 msedgewebview2 进程；
    ///      <see cref="CoreWebView2Environment"/> 进程级缓存一份，之后每次只 EnsureCoreWebView2Async；
    ///   ② 关闭清空：宿主 Content=null → Dispose() ⇒ 浏览器进程要真的退出（不缓存实例）；
    ///   ③ 刷新不重载：首次 NavigateToString(壳 HTML)，之后一律 ExecuteScriptAsync("window.qnRender(...)")，
    ///      绝不二次 NavigateToString —— 那会把 scrollTop 打回 0。
    ///
    /// 已知红线：不用 WebView2CompositionControl（#5398）；CoreWebView2 只出现在本文件。
    /// </summary>
    public sealed partial class PreviewPaneWeb : UserControl, IPreviewPane
    {
        /// <summary>主题目录的虚拟主机名（data 目录映射到这里，CSS 用 https 引，避免 file:// 被拦）。</summary>
        private const string ThemeHost = "qnpreview.local";

        /// <summary>笔记目录的虚拟主机名（相对图片靠 &lt;base href&gt; 解析到这里）。</summary>
        private const string NoteHost = "qnnote.local";

        /// <summary>进程级环境缓存：同一进程里第二次开预览不再 CreateAsync（handoff §2.1）。</summary>
        private static CoreWebView2Environment _env;
        private static readonly object _envLock = new object();

        private WebView2 _browser;
        private bool _coreReady;
        private bool _disposed;
        private bool _navigated;
        private string _coreError;
        private string _lastHtml;
        private string _bodyHtml;
        private string _noteDir;
        private string _themeUrl;
        private DateTime _themeStamp = DateTime.MinValue;
        private double _lastScrollTop;

        public PreviewPaneWeb(QuickNoteConfig config)
        {
            InitializeComponent();
            _config = config;
            DataDir = config == null ? null : config.DataDir;
            _themeName = QuickNoteConfig.NormalizePreviewTheme(config == null ? null : config.PreviewTheme);
            _themeUrl = ThemeUrlFor(_themeName);
        }

        private readonly QuickNoteConfig _config;

        /// <summary>data 目录（preview-themes / preview-custom 的父目录）。</summary>
        public string DataDir { get; private set; }

        private string _themeName;

        public string Title { get; set; }

        public bool UseShellPreviewer { get; set; }

        public bool IsReady
        {
            get { return !_disposed && Host != null; }
        }

        public bool CoreReady
        {
            get { return _coreReady; }
        }

        public string CoreError
        {
            get { return _coreError; }
        }

        /// <summary>最近一次渲染的正文 HTML（selftest 的 &lt;h1&gt; 判据沿用同一口径）。</summary>
        public string LastRenderedHtml
        {
            get { return _lastHtml; }
        }

        /// <summary>当前主题名（不带扩展名）。</summary>
        public string CurrentTheme
        {
            get { return _themeName; }
        }

        /// <summary>壳 HTML 原文（含 <c>@import</c>）—— 「切主题后 @import 指向新文件」的断言读这个。</summary>
        public string ShellHtml
        {
            get { return MarkdownRenderer.Shell(_themeUrl); }
        }

        /// <summary>当前主题 CSS 的虚拟主机 URL（诊断用；断言从 ShellHtml 里读 @import）。</summary>
        public string ThemeUrl
        {
            get { return _themeUrl; }
        }

        /// <summary>切主题前记下的 scrollTop（切完再读，值必须一样）。</summary>
        public double LastScrollTop
        {
            get { return _lastScrollTop; }
        }

        private string ThemeUrlFor(string name)
        {
            return "https://" + ThemeHost + "/" + MarkdownRenderer.ThemeRelativePath(DataDir, name);
        }

        // ------------------------------------------------------------------ 渲染

        public async Task<bool> RenderAsync(string markdown, string noteDir, string docPath)
        {
            if (_disposed) return false;

            try
            {
                // 卡AF：Markdig 解析放到线程池，避免实时键入时占用 UI 线程。
                string bodyHtml = await Task.Run(delegate
                {
                    return MarkdownRenderer.RenderBody(markdown ?? string.Empty);
                }).ConfigureAwait(true);
                _noteDir = noteDir;

                bool core = await EnsureCoreAsync().ConfigureAwait(true);
                if (!core) return false;

                ApplyNoteHost();
                if (!_navigated)
                {
                    await NavigateShellAsync().ConfigureAwait(true);
                    _navigated = true;
                }

                MaybeReloadTheme();
                await ExecuteRenderAsync(bodyHtml).ConfigureAwait(true);
                // 卡AF：渲染成功后才更新「最近一次成功」快照；失败时保留上一次画面/HTML，不白屏。
                _bodyHtml = bodyHtml;
                _lastHtml = bodyHtml;
                Log.Info("预览（web）：渲染完成 字符=" + (markdown ?? string.Empty).Length
                         + " 主题=" + _themeName
                         + " 基准目录=" + (string.IsNullOrWhiteSpace(noteDir) ? "<无>" : noteDir));
                return true;
            }
            catch (Exception ex)
            {
                _coreError = ex.Message;
                Log.Error("预览（web）：渲染异常：" + ex);
                return false;
            }
        }

        /// <summary>切主题：只换 @import，用 qnSetTheme —— 不 NavigateToString，滚动位置保住。</summary>
        public async Task<bool> ApplyThemeAsync(string themeName)
        {
            if (_disposed) return false;

            string name = QuickNoteConfig.NormalizePreviewTheme(themeName);
            try
            {
                if (_coreReady && _browser != null)
                {
                    // ① 先记 scrollTop（断言：切完再记一次，两次必须相等）
                    _lastScrollTop = await ReadScrollTopAsync().ConfigureAwait(true);
                    _themeUrl = ThemeUrlFor(name);
                    _themeName = name;
                    // ② 只改 @import 那一行
                    await _browser.ExecuteScriptAsync("window.qnSetTheme(" + JsString(_themeUrl) + ")")
                        .ConfigureAwait(true);
                }
                else
                {
                    _themeUrl = ThemeUrlFor(name);
                    _themeName = name;
                }

                Log.Info("预览（web）：主题切到 " + _themeName + " @" + _themeUrl
                         + " scrollTop=" + _lastScrollTop.ToString("0.#", CultureInfo.InvariantCulture));
                return true;
            }
            catch (Exception ex)
            {
                _coreError = ex.Message;
                Log.Warn("预览（web）：切主题失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 把页面滚到指定位置（selftest 用它造一个非零 scrollTop，验证切主题不会把位置打回 0；
        /// 「保存 CSS 后重绘保住滚动位置」也走同一条路）。
        /// </summary>
        public async Task ScrollToAsync(double top)
        {
            if (_disposed || _browser == null || _browser.CoreWebView2 == null) return;
            try
            {
                await _browser.ExecuteScriptAsync(
                    "window.scrollTo(0," + top.ToString("0", CultureInfo.InvariantCulture) + ")")
                    .ConfigureAwait(true);
            }
            catch { }
        }

        private async Task<double> ReadScrollTopAsync()
        {
            if (_browser == null) return 0;
            try
            {
                string raw = await _browser.ExecuteScriptAsync("window.qnScrollTop()").ConfigureAwait(true);
                double v;
                if (double.TryParse((raw ?? string.Empty).Trim('"'), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out v))
                {
                    return v;
                }
            }
            catch { }
            return 0;
        }

        /// <summary>
        /// 「在编辑器打开当前 CSS → 保存」后重绘：比对主题文件的写入时间，变了就用带时间戳的 URL
        /// 重新 qnSetTheme（带 query 才能绕过 @import 缓存）。滚动位置照旧保住。
        /// </summary>
        private void MaybeReloadTheme()
        {
            try
            {
                string path = MarkdownRenderer.ThemeFullPath(DataDir, _themeName);
                if (!File.Exists(path)) return;

                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (_themeStamp == stamp) return;
                _themeStamp = stamp;

                if (_browser == null || _browser.CoreWebView2 == null) return;
                string url = _themeUrl + "?v=" + stamp.Ticks.ToString(CultureInfo.InvariantCulture);
                _browser.ExecuteScriptAsync("window.qnSetTheme(" + JsString(url) + ")");
                Log.Info("预览（web）：主题文件已更新，重新加载 " + path);
            }
            catch { }
        }

        private async Task ExecuteRenderAsync(string bodyHtml)
        {
            if (_browser == null) return;
            string baseHref = string.IsNullOrWhiteSpace(_noteDir) ? string.Empty : "https://" + NoteHost + "/";
            await _browser.ExecuteScriptAsync(
                "window.qnRender(" + JsString(bodyHtml ?? string.Empty) + "," + JsString(baseHref) + ")")
                .ConfigureAwait(true);
            // 卡AE：Mermaid 在 qnRender 里异步渲染（window.qnMermaidBusy）—— 等它完成再返回，
            // 保证调用方（selftest / 后续查询）拿到的是已渲染的 DOM。无图时一次查询即返回。
            await WaitMermaidIdleAsync(15000).ConfigureAwait(true);
        }

        /// <summary>等 window.qnMermaidBusy 从 true 变 false（无图/脚本缺失时立即返回）。</summary>
        private async Task<bool> WaitMermaidIdleAsync(int timeoutMs)
        {
            if (_browser == null || _browser.CoreWebView2 == null) return false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                string raw;
                try
                {
                    raw = await _browser.ExecuteScriptAsync("window.qnMermaidBusy===true")
                        .ConfigureAwait(true);
                }
                catch
                {
                    return false;
                }
                if (!string.Equals((raw ?? string.Empty).Trim(), "true", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                await Task.Delay(50).ConfigureAwait(true);
            }
            Log.Warn("预览（web）：等待 Mermaid 渲染超时 " + timeoutMs + "ms");
            return false;
        }

        /// <summary>selftest 用：在当前预览页面执行一段脚本并拿回 JSON/字符串结果。</summary>
        public async Task<string> EvaluateScriptAsync(string script)
        {
            if (_disposed || _browser == null || _browser.CoreWebView2 == null) return null;
            try
            {
                return await _browser.ExecuteScriptAsync(script ?? string.Empty).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Warn("预览（web）：脚本执行失败：" + ex.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------ 内核

        private async Task<bool> EnsureCoreAsync()
        {
            if (_coreReady) return true;
            if (_disposed) return false;

            if (_browser == null)
            {
                // 只有走到这里才真的 new WebView2 —— 懒加载的落点。
                // 不设 Width/Height：尺寸交给 Border/布局（上一个宿主就是这么被压扁的）。
                _browser = new WebView2
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                Host.Child = _browser;
            }

            // Runtime 缺失要给出可读原因（与 native 的 CoreError 口径一致：preview-render 打 ok=skip）
            string version = null;
            try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch (Exception ex) { _coreError = "WebView2 Runtime 缺失：" + ex.Message; }

            if (string.IsNullOrEmpty(version))
            {
                if (string.IsNullOrEmpty(_coreError)) _coreError = "WebView2 Runtime 缺失";
                Log.Warn("预览（web）：" + _coreError);
                return false;
            }

            try
            {
                CoreWebView2Environment env = _env;
                if (env == null)
                {
                    lock (_envLock)
                    {
                        if (_env == null)
                        {
                            // 缓存一份环境（同一进程复用，不再每次 CreateAsync）
                            _env = CoreWebView2Environment.CreateAsync(null, null, null)
                                .GetAwaiter().GetResult();
                        }
                        env = _env;
                    }
                }

                await _browser.EnsureCoreWebView2Async(env).ConfigureAwait(true);
                _coreReady = true;
                _coreError = null;

                try
                {
                    _browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                    _browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
                    _browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
                }
                catch { }

                ApplyThemeHost();
                // 卡AE：NavigateToString 页面是 about:blank 源，壳里 <script src=https://qnpreview.local/...>
                // 实测加载不到（window.mermaid undefined）。退路用 WebView2 的文档创建期注入，
                // 把本地 data\preview-runtime\mermaid.min.js 以脚本注入 —— 不走 CDN、不依赖页面源。
                await InjectMermaidRuntimeAsync().ConfigureAwait(true);
                return true;
            }
            catch (Exception ex)
            {
                _coreError = ex.Message;
                Log.Error("预览（web）：EnsureCoreWebView2Async 失败：" + ex);
                return false;
            }
        }

        private bool _mermaidInjected;

        /// <summary>
        /// 把本地 Mermaid 运行时注入到 WebView2 的每个新文档（文档创建期执行）。
        /// 失败只记日志：壳里的共用脚本会退化成原始代码块（mermaid-fallback），不白屏。
        /// </summary>
        private async Task InjectMermaidRuntimeAsync()
        {
            if (_mermaidInjected || _browser == null || _browser.CoreWebView2 == null) return;
            try
            {
                string root = string.IsNullOrWhiteSpace(DataDir)
                    ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data")
                    : DataDir;
                string path = Path.Combine(root, MarkdownRenderer.RuntimeDirName,
                    Path.GetFileName(MarkdownRenderer.MermaidRuntimeRelPath));
                if (!File.Exists(path))
                {
                    Log.Warn("预览（web）：找不到 Mermaid 运行时 " + path + "（图退化为代码块）");
                    return;
                }
                string source = File.ReadAllText(path, Encoding.UTF8);
                await _browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(source)
                    .ConfigureAwait(true);
                _mermaidInjected = true;
                Log.Info("预览（web）：已注入 Mermaid 运行时（" + source.Length + " 字符）");
            }
            catch (Exception ex)
            {
                Log.Warn("预览（web）：注入 Mermaid 运行时失败：" + ex.Message);
            }
        }

        /// <summary>把 data 目录映射成虚拟主机，CSS 走 https（file:// 会被 WebView2 拦）。</summary>
        private void ApplyThemeHost()
        {
            try
            {
                string dir = DataDir;
                if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                Directory.CreateDirectory(dir);
                _browser.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    ThemeHost, dir, CoreWebView2HostResourceAccessKind.Allow);
            }
            catch (Exception ex)
            {
                Log.Warn("预览（web）：主题虚拟主机映射失败：" + ex.Message);
            }
        }

        /// <summary>笔记目录映射（相对图片走 &lt;base href="https://qnnote.local/"&gt;）。</summary>
        private void ApplyNoteHost()
        {
            if (_browser == null || _browser.CoreWebView2 == null) return;
            if (string.IsNullOrWhiteSpace(_noteDir)) return;
            try
            {
                if (!Directory.Exists(_noteDir)) return;
                _browser.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    NoteHost, _noteDir, CoreWebView2HostResourceAccessKind.Allow);
            }
            catch (Exception ex)
            {
                Log.Warn("预览（web）：笔记目录映射失败：" + ex.Message);
            }
        }

        private Task NavigateShellAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            EventHandler<CoreWebView2NavigationCompletedEventArgs> handler = null;
            handler = delegate(object sender, CoreWebView2NavigationCompletedEventArgs e)
            {
                _browser.NavigationCompleted -= handler;
                tcs.TrySetResult(e.IsSuccess);
            };
            _browser.NavigationCompleted += handler;

            // 唯一一次 NavigateToString：只灌壳（样式 + qnRender/qnSetTheme 两个函数）
            _browser.NavigateToString(MarkdownRenderer.Shell(_themeUrl));

            // 兜底：导航事件理论上必来，真不来也别把预览卡死
            Task.Delay(4000).ContinueWith(delegate { tcs.TrySetResult(true); });
            return tcs.Task;
        }

        // ------------------------------------------------------------------ 释放

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _coreReady = false;

            try
            {
                if (_browser != null)
                {
                    // 先摘出可视化树，再 Dispose —— 否则 HWND 还挂着，进程不退出
                    Host.Child = null;
                    _browser.Dispose();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("预览（web）：释放异常：" + ex.Message);
            }

            _browser = null;
            _bodyHtml = null;
            _lastHtml = null;
            _noteDir = null;
        }

        // ------------------------------------------------------------------ 工具

        /// <summary>把字符串包成 JS 字符串字面量（转义 \\ &quot; 换行与控制字符）。</summary>
        private static string JsString(string value)
        {
            var sb = new StringBuilder(value == null ? 2 : value.Length + 2);
            sb.Append('"');
            if (value != null)
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '\\': sb.Append("\\\\"); break;
                        case '"': sb.Append("\\\""); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\t': sb.Append("\\t"); break;
                        case '\u2028': sb.Append("\\u2028"); break;
                        case '\u2029': sb.Append("\\u2029"); break;
                        default:
                            if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
