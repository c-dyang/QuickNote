using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace QuickNote.Cs
{
    /// <summary>
    /// 日历面板弹窗（原 MainWindow 正名而来）。2026-11-28 起内容是 **WPF 原生绘制**（<see cref="Views.CalendarPanelView"/>），
    /// 不再有 WebView2 —— 窗口只负责「定位 / 显隐 / 装配数据源」这三件事。
    ///
    /// ★ 本窗口不是编辑器主窗口。编辑器主窗口是 <see cref="EditorWindow"/>（菜单/文件树/标签页/状态栏）。
    ///   块0 把面板做成了 MainWindow，导致「主窗口」名不副实，故改名 PanelWindow。
    /// ★ 卡S：WebView2 时代的 Core / ExecuteScriptAsync / 定高解析全部删掉（面板已是原生控件，
    ///   那几条路只有「恒 null + 打日志」的效果，排障时反而误导）。
    /// ★ UserDataFolder 那段历史说明已无意义（不再建 WebView2 环境），一并删除。
    ///
    /// 卡K1 §3/§4：
    ///   · 日历面板改为**跟随鼠标**定位（光标所在屏的工作区、偏移 12、越界翻转、留 8px 钳边）；
    ///   · 窗口高按内容定（原生视图铺满窗口即可）；
    ///   · 两者都由纯函数 <see cref="ComputePlacement"/> 算，selftest 喂假光标即可断言，不动真鼠标。
    /// </summary>
    public partial class PanelWindow : Wpf.Ui.Controls.FluentWindow
    {
        /// <summary>顶部 TitleBar 的高度（DIP）：按内容定高时要把它加进窗口高度。</summary>
        internal const double CaptionBarHeight = 32;
        /// <summary>光标到面板左上角的偏移（DIP）。</summary>
        internal const double CursorGap = 12;

        /// <summary>面板离工作区边缘的最小距离（DIP）。</summary>
        internal const double WorkMargin = 8;

        /// <summary>日历面板固定宽度（DIP）；内容更宽时按内容宽，上限 560。</summary>
        internal const double PanelWidth = 380;

        /// <summary>内容定高的钳制上限 = 工作区高度的这个比例。</summary>
        internal const double MaxHeightRatio = 0.85;

        private TaskCompletionSource<bool> _ready;
        private bool _coreReady;
        private bool _followCursor;

        public PanelWindow()
        {
            InitializeComponent();

            // 2026-11-28：点别处/切到别的程序就自己收起来（Topmost 非激活弹窗的标准做法）。
            // 用 Dispatcher 延后一拍再判：激活瞬间可能被 IME / WebView2 子窗口短暂抢焦点，直接 Hide 会闪。
            Deactivated += OnDeactivatedHide;
            PreviewKeyDown += OnPreviewKeyDownHide;
        }

        /// <summary>失焦即隐藏（面板模式）。Markdown 模式走同一窗口，稍后也按此收。</summary>
        /// <summary>2026-11-28（用户纠正）：面板收起即释放数据，别让「关了还在内存里」。</summary>
        private void ReleasePanelView()
        {
            try { if (PanelView != null) PanelView.Release(); } catch { }
        }

        private void OnDeactivatedHide(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!IsVisible || IsActive) return;
                // 卡Y：编辑对话框 / 二次确认也是「面板失焦」，这时候收起面板会把用户的操作现场抹掉
                if (PanelView != null && PanelView.IsDialogOpen) return;
                Hide();
                ReleasePanelView();
                Log.Info("面板：失焦自动隐藏");
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>Esc 收起面板。</summary>
        private void OnPreviewKeyDownHide(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            Hide();
            e.Handled = true;
            Log.Info("面板：Esc 隐藏");
        }

        public bool IsCoreReady
        {
            get { return _coreReady; }
        }

        /// <summary>
        /// 卡S：面板内容高度（DIP）。原生面板不再"按 CSS 量高"，直接用视图实际高度 ——
        /// 断言「窗口高 ≈ 内容高」对原生面板的语义就是"视图铺满窗口"。
        /// </summary>
        public double ContentHeight
        {
            get { return PanelView == null ? 0 : PanelView.ActualHeight; }
        }

        /// <summary>面板内容宽度（DIP）。</summary>
        public double ContentWidth
        {
            get { return PanelView == null ? 0 : PanelView.ActualWidth; }
        }

        /// <summary>内容控件实际占用的高度（DIP）—— 断言「窗口高 ≈ 内容高」用它。</summary>
        public double ContentHostHeight
        {
            get { return PanelView == null ? 0 : PanelView.ActualHeight; }
        }

        /// <summary>初始化（幂等；多次调用返回同一个 Task）。原生面板只等 Loaded，不建浏览器环境。</summary>
        public Task<bool> InitAsync()
        {
            if (_ready != null) return _ready.Task;

            _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            if (IsLoaded)
            {
                var ignored = InitCoreAsync();
            }
            else
            {
                Loaded += delegate { var ignored = InitCoreAsync(); };
            }

            return _ready.Task;
        }

        /// <summary>
        /// 装配数据源（由 WebHostService 在每次显示面板前调用）。
        ///
        /// A5（2026-11-30）：装配参数**先记下来**，<see cref="PanelView"/> 没就绪时不能直接丢掉 ——
        /// 以前这里第一句就是 <c>if (PanelView == null) return;</c>，那一丢之后没有任何补接线，
        /// 面板建好了也没有 OpenMdRequested，用户点日记就是「宿主未接线，日记打不开」。
        /// 现在存起来，<see cref="InitCoreAsync"/>（视图 Loaded 之后）补应用一次。
        /// </summary>
        internal void AttachSource(QuickNote.Cs.Services.IPanelEventSource source, string kind, Action<string, string> openMd,
                                   Action<string> openByName = null, string defaultCalendarId = null)
        {
            _pendingSource = source;
            _pendingKind = kind;
            _pendingOpenMd = openMd;
            _pendingOpenByName = openByName;
            _pendingDefaultCalendarId = defaultCalendarId;
            _pendingAttachSet = true;

            // 视图已就绪就当场应用；没就绪则留给 InitCoreAsync。
            TryApplyPendingAttach();
        }

        // A5：待应用的装配参数（View 未就绪时先存着）。
        private bool _pendingAttachSet;
        private QuickNote.Cs.Services.IPanelEventSource _pendingSource;
        private string _pendingKind;
        private Action<string, string> _pendingOpenMd;
        private Action<string> _pendingOpenByName;
        private string _pendingDefaultCalendarId;

        /// <summary>
        /// 把暂存的装配参数应用到视图上；视图还没就绪 ⇒ 返回 false（参数留着，下次再试）。
        /// 应用成功后清掉暂存标志：同一份参数只应用一次，避免重复 AttachSource 把代次多推一格。
        /// </summary>
        private bool TryApplyPendingAttach()
        {
            if (!_pendingAttachSet) return false;
            Views.CalendarPanelView view = PanelView;
            if (view == null) return false;

            view.OpenMdRequested = _pendingOpenMd;
            view.OpenByNameRequested = _pendingOpenByName;
            view.DefaultCalendarId = _pendingDefaultCalendarId;
            // 2026-11-28（①）：这里**只装配**，不触发加载 —— 加载统一由 NavigateAsync 做。
            // 之前 AttachAsync 内部 reload 一次、ShowPanel→NavigateAsync 又 reload 一次，
            // 实测每次开面板都把 4 个日历拉两遍（首屏 34s 里有一半是重复的）。
            view.AttachSource(_pendingSource, _pendingKind);

            _pendingAttachSet = false;
            Log.Info("面板：装配已应用到视图（kind=" + (_pendingKind ?? "?")
                     + " openMd=" + (_pendingOpenMd != null) + "）");
            return true;
        }

        /// <summary>2026-11-28：面板已改 WPF 原生绘制，不再初始化 WebView2。</summary>
        private Task InitCoreAsync()
        {
            _coreReady = true;
            TryApplyPendingAttach();     // A5：视图 Loaded 之后补接线（之前被丢掉的装配在这里补上）
            _ready.TrySetResult(true);
            return Task.FromResult(true);
        }

        /// <summary>卡Y：日历数据还在后台拉（面板已在屏幕上，只是列表还没回来）。</summary>
        internal bool IsPanelLoading
        {
            get { return PanelView != null && PanelView.IsLoading; }
        }

        /// <summary>这一轮加载已经跑了多久（毫秒）；没在加载 = 0。宿主判「卡死」用。</summary>
        internal double PanelLoadingForMs
        {
            get { return PanelView == null ? 0 : PanelView.LoadingForMs; }
        }

        /// <summary>宿主判定加载卡死时把在飞的那一轮作废（A2），之后热键才能重新展开。</summary>
        internal void AbandonPanelLoad(string reason)
        {
            try
            {
                if (PanelView != null) PanelView.AbandonInFlight(reason);
            }
            catch (Exception ex) { Log.Warn("面板：作废在飞加载失败 " + ex.Message); }
        }

        /// <summary>卡Y：selftest / 宿主自查用的视图入口（不额外造控件）。</summary>
        internal Views.CalendarPanelView ViewForTest
        {
            get { return PanelView; }
        }

        /// <summary>刷新面板内容。</summary>
        /// <summary>
        /// 2026-11-28：入参 html 已不再使用（原生日历面板），仅触发一次数据刷新。
        /// 卡Y（2026-11-29）：**这里不再 await 数据**。以前是
        /// <c>await PanelView.ReloadAsync()</c> → CalDAV 4.8 s，整条链扣住 UI 线程时
        /// 窗口不出、WM_HOTKEY 在队列里堆着；现在只把后台那一轮「点着」（单飞）就返回，
        /// 画面由 <see cref="Views.CalendarPanelView"/> 自己先摆、数据回来再重画。
        /// </summary>
        public Task<bool> NavigateAsync(string html)
        {
            try
            {
                if (PanelView != null)
                {
                    var ignored = PanelView.BeginLoadAsync();
                }
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                Log.Error("面板：刷新失败 " + ex.Message);
                return Task.FromResult(false);
            }
        }

        public double DpiScale
        {
            get
            {
                try
                {
                    // VisualTreeHelper.GetDpi 在 Show 之前也能给出系统 DPI（PresentationSource 会返回 null）
                    System.Windows.DpiScale dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
                    if (dpi.DpiScaleX > 0.1 && dpi.DpiScaleX < 8) return dpi.DpiScaleX;
                }
                catch { }

                HwndSource src = PresentationSource.FromVisual(this) as HwndSource;
                if (src != null && src.CompositionTarget != null)
                    return src.CompositionTarget.TransformToDevice.M11;
                return 1.0;
            }
        }

        public void SetPanelMode(bool activate)
        {
            ApplyMode(PanelWidth, 620, activate, true);
        }

        public void SetMarkdownMode(bool activate)
        {
            ApplyMode(760, 760, activate, false);
        }

        private void ApplyMode(double width, double height, bool activate, bool followCursor)
        {
            _followCursor = followCursor;
            Width = width;
            Height = height;

            PlaceWindow();

            if (!IsVisible)
            {
                // 卡Z（2026-11-29，闪退修复）：窗口一旦 Close 过，WPF 的 Window.Show() 会抛
                // InvalidOperationException（VerifyCanShow）。这条异常在 Dispatcher 线程上没人接，
                // 直接杀进程 —— 用户侧表现就是"按热键闪退"（事件日志 CLR20r3 / 0xe0434352）。
                // 这里只做防护：不再 Show 死窗口，交由宿主重建；异常绝不外抛。
                try
                {
                    Show();
                }
                catch (InvalidOperationException ex) when (HasBeenClosed)
                {
                    Log.Warn("面板：窗口已关闭，忽略本次 Show（等宿主重建）：" + ex.Message);
                    return;
                }
            }

            if (activate)
            {
                try { Activate(); } catch { }
            }
        }

        /// <summary>卡Z：这个窗口是否已经被 Close 过（关闭后 WPF 不允许再 Show）。</summary>
        public bool HasBeenClosed { get; private set; }

        protected override void OnClosed(EventArgs e)
        {
            HasBeenClosed = true;
            base.OnClosed(e);
        }

        /// <summary>
        /// 按当前 Width/Height 重新定位：日历面板贴光标（偏移 12、越界翻转、钳进工作区留 8）；
        /// Markdown 形态沿用旧的「主屏右下角、离边 24」。
        /// </summary>
        private void PlaceWindow()
        {
            double scale = DpiScale;
            if (scale <= 0.1) scale = 1.0;

            bool flippedX, flippedY;
            Rect spot;

            if (_followCursor)
            {
                int px = 0, py = 0;
                bool hasCursor = NativeCursor.TryGetPosition(out px, out py);

                Rect work = hasCursor
                    ? NativeCursor.WorkAreaDip(px, py, scale)
                    : PrimaryWorkAreaDip(scale);

                double cx = hasCursor ? px / scale : work.Left + 40;
                double cy = hasCursor ? py / scale : work.Top + 40;

                spot = ComputePlacement(work, cx, cy, ActualWidthOr(Width), ActualHeightOr(Height),
                    out flippedX, out flippedY);
            }
            else
            {
                Rect work = PrimaryWorkAreaDip(scale);
                double w = ActualWidthOr(Width);
                double h = ActualHeightOr(Height);
                spot = new Rect(
                    Math.Max(work.Left + WorkMargin, work.Right - w - 24),
                    Math.Max(work.Top + WorkMargin, work.Bottom - h - 24),
                    w, h);
                flippedX = false;
                flippedY = false;
            }

            Left = spot.Left;
            Top = spot.Top;
        }

        // Width/Height 是我们刚设的权威值；未设（NaN）时才回落到布局结果。
        // 不能用 ActualHeight：刚改完尺寸时它是旧值（窗口 resize 是异步的），会算错翻转/钳边的位置。
        private double ActualWidthOr(double fallback)
        {
            return double.IsNaN(Width) ? (ActualWidth > 0.5 ? ActualWidth : fallback) : Width;
        }

        private double ActualHeightOr(double fallback)
        {
            return double.IsNaN(Height) ? (ActualHeight > 0.5 ? ActualHeight : fallback) : Height;
        }

        private static Rect PrimaryWorkAreaDip(double scale)
        {
            try
            {
                System.Drawing.Rectangle r = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
                return new Rect(r.X / scale, r.Y / scale, Math.Max(1, r.Width / scale), Math.Max(1, r.Height / scale));
            }
            catch
            {
                return new Rect(0, 0, 1920, 1040);
            }
        }

        /// <summary>
        /// 纯函数：给定工作区、光标点（都是 DIP）和面板尺寸，算出左上角。
        /// 规则（卡K1 §4）：默认光标右下 12px；右侧/下方放不下就翻到光标另一侧；最后钳进工作区留 8px。
        /// </summary>
        internal static Rect ComputePlacement(Rect work, double cursorX, double cursorY,
                                              double width, double height,
                                              out bool flippedX, out bool flippedY)
        {
            if (width <= 0) width = PanelWidth;
            if (height <= 0) height = 240;
            if (work.Width <= 0 || work.Height <= 0) work = new Rect(0, 0, 1920, 1040);

            flippedX = false;
            flippedY = false;

            double left = cursorX + CursorGap;
            double top = cursorY + CursorGap;

            if (left + width > work.Right - WorkMargin)
            {
                left = cursorX - CursorGap - width;
                flippedX = true;
            }
            if (top + height > work.Bottom - WorkMargin)
            {
                top = cursorY - CursorGap - height;
                flippedY = true;
            }

            // 翻到另一侧也可能出界（光标贴边 / 面板比工作区还宽）⇒ 最后钳进工作区
            left = ClampAxis(left, work.Left + WorkMargin, work.Right - WorkMargin - width);
            top = ClampAxis(top, work.Top + WorkMargin, work.Bottom - WorkMargin - height);

            return new Rect(left, top, width, height);
        }

        private static double ClampAxis(double value, double min, double max)
        {
            if (max < min) return min;   // 工作区比面板还小：贴左上角，至少保证可见
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        /// <summary>
        /// 卡K1 §3：按内容定高。panel.html 的卡片实际只有 ~570px 高，窗口却写死 620 ⇒ 下方一条白块。
        /// 这里量 document 的 scrollHeight/scrollWidth，换算 DIP 后设窗口尺寸并重新定位；
        /// 高度钳到「光标所在屏工作区的 85%」，宽度下限 380、上限 560。
        /// 选这条而不是「让 panel.html 撑满 100vh」：不动 card3-panel 的交付文件，也不影响其它宿主。
        /// </summary>
        public async Task<bool> FitToContentAsync()
        {
            // 2026-11-28（③-1）：面板已改 WPF 原生绘制，没有 CSS 内容高度可量 → 直接返回。
            // 卡S：原来量高度用的 JS 结果解析（TryParsePair / Fmt）已一并删除 —— 那段是 WebView2 时代的路。
            await Task.CompletedTask;
            return true;
        }
    }

    /// <summary>面板定位用的最小 Win32 封装（只读光标与显示器，不改任何系统设置）。</summary>
    internal static class NativeCursor
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        /// <summary>物理像素光标位置。</summary>
        internal static bool TryGetPosition(out int x, out int y)
        {
            POINT p;
            if (!GetCursorPos(out p)) { x = 0; y = 0; return false; }
            x = p.X;
            y = p.Y;
            return true;
        }

        /// <summary>光标所在屏的工作区，换算成 DIP。</summary>
        internal static Rect WorkAreaDip(int physicalX, int physicalY, double scale)
        {
            try
            {
                System.Windows.Forms.Screen screen =
                    System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(physicalX, physicalY));
                System.Drawing.Rectangle r = screen.WorkingArea;
                double s = scale > 0.1 ? scale : 1.0;
                return new Rect(r.X / s, r.Y / s, Math.Max(1, r.Width / s), Math.Max(1, r.Height / s));
            }
            catch
            {
                return new Rect(0, 0, 1920, 1040);
            }
        }
    }
}
