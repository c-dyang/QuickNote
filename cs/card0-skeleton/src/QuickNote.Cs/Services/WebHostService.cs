using System;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 面板宿主服务（**只负责日历面板**）。2026-11-28 起面板是 WPF 原生绘制，
    /// 这个类退化成「懒建 PanelWindow + 装配数据源 + 显隐」的一层薄壳，内部已无浏览器对象。
    ///
    /// 设计取舍：
    ///   · 懒初始化 —— 常驻托盘期间不建窗（runever 的教训：把重型 UI 拉进常驻进程会白占内存），
    ///     第一次 ShowPanel 才建窗。
    ///   · 初始化期间先把窗口屏外预热（1 像素都不给用户看见），就绪后再贴到光标旁边。
    ///
    /// Markdown 预览（批I）已**搬出**本服务：预览改成 EditorWindow 右侧的内嵌面板
    /// （Views/PreviewPane），开合跟随列宽、收起即释放，和这里的日历面板互不相干。
    /// </summary>
    public sealed class WebHostService : IWebHostService, IDisposable
    {
        private PanelWindow _window;
        private Task<bool> _initTask;
        private bool _ready;
        private bool _disposed;

        // 卡Y：面板热键的「去抖窗口 + 进行中标志」。WM_HOTKEY 是投递到注册线程的消息，
        // UI 线程一忙就全在队列里堆着，松手后一次性涌出；这两个状态量把「连按 5 次」
        // 收敛成「只跑一次装配 + 首屏加载」，其余只把窗口置前。
        private DateTime _lastShowUtc = DateTime.MinValue;
        private int _showInFlight;
        private int _coalesced;

        /// <summary>
        /// 卡Y：「面板已经在用户眼前」这个事实。不能用 <see cref="IsVisible"/> 代替 ——
        /// 初始化时窗口会先屏外预热（IsVisible 已经是 true），拿它判重入会把第一次热键也吞掉。
        /// 窗口一旦不可见（失焦收 / Esc / HideAll）就复位。
        /// </summary>
        private bool _presented;

        /// <summary>卡Y：热键去抖窗口（毫秒）。窗口内的重复触发只置前，不再重新装配/加载。</summary>
        internal int ShowDebounceMs { get; set; }

        /// <summary>
        /// A2（2026-11-30）：一轮加载跑多久算「卡死」（毫秒）。
        /// 正常最坏情况 = 日历层 8 s + md 层 4 s（A1 的超时），留一倍余量取 15 s。
        /// 超过就作废这一轮、按「没在加载」重新展开 —— 否则 <c>busy=true</c> 会让之后每次热键
        /// 都走「合并」分支，面板永远出不来（用户实测的自锁就是这个）。
        /// </summary>
        internal int PanelLoadStallMs { get; set; }

        // A5（2026-11-30）：窗口还没建时收到的装配参数先存着，InitAsync 建好窗口后补接线。
        // 不这么做的话，**第一次**热键开出来的面板既没有数据源、也没有 OpenMdRequested，
        // 用户点日记就只会看到「宿主未接线 OpenMdRequested，日记打不开」。
        private bool _pendingAttachSet;
        private IPanelEventSource _pendingSource;
        private string _pendingKind;
        private Action<string, string> _pendingOpenMd;
        private Action<string> _pendingOpenByName;
        private string _pendingDefaultCalendarId;

        public WebHostService()
        {
            ShowDebounceMs = 400;
            PanelLoadStallMs = 15000;
        }

        /// <summary>卡Y：面板是否正在后台拉数据（3.1 的单飞 Task 未完成）。</summary>
        internal bool IsPanelLoading
        {
            get { return _window != null && _window.IsPanelLoading; }
        }

        /// <summary>卡Y：被合并掉的触发次数（诊断 / selftest 可读）。</summary>
        internal int CoalescedCount
        {
            get { return System.Threading.Volatile.Read(ref _coalesced); }
        }

        /// <summary>面板宿主是否就绪。</summary>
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
        internal void AttachPanelSource(QuickNote.Cs.Services.IPanelEventSource source, string kind, Action<string, string> openMd,
                                        Action<string> openByName = null, string defaultCalendarId = null)
        {
            // A5：先存下来 —— 第一次热键时窗口还没建，以前这里 `if (_window != null)` 直接丢掉，
            // 之后没人再接线（那次开出来的面板既没数据源也打不开日记）。
            _pendingSource = source;
            _pendingKind = kind;
            _pendingOpenMd = openMd;
            _pendingOpenByName = openByName;
            _pendingDefaultCalendarId = defaultCalendarId;
            _pendingAttachSet = true;

            try
            {
                if (_window != null) _window.AttachSource(source, kind, openMd, openByName, defaultCalendarId);
            }
            catch (Exception ex) { Log.Warn("面板：装配数据源失败 " + ex.Message); }
        }

        /// <summary>A5：窗口就绪后把暂存的装配参数补上（暂存不清 —— 窗口被重建时还要用）。</summary>
        private void ApplyPendingAttach()
        {
            if (!_pendingAttachSet || _window == null) return;
            try
            {
                _window.AttachSource(_pendingSource, _pendingKind, _pendingOpenMd,
                                     _pendingOpenByName, _pendingDefaultCalendarId);
            }
            catch (Exception ex) { Log.Warn("面板：补装配数据源失败 " + ex.Message); }
        }

        public void ShowPanel(string html)
        {
            var task = ShowPanelAsync(html);
            // 不阻塞调用方（热键回调），失败已在内部写日志
        }

        /// <summary>
        /// 卡Y：面板热键的**唯一入口**（AppShell 的热键回调只调它）。
        ///
        /// 规则：
        ///   · 去抖 —— 距上次真正展开不到 <see cref="ShowDebounceMs"/> 的触发直接合并；
        ///   · 重入合并 —— 面板已可见、或后台还在拉数据、或装配正进行中 ⇒ 只置前 + 保留上次内容；
        ///   · 合并时**不动数据源、不触发加载**（装配只走一次，ListAsync 也只会被调一次）。
        ///
        /// <paramref name="assemble"/> 是 AppShell 装配数据源那段（含 md 打开回调的接线）。
        /// </summary>
        /// <returns>true = 这一次真的展开了面板；false = 被合并（只置前）。</returns>
        internal bool ShowPanelCoalesced(Action assemble, string html)
        {
            DateTime now = DateTime.UtcNow;
            bool tooSoon = _lastShowUtc != DateTime.MinValue
                           && (now - _lastShowUtc).TotalMilliseconds < ShowDebounceMs;

            // A2：busy 不能只看「IsLoading 是不是 true」—— 一轮挂死的加载会让它永远为 true，
            // 于是之后每次热键都被合并成「只置前」，面板再也展不开（用户实测的自锁）。
            // 所以按「已经加载了多久」判：超过 PanelLoadStallMs 视为卡死，先作废再照常展开。
            double loadingMs = PanelLoadingMsNow();
            if (loadingMs > PanelLoadStallMs)
            {
                Log.Warn("面板热键：加载已持续 " + (long)loadingMs + "ms（阈值 " + PanelLoadStallMs
                         + "ms），判定卡死，作废这一轮后重新展开");
                if (_window != null) _window.AbandonPanelLoad("宿主判定加载卡死 " + (long)loadingMs + "ms");
                loadingMs = PanelLoadingMsNow();
            }

            bool busy = _presented || loadingMs > 0;

            if (!tooSoon && !busy && System.Threading.Interlocked.CompareExchange(ref _showInFlight, 1, 0) != 0)
            {
                busy = true;   // 另一次触发正在装配（同步段），本次让位
            }

            if (tooSoon || busy)
            {
                System.Threading.Interlocked.Increment(ref _coalesced);
                BringToFront();
                Log.Info("面板热键：合并（tooSoon=" + tooSoon + " presented=" + _presented
                         + " loading=" + IsPanelLoading + " loadingMs=" + (long)loadingMs + "）");
                return false;
            }

            _lastShowUtc = now;
            _presented = true;
            try
            {
                if (assemble != null) assemble();
                PresentAsync(html);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("面板热键：展开失败 " + ex);
                _presented = false;
                return false;
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _showInFlight, 0);
            }
        }

        /// <summary>A2：当前这一轮加载跑了多久（毫秒）；没在加载 = 0。</summary>
        private double PanelLoadingMsNow()
        {
            try { return _window == null ? 0 : _window.PanelLoadingForMs; }
            catch (Exception) { return 0; }
        }

        /// <summary>
        /// 卡Y：展开面板并「记账」—— 展开失败（窗口没建起来）必须把 <c>_presented</c> 复位，
        /// 否则后面每一次热键都会被当成「已经展示过」而只置前，面板永远出不来。
        /// </summary>
        private async void PresentAsync(string html)
        {
            bool ok = await ShowPanelAsync(html).ConfigureAwait(true);
            if (!ok)
            {
                _presented = false;
                Log.Warn("面板热键：展开未成功，已复位「已展示」标志（下次热键会重试）");
            }
        }

        /// <summary>
        /// 卡Y：只把面板置前（隐藏了就按面板形态显示、最小化就还原），**不碰数据**。
        /// </summary>
        internal void BringToFront()
        {
            try
            {
                if (_window == null) return;
                if (!_window.IsVisible)
                {
                    _window.SetPanelMode(true);
                    _presented = true;
                    // 收起时视图已经 Release 过数据（2026-11-28 的"关了要回收"），
                    // 这里只是"再点着"后台那一轮把内容恢复回来 —— 单飞，不会叠着拉。
                    var ignored = _window.NavigateAsync(string.Empty);
                    return;
                }
                if (_window.WindowState == System.Windows.WindowState.Minimized)
                {
                    _window.WindowState = System.Windows.WindowState.Normal;
                }
                _window.Activate();
                _presented = true;
            }
            catch (Exception ex)
            {
                Log.Warn("面板：置前失败 " + ex.Message);
            }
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

            _window.SetPanelMode(true);
            _presented = true;   // 卡Y：从这一刻起面板在用户眼前，重复热键只置前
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

        public async Task<bool> ShowMarkdownAsync(string html)
        {
            if (!await EnsureReadyAsync()) return false;

            _window.SetMarkdownMode(true);
            bool ok = await _window.NavigateAsync(html);
            Log.Info("ShowMarkdown 完成 loaded=" + ok);
            return ok;
        }

        public Task<bool> EnsureReadyAsync()
        {
            // 卡Z（2026-11-29，闪退修复）：宿主窗口一旦 Close，_ready 仍为 true、_window 仍非 null，
            // 但那个 Window 不能再 Show —— 之前下次热键就在 Dispatcher 线程抛
            // InvalidOperationException(VerifyCanShow)，无人接管直接杀进程（CLR20r3 / 0xe0434352）。
            // 这里统一判活：死了就退回未初始化状态，让调用方重建一个。
            if (_window != null && _window.HasBeenClosed)
            {
                Log.Warn("面板宿主：窗口已关闭，丢弃旧实例准备重建");
                _window = null;
                _ready = false;
                _initTask = null;
            }

            if (_ready) return Task.FromResult(true);
            if (_initTask != null)
            {
                if (!_initTask.IsCompleted) return _initTask;
                // 2026-11-30（卡 qn-panel 收尾）：已结束的**失败**结果不能复用 ——
                // 否则一次初始化失败后面板永远打不开（只有重启程序才恢复）。
                if (_initTask.Status == TaskStatus.RanToCompletion && _initTask.Result) return _initTask;
                _initTask = null;
            }

            _initTask = InitAsync();
            return _initTask;
        }

        /// <summary>
        /// 卡S：原生面板没有脚本层，注入恒不可用（保留签名只为 <c>--dpi-diag</c> 那条诊断读取时不炸）。
        /// </summary>
        public Task<string> ExecuteScriptAsync(string js)
        {
            return Task.FromResult<string>(null);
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
                // 卡Y：任何一次收起（失焦 / Esc / HideAll）都把「已展示」复位，
                // 下一次热键才是真正重新展开（并重新走一次装配 + 首屏加载）。
                _window.IsVisibleChanged += delegate
                {
                    if (!_window.IsVisible) _presented = false;
                };

                // 屏外预热：窗口必须真正 Show（WPF 才会建 HWND、跑 Loaded），但用户看不见
                _window.Left = -32000;
                _window.Top = -32000;
                _window.ShowActivated = false;
                _window.Show();

                bool ok = await _window.InitAsync();
                _ready = ok;

                // A5：窗口建好了 ⇒ 把第一次热键时暂存的装配补上（数据源 + OpenMdRequested）。
                if (ok) ApplyPendingAttach();

                sw.Stop();
                if (ok)
                {
                    Log.Info("面板宿主初始化 OK，耗时 " + sw.ElapsedMilliseconds + "ms");
                }
                else
                {
                    Log.Error("面板宿主初始化失败（耗时 " + sw.ElapsedMilliseconds + "ms）");
                    try { _window.Close(); } catch { }
                    _window = null;
                }
                return ok;
            }
            catch (Exception ex)
            {
                sw.Stop();
                Log.Error("面板宿主创建异常: " + ex);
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
            Log.Info("面板原生宿主已释放（PanelWindow + 日历视图）");
        }
    }
}
