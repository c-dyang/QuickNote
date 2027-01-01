using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using QuickNote.Cs.Services;
using QuickNote.Cs.Views.SettingsPages;
using FileStore;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 设置窗（域 17）：规格书 §1 的 21 个字段分 5 个页面呈现；
    /// HANDOFF C 另加第 6 页「外观」（theme light/dark/system，不在 §1 里）。
    ///
    /// 结构抄 RunEver 设置窗（claw-tools/runever/cs/Views/SettingsWindow.cs）：
    /// **左侧页面导航 + 右侧内容区 + 底部固定按钮**，不用顶部 TabControl。
    /// 导航用 WPF-UI 的 <see cref="Wpf.Ui.Controls.NavigationView"/>；窗口基类仍是
    /// <see cref="Window"/>（本机 Win10 不支持 FluentWindow 的 Mica/圆角）。
    ///
    /// 设计口径：
    ///   · 五个页面是**单例**（构造时建好，交给 NavigationView 的 page provider），
    ///     切页不重建，输入中的值不会丢；
    ///   · 保存通过校验才写盘（UTF-8 无 BOM / 缩进 2 / \n），取消 = 丢弃，Esc = 取消；
    ///   · 热键不做**即时重注册**（RegisterHotKey 对同一键只能成功一次，改键要先注销旧键，
    ///     跨进程状态容易留下"看似保存、实际没生效"的坑）——保存后由宿主提示「下次启动生效」；
    ///   · 字号/换行由宿主订阅 <see cref="Saved"/> 后立即下发到当前编辑器实例。
    ///
    /// selftest 不走 ShowDialog（会阻塞消息循环），只 Show + Close，并用 GetFieldValue 断言控件可读。
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly QuickNoteConfig _config;
        // 装载时的密码快照：保存时输入框为空就用它兜底（防 UI 重建 / 搜索过滤把框清空后误写盘）
        private string _loadedWebDavPwd = string.Empty;
        private string _loadedCalDavPwd = string.Empty;
        // 只在「用户真的改过密码框」时才用框里的值（WPF 有时会把 PasswordBox 内容清掉，不能信它）
        private bool _pwdEdited;
        private bool _calPwdEdited;
        private bool _pwdHookInstalled;
        private bool _suppressPwdEvent;

        private static int Bool01(bool v) { return v ? 1 : 0; }

        /// <summary>
        /// WebDAV 密码的有效值：用户真改过 ⇒ 以框为准（允许清空）；没改过 ⇒ 装载快照，其次配置现值。
        /// 这样即便 WPF 把 PasswordBox 内容抹掉，也不会把已存密码判成空、更不会写空。
        /// </summary>
        private string EffectiveWebDavPassword
        {
            get
            {
                string box = WebDavPasswordBox == null ? string.Empty : (WebDavPasswordBox.Text ?? string.Empty);
                if (_pwdEdited) return box;
                if (!string.IsNullOrEmpty(_loadedWebDavPwd)) return _loadedWebDavPwd;
                return box.Length > 0 ? box : (_config.WebDavPassword ?? string.Empty);
            }
        }

        /// <summary>CalDAV 密码的有效值，规则同 <see cref="EffectiveWebDavPassword"/>。</summary>
        private string EffectiveCalDavPassword
        {
            get
            {
                string box = CalDavPasswordBox == null ? string.Empty : (CalDavPasswordBox.Text ?? string.Empty);
                if (_calPwdEdited) return box;
                if (!string.IsNullOrEmpty(_loadedCalDavPwd)) return _loadedCalDavPwd;
                return box.Length > 0 ? box : (_config.CalDavPassword ?? string.Empty);
            }
        }

        /// <summary>密码框变化：只有非程序赋值才算「用户改过」。</summary>
        private void OnAnyPasswordChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressPwdEvent) return;
            if (ReferenceEquals(sender, WebDavPasswordBox)) _pwdEdited = true;
            else if (ReferenceEquals(sender, CalDavPasswordBox)) _calPwdEdited = true;
            else return;
            Log.Info("PWDCHG webdav.edited=" + Bool01(_pwdEdited) + " caldav.edited=" + Bool01(_calPwdEdited));
        }
        private readonly List<AppendTarget> _targets = new List<AppendTarget>();
        private readonly List<AppendTarget> _comboTargets = new List<AppendTarget>();

        // 六个设置页：单例，切页不重建（NavigationView 的 page provider 会把它们原样交回去）
        // 卡R：左导航收成 6 组 —— 原「本地与远端」+「日历」合并成「连接」页（LocalPage），
        //      外观页从 Footer 提到顶级（顶级项仍是 6 个，nav-items 判据不变）。
        private LocalPage _local;
        private AppearancePage _appearance;
        private AppendPage _append;
        private HotkeyPage _hotkey;
        private EditorPage _editor;
        private DiagPage _diag;
        private RemoteSearchPage _remoteSearch;
        /// <summary>卡AB：配置备份/还原页（挂 Footer；本页自己要发起导出/还原，需要配置引用）。</summary>
        private BackupPage _backup;

        /// <summary>保存成功（已写盘）后触发；宿主在这里把字号/换行/树位置即时应用。</summary>
        public event Action Saved;

        public SettingsWindow(QuickNoteConfig config)
        {
            _config = config ?? QuickNoteConfig.CreateDefault();
            InitializeComponent();

            CreatePages();

            HotkeyBox.InvalidInput += ShowHint;
            WakeHotkeyBox.InvalidInput += ShowHint;
            PreviewHotkeyBox.InvalidInput += ShowHint;
            FloatHotkeyBox.InvalidInput += ShowHint;
            PanelHotkeyBox.InvalidInput += ShowHint;
            TreeHotkeyBox.InvalidInput += ShowHint;

            // HANDOFF E §2B：离开地址框时给一次内网段提示（非阻塞、不改写、不拦保存）
            if (WebDavUrlBox != null) WebDavUrlBox.LostFocus += delegate { RefreshUrlHint(); };

            LoadForm();
        }

        public QuickNoteConfig Config
        {
            get { return _config; }
        }

        /// <summary>左导航控件（selftest 断言类型 / 菜单项 / Navigate 用）。</summary>
        public Wpf.Ui.Controls.NavigationView Navigation
        {
            get { return Nav; }
        }

        public HotkeyEntry ExtractHotkeyEntry { get { return HotkeyBox; } }
        public HotkeyEntry WakeHotkeyEntry { get { return WakeHotkeyBox; } }
        public HotkeyEntry PreviewHotkeyEntry { get { return PreviewHotkeyBox; } }
        public HotkeyEntry FloatHotkeyEntry { get { return FloatHotkeyBox; } }
        public HotkeyEntry PanelHotkeyEntry { get { return PanelHotkeyBox; } }
        public HotkeyEntry TreeHotkeyEntry { get { return TreeHotkeyBox; } }

        /// <summary>当前表单的校验结果：null = 通过；否则是一句可直接展示的提示。</summary>
        public string ValidationError
        {
            get { return ValidateForm(); }
        }

        public int TargetCount
        {
            get { return _targets.Count; }
        }

        // ---------------------------------------------------------------- 页面装配

        private void CreatePages()
        {
            _local = new LocalPage();
            _append = new AppendPage();
            _hotkey = new HotkeyPage();
            _editor = new EditorPage();
            _diag = new DiagPage();
            _appearance = new AppearancePage();
            _remoteSearch = new RemoteSearchPage();
            // 卡AB：备份页要自己发起导出/还原，注入同一份配置对象（其余页仍是纯控件、由窗口读写）
            _backup = new BackupPage();
            _backup.Config = _config;

            // 删除目标的逻辑归窗口（列表归窗口所有），页面只转发点击
            _append.DeleteRequested += DeleteSelectedTargets;

            // 卡R0：检查更新同理 —— 页面只发事件，网络/Snackbar/对话框都在窗口层
            _diag.CheckUpdateRequested += OnCheckUpdateRequested;

            // 卡R：外观页「打开当前 CSS」「导入主题…」也只发事件（开标签页/选文件都在窗口层）
            _appearance.OpenThemeRequested += OnOpenThemeRequested;
            _appearance.ImportThemeRequested += OnImportThemeRequested;
            RefreshThemeList(_config == null ? null : _config.PreviewTheme);

            Nav.SetPageProviderService(
                new PageProvider(_local, _append, _hotkey, _editor, _diag, _appearance, _remoteSearch, _backup));
        }

        /// <summary>把构造好的五个页面实例交给 NavigationView（按类型取，保证切页复用同一个实例）。</summary>
        private sealed class PageProvider : Wpf.Ui.Abstractions.INavigationViewPageProvider
        {
            private readonly Dictionary<Type, object> _pages = new Dictionary<Type, object>();

            public PageProvider(params object[] pages)
            {
                for (int i = 0; i < pages.Length; i++)
                {
                    _pages[pages[i].GetType()] = pages[i];
                }
            }

            public object GetPage(Type pageType)
            {
                object page;
                return _pages.TryGetValue(pageType, out page) ? page : null;
            }
        }

        /// <summary>默认落在第一页（左导航首项高亮）。</summary>
        /// <summary>
        /// 把当前导航页的高度钉在导航区实际高度上 —— 页面内部的 ScrollViewer 才拿得到边界。
        /// WPF-UI NavigationView 的内容宿主给的是不受限高度：内容超出会被裁掉且不出滚动条。
        /// （NavigationView 不是 ContentControl，没有 Content 属性，所以按可视化树找承载 Page 的 ContentPresenter。）
        /// </summary>
        private void ClampContentHeight()
        {
            try
            {
                if (Nav == null) return;
                double h = Nav.ActualHeight;
                if (h <= 0) return;
                var page = FindHostedPage(Nav);
                if (page == null) return;
                if (Math.Abs(page.MaxHeight - h) > 0.5) page.MaxHeight = h;
            }
            catch { }
        }

        private static System.Windows.FrameworkElement FindHostedPage(System.Windows.DependencyObject root)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                var cp = child as System.Windows.Controls.ContentPresenter;
                if (cp != null)
                {
                    var page = cp.Content as System.Windows.Controls.Page;
                    if (page != null) return page;
                }
                var found = FindHostedPage(child);
                if (found != null) return found;
            }
            return null;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (Nav == null || Nav.MenuItems == null || Nav.MenuItems.Count == 0) return;

            // 2026-11-28：WPF-UI 的 NavigationView 给内容的是**不受限高度**，页面里那层 ScrollViewer
            // 因此拿不到边界 ⇒ 内容超出被裁掉、还不出现滚动条（实测：视口 482 而内容 537，ViewSize 仍报 100）。
            // 修法：把内容高度钉在导航区实际高度上，页面内部的 ScrollViewer 就会正常工作。
            Nav.SizeChanged += delegate { ClampContentHeight(); };
            Nav.LayoutUpdated += delegate { ClampContentHeight(); };

            try
            {
                // 默认落到第一页，并把左导航首项点亮（SelectedItem 的 setter 是 internal，
                // 所以走 NavigationViewItem.Activate —— 这是控件自己暴露的选中入口）。
                Nav.Navigate(typeof(LocalPage));
                ClampContentHeight();

                var first = Nav.MenuItems[0] as Wpf.Ui.Controls.NavigationViewItem;
                if (first != null) first.Activate(Nav);
            }
            catch (Exception ex)
            {
                Log.Warn("设置：默认页导航失败 " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- 页面控件访问器

        // cardF3：本地根目录控件已从设置页移除（local_root 仅旧配置兼容读取，不再是必须项）
        private TextBox WebDavUrlBox { get { return _local == null ? null : _local.WebDavUrlBox; } }
        private TextBox WebDavUserBox { get { return _local == null ? null : _local.WebDavUserBox; } }
        private TextBox WebDavPasswordBox { get { return _local == null ? null : _local.WebDavPasswordBox; } }

        // 2026-11-28：CalDAV 独立三键（与 WebDAV 分开配）
        private TextBox CalDavUrlBox { get { return _local == null ? null : _local.CalDavUrlBox; } }
        private TextBox CalDavUserBox { get { return _local == null ? null : _local.CalDavUserBox; } }
        private TextBox CalDavPasswordBox { get { return _local == null ? null : _local.CalDavPasswordBox; } }
        private TextBox WebDavRootBox { get { return _local == null ? null : _local.WebDavRootBox; } }
        /// <summary>卡AA：日记目录（journal_dir）。</summary>
        private TextBox JournalDirBox { get { return _local == null ? null : _local.JournalDirBox; } }
        /// <summary>卡P3：落盘后端（journal_backend，索引 0=local / 1=webdav）。</summary>
        private ComboBox JournalBackendBox { get { return _local == null ? null : _local.JournalBackendBox; } }
        /// <summary>卡T：日历层（calendar_backend，索引 0=none / 1=local / 2=caldav）。</summary>
        // 2026-11-28：预览壳开关
        private CheckBox PreviewerEmbedBox { get { return _editor == null ? null : _editor.PreviewerEmbedBox; } }

        private ComboBox CalendarBackendBox { get { return _local == null ? null : _local.CalendarBackendBox; } }
        /// <summary>卡T：日历 id（calendar_id）。</summary>
        private TextBox CalendarIdBox { get { return _local == null ? null : _local.CalendarIdBox; } }

        /// <summary>
        /// 「默认日历」的**有效值**：UI 上选中的那一行（单选按钮）优先，其次才是隐藏字段。
        /// 校验与落盘都必须走这里 —— 只看隐藏字段会误判「没选默认日历」。
        /// </summary>
        private string EffectiveDefaultCalendarId
        {
            get
            {
                string fromPage = _local == null ? string.Empty : (_local.DefaultCalendarId ?? string.Empty);
                if (fromPage.Length > 0) return fromPage;
                return CalendarIdBox == null ? string.Empty : (CalendarIdBox.Text ?? string.Empty).Trim();
            }
        }
        /// <summary>卡N：本机日历库位置（calendar_location，索引 0=local / 1=webdav）。</summary>
        private ComboBox CalendarLocationBox { get { return _local == null ? null : _local.CalendarLocationBox; } }
        /// <summary>卡N：日历根目录（calendar_dir）。</summary>
        private TextBox CalendarDirBox { get { return _local == null ? null : _local.CalendarDirBox; } }
        /// <summary>卡Q：事件 DESCRIPTION 的绝对链接前缀（calendar_link_base）。</summary>
        private TextBox CalendarLinkBaseBox { get { return _local == null ? null : _local.CalendarLinkBaseBox; } }

        private ListBox TargetsList { get { return _append == null ? null : _append.TargetsList; } }
        private ComboBox AppendTargetBox { get { return _append == null ? null : _append.AppendTargetBox; } }
        private TextBox TemplateBox { get { return _append == null ? null : _append.TemplateBox; } }

        private HotkeyEntry HotkeyBox { get { return _hotkey == null ? null : _hotkey.ExtractEntry; } }
        private HotkeyEntry WakeHotkeyBox { get { return _hotkey == null ? null : _hotkey.WakeEntry; } }
        private HotkeyEntry PreviewHotkeyBox { get { return _hotkey == null ? null : _hotkey.PreviewEntry; } }
        private HotkeyEntry FloatHotkeyBox { get { return _hotkey == null ? null : _hotkey.FloatEntry; } }
        private HotkeyEntry PanelHotkeyBox { get { return _hotkey == null ? null : _hotkey.PanelEntry; } }
        private HotkeyEntry TreeHotkeyBox { get { return _hotkey == null ? null : _hotkey.TreeEntry; } }

        private TextBox FontSizeBox { get { return _editor == null ? null : _editor.FontSizeBox; } }
        private CheckBox WordWrapBox { get { return _editor == null ? null : _editor.WordWrapBox; } }
        private CheckBox MdAutocompleteBox { get { return _editor == null ? null : _editor.MdAutocompleteBox; } }
        private CheckBox DraftCalcBox { get { return _editor == null ? null : _editor.DraftCalcBox; } }

        private TextBox TempTtlBox { get { return _diag == null ? null : _diag.TempTtlBox; } }
        private TextBox PreviewWidthBox { get { return _diag == null ? null : _diag.PreviewWidthBox; } }
        private TextBox PreviewHeightBox { get { return _diag == null ? null : _diag.PreviewHeightBox; } }
        private RadioButton TreeLeftRadio { get { return _diag == null ? null : _diag.TreeLeftRadio; } }
        private RadioButton TreeRightRadio { get { return _diag == null ? null : _diag.TreeRightRadio; } }
        private Slider FloatAlphaSlider { get { return _diag == null ? null : _diag.FloatAlphaSlider; } }
        private TextBlock FloatAlphaText { get { return _diag == null ? null : _diag.FloatAlphaText; } }
        private CheckBox ToastBox { get { return _diag == null ? null : _diag.ToastBox; } }
        private CheckBox AutostartBox { get { return _diag == null ? null : _diag.AutostartBox; } }
        private CheckBox RegisterMdBox { get { return _diag == null ? null : _diag.RegisterMdBox; } }
        private TextBlock TempCacheInfo { get { return _diag == null ? null : _diag.TempCacheInfo; } }

        // HANDOFF C §2A：软件呈现（诊断页最后一行）
        private CheckBox SoftwareRenderBox { get { return _diag == null ? null : _diag.SoftwareRenderBox; } }

        // HANDOFF C §2B：外观页的主题三选一
        private string SelectedTheme
        {
            get { return _appearance == null ? "light" : _appearance.SelectedTheme; }
            set { if (_appearance != null) _appearance.SelectedTheme = value; }
        }

        // ---------------------------------------------------------------- 表单装载

        private void LoadForm()
        {
            WebDavUrlBox.Text = _config.WebDavUrl ?? string.Empty;
            WebDavUserBox.Text = _config.WebDavUser ?? string.Empty;
            _suppressPwdEvent = true;
            WebDavPasswordBox.Text = _config.WebDavPassword ?? string.Empty;
            if (CalDavUrlBox != null) CalDavUrlBox.Text = _config.CalDavUrl ?? string.Empty;
            if (CalDavUserBox != null) CalDavUserBox.Text = _config.CalDavUser ?? string.Empty;
            if (CalDavPasswordBox != null) CalDavPasswordBox.Text = _config.CalDavPassword ?? string.Empty;
            _suppressPwdEvent = false;
            _pwdEdited = false;
            _calPwdEdited = false;
            // 只装一次：PasswordChanged 用来区分「程序赋值」与「用户真的改了」
            if (!_pwdHookInstalled)
            {
                _pwdHookInstalled = true;
                if (WebDavPasswordBox != null) WebDavPasswordBox.TextChanged += OnAnyPasswordChanged;
                if (CalDavPasswordBox != null) CalDavPasswordBox.TextChanged += OnAnyPasswordChanged;
            }
            // 装载时的密码快照：保存时若输入框为空，用它兜底（防止任何 UI 重建把框清空后误写盘）
            _loadedWebDavPwd = _config.WebDavPassword ?? string.Empty;
            _loadedCalDavPwd = _config.CalDavPassword ?? string.Empty;
            // 诊断（ASCII 标记，便于远程 grep；只记长度，不记内容）
            Log.Info("PWDLOAD webdav.cfg=" + _loadedWebDavPwd.Length
                     + " webdav.box=" + (WebDavPasswordBox == null ? -1 : (WebDavPasswordBox.Text ?? string.Empty).Length)
                     + " caldav.cfg=" + _loadedCalDavPwd.Length
                     + " caldav.box=" + (CalDavPasswordBox == null ? -1 : (CalDavPasswordBox.Text ?? string.Empty).Length));
            // 诊断（ASCII）：装载后各字段的实际长度，用来区分「配置没读进来」与「控件没接住」
            Log.Info("CFGLOAD webdav.url=" + (WebDavUrlBox == null ? -1 : (WebDavUrlBox.Text ?? string.Empty).Length)
                     + " webdav.user=" + (WebDavUserBox == null ? -1 : (WebDavUserBox.Text ?? string.Empty).Length)
                     + " caldav.url=" + (CalDavUrlBox == null ? -1 : (CalDavUrlBox.Text ?? string.Empty).Length)
                     + " caldav.user=" + (CalDavUserBox == null ? -1 : (CalDavUserBox.Text ?? string.Empty).Length)
                     + " caldav.id=" + (CalendarIdBox == null ? -1 : (CalendarIdBox.Text ?? string.Empty).Length));
            WebDavRootBox.Text = _config.WebDavRoot ?? string.Empty;
            if (JournalDirBox != null) JournalDirBox.Text = _config.JournalDir ?? string.Empty;
            // 卡AA：journal_naming / journal_body 两个下拉已删除（键保留在配置里，不再影响行为）
            // 卡P3：落盘后端（0 = local 默认；1 = webdav）
            if (JournalBackendBox != null)
                JournalBackendBox.SelectedIndex =
                    string.Equals(QuickNoteConfig.NormalizeJournalBackend(_config.JournalBackend), "webdav", StringComparison.Ordinal) ? 1 : 0;
            // 卡T：日历层（0 = none 默认；1 = local；2 = caldav）+ 日历 id
            if (CalendarBackendBox != null)
            {
                string calendarBackend = QuickNoteConfig.NormalizeCalendarBackend(_config.CalendarBackend);
                CalendarBackendBox.SelectedIndex =
                    string.Equals(calendarBackend, "caldav", StringComparison.Ordinal) ? 2
                    : (string.Equals(calendarBackend, "local", StringComparison.Ordinal) ? 1 : 0);
            }
            if (CalendarIdBox != null) CalendarIdBox.Text = _config.CalendarId ?? string.Empty;
            if (PreviewerEmbedBox != null) PreviewerEmbedBox.IsChecked = _config.PreviewerEmbed;
            // 2026-11-28：把已保存的「同步日历列表 + 默认日历」回填到列表控件
            if (_local != null)
            {
                try { _local.RestoreSelection(_config.CalDavSyncIds, _config.CalDavDefaultId); }
                catch (Exception ex) { Log.Warn("设置：回填日历选择失败：" + ex.Message); }
            }
            // 卡N：日历位置（0 = local 默认；1 = webdav）+ 日历目录
            if (CalendarLocationBox != null)
                CalendarLocationBox.SelectedIndex =
                    string.Equals(QuickNoteConfig.NormalizeCalendarLocation(_config.CalendarLocation), "webdav", StringComparison.Ordinal) ? 1 : 0;
            if (CalendarDirBox != null) CalendarDirBox.Text = QuickNoteConfig.NormalizeCalendarDir(_config.CalendarDir);
            // 卡Q：事件链接前缀（空 = 由 WebDAV 配置推导，界面保持空着）
            if (CalendarLinkBaseBox != null) CalendarLinkBaseBox.Text = _config.CalendarLinkBase ?? string.Empty;

            _targets.Clear();
            if (_config.AppendTargets != null) _targets.AddRange(_config.AppendTargets);
            RefreshTargets();

            TemplateBox.Text = _config.Template ?? AppendService.DefaultTemplate;

            HotkeyBox.Text = _config.Hotkey ?? string.Empty;
            WakeHotkeyBox.Text = _config.WakeHotkey ?? string.Empty;
            PreviewHotkeyBox.Text = _config.PreviewHotkey ?? string.Empty;
            FloatHotkeyBox.Text = _config.FloatHotkey ?? string.Empty;
            PanelHotkeyBox.Text = _config.PanelHotkey ?? string.Empty;
            TreeHotkeyBox.Text = _config.TreeHotkey ?? string.Empty;

            FontSizeBox.Text = FormatNumber(_config.FontSize);
            WordWrapBox.IsChecked = _config.WordWrap;
            MdAutocompleteBox.IsChecked = _config.MdAutocomplete;
            DraftCalcBox.IsChecked = _config.DraftCalc;
            TempTtlBox.Text = _config.TempTtlDays.ToString(CultureInfo.InvariantCulture);
            PreviewWidthBox.Text = _config.PreviewW.ToString(CultureInfo.InvariantCulture);
            PreviewHeightBox.Text = _config.PreviewH.ToString(CultureInfo.InvariantCulture);
            TreeLeftRadio.IsChecked = !string.Equals(_config.TreePosition, "right", StringComparison.OrdinalIgnoreCase);
            TreeRightRadio.IsChecked = string.Equals(_config.TreePosition, "right", StringComparison.OrdinalIgnoreCase);

            double alpha = _config.FloatAlpha;
            if (alpha < 0.1) alpha = 0.1;
            if (alpha > 1.0) alpha = 1.0;
            FloatAlphaSlider.Value = alpha;
            FloatAlphaText.Text = ((int)Math.Round(alpha * 100)) + "%";

            ToastBox.IsChecked = _config.ToastAppend;
            AutostartBox.IsChecked = _config.Autostart;
            RegisterMdBox.IsChecked = _config.RegisterMd;

            // HANDOFF C：软件呈现 + 主题
            if (SoftwareRenderBox != null) SoftwareRenderBox.IsChecked = _config.SoftwareRender;
            SelectedTheme = _config.Theme;

            // 卡R：预览引擎 / 预览主题 / 标签配色（主题下拉扫两个目录）
            if (_appearance != null)
            {
                _appearance.SelectedEngine = QuickNoteConfig.NormalizePreviewEngine(_config.PreviewEngine);
                RefreshThemeList(_config.PreviewTheme);
                _appearance.TabColorByKind = _config.TabColorByKind;
            }

            // 卡AB：备份/还原页（远端路径 / 保留份数 / 是否含凭据 / 上次导出）
            if (_backup != null) _backup.LoadFromConfig(_config);

            TempCacheInfo.Text = "临时缓存：" + _config.TempEntries.Count
                                 + " 条（由程序自动维护，不在此编辑）";

            HintText.Text = string.Empty;
        }

        private void RefreshTargets()
        {
            TargetsList.Items.Clear();
            foreach (AppendTarget t in _targets)
            {
                TargetsList.Items.Add(TargetLabel(t));
            }

            _comboTargets.Clear();
            _comboTargets.AddRange(_targets);

            AppendTarget last = _config.AppendTarget;
            AppendTargetBox.Items.Clear();
            foreach (AppendTarget t in _comboTargets)
            {
                AppendTargetBox.Items.Add(TargetLabel(t));
            }

            int selected = -1;
            if (last != null)
            {
                for (int i = 0; i < _comboTargets.Count; i++)
                {
                    if (SameTarget(_comboTargets[i], last)) { selected = i; break; }
                }
            }
            AppendTargetBox.SelectedIndex = selected;
        }

        private static bool SameTarget(AppendTarget a, AppendTarget b)
        {
            if (a == null || b == null) return false;
            return string.Equals(a.Type ?? string.Empty, b.Type ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(a.Path ?? string.Empty, b.Path ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        private static string TargetLabel(AppendTarget t)
        {
            if (t == null) return string.Empty;
            return (t.IsWebDav ? "[WD] " : "[本地] ") + (t.Path ?? string.Empty);
        }

        // ---------------------------------------------------------------- 校验

        private string ValidateForm()
        {
            string url = (WebDavUrlBox.Text ?? string.Empty).Trim();
            string user = (WebDavUserBox.Text ?? string.Empty).Trim();
            string root = (WebDavRootBox.Text ?? string.Empty).Trim();

            if (url.Length > 0 && (user.Length == 0 || root.Length == 0))
            {
                return "远端配置不完整（需要 url + user + root）";
            }

            string template = TemplateBox.Text ?? string.Empty;
            if (template.IndexOf("%content%", StringComparison.Ordinal) < 0
                && template.IndexOf("%meta%", StringComparison.Ordinal) < 0)
            {
                return "模板必须包含 %content% 或 %meta%，否则追加内容会丢失";
            }

            var entries = new[]
            {
                new HotkeyCheck("快捷追加热键", HotkeyBox),
                new HotkeyCheck("日历面板热键", PanelHotkeyBox),
                new HotkeyCheck("唤醒窗口热键", WakeHotkeyBox),
                new HotkeyCheck("预览快捷键", PreviewHotkeyBox),
                new HotkeyCheck("悬浮置顶热键", FloatHotkeyBox),
                new HotkeyCheck("文件树热键", TreeHotkeyBox)
            };

            for (int i = 0; i < entries.Length; i++)
            {
                string text = (entries[i].Box.Text ?? string.Empty).Trim();
                if (text.Length == 0) continue;

                string normalized = HotkeyEntry.NormalizeSpec(text);
                if (normalized == null)
                {
                    return entries[i].Label + "格式无效：必须包含 Ctrl/Alt/Shift/Win 中的至少一个修饰键";
                }

                if (normalized == "ctrl+s" || normalized == "ctrl+w")
                {
                    return entries[i].Label + "与内置快捷键 Ctrl+S / Ctrl+W 冲突";
                }

                for (int j = 0; j < i; j++)
                {
                    string other = (entries[j].Box.Text ?? string.Empty).Trim();
                    if (other.Length == 0) continue;

                    if (string.Equals(normalized, HotkeyEntry.NormalizeSpec(other), StringComparison.Ordinal))
                    {
                        return "热键冲突：与「" + entries[j].Label + "」重复（" + normalized + "）";
                    }
                }
            }

            double fontSize;
            if (!TryParseDouble(FontSizeBox.Text, out fontSize) || fontSize < 8 || fontSize > 48)
            {
                return "编辑区字号必须是 8 ~ 48 之间的数字";
            }

            int ttl;
            if (!TryParseInt(TempTtlBox.Text, out ttl) || ttl < 1 || ttl > 30)
            {
                return "缓存保留天数必须是 1 ~ 30 之间的整数";
            }

            int previewW, previewH;
            if (!TryParseInt(PreviewWidthBox.Text, out previewW) || previewW <= 0
                || !TryParseInt(PreviewHeightBox.Text, out previewH) || previewH <= 0)
            {
                return "预览窗口宽高必须是正整数";
            }

            // 事件链接前缀：填了就必须是完整的 http(s) 地址才允许保存（空 = 按 WebDAV 地址拼）。
            // 内外网只做提示、不拦保存；拼接端不再重复判定。
            string linkBase = CalendarLinkBaseBox == null
                ? (_config.CalendarLinkBase ?? string.Empty)
                : (CalendarLinkBaseBox.Text ?? string.Empty);
            linkBase = linkBase.Trim();
            if (linkBase.Length > 0 && !DayBindingStore.IsAbsoluteHttpUrl(linkBase))
            {
                return "事件链接前缀必须是完整的 http(s) 地址（例：https://dav.jianguoyun.com/dav/）；留空则不写链接";
            }

            // ---- 远端地址格式：填了就必须是完整 http(s)（两个服务各自独立，互不推导） ----
            if (url.Length > 0 && !DayBindingStore.IsAbsoluteHttpUrl(url))
            {
                return "WebDAV 地址必须是完整的 http(s) 地址（例：http://192.168.0.13:5005）";
            }

            string calDavUrl = CalDavUrlBox == null ? string.Empty : (CalDavUrlBox.Text ?? string.Empty).Trim();
            string calDavUser = CalDavUserBox == null ? string.Empty : (CalDavUserBox.Text ?? string.Empty).Trim();
            string calDavPwd = EffectiveCalDavPassword;
            if (calDavUrl.Length > 0 && !DayBindingStore.IsAbsoluteHttpUrl(calDavUrl))
            {
                return "CalDAV 地址必须是完整的 http(s) 地址（例：http://192.168.0.13:5000/caldav.php/<账号>/）";
            }

            // ---- 日历后端 = caldav ⇒ 地址/账号/密码/默认日历 必填 ----
            int calBackendIndex = CalendarBackendBox == null ? 0 : CalendarBackendBox.SelectedIndex;
            if (calBackendIndex == 2)
            {
                if (calDavUrl.Length == 0 || calDavUser.Length == 0 || calDavPwd.Length == 0)
                {
                    string missing = (calDavUrl.Length == 0 ? "服务器地址 " : string.Empty)
                                   + (calDavUser.Length == 0 ? "账号 " : string.Empty)
                                   + (calDavPwd.Length == 0 ? "密码 " : string.Empty);
                    Log.Warn("CALDAV-MISSING url=" + calDavUrl.Length + " user=" + calDavUser.Length
                             + " pwd=" + calDavPwd.Length + " backend=" + calBackendIndex);
                    return "日历后端选了 CalDAV，但这些必填项是空的：" + missing.Trim();
                }
                string calId = EffectiveDefaultCalendarId;
                if (calId.Length == 0)
                {
                    return "日历后端选了 CalDAV，但没选默认日历（先点「获取日历」挑一个）";
                }
            }

            // ---- 日记后端 / 日历位置 选 webdav ⇒ WebDAV 三键必须齐全 ----
            bool journalWebDav = JournalBackendBox != null && JournalBackendBox.SelectedIndex == 1;
            bool calendarWebDav = CalendarLocationBox != null && CalendarLocationBox.SelectedIndex == 1;
            if ((journalWebDav || calendarWebDav) && (url.Length == 0 || user.Length == 0 || root.Length == 0))
            {
                return "选了 WebDAV 存放，但远端地址/账号/根路径没填全";
            }

            // ---- cardF3：日记 / 日历目录 = 保存路径（允许绝对目录；不再校验本地根） ----
            string why;
            if (!IsSafeSaveDir(JournalDirBox == null ? string.Empty : (JournalDirBox.Text ?? string.Empty), out why))
            {
                return "日记目录不合法：" + why;
            }
            if (!IsSafeSaveDir(CalendarDirBox == null ? string.Empty : (CalendarDirBox.Text ?? string.Empty), out why))
            {
                return "日历目录不合法：" + why;
            }

            return null;
        }

        /// <summary>
        /// cardF3：保存目录校验（绝对目录 / 相对路径都允许；空允许）。
        /// 拒绝非法字符与 . / .. 段；绝对路径允许盘符/UNC（不再要求必须是相对 local_root 的子目录）。
        /// </summary>
        private static bool IsSafeSaveDir(string dir, out string why)
        {
            why = null;
            if (string.IsNullOrWhiteSpace(dir)) return true;

            string d = dir.Trim();
            char[] bad = { '<', '>', '"', '|', '?', '*' };
            if (d.IndexOfAny(bad) >= 0)
            {
                why = "含非法字符（< > \" | ? *）";
                return false;
            }

            bool absolute = (d.Length >= 3 && char.IsLetter(d[0]) && d[1] == ':' && (d[2] == '\\' || d[2] == '/'))
                            || d.StartsWith("\\\\", StringComparison.Ordinal);
            string normalized = d.Replace('\\', '/');
            string tail = absolute
                ? (normalized.StartsWith("//", StringComparison.Ordinal)
                    ? normalized.Substring(2)
                    : normalized.Substring(normalized.IndexOf('/')))
                : normalized;
            string[] segs = tail.Split('/');
            for (int i = 0; i < segs.Length; i++)
            {
                string seg = segs[i];
                if (seg.Length == 0) continue;
                if (seg == "." || seg == "..")
                {
                    why = "不能含空段、. 或 ..";
                    return false;
                }
                if (seg.IndexOf(':') >= 0)
                {
                    why = "只能是单个盘符前缀或相对路径";
                    return false;
                }
            }
            if (!absolute && (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.IndexOf(':') >= 0))
            {
                why = "必须是绝对路径或相对子目录（不能以 / 开头、不能带盘符）";
                return false;
            }
            return true;
        }

        private sealed class HotkeyCheck
        {
            public HotkeyCheck(string label, HotkeyEntry box) { Label = label; Box = box; }
            public string Label { get; private set; }
            public HotkeyEntry Box { get; private set; }
        }

        // ---------------------------------------------------------------- 保存

        /// <summary>校验 → 写盘。失败时 error 是一句可直接展示的原因，不抛异常。</summary>
        public bool TrySave(out string error)
        {
            error = ValidateForm();
            if (error != null)
            {
                Log.Warn("设置：校验未通过 — " + error);
                ShowHint(error);
                return false;
            }

            ApplyFormToConfig();

            try
            {
                _config.Save();
            }
            catch (Exception ex)
            {
                error = "保存失败：" + ex.Message;
                ShowHint(error);
                Log.Error("设置：保存失败 " + ex);
                return false;
            }

            // 批G：autostart 落到用户级启动文件夹（启动文件夹快捷方式，**不碰注册表**）。
            // 快捷方式失败不回滚已保存的配置，也不抛异常，只把原因提示在设置页上（详见日志）。
            string shortcutError;
            if (!AutostartShortcut.Apply(_config.Autostart, out shortcutError))
            {
                Log.Warn("设置：开机自启快捷方式处理失败：" + shortcutError);
            }

            ShowHint(string.IsNullOrEmpty(shortcutError)
                ? string.Empty
                : "设置已保存，但开机自启快捷方式处理失败：" + shortcutError + "（详见日志）");
            // 保存成功后照常给内网提示（提示与「保存成功」可以同时出现；不拦、不改写）
            RefreshUrlHint();
            Log.Info("设置：已保存到 " + _config.ConfigPath);

            var sink = Saved;
            if (sink != null) sink();
            return true;
        }

        private void ApplyFormToConfig()
        {
            // 2026-11-28：保存链路的入口留痕（此前这里一行日志都没有，导致「点了保存但配置没变」无法定位）
            Log.Info("设置：ApplyFormToConfig 开始 HasFetched=" + (_local != null && _local.HasFetched)
                     + " 勾选=" + (_local == null ? -1 : _local.SelectedCalendarIds.Count)
                     + " 默认=" + (_local == null ? "<null>" : (_local.DefaultCalendarId.Length == 0 ? "<空>" : _local.DefaultCalendarId)));
            // cardF3：local_root 不再是必须项，配置对象里的旧值原样保留（不再从界面取）
            _config.WebDavUrl = (WebDavUrlBox.Text ?? string.Empty).Trim();
            _config.WebDavUser = (WebDavUserBox.Text ?? string.Empty).Trim();
            // 密码：**只在用户真的改过**（PasswordChanged 且非程序赋值）时才采信框里的值；
            // 否则用装载快照 / 配置现值 —— WPF 可能把 PasswordBox 内容清掉，不能信它。
            _config.WebDavPassword = EffectiveWebDavPassword;
            if (CalDavUrlBox != null) _config.CalDavUrl = (CalDavUrlBox.Text ?? string.Empty).Trim();
            if (CalDavUserBox != null) _config.CalDavUser = (CalDavUserBox.Text ?? string.Empty).Trim();
            if (CalDavPasswordBox != null) _config.CalDavPassword = EffectiveCalDavPassword;
            Log.Info("PWDSAVE webdav.box=" + (WebDavPasswordBox == null ? -1 : (WebDavPasswordBox.Text ?? string.Empty).Length)
                     + " webdav.edited=" + Bool01(_pwdEdited)
                     + " webdav.out=" + (_config.WebDavPassword ?? string.Empty).Length
                     + " caldav.box=" + (CalDavPasswordBox == null ? -1 : (CalDavPasswordBox.Text ?? string.Empty).Length)
                     + " caldav.edited=" + Bool01(_calPwdEdited)
                     + " caldav.out=" + (_config.CalDavPassword ?? string.Empty).Length);

            // 2026-11-28：勾选的同步日历**回写**（此前这段被前几轮编辑弄丢了 —— 日志证据：
            // 「勾选=1」但「配置已保存」后 sync 仍是 []，就是因为根本没赋给 _config）。
            if (_local != null && _local.HasFetched)
            {
                IList<string> picked = _local.SelectedCalendarIds;
                _config.CalDavSyncIds = picked == null ? new List<string>() : new List<string>(picked);
                _config.CalDavDefaultId = _local.DefaultCalendarId ?? string.Empty;
                if (!string.IsNullOrEmpty(_config.CalDavDefaultId)) _config.CalDavDefaultId = _config.CalDavDefaultId.Trim();
                else if (_config.CalDavSyncIds.Count > 0) _config.CalDavDefaultId = _config.CalDavSyncIds[0];
                // 兼容旧字段：calendar_id 跟默认日历走
                if (!string.IsNullOrEmpty(_config.CalDavDefaultId)) _config.CalendarId = _config.CalDavDefaultId;
                Log.Info("设置：回写日历选择 sync=" + _config.CalDavSyncIds.Count + " 个["
                         + string.Join(",", _config.CalDavSyncIds) + "] default="
                         + (string.IsNullOrEmpty(_config.CalDavDefaultId) ? "<空>" : _config.CalDavDefaultId));
            }
            _config.WebDavRoot = (WebDavRootBox.Text ?? string.Empty).Trim();
            // 卡AA：journal_dir 空 = 不启用日记（保留原样，只规范斜杠）
            _config.JournalDir = QuickNoteConfig.NormalizeJournalDir(JournalDirBox == null ? null : JournalDirBox.Text);
            // 卡AA：journal_naming / journal_body 已废弃 —— 保存时不再从界面取值，键原样写回（旧配置不报错）
            // 卡P3：索引就是取值（0 = local / 1 = webdav）
            _config.JournalBackend = (JournalBackendBox != null && JournalBackendBox.SelectedIndex == 1) ? "webdav" : "local";
            // 卡T：日历层（索引就是取值：0 = none / 1 = local / 2 = caldav）+ 日历 id
            _config.CalendarBackend = CalendarBackendBox == null
                ? QuickNoteConfig.NormalizeCalendarBackend(_config.CalendarBackend)
                : (CalendarBackendBox.SelectedIndex == 2 ? "caldav"
                   : (CalendarBackendBox.SelectedIndex == 1 ? "local" : "none"));
            _config.CalendarId = EffectiveDefaultCalendarId;
            // 卡N：日历位置 / 日历目录（索引就是取值；目录走规范化，空 = calendar）
            _config.CalendarLocation = (CalendarLocationBox != null && CalendarLocationBox.SelectedIndex == 1) ? "webdav" : "local";
            _config.CalendarDir = QuickNoteConfig.NormalizeCalendarDir(CalendarDirBox == null ? null : CalendarDirBox.Text);
            // 卡Q：事件链接前缀（空 = 交给后端按 WebDAV 配置推导；填了就必须是绝对 URL）
            _config.CalendarLinkBase = CalendarLinkBaseBox == null
                ? (_config.CalendarLinkBase ?? string.Empty).Trim().TrimEnd('/')
                : (CalendarLinkBaseBox.Text ?? string.Empty).Trim().TrimEnd('/');

            _config.AppendTargets = new List<AppendTarget>(_targets);

            int comboIndex = AppendTargetBox.SelectedIndex;
            _config.AppendTarget = (comboIndex >= 0 && comboIndex < _comboTargets.Count)
                ? _comboTargets[comboIndex]
                : null;

            _config.Template = TemplateBox.Text ?? string.Empty;
            _config.Hotkey = (HotkeyBox.Text ?? string.Empty).Trim();
            _config.WakeHotkey = (WakeHotkeyBox.Text ?? string.Empty).Trim();
            _config.PreviewHotkey = (PreviewHotkeyBox.Text ?? string.Empty).Trim();
            _config.FloatHotkey = (FloatHotkeyBox.Text ?? string.Empty).Trim();
            _config.PanelHotkey = (PanelHotkeyBox.Text ?? string.Empty).Trim();
            _config.TreeHotkey = (TreeHotkeyBox.Text ?? string.Empty).Trim();

            double fontSize;
            if (TryParseDouble(FontSizeBox.Text, out fontSize)) _config.FontSize = fontSize;

            int ttl;
            if (TryParseInt(TempTtlBox.Text, out ttl)) _config.TempTtlDays = ttl;

            int previewW, previewH;
            if (TryParseInt(PreviewWidthBox.Text, out previewW)) _config.PreviewW = previewW;
            if (TryParseInt(PreviewHeightBox.Text, out previewH)) _config.PreviewH = previewH;

            if (PreviewerEmbedBox != null) _config.PreviewerEmbed = PreviewerEmbedBox.IsChecked == true;
            _config.WordWrap = WordWrapBox.IsChecked == true;
            _config.MdAutocomplete = MdAutocompleteBox.IsChecked == true;
            _config.DraftCalc = DraftCalcBox.IsChecked == true;
            _config.TreePosition = TreeRightRadio.IsChecked == true ? "right" : "left";
            _config.FloatAlpha = Math.Round(FloatAlphaSlider.Value, 2);
            _config.ToastAppend = ToastBox.IsChecked == true;
            _config.Autostart = AutostartBox.IsChecked == true;
            _config.RegisterMd = RegisterMdBox.IsChecked == true;

            // HANDOFF C：软件呈现（下次启动生效）+ 主题（保存后即时生效）
            _config.SoftwareRender = SoftwareRenderBox != null && SoftwareRenderBox.IsChecked == true;
            _config.Theme = QuickNoteConfig.NormalizeTheme(SelectedTheme);

            // 卡R：预览引擎 / 预览主题 / 标签配色（引擎与主题都在保存后生效）
            if (_appearance != null)
            {
                _config.PreviewEngine = QuickNoteConfig.NormalizePreviewEngine(_appearance.SelectedEngine);
                _config.PreviewTheme = QuickNoteConfig.NormalizePreviewTheme(_appearance.SelectedThemeName);
                _config.TabColorByKind = _appearance.TabColorByKind;
            }

            // 卡AB：备份节（主口令不在这里 —— 它只在导出/还原那一刻从 PasswordBox 现取）
            if (_backup != null)
            {
                _config.BackupRemotePath = _backup.RemotePath;
                _config.BackupIncludeSecrets = _backup.IncludeSecrets;
                _config.BackupKeepLocalCopies = _backup.KeepLocalCopies;
            }
        }

        // ---------------------------------------------------------------- 控件事件

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            // 2026-11-28：先落一条「点了保存」——区分「没点」与「点了被校验挡回」（后者此前完全无日志）
            Log.Info("设置：用户点了保存");
            string error;
            if (!TrySave(out error))
            {
                MessageBox.Show(this, error, "设置", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 卡Z：整份配置重写不含 remote_search，保存后补写这一个节点
            if (_remoteSearch != null) _remoteSearch.PersistSelection();
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            _config.ResetEditableToDefaults();
            LoadForm();
            HintText.Text = "已恢复默认值，点「保存」生效";
        }

        private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        private void DeleteSelectedTargets()
        {
            var selected = new List<int>();
            foreach (object item in TargetsList.SelectedItems)
            {
                int index = TargetsList.Items.IndexOf(item);
                if (index >= 0) selected.Add(index);
            }

            // 从后往前删，索引不漂移
            selected.Sort();
            for (int i = selected.Count - 1; i >= 0; i--)
            {
                _targets.RemoveAt(selected[i]);
            }

            RefreshTargets();
            HintText.Text = "已删除目标（点「保存」写盘）";
        }

        private void ShowHint(string message)
        {
            if (HintText != null) HintText.Text = message ?? string.Empty;
        }

        // ---------------------------------------------------------------- 卡R：搜索（一处实现，7 页共用）

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            ApplySearch(SearchBox == null ? null : SearchBox.Text);
        }

        /// <summary>
        /// 对「标题 + 描述」做本地过滤：命中的 SettingRow 显示，其余折叠；全部页面一起过滤
        /// （切页时筛选条件保持）。所有行都不命中时显示「无匹配」。
        /// 不走索引、不碰配置 —— 纯前端一次遍历。
        /// </summary>
        private void ApplySearch(string keyword)
        {
            string k = (keyword ?? string.Empty).Trim();
            int hits = 0;

            object[] pages = { _local, _appearance, _editor, _append, _hotkey, _diag };
            for (int i = 0; i < pages.Length; i++)
            {
                var page = pages[i] as System.Windows.DependencyObject;
                if (page == null) continue;

                var rows = new List<QuickNote.Cs.Views.Controls.SettingRow>();
                CollectSettingRows(page, rows);
                for (int r = 0; r < rows.Count; r++)
                {
                    bool hit = rows[r].Matches(k);
                    rows[r].Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
                    if (hit) hits++;
                }
            }

            if (SearchEmptyText != null)
            {
                SearchEmptyText.Visibility = (k.Length > 0 && hits == 0) ? Visibility.Visible : Visibility.Collapsed;
            }
            Log.Info("SEARCHHITS '" + k + "' rows=" + hits);
        }

        /// <summary>沿逻辑树收集 SettingRow（页面未渲染时可视化树取不到子元素，逻辑树可以）。</summary>
        internal static void CollectSettingRows(System.Windows.DependencyObject root,
                                               List<QuickNote.Cs.Views.Controls.SettingRow> sink)
        {
            if (root == null || sink == null) return;

            var row = root as QuickNote.Cs.Views.Controls.SettingRow;
            if (row != null)
            {
                sink.Add(row);
                return;
            }

            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                var dep = child as System.Windows.DependencyObject;
                if (dep != null) CollectSettingRows(dep, sink);
            }
        }

        /// <summary>一页里有几个 SettingRow（selftest 的 settings-rows 判据用，不做像素判断）。</summary>
        public static int CountSettingRows(object page)
        {
            var rows = new List<QuickNote.Cs.Views.Controls.SettingRow>();
            CollectSettingRows(page as System.Windows.DependencyObject, rows);
            return rows.Count;
        }

        /// <summary>六个设置页实例（卡R：settings-rows 逐页数 SettingRow 用）。</summary>
        public System.Collections.IList AllPages()
        {
            return new object[] { _local, _appearance, _editor, _append, _hotkey, _diag };
        }

        // ---------------------------------------------------------------- 卡R：预览主题

        /// <summary>重扫两个主题目录并刷新下拉（保持当前选择，除非它已经不在了）。</summary>
        private void RefreshThemeList(string selected)
        {
            if (_appearance == null) return;
            var themes = MarkdownRenderer.ListThemes(_config == null ? null : _config.DataDir);
            _appearance.SetThemes(themes, string.IsNullOrWhiteSpace(selected)
                ? MarkdownRenderer.DefaultTheme
                : selected);
        }

        /// <summary>「在编辑器打开当前 CSS」：开成标签页（同一进程内的主窗），保存后预览重绘。</summary>
        private void OnOpenThemeRequested(string themeName)
        {
            try
            {
                string path = MarkdownRenderer.ThemeFullPath(_config == null ? null : _config.DataDir, themeName);
                var owner = Owner as EditorWindow;
                if (owner == null)
                {
                    ShowHint("找不到主窗口，无法在编辑器打开：" + path);
                    return;
                }
                owner.OpenPath(path);
                Log.Info("设置：已请求在编辑器打开主题 " + path);
                ShowHint("已在编辑器打开 " + System.IO.Path.GetFileName(path) + "（保存后预览会重绘）");
            }
            catch (Exception ex)
            {
                Log.Warn("设置：打开主题失败 " + ex.Message);
                ShowHint("打开主题失败：" + ex.Message);
            }
        }

        /// <summary>「导入主题…」：选一个 .css 复制进 data\preview-custom（升级不覆盖），然后选中它。</summary>
        private void OnImportThemeRequested()
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "导入预览主题",
                    Filter = "CSS 主题 (*.css)|*.css",
                    CheckFileExists = true
                };
                if (dialog.ShowDialog(this) != true) return;

                string dir = System.IO.Path.Combine(
                    _config == null ? System.AppDomain.CurrentDomain.BaseDirectory : _config.DataDir,
                    MarkdownRenderer.CustomDirName);
                System.IO.Directory.CreateDirectory(dir);

                string target = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(dialog.FileName));
                System.IO.File.Copy(dialog.FileName, target, true);

                string name = System.IO.Path.GetFileNameWithoutExtension(target);
                RefreshThemeList(name);
                Log.Info("设置：已导入主题 " + target);
                ShowHint("已导入主题 " + name + "（点「保存」生效）");
            }
            catch (Exception ex)
            {
                Log.Warn("设置：导入主题失败 " + ex.Message);
                ShowHint("导入主题失败：" + ex.Message);
            }
        }

        // ---------------------------------------------------------------- 内网段被动提示（HANDOFF E §2B）
        //
        // 定案：地址能不能访问是用户自己的事 —— 只提示、不判断对错、不拦保存、不改写输入、不弹模态。
        // 只有「能解析成内网/回环 IP」或 localhost / *.local 才提示；域名（含解析不出 IP 的）一个字都不提示。

        /// <summary>提示文案（逐字照抄 HANDOFF E，别改语气、别加「建议改用公网地址」）。</summary>
        public const string IntranetHintText =
            "提示：这是内网地址，公网设备（手机流量）可能访问不到；本机能连上就属正常。";

        /// <summary>当前 LocalPage 上那条提示的实际文本（selftest 用；空串 = 没显示提示）。</summary>
        public string UrlHintText
        {
            get
            {
                if (_local == null || _local.UrlHint == null) return null;
                return _local.UrlHint.Visibility == Visibility.Visible ? _local.UrlHint.Text : string.Empty;
            }
        }

        /// <summary>按输入框当前内容刷新提示位（离开输入框 / 保存后各调一次）。</summary>
        private void RefreshUrlHint()
        {
            if (_local == null || _local.UrlHint == null) return;

            string hint = DescribeIntranetHint(WebDavUrlBox == null ? null : WebDavUrlBox.Text);
            _local.UrlHint.Text = hint ?? string.Empty;
            _local.UrlHint.Visibility = string.IsNullOrEmpty(hint)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        /// <summary>
        /// 命中内网/回环/本机名时返回提示文案，其余（含域名）返回 null。
        /// 只读判断，不产生任何副作用 —— 保存流程完全不看它的返回值。
        /// </summary>
        public static string DescribeIntranetHint(string url)
        {
            string host;
            if (!TryGetHost(url, out host)) return null;

            host = host.Trim().TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0) return null;

            if (host == "localhost" || host.EndsWith(".local", StringComparison.Ordinal))
            {
                return IntranetHintText;
            }

            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip)) return null;

            byte[] b = ip.GetAddressBytes();
            if (b.Length != 4) return null;                 // IPv6 不判断（避免误伤）

            bool privateIp =
                b[0] == 127                              // 127/8 回环
                || b[0] == 10                            // 10/8
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)   // 172.16/12
                || (b[0] == 192 && b[1] == 168)          // 192.168/16
                || (b[0] == 169 && b[1] == 254);         // 169.254/16 链路本地

            return privateIp ? IntranetHintText : null;
        }

        /// <summary>
        /// 从用户输入里取 host。允许省略 scheme（<c>192.168.0.13:5005</c> / <c>localhost:5005</c>）：
        /// 先按绝对 URI 解析，scheme 不是 http/https/ftp 或 host 为空时补 <c>http://</c> 再试一次。
        /// </summary>
        private static bool TryGetHost(string url, out string host)
        {
            host = null;
            string text = (url ?? string.Empty).Trim();
            if (text.Length == 0) return false;

            Uri uri;
            bool parsed = Uri.TryCreate(text, UriKind.Absolute, out uri)
                          && uri != null
                          && !string.IsNullOrEmpty(uri.Host)
                          && (uri.Scheme == Uri.UriSchemeHttp
                              || uri.Scheme == Uri.UriSchemeHttps
                              || uri.Scheme == Uri.UriSchemeFtp);

            if (!parsed)
            {
                if (!Uri.TryCreate("http://" + text, UriKind.Absolute, out uri) || uri == null) return false;
            }

            host = uri.Host;
            return !string.IsNullOrEmpty(host);
        }

        // ---------------------------------------------------------------- selftest 读写口

        /// <summary>
        /// 读取一个字段的当前表单值（spec 的 21 个键 + webdav 的四个子键 + HANDOFF C 的
        /// software_render / theme）。返回 null 表示对应控件不存在（selftest 的"控件存在且能读值"判据）。
        /// </summary>
        public string GetFieldValue(string key)
        {
            if (key == null) return null;

            switch (key)
            {
                case "local_root":
                    return _config.LocalRootRaw ?? string.Empty;
                case "webdav":
                    if (WebDavUrlBox == null) return null;
                    return (WebDavUrlBox.Text ?? string.Empty) + "|"
                           + (WebDavUserBox == null ? string.Empty : (WebDavUserBox.Text ?? string.Empty)) + "|"
                           + (WebDavPasswordBox == null ? string.Empty : (WebDavPasswordBox.Text ?? string.Empty)) + "|"
                           + (WebDavRootBox == null ? string.Empty : (WebDavRootBox.Text ?? string.Empty));
                case "webdav.url":
                    return WebDavUrlBox == null ? null : (WebDavUrlBox.Text ?? string.Empty);
                case "webdav.user":
                    return WebDavUserBox == null ? null : (WebDavUserBox.Text ?? string.Empty);
                case "webdav.password":
                    return WebDavPasswordBox == null ? null : (WebDavPasswordBox.Text ?? string.Empty);
                case "webdav.root":
                    return WebDavRootBox == null ? null : (WebDavRootBox.Text ?? string.Empty);

                // 卡AA：日记目录（journal_naming / journal_body 已废弃，界面不再有这两个下拉）
                case "journal_dir":
                    return JournalDirBox == null ? null : (JournalDirBox.Text ?? string.Empty);
                case "journal_source":
                    return QuickNoteConfig.NormalizeJournalSource(_config.JournalSource);
                case "journal_naming":
                    return QuickNoteConfig.NormalizeJournalNaming(_config.JournalNaming);
                case "journal_body":
                    return QuickNoteConfig.NormalizeJournalBody(_config.JournalBody);
                // 卡P3：落盘后端
                case "journal_backend":
                    if (JournalBackendBox == null) return null;
                    return JournalBackendBox.SelectedIndex == 1 ? "webdav" : "local";
                // 卡T：日历层 / 日历 id
                case "calendar_backend":
                    if (CalendarBackendBox == null) return null;
                    return CalendarBackendBox.SelectedIndex == 2 ? "caldav"
                           : (CalendarBackendBox.SelectedIndex == 1 ? "local" : "none");
                case "calendar_id":
                    return CalendarIdBox == null ? null : (CalendarIdBox.Text ?? string.Empty);

                // 卡N：日历位置 / 日历目录
                case "calendar_location":
                    if (CalendarLocationBox == null) return null;
                    return CalendarLocationBox.SelectedIndex == 1 ? "webdav" : "local";
                case "calendar_dir":
                    return CalendarDirBox == null ? null : QuickNoteConfig.NormalizeCalendarDir(CalendarDirBox.Text);
                case "append_targets":
                    return TargetsList == null ? null : _targets.Count.ToString(CultureInfo.InvariantCulture);
                case "append_target":
                    return AppendTargetBox == null ? null : (AppendTargetBox.Text ?? string.Empty);

                case "template":
                    return TemplateBox == null ? null : (TemplateBox.Text ?? string.Empty);
                case "hotkey":
                    return HotkeyBox == null ? null : (HotkeyBox.Text ?? string.Empty);
                case "wake_hotkey":
                    return WakeHotkeyBox == null ? null : (WakeHotkeyBox.Text ?? string.Empty);
                case "preview_hotkey":
                    return PreviewHotkeyBox == null ? null : (PreviewHotkeyBox.Text ?? string.Empty);
                case "float_hotkey":
                    return FloatHotkeyBox == null ? null : (FloatHotkeyBox.Text ?? string.Empty);
                case "panel_hotkey":
                    return PanelHotkeyBox == null ? null : (PanelHotkeyBox.Text ?? string.Empty);
                case "tree_hotkey":
                    return TreeHotkeyBox == null ? null : (TreeHotkeyBox.Text ?? string.Empty);

                case "toast_append":
                    return ToastBox == null ? null : BoolText(ToastBox.IsChecked);
                case "autostart":
                    return AutostartBox == null ? null : BoolText(AutostartBox.IsChecked);
                case "register_md":
                    return RegisterMdBox == null ? null : BoolText(RegisterMdBox.IsChecked);
                case "word_wrap":
                    return WordWrapBox == null ? null : BoolText(WordWrapBox.IsChecked);
                case "md_autocomplete":
                    return MdAutocompleteBox == null ? null : BoolText(MdAutocompleteBox.IsChecked);
                case "draft_calc":
                    return DraftCalcBox == null ? null : BoolText(DraftCalcBox.IsChecked);

                case "preview_w":
                    return PreviewWidthBox == null ? null : (PreviewWidthBox.Text ?? string.Empty);
                case "preview_h":
                    return PreviewHeightBox == null ? null : (PreviewHeightBox.Text ?? string.Empty);
                case "temp_ttl_days":
                    return TempTtlBox == null ? null : (TempTtlBox.Text ?? string.Empty);
                case "tree_position":
                    if (TreeRightRadio == null) return null;
                    return TreeRightRadio.IsChecked == true ? "right" : "left";
                case "float_alpha":
                    return FloatAlphaSlider == null
                        ? null
                        : FloatAlphaSlider.Value.ToString("0.##", CultureInfo.InvariantCulture);
                case "temp_cache":
                    return TempCacheInfo == null
                        ? null
                        : _config.TempEntries.Count.ToString(CultureInfo.InvariantCulture);
                case "font_size":
                    return FontSizeBox == null ? null : (FontSizeBox.Text ?? string.Empty);

                // HANDOFF C 的两个软件级设置项
                case "software_render":
                    return SoftwareRenderBox == null ? null : BoolText(SoftwareRenderBox.IsChecked);
                case "theme":
                    return _appearance == null ? null : SelectedTheme;

                // 卡R：预览引擎 / 预览主题 / 标签配色开关
                case "preview_engine":
                    return _appearance == null
                        ? null
                        : QuickNoteConfig.NormalizePreviewEngine(_appearance.SelectedEngine);
                case "preview_theme":
                    return _appearance == null
                        ? null
                        : QuickNoteConfig.NormalizePreviewTheme(_appearance.SelectedThemeName);
                case "tab_color_by_kind":
                    return _appearance == null ? null : BoolText(_appearance.TabColorByKind);
                default:
                    return null;
            }
        }

        /// <summary>selftest 写字段（列表与自动维护项 temp_cache 只读；含 HANDOFF C 的 software_render / theme）。</summary>
        public bool SetFieldValue(string key, string value)
        {
            value = value ?? string.Empty;
            switch (key)
            {
                case "local_root":
                    // cardF3：界面已无此控件；旧配置兼容写入值（只保留键，不再影响行为）
                    _config.LocalRootRaw = value ?? string.Empty;
                    return true;
                case "webdav":
                    {
                        // 与 GetFieldValue("webdav") 对称：url|user|password|root
                        string[] parts = value.Split('|');
                        if (parts.Length != 4) return false;
                        WebDavUrlBox.Text = parts[0];
                        WebDavUserBox.Text = parts[1];
                        WebDavPasswordBox.Text = parts[2];
                        WebDavRootBox.Text = parts[3];
                        return true;
                    }
                case "webdav.url": WebDavUrlBox.Text = value; return true;
                case "webdav.user": WebDavUserBox.Text = value; return true;
                case "webdav.password": WebDavPasswordBox.Text = value; return true;
                case "webdav.root": WebDavRootBox.Text = value; return true;
                case "journal_dir":
                    if (JournalDirBox == null) return false;
                    JournalDirBox.Text = value;
                    return true;
                case "journal_source":
                    {
                        // 只接受两个合法值；本卡只有 md 能跑，caldav 保存得了但面板会报「未实现」
                        string want = (value ?? string.Empty).Trim().ToLowerInvariant();
                        if (want != "md" && want != "caldav") return false;
                        _config.JournalSource = want;
                        return true;
                    }
                case "journal_naming":
                    {
                        // 卡AA：键已废弃（不再影响行为）—— 只校验取值并把值记到配置里
                        string want = (value ?? string.Empty).Trim().ToLowerInvariant();
                        if (want != "event" && want != "day") return false;
                        _config.JournalNaming = want;
                        return true;
                    }
                case "journal_body":
                    {
                        string want = (value ?? string.Empty).Trim().ToLowerInvariant();
                        if (want != "note" && want != "body") return false;
                        _config.JournalBody = want;
                        return true;
                    }
                case "journal_backend":
                    {
                        if (JournalBackendBox == null) return false;
                        string want = (value ?? string.Empty).Trim().ToLowerInvariant();
                        if (want != "local" && want != "webdav") return false;
                        JournalBackendBox.SelectedIndex = want == "webdav" ? 1 : 0;
                        return true;
                    }
                case "calendar_backend":
                    {
                        if (CalendarBackendBox == null) return false;
                        string want = (value ?? string.Empty).Trim().ToLowerInvariant();
                        if (want != "none" && want != "local" && want != "caldav") return false;
                        CalendarBackendBox.SelectedIndex = want == "caldav" ? 2 : (want == "local" ? 1 : 0);
                        return true;
                    }
                case "calendar_id":
                    if (CalendarIdBox == null) return false;
                    CalendarIdBox.Text = value;
                    return true;
                // 卡N：日历位置 / 日历目录
                case "calendar_location":
                    {
                        if (CalendarLocationBox == null) return false;
                        string want = (value ?? string.Empty).Trim().ToLowerInvariant();
                        if (want != "local" && want != "webdav") return false;
                        CalendarLocationBox.SelectedIndex = want == "webdav" ? 1 : 0;
                        return true;
                    }
                case "calendar_dir":
                    if (CalendarDirBox == null) return false;
                    CalendarDirBox.Text = QuickNoteConfig.NormalizeCalendarDir(value);
                    return true;
                case "template": TemplateBox.Text = value; return true;
                case "hotkey": HotkeyBox.Text = value; return true;
                case "wake_hotkey": WakeHotkeyBox.Text = value; return true;
                case "preview_hotkey": PreviewHotkeyBox.Text = value; return true;
                case "float_hotkey": FloatHotkeyBox.Text = value; return true;
                case "panel_hotkey": PanelHotkeyBox.Text = value; return true;
                case "tree_hotkey": TreeHotkeyBox.Text = value; return true;
                case "font_size": FontSizeBox.Text = value; return true;
                case "temp_ttl_days": TempTtlBox.Text = value; return true;
                case "preview_w": PreviewWidthBox.Text = value; return true;
                case "preview_h": PreviewHeightBox.Text = value; return true;
                case "word_wrap": WordWrapBox.IsChecked = ParseBool(value); return true;
                case "md_autocomplete": MdAutocompleteBox.IsChecked = ParseBool(value); return true;
                case "draft_calc": DraftCalcBox.IsChecked = ParseBool(value); return true;
                case "toast_append": ToastBox.IsChecked = ParseBool(value); return true;
                case "autostart": AutostartBox.IsChecked = ParseBool(value); return true;
                case "register_md": RegisterMdBox.IsChecked = ParseBool(value); return true;
                case "tree_position":
                    bool right = string.Equals(value, "right", StringComparison.OrdinalIgnoreCase);
                    TreeRightRadio.IsChecked = right;
                    TreeLeftRadio.IsChecked = !right;
                    return true;
                case "float_alpha":
                    double alpha;
                    if (TryParseDouble(value, out alpha))
                    {
                        FloatAlphaSlider.Value = alpha;
                        return true;
                    }
                    return false;
                case "append_target":
                    {
                        // 空 = 不选；否则按显示标签匹配候选目标
                        if (value.Length == 0)
                        {
                            AppendTargetBox.SelectedIndex = -1;
                            return true;
                        }
                        for (int i = 0; i < AppendTargetBox.Items.Count; i++)
                        {
                            if (string.Equals(Convert.ToString(AppendTargetBox.Items[i]), value, StringComparison.Ordinal))
                            {
                                AppendTargetBox.SelectedIndex = i;
                                return true;
                            }
                        }
                        return false;
                    }

                // HANDOFF C：软件呈现 / 主题（主题只接受 light|dark|system，非法值判写失败）
                case "software_render":
                    if (SoftwareRenderBox == null) return false;
                    SoftwareRenderBox.IsChecked = ParseBool(value);
                    return true;
                case "theme":
                    {
                        if (_appearance == null) return false;
                        string want = value.Trim().ToLowerInvariant();
                        if (want != "light" && want != "dark" && want != "system") return false;
                        SelectedTheme = want;
                        return true;
                    }

                // 卡R：预览引擎 / 预览主题（下拉里已有的名字才算写成功）/ 标签配色
                case "preview_engine":
                    {
                        if (_appearance == null) return false;
                        string want = (value ?? string.Empty).Trim().ToLowerInvariant();
                        if (want != "native" && want != "web") return false;
                        _appearance.SelectedEngine = want;
                        return true;
                    }
                case "preview_theme":
                    {
                        if (_appearance == null) return false;
                        _appearance.SelectedThemeName = value;
                        return _appearance.SelectedThemeName.Length > 0;
                    }
                case "tab_color_by_kind":
                    if (_appearance == null) return false;
                    _appearance.TabColorByKind = ParseBool(value);
                    return true;
                default:
                    return false;
            }
        }

        // ---------------------------------------------------------------- 工具

        private static string BoolText(bool? value)
        {
            return value == true ? "true" : "false";
        }

        private static bool ParseBool(string value)
        {
            return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                   || value == "1";
        }

        private static string FormatNumber(double value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static bool TryParseDouble(string text, out double value)
        {
            return double.TryParse((text ?? string.Empty).Trim(),
                NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseInt(string text, out int value)
        {
            return int.TryParse((text ?? string.Empty).Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        // ---------------------------------------------------------------- 检查更新（卡R0）

        /// <summary>同一时间只允许一次检查（按钮点快了不叠网络请求）。</summary>
        private bool _checkingUpdate;

        /// <summary>
        /// 「检查更新」的唯一出口。两种情况必须区分清楚：
        ///   · 查到且不比本地新 → Snackbar「已是最新（x.y.z）」；
        ///   · 网络/解析失败 → Snackbar「检查更新失败：&lt;原因&gt;」，**绝不**落到「已是最新」。
        /// </summary>
        private async void OnCheckUpdateRequested()
        {
            if (_checkingUpdate)
            {
                Toast("正在检查更新…");
                return;
            }

            _checkingUpdate = true;
            if (_diag != null) _diag.SetCheckUpdateHint("正在检查更新…");

            try
            {
                LatestRelease release = await UpdateCheck.FetchLatestAsync().ConfigureAwait(true);

                if (release == null)
                {
                    string reason = UpdateCheck.LastError ?? "未知原因";
                    if (_diag != null) _diag.SetCheckUpdateHint("检查更新失败：" + reason);
                    Toast("检查更新失败：" + reason);
                    return;
                }

                string local = AppVersion.Informational;
                if (UpdateCheck.IsNewer(release.TagName, local))
                {
                    if (_diag != null) _diag.SetCheckUpdateHint("发现新版本 " + release.TagName);
                    await ShowUpdateDialogAsync(release, local).ConfigureAwait(true);
                }
                else
                {
                    if (_diag != null) _diag.SetCheckUpdateHint("已是最新（" + local + "）");
                    Toast("已是最新（" + local + "）");
                }
            }
            catch (Exception ex)
            {
                // 兜底也要走「失败」语义，别让异常把按钮卡成无响应
                Log.Error("检查更新异常：" + ex);
                if (_diag != null) _diag.SetCheckUpdateHint("检查更新失败：" + ex.Message);
                Toast("检查更新失败：" + ex.Message);
            }
            finally
            {
                _checkingUpdate = false;
            }
        }

        /// <summary>有新版：WPF-UI 对话框（版本号 + 更新说明前 300 字 +「打开下载页」）。</summary>
        private async Task ShowUpdateDialogAsync(LatestRelease release, string local)
        {
            string summary = release.Summary(300);
            string text = "当前版本：" + local + "\n最新版本：" + release.TagName;
            if (summary.Length > 0) text += "\n\n" + summary;

            try
            {
                var box = new Wpf.Ui.Controls.MessageBox
                {
                    Title = "发现新版本 " + release.TagName,
                    Content = new TextBlock
                    {
                        Text = text,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 460
                    },
                    PrimaryButtonText = "打开下载页",
                    CloseButtonText = "稍后",
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };
                if (IsLoaded) box.Owner = this;

                Wpf.Ui.Controls.MessageBoxResult result = await box.ShowDialogAsync().ConfigureAwait(true);
                if (result == Wpf.Ui.Controls.MessageBoxResult.Primary)
                {
                    OpenDownloadPage(release.HtmlUrl);
                }
            }
            catch (Exception ex)
            {
                Log.Error("更新对话框失败（不影响主流程）：" + ex);
            }
        }

        /// <summary>只开 http/https：html_url 来自远端，别让奇怪的 scheme 借壳启动进程。</summary>
        private static void OpenDownloadPage(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Log.Warn("检查更新：下载页地址不可用，已忽略 " + (url ?? "<null>"));
                return;
            }

            try
            {
                Process.Start(uri.AbsoluteUri);
                Log.Info("检查更新：已打开下载页 " + uri.AbsoluteUri);
            }
            catch (Exception ex)
            {
                Log.Warn("检查更新：打开下载页失败 " + ex.Message);
            }
        }

        /// <summary>右下角瞬时反馈（与主窗 EditorWindow.Toast 同一套 WPF-UI Snackbar）。</summary>
        private void Toast(string text)
        {
            try
            {
                var snack = new Wpf.Ui.Controls.Snackbar(SnackbarHost)
                {
                    Title = text ?? string.Empty,
                    Content = string.Empty,
                    Timeout = TimeSpan.FromSeconds(3),
                    IsCloseButtonEnabled = false,
                    Appearance = Wpf.Ui.Controls.ControlAppearance.Success
                };
                snack.Show(true);   // true = 立刻替换上一条，连点不排队
                Log.Info("Snackbar（设置）：" + (text ?? string.Empty));
            }
            catch (Exception ex)
            {
                Log.Warn("设置窗 Toast 失败（不影响主流程）：" + ex.Message);
            }
        }
    }
}
