using System;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// WebView2 宿主服务（**只负责日历面板**）。
    ///
    /// 设计取舍：
    ///   · 懒初始化 —— 常驻托盘期间不碰 WebView2（runever 的教训：把重型 UI 拉进常驻进程会白占内存），
    ///     第一次 ShowPanel 才建窗、起 CoreWebView2。
    ///   · 初始化期间先把窗口屏外预热（1 像素都不给用户看见），拿到 CoreWebView2 后再贴到屏幕右下角。
    ///
    /// Markdown 预览（批I）已**搬出**本服务：预览改成 EditorWindow 右侧的内嵌面板
    /// （Views/PreviewPane），收开跟随列宽、收起即释放，和这里的日历面板互不相干。
    /// </summary>
    public sealed class WebHostService : IWebHostService, IDisposable
    {
        private PanelWindow _window;
        private Task<bool> _initTask;
        private bool _ready;
        private bool _disposed;

        /// <summary>CoreWebView2 是否就绪。</summary>
        public bool CoreReady
        {
            get { return _ready; }
        }

        /// <summary>宿主窗口当前是否可见（selftest 第 6 步用）。</summary>
        public bool IsVisible
        {
            get { return _window != null && _window.IsVisible; }
        }

        /// <summary>selftest 用：直接拿面板窗口断言「按内容定高 / 跟随鼠标」。</summary>
        internal PanelWindow PanelForTest
        {
            get { return _window; }
        }

        /// <summary>
        /// 卡K1 §3：最近一次「按内容定高」的快照（CSS 高度 / WebView2 实际高度，DIP）。
        /// 批G2 收尾会 Dispose 面板宿主（为了让 preview-mem 量到干净基线），
        /// 所以尺寸断言读这里，而不是回头摸已经被释放的窗口。
        /// </summary>
        public double PanelContentHeight { get; private set; }

        /// <summary>按内容定高后，WebView2 控件实际占用的高度（DIP）。</summary>
        public double PanelHostHeight { get; private set; }

        /// <summary>
        /// 卡P：面板后端（/api/panel/*）。由 AppShell 在读完配置后塞进来；
        /// 为 null 时面板与改造前完全一样（两个端点 404 → 前端静默降级）。
        /// </summary>
        internal PanelApiBridge Bridge { get; set; }

        // ============================================================
        // IWebHostService
        // ============================================================
        /// <summary>
        /// 2026-11-28：面板改成 WPF 原生绘制后，数据源由宿主注入（不再走 HTTP bridge）。
        /// 每次显示面板前调用一次 —— 配置可能已经变了。
        /// </summary>
        internal void AttachPanelSource(QuickNote.Cs.Services.IPanelEventSource source, string kind, Action<string, string> openMd, Action<string> openByName = null)
        {
            try
            {
                if (_window != null) _window.AttachSource(source, kind, openMd, openByName);
            }
            catch (Exception ex) { Log.Warn("面板：装配数据源失败 " + ex.Message); }
        }

        public void ShowPanel(string html)
        {
            var task = ShowPanelAsync(html);
            // 不阻塞调用方（热键回调），失败已在内部写日志
        }

        public void ShowMarkdown(string html)
        {
            var task = ShowMarkdownAsync(html);
        }

        public void HideAll()
        {
            try
            {
                if (_window != null && _window.IsVisible) _window.Hide();
                Log.Info("HideAll：宿主窗口 visible=" + IsVisible);
            }
            catch (Exception ex)
            {
                Log.Error("HideAll 异常: " + ex.Message);
            }
        }

        // ============================================================
        // 扩展 API（selftest 需要拿到「加载成功/失败」的确定结果）
        // ============================================================
        public async Task<bool> ShowPanelAsync(string html)
        {
            if (!await EnsureReadyAsync()) return false;

            // 2026-11-28：面板内容是 WebView2 里的 panel.html，它不读 WPF 资源字典；
            // 想让「深色跟随主窗」就得把配色方案告诉 Chromium —— panel.html 里有 prefers-color-scheme 分支。
            ApplyWebColorScheme();

            _window.SetPanelMode(true);
            bool ok = await _window.NavigateAsync(html);

            // 卡K1 §3：页面加载完再按内容定高（用户报的下方 ~250px 白块就是窗口比内容高）。
            if (ok)
            {
                try
                {
                    await _window.FitToContentAsync();
                    PanelContentHeight = _window.ContentHeight;
                    PanelHostHeight = _window.ContentHostHeight;
                }
                catch (Exception ex) { Log.Warn("ShowPanel：按内容定高失败：" + ex.Message); }
            }

            Log.Info("ShowPanel 完成 loaded=" + ok);
            return ok;
        }

        /// <summary>
        /// 把当前应用主题告诉 WebView2（panel.html 用 <c>prefers-color-scheme</c> 切深色/浅色）。
        /// 面板关闭再打开、或切主题后再次打开面板时都会重新下发。
        /// </summary>
        private void ApplyWebColorScheme()
        {
            try
            {
                var core = _window == null ? null : _window.Core;
                if (core == null) return;
                bool dark = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme()
                            == Wpf.Ui.Appearance.ApplicationTheme.Dark;
                core.Profile.PreferredColorScheme = dark
                    ? Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark
                    : Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
                Log.Info("面板：WebView2 配色方案 = " + (dark ? "Dark" : "Light"));
            }
            catch (Exception ex)
            {
                Log.Warn("面板：设置 WebView2 配色方案失败：" + ex.Message);
            }
        }

        public async Task<bool> ShowMarkdownAsync(string html)
        {
            if (!await EnsureReadyAsync()) return false;

            // 2026-11-28：预览也要吃主题（MarkdownRenderer 里有 prefers-color-scheme 深色分支）
            ApplyWebColorScheme();
            _window.SetMarkdownMode(true);
            bool ok = await _window.NavigateAsync(html);
            Log.Info("ShowMarkdown 完成 loaded=" + ok);
            return ok;
        }

        public Task<bool> EnsureReadyAsync()
        {
            if (_ready) return Task.FromResult(true);
            if (_initTask != null) return _initTask;

            _initTask = InitAsync();
            return _initTask;
        }

        public Task<string> ExecuteScriptAsync(string js)
        {
            if (_window == null || !_ready) return Task.FromResult<string>(null);
            return _window.ExecuteScriptAsync(js);
        }

        public double DpiScale
        {
            get { return _window != null ? _window.DpiScale : 1.0; }
        }

        private async Task<bool> InitAsync()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                _window = new PanelWindow();

                // 屏外预热：窗口必须真正 Show（WPF 才会建 HWND、跑 Loaded），但用户看不见
                _window.Left = -32000;
                _window.Top = -32000;
                _window.ShowActivated = false;
                _window.Show();

                bool ok = await _window.InitAsync();
                _ready = ok;

                // 卡P：面板后端必须在**导航之前**挂上（filter 加得早，第一次 bootstrap 就能拦到）
                if (ok && Bridge != null) Bridge.Attach(_window.Core);

                sw.Stop();
                if (ok)
                {
                    Log.Info("WebView2 初始化 OK，耗时 " + sw.ElapsedMilliseconds + "ms");
                }
                else
                {
                    Log.Error("WebView2 初始化失败（耗时 " + sw.ElapsedMilliseconds + "ms）");
                    try { _window.Close(); } catch { }
                    _window = null;
                }
                return ok;
            }
            catch (Exception ex)
            {
                sw.Stop();
                Log.Error("WebView2 宿主创建异常: " + ex);
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (_window != null)
                {
                    _window.Close();
                    _window = null;
                }
            }
            catch { }

            _ready = false;
            Log.Info("WebView2 宿主已释放");
        }
    }
}
