using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace QuickNote.Cs
{
    /// <summary>
    /// 日历面板弹窗（原 MainWindow 正名而来）：一张内嵌 WebView2，两种形态（日历面板 / Markdown 760×760）。
    ///
    /// ★ 本窗口不是编辑器主窗口。编辑器主窗口是 <see cref="EditorWindow"/>（菜单/文件树/标签页/状态栏）。
    ///   块0 把面板做成了 MainWindow，导致「主窗口」名不副实，故改名 PanelWindow。
    ///
    /// ★ WebView2 的初始化时机：WPF 控件必须先进可视树（拿到 HWND）才能 EnsureCoreWebView2Async，
    ///   所以 InitAsync 挂在 Loaded 上，调用方负责先 Show（selftest 里是屏外预热）。
    /// ★ UserDataFolder 显式指到 %LOCALAPPDATA%\QuickNote\webview2：
    ///   默认值在 exe 旁边，常驻程序可能装在只读目录 ⇒ 直接起不来。
    ///
    /// 卡K1 §3/§4：
    ///   · 日历面板改为**跟随鼠标**定位（光标所在屏的工作区、偏移 12、越界翻转、留 8px 钳边）；
    ///   · 窗口高按 panel.html 的 scrollHeight 定（用户报下方 ~250px 白块，就是窗口比内容高）；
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
        private void OnDeactivatedHide(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!IsVisible || IsActive) return;
                Hide();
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
        /// 卡P：CoreWebView2 本体（宿主用来挂 <c>WebResourceRequested</c> 面板后端）。
        /// 未就绪返回 null —— 调用方（WebHostService）在 InitAsync 成功之后才取。
        /// </summary>
        public CoreWebView2 Core
        {
            get { return _coreReady && ViewControl != null ? ViewControl.CoreWebView2 : null; }
        }

        /// <summary>最近一次按内容量到的 CSS 高度（DIP）；未量到为 0。</summary>
        public double ContentHeight { get; private set; }

        /// <summary>最近一次按内容量到的 CSS 宽度（DIP）；未量到为 0。</summary>
        public double ContentWidth { get; private set; }

        /// <summary>WebView2 控件实际占用的高度（DIP）—— 断言「窗口高 ≈ 内容高」用它。</summary>
        public double ContentHostHeight
        {
            get { return ViewControl == null ? 0 : ViewControl.ActualHeight; }
        }

        /// <summary>初始化 CoreWebView2（幂等；多次调用返回同一个 Task）。</summary>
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

        private async Task InitCoreAsync()
        {
            try
            {
                if (_coreReady)
                {
                    _ready.TrySetResult(true);
                    return;
                }

                string dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickNote", "webview2");
                Directory.CreateDirectory(dataDir);

                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataDir, null);
                await ViewControl.EnsureCoreWebView2Async(env);

                _coreReady = true;
                Log.Info("CoreWebView2 就绪，版本=" + (ViewControl.CoreWebView2.Environment.BrowserVersionString ?? "?"));
                _ready.TrySetResult(true);
            }
            catch (Exception ex)
            {
                Log.Error("CoreWebView2 初始化失败: " + ex);
                _ready.TrySetResult(false);
            }
        }

        /// <summary>把一段 HTML 灌进 WebView2，等 NavigationCompleted（<see cref="CoreWebView2NavigationCompletedEventArgs.IsSuccess"/>）。</summary>
        public async Task<bool> NavigateAsync(string html)
        {
            if (!_coreReady || ViewControl.CoreWebView2 == null)
            {
                Log.Warn("NavigateAsync：CoreWebView2 未就绪");
                return false;
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<CoreWebView2NavigationCompletedEventArgs> handler = null;
            handler = delegate (object s, CoreWebView2NavigationCompletedEventArgs e)
            {
                ViewControl.CoreWebView2.NavigationCompleted -= handler;
                Log.Info("导航完成 IsSuccess=" + e.IsSuccess + " WebErrorStatus=" + e.WebErrorStatus
                         + " httpStatus=" + e.HttpStatusCode);
                tcs.TrySetResult(e.IsSuccess);
            };

            ViewControl.CoreWebView2.NavigationCompleted += handler;

            try
            {
                ViewControl.CoreWebView2.NavigateToString(html ?? "<html><body></body></html>");
            }
            catch (Exception ex)
            {
                ViewControl.CoreWebView2.NavigationCompleted -= handler;
                Log.Error("NavigateToString 失败: " + ex.Message);
                return false;
            }

            Task done = await Task.WhenAny(tcs.Task, Task.Delay(15000));
            if (done != tcs.Task)
            {
                ViewControl.CoreWebView2.NavigationCompleted -= handler;
                Log.Error("导航超时（15s）");
                return false;
            }
            return tcs.Task.Result;
        }

        public Task<string> ExecuteScriptAsync(string js)
        {
            if (!_coreReady || ViewControl.CoreWebView2 == null) return Task.FromResult<string>(null);
            return ViewControl.ExecuteScriptAsync(js);
        }

        /// <summary>当前窗口的 DPI 缩放比（1.0 = 96dpi）。</summary>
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

            if (!IsVisible) Show();
            if (activate)
            {
                try { Activate(); } catch { }
            }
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
            if (!_followCursor) return true;           // Markdown 形态固定 760×760
            if (!_coreReady || ViewControl.CoreWebView2 == null) return false;

            try
            {
                // ⚠ 不能用 document.body.scrollHeight：它至少等于视口高度（当前窗口 620），
                //   永远量不出「内容比窗口矮」。要的是卡片本体的 getBoundingClientRect。
                const string measure =
                    "(function(){var p=document.getElementById('panel');" +
                    "if(p){var r=p.getBoundingClientRect();return [r.width,r.height];}" +
                    "var b=document.body;return [b.scrollWidth,b.scrollHeight];})()";

                string raw = await ExecuteScriptAsync(measure).ConfigureAwait(true);
                double w, h;
                if (!TryParsePair(raw, out w, out h))
                {
                    Log.Warn("面板：量内容尺寸失败 raw=" + (raw ?? "<null>"));
                    return false;
                }

                if (h <= 0) return false;
                ContentHeight = h;
                ContentWidth = w;

                double scale = DpiScale;
                if (scale <= 0.1) scale = 1.0;

                int px = 0, py = 0;
                bool hasCursor = NativeCursor.TryGetPosition(out px, out py);
                Rect work = hasCursor ? NativeCursor.WorkAreaDip(px, py, scale) : PrimaryWorkAreaDip(scale);

                double maxH = Math.Max(240, work.Height * MaxHeightRatio);
                double targetH = Math.Min(Math.Max(h, 200), maxH);
                double targetW = PanelWidth;
                if (w > PanelWidth) targetW = Math.Min(560, w + 20);

                bool changed = Math.Abs(targetH - Height) > 0.5 || Math.Abs(targetW - Width) > 0.5;
                if (changed)
                {
                    Width = targetW;
                    // 内容高度 + 顶部 TitleBar 高度（窗口比内容多出这一条就是拖拽条）
                    Height = targetH + CaptionBarHeight;
                    UpdateLayout();
                    PlaceWindow();
                }

                Log.Info("面板：按内容定尺寸 content=" + Fmt(w) + "x" + Fmt(h)
                         + " window=" + Fmt(Width) + "x" + Fmt(Height)
                         + " host_h=" + Fmt(ContentHostHeight));
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("面板：按内容定高失败（保持固定尺寸）：" + ex.Message);
                return false;
            }
        }

        /// <summary>解析 ExecuteScriptAsync 返回的 <c>[w,h]</c>（JSON 数组，数字可能是小数）。</summary>
        private static bool TryParsePair(string raw, out double first, out double second)
        {
            first = 0;
            second = 0;
            if (string.IsNullOrEmpty(raw)) return false;

            int lb = raw.IndexOf('[');
            int comma = raw.IndexOf(',', lb + 1);
            int rb = raw.IndexOf(']', comma + 1);
            if (lb < 0 || comma < 0 || rb < 0) return false;

            string a = raw.Substring(lb + 1, comma - lb - 1).Trim();
            string b = raw.Substring(comma + 1, rb - comma - 1).Trim();
            return double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out first)
                   && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out second);
        }

        private static string Fmt(double value)
        {
            return value.ToString("0.#", CultureInfo.InvariantCulture);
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
