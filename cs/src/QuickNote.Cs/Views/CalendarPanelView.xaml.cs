using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileStore;
using QuickNote.Cs.Services;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
using TextBlock = System.Windows.Controls.TextBlock;
using Ellipse = System.Windows.Shapes.Ellipse;
using Brushes = System.Windows.Media.Brushes;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 日历面板（WPF 原生）：月历格子 + 当日事件列表 + 记一笔。
    ///
    /// 2026-11-28 起替代 panel.html + PanelApiBridge + WebView2：
    ///   · 面板那个 WebView2 会常驻 4 个 msedgewebview2.exe 进程（实测 ~280 MB），
    ///     而面板只做「月历 + 当天条目」，原生控件足够；
    ///   · 数据仍走 <see cref="IPanelEventSource"/>（CalDAV / 本地日历），不再经 HTTP bridge；
    ///   · 点条目 → 通过 <see cref="OpenMdRequested"/> 把 md 打开（宿主接到 EditorWindow.OpenPath）。
    ///
    /// 卡Y（2026-11-29）两件事：
    ///   ① <b>日历加载不阻塞 UI</b>：<see cref="BeginLoadAsync"/> 先把画面摆出来（月历骨架 +
    ///      上一次的结果），拉取扔到线程池，回来再 <c>Dispatcher.BeginInvoke</c> 重画；
    ///      同一轮没回来之前重复触发只复用同一个 Task（单飞，不会叠着拉）。
    ///   ② <b>事件维护</b>：条目的右键菜单「编辑… / 删除」，支持 Ctrl/Shift 多选删除，
    ///      失败只写状态栏一行 + <see cref="Log.Error"/>，不弹窗（面板风格）。
    /// </summary>
    public partial class CalendarPanelView : UserControl
    {
        private IPanelEventSource _source;
        private DateTime _month;                 // 当月 1 号
        private DateTime _selected;              // 选中日
        private PanelQueryResult _data;
        private readonly Dictionary<string, DayCell> _cells = new Dictionary<string, DayCell>(StringComparer.Ordinal);

        // 卡Y：在飞的那一轮加载（单飞）+ 它的完成信号 + 数据源代次（换源后旧结果作废）
        private Task _loadTask;
        private TaskCompletionSource<bool> _loadTcs;
        private int _loadGeneration;

        /// <summary>
        /// 2026-11-30（卡 20261130-fix-qn mid2）：在飞那一轮的查询区间 = 单飞的 key。
        /// 单飞只在「同一区间」成立；切月份后区间变了，旧 Task 不能拿来复用
        /// （以前只看 IsCompleted，切月份命中单飞直接返回旧 Task，新区间从不发起）。
        /// </summary>
        private DateTime _loadFrom = DateTime.MinValue;
        private DateTime _loadTo = DateTime.MinValue;

        /// <summary>卡Y：这一轮是什么时候开始的（宿主的「加载卡死」判定要它，见 WebHostService）。</summary>
        private DateTime _loadStartedUtc = DateTime.MinValue;

        /// <summary>
        /// 2026-11-30（卡 qn-panel A2）：强制刷新最多等上一轮多久（毫秒）。
        /// 超过就放弃等待、直接作废它并起新一轮 —— 「记一笔」成功后要刷新，
        /// 而上一轮可能正卡在挂住的 md 层上；不设上限就会把成功路径一起卡死。
        /// </summary>
        internal const int ForceReloadWaitMs = 3000;

        // 卡Y：多选状态（Ctrl 点切换 / Shift 点区间）与当前日列表顺序
        private readonly List<PanelEventItem> _selection = new List<PanelEventItem>();
        private List<PanelEventItem> _dayItems = new List<PanelEventItem>();
        private PanelEventItem _anchor;

        private string _status;

        // ---------------- 卡AA：日记标记（只读） ----------------
        // 数据来源只有一处：DailyNoteService.ListDaysAsync（= 列一遍 journal_dir 里的 <date>.md）。
        // 绝不写 CalDAV、不写 bindings.json、不写任何远端状态 —— 这里只有一次目录列举。
        private readonly HashSet<string> _diaryDays = new HashSet<string>(StringComparer.Ordinal);
        private IFileStore _diaryStore;
        private string _diaryDir = string.Empty;
        private string _diaryBackend = MdJournalSource.BackendLocal;
        private int _diaryGeneration;
        private bool _diaryWired;

        /// <summary>
        /// 2026-11-30（卡 qn-panel A4）：日记目录列举的 TTL（毫秒）与「上次扫完」的时刻/代次。
        /// 面板每次重载都会调一次 <c>RefreshDiaryDaysAsync</c>，而它扫的正是那条会挂住 100 s 的
        /// 公网 WebDAV；5 min 内直接复用上次结果（与 CalDavSource 的 5 min 目录缓存对称）。
        /// </summary>
        internal const int DiaryListTtlMs = 5 * 60 * 1000;
        private DateTime _diaryScannedAtUtc = DateTime.MinValue;
        private int _diaryScanGeneration = -1;

        /// <summary>
        /// 卡AA：日记目录/后端从哪来。主窗（<see cref="EditorWindow"/>）在构造时把「当前配置」接进来；
        /// null = 没接线（不显示日记标记）。selftest 直接调 <see cref="ConfigureDiary"/> 覆盖。
        /// </summary>
        internal static Func<QuickNoteConfig> ConfigProvider { get; set; }

        /// <summary>
        /// 卡Y：当前开着几个模态框（编辑对话框 / 二次确认）。
        /// 面板是「失焦自动收起」的，不把这个状态告诉窗口，一弹框面板就先自己消失了 ——
        /// 用户点完确定看到的是一片消失的窗口，状态栏也没了。
        /// </summary>
        private int _modalDepth;

        /// <summary>卡Y：是否正开着模态框（窗口据此跳过「失焦即隐藏」）。</summary>
        internal bool IsDialogOpen
        {
            get { return _modalDepth > 0; }
        }

        /// <summary>
        /// 点击条目要打开 md 时回调宿主。
        /// 2026-11-28：改成 (backend, relPath) 两参 —— 后端可能是 local 或 webdav，
        /// 宿主按 backend 选对应 store 打开；只传字符串会让远端 md 打不开（旧 bug）。
        /// </summary>
        internal Action<string, string> OpenMdRequested { get; set; }

        /// <summary>2026-11-28（④）：只拿到文件名时的兜底回调（宿主用 Everything 在本地根下搜）。</summary>
        internal Action<string> OpenByNameRequested { get; set; }

        /// <summary>条目所属源（用于填 Path/uid 调试）。</summary>
        internal string SourceKind { get; set; }

        /// <summary>
        /// 设置里的「默认日历」（calendar_default_id）。只作**兜底与默认选中**：
        /// 面板上的下拉是会话级选择，不写回配置 —— 绑定 md 那条系统动作仍只认这个值。
        /// </summary>
        public string DefaultCalendarId { get; set; }

        /// <summary>
        /// 卡Y：二次确认的出口。默认走 MessageBox；selftest 用一个假回调把「点确定/取消」变成
        /// 可断言的布尔值（不弹任何窗口）。
        /// </summary>
        internal Func<string, bool> ConfirmRequested { get; set; }

        /// <summary>卡Y：确认框被调用过几次（断言「多个事件只确认一次」用它）。</summary>
        internal int ConfirmCount { get; private set; }

        public CalendarPanelView()
        {
            InitializeComponent();

            var today = DateTime.Today;
            _month = new DateTime(today.Year, today.Month, 1);
            _selected = today;

            BuildDayCells();
            RenderMonth();
            RenderDay();
            UpdateTimeInputsEnabled();
        }

        // ---------------- 状态（selftest 读的量）----------------

        /// <summary>卡Y：后台那一轮还没回来（= 单飞锁被占着）。</summary>
        internal bool IsLoading
        {
            get { return _loadTask != null && !_loadTask.IsCompleted; }
        }

        /// <summary>卡Y：在飞的那一轮（没在飞时是 null）。</summary>
        internal Task PendingLoad
        {
            get { return _loadTask; }
        }

        /// <summary>当前数据源代次（换源 / 释放 / 作废都会 +1；旧结果据此丢弃）。selftest 断言用。</summary>
        internal int LoadGeneration
        {
            get { return _loadGeneration; }
        }

        /// <summary>
        /// 这一轮已经加载了多久（毫秒）；没在加载返回 0。
        /// 宿主用它区分「正在加载」与「加载卡死」—— 只看 IsLoading 布尔是分不出来的。
        /// </summary>
        internal double LoadingForMs
        {
            get
            {
                if (!IsLoading || _loadStartedUtc == DateTime.MinValue) return 0;
                return (DateTime.UtcNow - _loadStartedUtc).TotalMilliseconds;
            }
        }

        /// <summary>卡Y：状态栏当前文案（空 = 没话说）。</summary>
        internal string StatusText
        {
            get { return _status ?? string.Empty; }
        }

        /// <summary>卡Y：当日列表里真的摆了几个控件（空态那行文字也算一行）。</summary>
        internal int EventRowCount
        {
            get { return EventList == null ? 0 : EventList.Children.Count; }
        }

        /// <summary>卡Y：当前选中几条。</summary>
        internal int SelectedCount
        {
            get { return _selection.Count; }
        }

        /// <summary>
        /// 装配数据源（**不触发加载**）。宿主每次显示面板前调用。
        /// 2026-11-28（①）：拆出 AttachSource，加载改由 BeginLoadAsync 单独负责，
        /// 避免 AttachAsync 与 NavigateAsync 各拉一遍数据。
        /// 卡Y：换源 ⇒ 代次 +1，在飞那一轮的结果作废（否则会把旧源的数据画到新源上）。
        /// </summary>
        internal void AttachSource(IPanelEventSource source, string sourceKind)
        {
            _source = source;
            SourceKind = sourceKind;
            _loadGeneration++;
            _loadTask = null;
            _loadTcs = null;
            _loadStartedUtc = DateTime.MinValue;
        }

        /// <summary>装配并立即加载（兼容入口，selftest/一次性场景用）。</summary>
        internal async Task AttachAsync(IPanelEventSource source, string sourceKind)
        {
            AttachSource(source, sourceKind);
            await BeginLoadAsync().ConfigureAwait(true);
        }

        // ---------------- 月历格子 ----------------

        private sealed class DayCell
        {
            public Button Host;
            /// <summary>2026-12-02：固定 24px 圆。今天=细边、选中=实心底 —— 描边不再画在整格上，
            /// 否则格子内容高度一变（有无小点）就出现「竖长胶囊」那种歪形状。</summary>
            public Border Ring;
            public TextBlock DayText;
            /// <summary>休/班 上标（法定假日「休」红、调休补班「班」灰）。</summary>
            public TextBlock Badge;
            public Ellipse Dot;
            /// <summary>卡AA：这一天有日记 md 的标记（与事件小点分开两个位置，语义不混）。</summary>
            public Ellipse DiaryDot;
            public DateTime Date;
        }

        private void BuildDayCells()
        {
            DayGrid.Children.Clear();
            _cells.Clear();

            for (int i = 0; i < 42; i++)
            {
                // 2026-12-02：格子内部重排成「固定圆(24) + 小点行(6)」，等高 34px。
                // 旧版把 日号/事件点/日记点 直接摞在 Button 里、边框画在 Button 上 ⇒
                // 有日记点的日子描边被撑高，出现竖长胶囊（截图 25 号那个形状）。
                var day = new TextBlock
                {
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var ring = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(0),
                    BorderBrush = Brushes.Transparent,
                    Background = Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = day
                };

                // 休/班 上标：压在圆右上角，字号 7（不挤占数字空间）
                var badge = new TextBlock
                {
                    FontSize = 7,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -1, -1, 0),
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                };

                var ringHost = new Grid { Width = 26, Height = 26, HorizontalAlignment = HorizontalAlignment.Center };
                ringHost.Children.Add(ring);
                ringHost.Children.Add(badge);

                var dot = new Ellipse
                {
                    Width = 4,
                    Height = 4,
                    Margin = new Thickness(1, 0, 1, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
                    Visibility = Visibility.Collapsed
                };
                // 卡AA：日记标记用一个稍大的空心点，跟「有事件」的实心点区分开（视觉由用户验收）
                var diaryDot = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Margin = new Thickness(1, 0, 1, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Stroke = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
                    StrokeThickness = 1.4,
                    Fill = Brushes.Transparent,
                    Visibility = Visibility.Collapsed
                };

                var dots = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Height = 7,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                dots.Children.Add(dot);
                dots.Children.Add(diaryDot);

                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(ringHost);
                stack.Children.Add(dots);

                var btn = new Button
                {
                    Content = stack,
                    Margin = new Thickness(1),
                    Padding = new Thickness(0),
                    Height = 34,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    BorderBrush = Brushes.Transparent,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Focusable = false
                };
                var cell = new DayCell
                {
                    Host = btn,
                    Ring = ring,
                    DayText = day,
                    Badge = badge,
                    Dot = dot,
                    DiaryDot = diaryDot
                };
                btn.Tag = cell;
                btn.Click += OnDayClick;
                // 2026-12-02：双击才开日记（单击只选中，见 OnDayMouseDown 注释）
                btn.PreviewMouseLeftButtonDown += OnDayMouseDown;
                DayGrid.Children.Add(btn);
                _cells["#" + i] = cell;
            }
        }

        private void RenderMonth()
        {
            MonthLabel.Text = _month.ToString("yyyy 年 M 月", CultureInfo.InvariantCulture);

            // 周一为一周起点：回退到当月 1 号所在周的周一
            int back = ((int)_month.DayOfWeek + 6) % 7;
            DateTime first = _month.AddDays(-back);

            for (int i = 0; i < 42; i++)
            {
                DayCell cell = _cells["#" + i];
                DateTime d = first.AddDays(i);
                cell.Date = d;
                cell.DayText.Text = d.Day.ToString(CultureInfo.InvariantCulture);

                bool inMonth = d.Month == _month.Month && d.Year == _month.Year;
                bool isToday = d.Date == DateTime.Today;
                bool isSelected = d.Date == _selected.Date;

                // 2026-12-02：法定节假日/调休补班（Assets\holidays.json 内嵌，见 HolidayTable）。
                // 语义：1=休 2=班；「与周末连休」的普通周末不在表里 —— 周末按日历自身判定，
                // 补班日必须盖过周末（否则周末上班日会被当成休息日）。
                int holType = 0;
                string holName = null;
                bool isHol = HolidayTable.TryGet(d, out holType, out holName);

                // 字色优先级：非本月 > 补班(灰) > 法定休(红) > 本月(主色)
                Brush fg;
                if (!inMonth) fg = ThemeBrush("TextFillColorTertiaryBrush", Brushes.Gray);
                else if (isHol && holType == HolidayTable.Work) fg = ThemeBrush("TextFillColorSecondaryBrush", Brushes.DimGray);
                else if (isHol) fg = RestBrush();
                else fg = ThemeBrush("TextFillColorPrimaryBrush", Brushes.Black);
                cell.DayText.Foreground = fg;
                cell.DayText.FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal;

                // 圆：选中=实心底（accent 15%），今天=细边，其余无装饰。
                // 两个状态同时成立时实心底优先 —— 今天另有「加粗」这一个独立通道，不会丢。
                cell.Host.Background = Brushes.Transparent;
                if (isSelected)
                {
                    cell.Ring.BorderThickness = new Thickness(0);
                    cell.Ring.BorderBrush = Brushes.Transparent;
                    cell.Ring.Background = AccentWashBrush();
                }
                else if (isToday)
                {
                    cell.Ring.BorderThickness = new Thickness(1);
                    cell.Ring.BorderBrush = ThemeBrush("AccentTextFillColorPrimaryBrush", Brushes.DodgerBlue);
                    cell.Ring.Background = Brushes.Transparent;
                }
                else
                {
                    cell.Ring.BorderThickness = new Thickness(0);
                    cell.Ring.BorderBrush = Brushes.Transparent;
                    cell.Ring.Background = Brushes.Transparent;
                }

                // 休/班 上标
                if (isHol)
                {
                    cell.Badge.Text = holType == HolidayTable.Work ? "班" : "休";
                    cell.Badge.Foreground = holType == HolidayTable.Work
                        ? ThemeBrush("TextFillColorSecondaryBrush", Brushes.DimGray)
                        : RestBrush();
                    cell.Badge.Visibility = Visibility.Visible;
                }
                else
                {
                    cell.Badge.Visibility = Visibility.Collapsed;
                }

                // 事件小点：由后端 dots 决定
                int count = 0;
                if (_data != null && _data.Dots != null)
                {
                    _data.Dots.TryGetValue(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), out count);
                }
                cell.Dot.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;

                // 卡AA：日记标记 —— 本地看到 <date>.md 就在，纯展示（双击该日打开，2026-12-02 改）
                bool hasDiary = IsDiaryDay(d);
                cell.DiaryDot.Visibility = hasDiary ? Visibility.Visible : Visibility.Collapsed;

                string tip = null;
                if (isHol && !string.IsNullOrEmpty(holName)) tip = holName;
                if (hasDiary) tip = (tip == null ? "" : tip + " · ") + "双击打开日记";
                cell.Host.ToolTip = tip;
            }
        }

        // ---------------- 2026-12-02：日格视觉小工具（主题取不到就退固定色） ----------------

        /// <summary>取主题画刷；资源没装（selftest 无主题）时用 fallback，绝不抛。</summary>
        private static Brush ThemeBrush(string key, Brush fallback)
        {
            try
            {
                object res = Application.Current == null ? null : Application.Current.Resources[key];
                var brush = res as Brush;
                return brush ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>法定休假日字色（红）。用主题的 critical 色，缺省 #C42B1C。</summary>
        private static Brush RestBrush()
        {
            return ThemeBrush("SystemFillColorCriticalBrush",
                new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));
        }

        /// <summary>选中日格的实心底：accent 色 15% 透明（不遮数字、不抢今天）。</summary>
        private static Brush AccentWashBrush()
        {
            Color color = Color.FromRgb(0x00, 0x67, 0xC0);
            try
            {
                var accent = (Application.Current == null
                    ? null
                    : Application.Current.Resources["AccentFillColorDefaultBrush"]) as SolidColorBrush;
                if (accent != null) color = accent.Color;
            }
            catch
            {
                // 主题没装：用默认蓝
            }
            var wash = new SolidColorBrush(Color.FromArgb(0x26, color.R, color.G, color.B));
            wash.Freeze();
            return wash;
        }

        // ---------------- 卡AA：日记标记（只读，一天一个 md） ----------------

        /// <summary>
        /// 装配「日记在哪」。store/dir 与主窗「今日日记」按钮同源（<see cref="DailyNoteService.Resolve"/>），
        /// 因此「按钮建出来的文件」和「面板上看到的标记」永远是同一份。
        /// 显式配置过就锁住（selftest / 宿主注入），不再被静态 provider 覆盖。
        /// </summary>
        internal void ConfigureDiary(IFileStore store, string dir, string backend)
        {
            _diaryStore = store;
            _diaryDir = MdJournalSource.NormalizeDir(dir);
            _diaryBackend = string.IsNullOrWhiteSpace(backend) ? MdJournalSource.BackendLocal : backend;
            _diaryWired = true;
            _diaryGeneration++;
            _diaryDays.Clear();

            // A4：配置变了 ⇒ 两处缓存都失效（视图这层的日记标记 + md 层的目录缓存），
            // 否则换了 journal_dir 还要等 TTL 到期才看到新目录。
            _diaryScannedAtUtc = DateTime.MinValue;
            _diaryScanGeneration = -1;
            var concrete = _source as PanelCalendarSource;
            if (concrete != null) concrete.InvalidateMdCache();
        }

        /// <summary>没显式配过就用主窗接进来的当前配置；没接线 / 没配目录 ⇒ 不显示标记。</summary>
        private void EnsureDiaryWiring()
        {
            if (_diaryWired) return;
            _diaryWired = true;                       // 只尝试一次（配置由主窗负责，面板不读盘）

            Func<QuickNoteConfig> provider = ConfigProvider;
            if (provider == null) return;

            try
            {
                IFileStore store;
                string dir, backend;
                if (!DailyNoteService.Resolve(provider(), out store, out dir, out backend)) return;
                _diaryStore = store;
                _diaryDir = dir;
                _diaryBackend = backend;
            }
            catch (Exception ex)
            {
                Log.Warn("日历面板：日记标记接线失败（不显示标记）：" + ex.Message);
            }
        }

        /// <summary>
        /// 重扫一遍日记目录（一次 <c>ListAsync</c>，结果按日期缓存到 <see cref="_diaryDays"/>）。
        /// 纯读：不建文件、不写 CalDAV、不写 bindings。
        /// </summary>
        internal async Task RefreshDiaryDaysAsync()
        {
            EnsureDiaryWiring();
            if (_diaryStore == null || _diaryDir.Length == 0)
            {
                if (_diaryDays.Count > 0) { _diaryDays.Clear(); RenderMonth(); }
                return;
            }

            int gen = _diaryGeneration;

            // A4：TTL 内且配置没换 ⇒ 直接复用上一次的扫描结果（不重扫远端目录）。
            // 这条早退是面板重载链上最省的一次网络 —— 每次「记一笔 / 翻月 / 开面板」都会走到这里。
            if (gen == _diaryScanGeneration
                && _diaryScannedAtUtc != DateTime.MinValue
                && (DateTime.UtcNow - _diaryScannedAtUtc).TotalMilliseconds < DiaryListTtlMs)
            {
                Log.Info("日历面板：日记目录命中 TTL 缓存（不重扫）age="
                         + (long)(DateTime.UtcNow - _diaryScannedAtUtc).TotalMilliseconds + "ms dir=" + _diaryDir);
                return;
            }

            HashSet<string> days;
            try
            {
                days = await Task.Run(delegate
                {
                    return DailyNoteService.ListDaysAsync(_diaryStore, _diaryDir);
                }).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Warn("日历面板：日记目录列举失败（标记按「没有」处理）：" + ex.Message);
                return;
            }

            if (gen != _diaryGeneration) return;     // 扫描期间换了配置：丢弃

            _diaryDays.Clear();
            foreach (string d in days) _diaryDays.Add(d);
            _diaryScannedAtUtc = DateTime.UtcNow;
            _diaryScanGeneration = gen;
            RenderMonth();
        }

        /// <summary>这一天有没有日记 md（数据层判据，selftest 直接断言它）。</summary>
        internal bool IsDiaryDay(DateTime day)
        {
            return _diaryDays.Contains(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        /// <summary>这一天格子上的日记标记是否真的可见（月历外的日子不在 42 格里 ⇒ false）。</summary>
        internal bool DiaryDotVisible(DateTime day)
        {
            string want = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (DayCell cell in _cells.Values)
            {
                if (cell.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != want) continue;
                return cell.DiaryDot != null && cell.DiaryDot.Visibility == Visibility.Visible;
            }
            return false;
        }

        /// <summary>点「有日记的那天」⇒ 打开当日 md（走宿主接好的 OpenMdRequested，不自己动文件）。</summary>
        private void OpenDiary(DateTime day)
        {
            string rel = DailyNoteService.RelativePath(_diaryDir,
                day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            Action<string, string> open = OpenMdRequested;
            if (open == null)
            {
                // 宿主没接 OpenMdRequested（事件源没装配起来时会这样）：退回「按文件名找」的兜底口
                Action<string> byName = OpenByNameRequested;
                if (byName != null)
                {
                    string name = rel.Substring(rel.LastIndexOf('/') + 1);
                    Log.Warn("日历面板：OpenMdRequested 未接线，日记改按文件名兜底找 " + name);
                    byName(name);
                    return;
                }
                Log.Warn("日历面板：宿主未接线 OpenMdRequested，日记打不开 dir=" + _diaryDir);
                return;
            }

            Log.Info("日历面板：打开日记 backend=" + _diaryBackend + " rel=" + rel);
            open(_diaryBackend, rel);
        }

        private void RenderDay()
        {
            DayLabel.Text = _selected.ToString("M 月 d 日 dddd", CultureInfo.GetCultureInfo("zh-CN"));
            EventList.Children.Clear();

            string want = _selected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var items = new List<PanelEventItem>();
            if (_data != null && _data.Events != null)
            {
                foreach (PanelEventItem e in _data.Events)
                {
                    if (e != null && string.Equals(e.Date, want, StringComparison.Ordinal)) items.Add(e);
                }
            }
            items.Sort((a, b) =>
            {
                int aa = a.AllDay ? 0 : 1, bb = b.AllDay ? 0 : 1;
                if (aa != bb) return aa - bb;
                return string.CompareOrdinal(a.Start ?? string.Empty, b.Start ?? string.Empty);
            });
            _dayItems = items;

            // 换了一天，旧的选择就没对象了
            _selection.RemoveAll(delegate(PanelEventItem s) { return !items.Contains(s); });
            _anchor = null;

            if (items.Count == 0)
            {
                string empty = _data == null
                    ? "日历加载中…"
                    : (_data.Configured == false ? "后端没配置（设置 → 本地）" : "这一天还没有安排");
                EventList.Children.Add(new TextBlock
                {
                    Text = empty,
                    FontSize = 12,
                    Margin = new Thickness(2, 4, 2, 4),
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                });
                return;
            }

            foreach (PanelEventItem e in items)
            {
                EventList.Children.Add(BuildEventRow(e));
            }
            UpdateSelectionVisuals();
        }

        private UIElement BuildEventRow(PanelEventItem e)
        {
            var row = new Button
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2, 3, 2, 3),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
                Tag = e
            };
            row.Click += OnEventClick;
            // 卡Y：多选 —— Ctrl 点切换、Shift 点选区间；按住修饰键时不再打开 md
            row.PreviewMouseLeftButtonDown += OnEventRowPreviewDown;
            row.PreviewMouseRightButtonDown += OnEventRowPreviewRightDown;

            // 卡Y：右键菜单「编辑… / 删除」（找不到可写日的条目置灰，不做假动作）
            var menu = new ContextMenu();
            var editItem = new MenuItem
            {
                Header = "编辑…",
                Tag = e,
                IsEnabled = CanModify(e)
            };
            editItem.Click += OnEditMenuClick;
            var deleteItem = new MenuItem
            {
                Header = "删除",
                Tag = e,
                IsEnabled = CanModify(e)
            };
            deleteItem.Click += OnDeleteMenuClick;
            menu.Items.Add(editItem);
            menu.Items.Add(deleteItem);
            row.ContextMenu = menu;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var time = new TextBlock
            {
                Text = e.AllDay ? "全天" : ShortTime(e.Start),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            };
            Grid.SetColumn(time, 0);
            grid.Children.Add(time);

            var summary = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(e.Summary) ? "（无标题）" : e.Summary,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(summary, 1);
            grid.Children.Add(summary);

            // 绑定状态：bound=有 md，missing=绑了但文件没了，orphan=事件侧有标记但找不到 md
            if (!string.IsNullOrWhiteSpace(e.Binding))
            {
                var badge = new TextBlock
                {
                    Text = e.Binding == "bound" ? "md" : e.Binding,
                    FontSize = 10,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = e.Binding == "bound"
                        ? (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"]
                        : (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"]
                };
                Grid.SetColumn(badge, 2);
                grid.Children.Add(badge);
            }

            row.Content = grid;
            return row;
        }

        private static string ShortTime(string start)
        {
            if (string.IsNullOrWhiteSpace(start)) return "";
            // 后端给的是 HH:mm 或完整时间串，取前 5 个字符即可
            return start.Length >= 5 ? start.Substring(0, 5) : start;
        }

        /// <summary>
        /// 2026-11-28（用户纠正）：面板隐藏/关闭时释放持有的数据与视图子元素 ——
        /// 之前面板关了 `_data`（事件列表）与列表控件都还在，属于「开了就进内存、关了不回收」。
        /// 下次显示会重新加载（BeginLoadAsync 本来就缓存优先）。
        /// </summary>
        internal void Release()
        {
            try
            {
                // A3（2026-11-30）：释放必须同时把「在飞的那一轮」作废掉。
                // 以前只清 _data / 视图，_loadTask 只要没回来就一直是未完成 ⇒ IsLoading 恒 true
                // ⇒ 宿主把之后每一次热键都当「合并」（只置前、不重装不重载）⇒ 面板永久自锁。
                // 代次 +1 之后，那一轮迟到的结果会走 ApplyLoad 的「丢弃过期结果」分支，不会画回来。
                _loadGeneration++;
                _loadTask = null;
                _loadTcs = null;
                _loadStartedUtc = DateTime.MinValue;
                _loadFrom = DateTime.MinValue;
                _loadTo = DateTime.MinValue;

                _data = null;
                _selection.Clear();
                _anchor = null;
                if (EventList != null) EventList.Children.Clear();
                if (DayLabel != null) DayLabel.Text = string.Empty;
                SetLoadingUi(false);
                Log.Info("日历面板：已释放数据与视图（在飞加载已作废 gen=" + _loadGeneration + "）");
            }
            catch (Exception ex) { Log.Warn("日历面板：释放失败 " + ex.Message); }
        }

        /// <summary>
        /// 放弃正在飞的那一轮加载：代次 +1（它的结果会被丢弃）、指针清空（不再是单飞锁）、
        /// 完成信号收尾（等在它上面的 await 不会永远悬着）。
        /// 两个调用点：强制刷新等超时（A2）、宿主判定「加载卡死」（A2）。
        /// </summary>
        internal void AbandonInFlight(string reason)
        {
            TaskCompletionSource<bool> oldTcs = _loadTcs;
            _loadGeneration++;
            _loadTask = null;
            _loadTcs = null;
            _loadStartedUtc = DateTime.MinValue;
            _loadFrom = DateTime.MinValue;
            _loadTo = DateTime.MinValue;
            SetLoadingUi(false);
            if (oldTcs != null) oldTcs.TrySetResult(false);
            Log.Warn("日历面板：作废在飞的那一轮加载（" + reason + "，gen=" + _loadGeneration + "）");
        }

        // ---------------- 数据加载（卡Y：后台拉，UI 不等）----------------

        /// <summary>
        /// 卡Y 的核心：**先把画面摆出来，再去拉数据**。
        ///   · 有上一次结果 ⇒ 立即重画（缓存优先，用户先看到内容）；
        ///   · 拉取走线程池，UI 线程一秒都不占（CalDAV 单次实测 4.8 s）；
        ///   · 单飞：上一轮还没回来时再次调用返回**同一个 Task**，不启动第二轮；
        ///   · 返回的 Task 在「数据已经画到界面上」之后才完成（selftest 靠它做验收）。
        /// </summary>
        internal Task BeginLoadAsync()
        {
            if (_source == null)
            {
                RenderMonth();
                RenderDay();
                SetLoadingUi(false);
                // 卡AA：后端没配也照样显示「这天有日记」（日记与日历解耦，不依赖事件源）
                var ignoredDiary = RefreshDiaryDaysAsync();
                return Task.FromResult(false);
            }

            DateTime from = _month.AddDays(-7);
            DateTime to = _month.AddMonths(1).AddDays(14);

            if (_loadTask != null && !_loadTask.IsCompleted)
            {
                // 单飞只在同一区间成立：切月份（from/to 变了）必须发起新一轮，
                // 否则 OnPrevClick / OnTodayClick 拿到的是上一轮的 Task，新区间永远不加载。
                if (_loadFrom == from && _loadTo == to) return _loadTask;

                AbandonInFlight("查询区间变化（"
                                + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " → "
                                + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "）");
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _loadTcs = tcs;
            _loadTask = tcs.Task;
            _loadFrom = from;
            _loadTo = to;
            _loadStartedUtc = DateTime.UtcNow;      // A2：宿主据此判「加载卡死」

            SetLoadingUi(true);
            if (_data != null)
            {
                RenderMonth();
                RenderDay();
            }

            IPanelEventSource src = _source;
            int gen = _loadGeneration;
            var ignored = LoadCoreAsync(src, from, to, gen, tcs);
            var ignoredDiaryLoad = RefreshDiaryDaysAsync();   // 卡AA：日记标记与事件并行扫（只读一次目录）
            return _loadTask;
        }

        /// <summary>旧名字保留（调用方多），语义 = <see cref="BeginLoadAsync"/>。</summary>
        internal Task ReloadAsync()
        {
            return BeginLoadAsync();
        }

        /// <summary>
        /// 卡Y：增 / 删 / 改之后的强制刷新 —— 上一轮还在飞就先等它结束，再起一轮新的，
        /// 否则单飞会把它当成同一次触发，改动看不到。
        ///
        /// A2（2026-11-30）：这个「等」**必须有上限**。上一轮可能正挂在 md 层的公网请求上
        /// （实测 100 s 才超时），无上限的 await 会把「记一笔成功 → 刷新」这条链一起卡住，
        /// 表现就是用户报的「连续记一笔之后面板再也刷不出来」。超过 <see cref="ForceReloadWaitMs"/>
        /// 就放弃等待、作废那一轮，直接起新一轮。
        /// </summary>
        internal async Task ReloadAsync(bool force)
        {
            if (!force)
            {
                await BeginLoadAsync().ConfigureAwait(true);
                return;
            }

            Task pending = _loadTask;
            if (pending != null && !pending.IsCompleted)
            {
                Task finished = await Task.WhenAny(pending, Task.Delay(ForceReloadWaitMs)).ConfigureAwait(true);
                if (!ReferenceEquals(finished, pending))
                {
                    AbandonInFlight("强制刷新等上一轮超过 " + ForceReloadWaitMs + "ms");
                }
                else
                {
                    try { await pending.ConfigureAwait(true); }
                    catch (Exception) { /* 上一轮的失败已经写过日志，这里只为排队 */ }
                }
            }
            await BeginLoadAsync().ConfigureAwait(true);
        }

        private async Task LoadCoreAsync(IPanelEventSource src, DateTime from, DateTime to,
                                         int generation, TaskCompletionSource<bool> tcs)
        {
            PanelQueryResult data = null;
            string error = null;
            try
            {
                // 关键：`Task.Run` 把整条拉取链（md 扫盘 + CalDAV）挪出 UI 线程
                data = await Task.Run(delegate { return src.ListAsync(from, to); }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            try
            {
                var ignored = Dispatcher.BeginInvoke(
                    new Action(delegate { ApplyLoad(data, error, from, to, generation, tcs); }),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                // 视图已经随窗口关掉（Dispatcher 停了）：不炸，只把 Task 收尾
                Log.Warn("日历面板：回投 UI 失败 " + ex.Message);
                tcs.TrySetResult(false);
            }
        }

        private void ApplyLoad(PanelQueryResult data, string error, DateTime from, DateTime to,
                               int generation, TaskCompletionSource<bool> tcs)
        {
            bool ok = false;
            try
            {
                if (generation != _loadGeneration)
                {
                    Log.Info("日历面板：丢弃过期结果（数据源已换）");
                }
                else if (error != null)
                {
                    Log.Warn("日历面板：加载失败 " + error);
                    SetStatus("日历加载失败：" + error);
                }
                else
                {
                    // 源回 null 也当成"空结果"，否则界面会一直停在「日历加载中…」
                    _data = data ?? new PanelQueryResult { Configured = true };
                    ok = true;
                    Log.Info("日历面板：加载完成 事件=" + (_data.Events == null ? 0 : _data.Events.Count)
                             + " 区间=" + from.ToString("yyyy-MM-dd") + "~" + to.ToString("yyyy-MM-dd")
                             + " 源=" + (SourceKind ?? "?"));
                    if (_status != null && _status.StartsWith("日历加载失败", StringComparison.Ordinal)) SetStatus(null);
                }

                SetLoadingUi(false);
                RefreshCalendarChoices();
                RenderMonth();
                RenderDay();
            }
            catch (Exception ex)
            {
                Log.Error("日历面板：渲染失败 " + ex);
            }
            finally
            {
                if (ReferenceEquals(_loadTcs, tcs))
                {
                    _loadTcs = null;
                    _loadTask = null;
                    _loadStartedUtc = DateTime.MinValue;
                }
                tcs.TrySetResult(ok);
            }
        }

        private void SetLoadingUi(bool loading)
        {
            if (LoadingHint == null) return;
            LoadingHint.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>面板状态栏：一句话，null/空 = 收起。绝不弹窗（面板风格）。</summary>
        private void SetStatus(string text)
        {
            _status = text;
            if (StatusBarText == null) return;
            StatusBarText.Text = text ?? string.Empty;
            StatusBarText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------------- 交互 ----------------

        private async void OnPrevClick(object sender, RoutedEventArgs e)
        {
            _month = _month.AddMonths(-1);
            RenderMonth();
            await BeginLoadAsync().ConfigureAwait(true);
        }

        private async void OnNextClick(object sender, RoutedEventArgs e)
        {
            _month = _month.AddMonths(1);
            RenderMonth();
            await BeginLoadAsync().ConfigureAwait(true);
        }

        private async void OnTodayClick(object sender, RoutedEventArgs e)
        {
            _selected = DateTime.Today;
            _month = new DateTime(_selected.Year, _selected.Month, 1);
            await BeginLoadAsync().ConfigureAwait(true);
        }

        private void OnDayClick(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            var cell = btn == null ? null : btn.Tag as DayCell;
            if (cell == null) return;

            _selected = cell.Date;
            if (_selected.Month != _month.Month || _selected.Year != _month.Year)
            {
                _month = new DateTime(_selected.Year, _selected.Month, 1);
                RenderMonth();
            }
            RenderMonth();
            RenderDay();

            // 2026-12-02 改：单击只「选中 + 刷新当天列表」，不再顺手打开日记。
            // 旧行为（卡AA）是「这天有日记 ⇒ 点格子就把 md 打开」，一次单击干两件事、
            // 且和「点事件开事件 md」是两个通道，用户点日格想看列表却被弹走。
            // 现在打开日记的唯一入口 = 双击（OnDayMouseDown）。
        }

        /// <summary>
        /// 双击日格 = 打开当天日记（有 md 才开，没有就什么都不做 —— 静默优于弹框）。
        /// 用 PreviewMouseLeftButtonDown 读 ClickCount：WPF 的 Button.Click 不带点击次数，
        /// 双击会先触发一次 Click（那次只完成选中，正是期望行为）。
        /// </summary>
        private void OnDayMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount < 2) return;

            var btn = sender as Button;
            var cell = btn == null ? null : btn.Tag as DayCell;
            if (cell == null) return;

            e.Handled = true;                     // 双击不再走 Button.Click，避免重复选中/刷新
            if (IsDiaryDay(cell.Date)) OpenDiary(cell.Date);
        }

        /// <summary>点条目：有 md 就开；没有就给提示（不弹窗打断）。</summary>
        private void OnEventClick(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            var item = btn == null ? null : btn.Tag as PanelEventItem;
            if (item == null) return;

            string rel = string.IsNullOrWhiteSpace(item.RelPath) ? item.Path : item.RelPath;
            if (string.IsNullOrWhiteSpace(rel))
            {
                // 2026-11-28（④）：没有路径就按「文件名」兜底 —— 事件 summary 常见形态是 "id: <hash>"，
                // 对应 md 文件名就是 <hash>.md；交给宿主用 Everything 在本地根下搜。
                string guess = GuessFileName(item);
                if (!string.IsNullOrWhiteSpace(guess) && OpenByNameRequested != null)
                {
                    Log.Info("日历面板：无路径，按文件名兜底搜 " + guess + "（uid=" + (item.Uid ?? "-") + "）");
                    OpenByNameRequested(guess);
                    return;
                }
                Log.Info("日历面板：条目没有 md 路径且无法推文件名，忽略 uid=" + (item.Uid ?? "?")
                         + " summary=" + (item.Summary ?? "?"));
                return;
            }

            Action<string, string> open = OpenMdRequested;
            if (open == null)
            {
                Log.Warn("日历面板：宿主未接线 OpenMdRequested，path=" + rel);
                return;
            }

            string backend = string.IsNullOrWhiteSpace(item.Backend) ? "local" : item.Backend;
            Log.Info("日历面板：打开 md backend=" + backend + " rel=" + rel + "（uid=" + (item.Uid ?? "-") + "）");
            open(backend, rel);
        }

        /// <summary>
        /// 从条目推一个「可能的 md 文件名」：
        ///   ① summary 形如 `id: 8f43…` → `8f43….md`
        ///   ② RelPath/Path 有值 → 取其文件名
        ///   ③ 兜底用 `日期-summary.md`
        /// </summary>
        private static string GuessFileName(PanelEventItem item)
        {
            if (item == null) return null;

            string p = string.IsNullOrWhiteSpace(item.RelPath) ? item.Path : item.RelPath;
            if (!string.IsNullOrWhiteSpace(p))
            {
                string n = System.IO.Path.GetFileName(p.Replace('/', '\\'));
                if (!string.IsNullOrWhiteSpace(n)) return n;
            }

            string s = item.Summary ?? string.Empty;
            int colon = s.IndexOf(':');
            if (colon > 0 && colon < s.Length - 1)
            {
                string tail = s.Substring(colon + 1).Trim();
                if (tail.Length >= 8) return tail + (tail.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? "" : ".md");
            }

            if (!string.IsNullOrWhiteSpace(item.Date) && !string.IsNullOrWhiteSpace(s))
            {
                string slug = s.Trim().Replace('/', '_').Replace('\\', '_');
                if (slug.Length > 40) slug = slug.Substring(0, 40);
                return item.Date + "-" + slug + ".md";
            }
            return null;
        }

        private async void OnQuickAddClick(object sender, RoutedEventArgs e)
        {
            await QuickAddAsync().ConfigureAwait(true);
        }

        private async void OnQuickAddKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await QuickAddAsync().ConfigureAwait(true);
        }

        private void OnAllDayChanged(object sender, RoutedEventArgs e)
        {
            UpdateTimeInputsEnabled();
        }

        /// <summary>
        /// 卡X：日历列表刷新 —— 清掉目录缓存（7 天 TTL）后重新发现，再整面板重载。
        /// 目录缓存的存在让「服务器上新增/改名日历」最多滞后 7 天，这个按钮就是那个手动出口。
        /// </summary>
        private async void OnRefreshCalendarsClick(object sender, RoutedEventArgs e)
        {
            var src = _source as PanelCalendarSource;
            if (src == null)
            {
                ShowRefreshHint("当前数据源不支持刷新日历列表");
                return;
            }

            if (RefreshButton != null) RefreshButton.IsEnabled = false;
            try
            {
                bool supported = await src.RefreshCalendarsAsync().ConfigureAwait(true);
                if (!supported)
                {
                    ShowRefreshHint("当前日历层没有目录缓存，无需刷新");
                    return;
                }

                await ReloadAsync(true).ConfigureAwait(true);
                int n = CalendarCombo == null ? 0 : CalendarCombo.Items.Count;
                ShowRefreshHint("已重新发现：" + n + " 个日历");
            }
            catch (Exception ex)
            {
                Log.Error("日历面板：刷新日历列表失败 " + ex);
                ShowRefreshHint("刷新失败：" + ex.Message);
            }
            finally
            {
                if (RefreshButton != null) RefreshButton.IsEnabled = true;
            }
        }

        /// <summary>刷新结果提示：显示 4 秒后自动消失（不弹框，不打断记账）。</summary>
        private async void ShowRefreshHint(string text)
        {
            if (RefreshHint == null) return;

            RefreshHint.Text = text ?? string.Empty;
            RefreshHint.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            if (string.IsNullOrEmpty(text)) return;

            await Task.Delay(4000).ConfigureAwait(true);
            if (RefreshHint != null
                && string.Equals(RefreshHint.Text, text, StringComparison.Ordinal))
            {
                RefreshHint.Text = string.Empty;
                RefreshHint.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>勾了「全天」就禁用两个时间框（全天 = 分钟制 -1）。</summary>
        private void UpdateTimeInputsEnabled()
        {
            bool allDay = AllDayCheck == null || AllDayCheck.IsChecked == true;
            if (StartTimeBox != null) StartTimeBox.IsEnabled = !allDay;
            if (EndTimeBox != null) EndTimeBox.IsEnabled = !allDay;
        }

        /// <summary>解析 HH:mm / H:mm；空串成功但返回 -1（表示「没填」）。</summary>
        private static bool TryParseMinute(string text, out int minute)
        {
            minute = -1;
            string s = (text ?? string.Empty).Trim();
            if (s.Length == 0) return true;

            int colon = s.IndexOf(':');
            if (colon <= 0 || colon >= s.Length - 1) return false;

            int h, m;
            if (!int.TryParse(s.Substring(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out h)) return false;
            if (!int.TryParse(s.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out m)) return false;
            if (h < 0 || h > 23 || m < 0 || m > 59) return false;

            minute = h * 60 + m;
            return true;
        }

        /// <summary>按加载结果刷新日历下拉，尽量保住用户当前选择。</summary>
        private void RefreshCalendarChoices()
        {
            if (CalendarCombo == null) return;

            string keep = SelectedCalendarId();
            if (string.IsNullOrEmpty(keep)) keep = DefaultCalendarId;

            CalendarCombo.Items.Clear();
            var calendars = _data == null ? null : _data.Calendars;
            if (calendars == null || calendars.Count == 0)
            {
                CalendarCombo.IsEnabled = false;
                return;
            }

            CalendarCombo.IsEnabled = true;
            int pick = -1;
            for (int i = 0; i < calendars.Count; i++)
            {
                string name = string.IsNullOrWhiteSpace(calendars[i].Name) ? calendars[i].Id : calendars[i].Name;
                CalendarCombo.Items.Add(new ComboBoxItem { Content = name, Tag = calendars[i].Id });
                if (!string.IsNullOrEmpty(keep) && string.Equals(calendars[i].Id, keep, StringComparison.Ordinal)) pick = i;
            }
            CalendarCombo.SelectedIndex = pick >= 0 ? pick : 0;
        }

        /// <summary>当前选中的日历 id；没选返回 null（= 交给数据源用默认）。</summary>
        private string SelectedCalendarId()
        {
            if (CalendarCombo == null) return null;
            var item = CalendarCombo.SelectedItem as ComboBoxItem;
            return item == null ? null : (item.Tag as string);
        }

        private void ShowQuickAddHint(string message)
        {
            if (QuickAddHint == null) return;
            QuickAddHint.Text = message ?? string.Empty;
            QuickAddHint.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------------- 卡Y：多选 ----------------

        private void OnEventRowPreviewDown(object sender, MouseButtonEventArgs e)
        {
            var btn = sender as Button;
            var item = btn == null ? null : btn.Tag as PanelEventItem;
            if (item == null) return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (!ctrl && !shift) return;    // 普通左键 = 打开 md，交给 Click

            if (ctrl) ToggleSelect(item);
            else SelectRangeTo(item);
            e.Handled = true;               // 多选时不要顺带打开 md
        }

        private void OnEventRowPreviewRightDown(object sender, MouseButtonEventArgs e)
        {
            var btn = sender as Button;
            var item = btn == null ? null : btn.Tag as PanelEventItem;
            if (item == null) return;
            // 右键点在没选中的条目上 ⇒ 只选它（与资源管理器一致）
            if (!_selection.Contains(item)) SelectOnly(item);
        }

        private void ToggleSelect(PanelEventItem item)
        {
            if (item == null) return;
            if (_selection.Contains(item)) _selection.Remove(item);
            else _selection.Add(item);
            _anchor = item;
            UpdateSelectionVisuals();
        }

        private void SelectOnly(PanelEventItem item)
        {
            _selection.Clear();
            if (item != null) _selection.Add(item);
            _anchor = item;
            UpdateSelectionVisuals();
        }

        private void SelectRangeTo(PanelEventItem item)
        {
            if (item == null || _dayItems == null) return;
            int to = _dayItems.IndexOf(item);
            int from = _anchor == null ? to : _dayItems.IndexOf(_anchor);
            if (to < 0) return;
            if (from < 0) from = to;
            if (from > to) { int t = from; from = to; to = t; }

            _selection.Clear();
            for (int i = from; i <= to; i++) _selection.Add(_dayItems[i]);
            UpdateSelectionVisuals();
        }

        /// <summary>selftest 用：直接摆选择集（鼠标路径最终也落到同一份状态）。</summary>
        internal void SelectItems(IList<PanelEventItem> items)
        {
            _selection.Clear();
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++) if (items[i] != null) _selection.Add(items[i]);
            }
            _anchor = _selection.Count > 0 ? _selection[_selection.Count - 1] : null;
            UpdateSelectionVisuals();
        }

        private void UpdateSelectionVisuals()
        {
            if (EventList == null) return;
            for (int i = 0; i < EventList.Children.Count; i++)
            {
                var btn = EventList.Children[i] as Button;
                if (btn == null) continue;
                var item = btn.Tag as PanelEventItem;
                bool hit = item != null && _selection.Contains(item);
                btn.Background = hit
                    ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                    : Brushes.Transparent;
            }
        }

        // ---------------- 卡Y：编辑 / 删除 ----------------

        /// <summary>能否改这条：必须是日历层合成源、有 uid、且不是 md-only 的 orphan。</summary>
        private bool CanModify(PanelEventItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Uid)) return false;
            if (!(_source is PanelCalendarSource)) return false;
            return !string.Equals(item.Binding, "orphan", StringComparison.Ordinal);
        }

        private void OnEditMenuClick(object sender, RoutedEventArgs e)
        {
            var mi = sender as MenuItem;
            var item = mi == null ? null : mi.Tag as PanelEventItem;
            if (item == null) return;
            var ignored = EditEventAsync(item);
        }

        private void OnDeleteMenuClick(object sender, RoutedEventArgs e)
        {
            var mi = sender as MenuItem;
            var item = mi == null ? null : mi.Tag as PanelEventItem;
            if (item == null) return;

            var targets = new List<PanelEventItem>();
            if (_selection.Count > 1 && _selection.Contains(item)) targets.AddRange(_selection);
            else targets.Add(item);
            var ignored = DeleteEventsAsync(targets);
        }

        /// <summary>弹出编辑对话框（预填当前值），确定后转发给数据源；取消什么都不做。</summary>
        internal async Task<bool> EditEventAsync(PanelEventItem item)
        {
            if (!CanModify(item))
            {
                SetStatus("这条事件没有可写的日历，改不了（md-only）");
                return false;
            }

            var dialog = new CalEventDialog(item, _data == null ? null : _data.Calendars, SelectedCalendarId());
            Window owner = Window.GetWindow(this);
            if (owner != null) dialog.Owner = owner;

            bool? confirmed;
            _modalDepth++;
            try
            {
                confirmed = dialog.ShowDialog();
            }
            finally
            {
                _modalDepth--;
            }
            // 对话框关掉后把面板重新拿到前台（它刚才失焦过，别让「失焦即隐藏」把它收走）
            try { if (owner != null) owner.Activate(); } catch (Exception) { }
            if (confirmed != true) return false;

            return await UpdateEventAsync(item, dialog.SummaryText, dialog.AllDay,
                                          dialog.StartMinute, dialog.EndMinute).ConfigureAwait(true);
        }

        /// <summary>
        /// 卡Y：把「改标题 / 改时间」落到日历层。失败只写状态栏 + Log.Error（面板不弹窗、不崩）。
        /// </summary>
        internal async Task<bool> UpdateEventAsync(PanelEventItem item, string summary,
                                                   bool allDay, int startMinute, int endMinute)
        {
            if (!CanModify(item))
            {
                SetStatus("这条事件没有可写的日历，改不了（md-only）");
                return false;
            }

            var src = _source as PanelCalendarSource;
            try
            {
                await src.UpdateAsync(item.Uid, item.Date, summary, allDay, startMinute, endMinute)
                         .ConfigureAwait(true);
                SetStatus("已保存：" + (summary ?? string.Empty));
                Log.Info("日历面板：事件已更新 uid=" + item.Uid);
                await ReloadAsync(true).ConfigureAwait(true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("日历面板：保存事件失败 uid=" + item.Uid + "：" + ex);
                SetStatus("保存失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 卡Y：删除当前选中的事件（单条 / 多条同一入口，只确认一次）。
        /// 返回真正删掉的条数；失败只报状态栏，不再往下删。
        /// </summary>
        internal Task<int> DeleteSelectedAsync()
        {
            var targets = new List<PanelEventItem>(_selection);
            return DeleteEventsAsync(targets);
        }

        internal async Task<int> DeleteEventsAsync(IList<PanelEventItem> items)
        {
            if (items == null || items.Count == 0)
            {
                SetStatus("没有选中事件");
                return 0;
            }
            if (!(_source is PanelCalendarSource))
            {
                SetStatus("当前数据源不支持删除");
                return 0;
            }

            string message = items.Count == 1
                ? "确定删除该事件？"
                : "确定删除选中的 " + items.Count + " 个事件？";
            if (!Confirm(message))
            {
                SetStatus("已取消删除");
                return 0;
            }

            var src = _source as PanelCalendarSource;
            int done = 0;
            for (int i = 0; i < items.Count; i++)
            {
                PanelEventItem item = items[i];
                if (item == null || string.IsNullOrEmpty(item.Uid))
                {
                    SetStatus("有事件没有 id，跳过");
                    continue;
                }
                try
                {
                    await src.DeleteAsync(item.Uid).ConfigureAwait(true);
                    done++;
                    Log.Info("日历面板：已删除事件 uid=" + item.Uid);
                }
                catch (Exception ex)
                {
                    Log.Error("日历面板：删除事件失败 uid=" + item.Uid + "：" + ex);
                    SetStatus("删除失败：" + ex.Message);
                    return done;
                }
            }

            if (done > 0)
            {
                _selection.Clear();
                SetStatus("已删除 " + done + " 个事件");
                await ReloadAsync(true).ConfigureAwait(true);
            }
            return done;
        }

        private bool Confirm(string message)
        {
            ConfirmCount++;
            Func<string, bool> ask = ConfirmRequested;
            if (ask != null) return ask(message);

            Window owner = Window.GetWindow(this);
            MessageBoxResult result;
            _modalDepth++;
            try
            {
                result = owner == null
                    ? MessageBox.Show(message, "QuickNote", MessageBoxButton.YesNo, MessageBoxImage.Question)
                    : MessageBox.Show(owner, message, "QuickNote", MessageBoxButton.YesNo, MessageBoxImage.Question);
            }
            finally
            {
                _modalDepth--;
            }
            return result == MessageBoxResult.Yes;
        }

        // ---------------- 记一笔 ----------------

        /// <summary>
        /// selftest 用：摆好输入（日期 / 全天 / 时间）再跑一次「记一笔」。
        /// 返回 true = 成功（<see cref="QuickAddAsync"/> 成功后会把输入框清空）。
        /// </summary>
        internal async Task<bool> QuickAddForTestAsync(string summary, string date, bool allDay,
                                                      string startText, string endText)
        {
            DateTime day;
            if (DateTime.TryParseExact(date ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                       DateTimeStyles.None, out day))
            {
                _selected = day;
            }

            if (QuickAddBox != null) QuickAddBox.Text = summary ?? string.Empty;
            if (AllDayCheck != null) AllDayCheck.IsChecked = allDay;
            UpdateTimeInputsEnabled();
            if (StartTimeBox != null) StartTimeBox.Text = startText ?? string.Empty;
            if (EndTimeBox != null) EndTimeBox.Text = endText ?? string.Empty;

            ShowQuickAddHint(null);
            await QuickAddAsync().ConfigureAwait(true);

            return QuickAddBox != null && string.IsNullOrEmpty(QuickAddBox.Text);
        }

        private async Task QuickAddAsync()
        {
            string summary = (QuickAddBox.Text ?? string.Empty).Trim();
            if (summary.Length == 0) return;
            if (_source == null) { Log.Warn("日历面板：没有数据源，记一笔被忽略"); return; }

            bool allDay = AllDayCheck == null || AllDayCheck.IsChecked == true;
            int startMin = EventTime.AllDayMinute;
            int endMin = EventTime.AllDayMinute;
            if (!allDay)
            {
                int s;
                if (!TryParseMinute(StartTimeBox == null ? null : StartTimeBox.Text, out s) || s < 0)
                {
                    ShowQuickAddHint("开始时间格式不对：要 24 小时制的 HH:mm，例如 09:30");
                    return;
                }

                string endText = ((EndTimeBox == null ? null : EndTimeBox.Text) ?? string.Empty).Trim();
                int e;
                if (endText.Length == 0)
                {
                    e = s + 60;                                  // 留空 = 默认 1 小时
                }
                else if (!TryParseMinute(endText, out e) || e < 0)
                {
                    ShowQuickAddHint("结束时间格式不对：要 24 小时制的 HH:mm，例如 10:30");
                    return;
                }
                if (e <= s) e = s + 60;
                startMin = s;
                endMin = Math.Min(e, 24 * 60 - 1);
            }
            ShowQuickAddHint(null);

            string calendarId = SelectedCalendarId();
            try
            {
                string date = _selected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var concrete = _source as PanelCalendarSource;
                string uid = concrete != null
                    ? await concrete.CreateAsync(date, summary, calendarId, startMin, endMin).ConfigureAwait(true)
                    : await _source.CreateAsync(date, summary, calendarId).ConfigureAwait(true);

                Log.Info("日历面板：记一笔成功 date=" + date + " uid=" + uid + " summary=" + summary
                         + " startMin=" + startMin + " endMin=" + endMin
                         + " cal=" + (string.IsNullOrEmpty(calendarId) ? "<默认>" : calendarId));
                QuickAddBox.Text = string.Empty;
                await ReloadAsync(true).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error("日历面板：记一笔失败 " + ex);
                ShowQuickAddHint("记一笔失败：" + ex.Message);
            }
        }
    }
}
