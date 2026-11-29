using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CalDavService;
using QuickNote.Cs.Services;
using FileStore;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 设置 · 连接（卡R §2.3 合并页）：本地 / WebDAV / 日志落盘 / CalDAV 账号 / 日历。
    ///
    /// 为什么合并：左导航要收成 6 组，原来的「本地与远端」「日历」两页合成这一页的五个 Section。
    /// 页面只管控件与「带副作用」的按钮（选目录 / 测连接 / 拉日历）；校验与写盘仍在 SettingsWindow。
    /// </summary>
    public partial class LocalPage : Page
    {
        /// <summary>每行一个可用日历：Id（服务器 collection id）+ 显示名 + 勾选状态 + 该行控件。</summary>
        internal sealed class CalendarRow
        {
            public string Id;
            public string DisplayName;
            public CheckBox SyncBox;
            public RadioButton DefaultRadio;
        }

        private readonly List<CalendarRow> _rows = new List<CalendarRow>();
        private int _groupSeed;
        private List<string> _pendingSync = new List<string>();
        private string _pendingDefault = string.Empty;

        public LocalPage()
        {
            InitializeComponent();
        }

        // ---------------------------------------------------------------- 日历事件链接前缀

        /// <summary>输入变化就刷新提示语（只提示：不校验、不阻塞保存、不弹框）。</summary>
        private void OnCalendarLinkBaseTextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateLinkBaseNote();
        }

        /// <summary>
        /// 按当前输入给出四态提示：空 / 非法 / 合法但内网 / 合法外网。
        /// 提示语只影响观感；拼接逻辑在 <c>PanelApiBridge.ResolveLinkBase</c>（合法即直拼，非法才回落）。
        /// </summary>
        internal void UpdateLinkBaseNote()
        {
            if (CalendarLinkBaseNote == null) return;
            string raw = (CalendarLinkBaseBox == null ? null : CalendarLinkBaseBox.Text) ?? string.Empty;
            string v = raw.Trim();
            string text;
            if (v.Length == 0)
            {
                text = "留空：事件里不写 md 链接（CalDAV 与 WebDAV 独立配置，不互相借用）。示例：https://dav.jianguoyun.com/dav/";
            }
            else if (!DayBindingStore.IsAbsoluteHttpUrl(v))
            {
                text = "⚠ 不是合法的 http(s) 地址，保存会被拦下。示例：https://dav.jianguoyun.com/dav/";
            }
            else if (DayBindingStore.IsPrivateHost(v))
            {
                text = "⚠ 合法，但这是内网地址：会按它直拼，手机（外网）打不开。";
            }
            else
            {
                text = "✓ 合法外网地址：写进事件的链接会按它直拼。";
            }
            CalendarLinkBaseNote.Text = text;
        }

        // ---------------------------------------------------------------- 本地 / WebDAV

        private void OnBrowseLocalRootClick(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "选择本地笔记根目录";
                dialog.ShowNewFolderButton = true;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    RootBox.Text = dialog.SelectedPath;
                }
            }
        }

        private async void OnTestWebDavClick(object sender, RoutedEventArgs e)
        {
            string url = (WebDavUrlBox.Text ?? string.Empty).Trim();
            string user = (WebDavUserBox.Text ?? string.Empty).Trim();
            string password = WebDavPasswordBox.Text ?? string.Empty;
            string root = (WebDavRootBox.Text ?? string.Empty).Trim();

            if (url.Length == 0 || user.Length == 0 || root.Length == 0)
            {
                MessageBox.Show(Window.GetWindow(this),
                    "远端配置不完整（需要 url + user + root）",
                    "测试连接", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                IFileStore store = new FileStoreFactory().CreateWebDav(url, user, password, root);
                var entries = await store.ListAsync(string.Empty);
                MessageBox.Show(Window.GetWindow(this), "连接成功，根目录 " + entries.Count + " 项",
                    "测试连接", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log.Warn("设置：测试 WebDAV 失败 " + ex.Message);
                MessageBox.Show(Window.GetWindow(this), "连接失败：" + ex.Message,
                    "测试连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ---------------------------------------------------------------- 日历（原 CalendarPage）

        /// <summary>当前勾选的同步日历 id 列表（供 SettingsWindow 落盘）。</summary>
        internal IList<string> SelectedCalendarIds
        {
            get
            {
                return _rows.Where(r => r.SyncBox.IsChecked == true)
                            .Select(r => r.Id)
                            .ToList();
            }
        }

        /// <summary>当前选中的默认日历 id（未选 = 空串，落盘后由后端决定默认）。</summary>
        internal string DefaultCalendarId
        {
            get
            {
                CalendarRow hit = _rows.FirstOrDefault(r => r.DefaultRadio.IsChecked == true);
                return hit == null ? string.Empty : hit.Id;
            }
        }

        /// <summary>回填已保存的选择（打开设置时调用；行还没拉出来时只要记下来，等拉列表后再应用）。</summary>
        internal void RestoreSelection(IList<string> syncIds, string defaultId)
        {
            _pendingSync = syncIds == null ? new List<string>() : new List<string>(syncIds);
            _pendingDefault = defaultId ?? string.Empty;
            ApplyPendingSelection();
            Log.Info("日历：回填 sync=" + _pendingSync.Count + " 个[" + string.Join(",", _pendingSync) + "] default="
                     + (string.IsNullOrEmpty(_pendingDefault) ? "<空>" : _pendingDefault)
                     + " 渲染行数=" + _rows.Count + " HasFetched=" + HasFetched);
        }

        /// <summary>是否真的拉取过（没拉过就不许覆盖已保存的勾选，否则一次保存就把同步列表清空）。</summary>
        internal bool HasFetched { get; private set; }

        private void ApplyPendingSelection()
        {
            if (_rows.Count == 0)
            {
                // 打开设置时不自动联网，但**已保存的勾选必须看得见**：
                // 用保存的 id 生成占位行（显示名未知就先显示 id），否则用户看到空白列表，
                // 一保存就把 sync 列表覆盖成空 —— 这就是「每次重开配置都空」的根因。
                if (_pendingSync.Count == 0) return;
                _groupSeed++;
                foreach (string id in _pendingSync)
                {
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    _rows.Add(BuildRow(id, id, _groupSeed));
                }
                CalendarsStatusText.Text = "已保存 " + _rows.Count + " 个日历（点「连接并拉取」可刷新显示名）";
            }
            foreach (CalendarRow row in _rows)
            {
                row.SyncBox.IsChecked = _pendingSync.Contains(row.Id);
                row.DefaultRadio.IsChecked = string.Equals(row.Id, _pendingDefault, StringComparison.Ordinal);
            }
            if (!string.IsNullOrEmpty(_pendingDefault)) return;
            // 没设过默认：把第一个被勾选的当默认，避免"建事件不知道落哪"
            CalendarRow first = _rows.FirstOrDefault(r => r.SyncBox.IsChecked == true);
            if (first != null) first.DefaultRadio.IsChecked = true;
        }

        /// <summary>「连接并拉取日历列表」：用页面上填的三键连一次 CalDAV，列出所有可用日历。</summary>
        private async void OnFetchCalendarsClick(object sender, RoutedEventArgs e)
        {
            string url = (CalDavUrlBox.Text ?? string.Empty).Trim();
            string user = (CalDavUserBox.Text ?? string.Empty).Trim();
            string password = CalDavPasswordBox.Text ?? string.Empty;

            if (url.Length == 0 || user.Length == 0)
            {
                CalendarsStatusText.Text = "先填 CalDAV 地址与账号";
                return;
            }

            // DSM 的 CalDAV 必须是 /caldav.php/<账号>/ 结尾；只写 /caldav/ 会 401，
            // 而库会把 401 吞成"空日历列表"（已知缺口），看起来就像"拉不到"。
            if (!url.Contains("/caldav.php/"))
            {
                string guess = url.TrimEnd('/') + "/caldav.php/" + user + "/";
                Log.Warn("设置：CalDAV 地址缺 /caldav.php/ 段，建议 " + guess);
            }
            CalendarsStatusText.Text = "连接中…";
            FetchCalendarsButton.IsEnabled = false;
            try
            {
                ICalendarService cal = new CalDavServiceFactory().Create(url, user, password);
                IReadOnlyList<CalendarInfo> list = await cal.ListCalendarsAsync()
                    .ConfigureAwait(true);

                // 记住旧选择，重建列表后回填
                List<string> keepSync = new List<string>(SelectedCalendarIds);
                string keepDefault = DefaultCalendarId;

                _rows.Clear();
                CalendarListPanel.Children.Clear();
                _groupSeed++;

                foreach (CalendarInfo info in list)
                {
                    if (info == null) continue;
                    string label = string.IsNullOrWhiteSpace(info.DisplayName) ? info.Id : info.DisplayName;
                    _rows.Add(BuildRow(info.Id, label, _groupSeed));
                }

                if (_rows.Count == 0)
                {
                    // 空列表有两种原因，必须说清：真没日历 / 凭据或路径不对被库吞成空
                    CalendarsStatusText.Text = "拉取到 0 个日历：先确认地址形如 http://host:端口/caldav.php/<账号>/，再确认口令是 DSM 账号口令";
                    Log.Warn("设置：CalDAV 返回 0 个日历（疑似 401 被库吞掉）url=" + url + " user=" + user);
                    return;
                }

                _pendingSync = keepSync.Count > 0 ? keepSync : _pendingSync;
                _pendingDefault = string.IsNullOrEmpty(keepDefault) ? _pendingDefault : keepDefault;
                ApplyPendingSelection();
                HasFetched = true;
                CalendarsStatusText.Text = "已拉取 " + _rows.Count + " 个日历（勾选要同步的）";
                Log.Info("日历：拉取成功 " + _rows.Count + " 个；当前勾选 " + SelectedCalendarIds.Count
                         + " 个，默认=" + (DefaultCalendarId.Length == 0 ? "<未选>" : DefaultCalendarId));
            }
            catch (Exception ex)
            {
                CalendarsStatusText.Text = "拉取失败：" + ex.Message;
                Log.Warn("设置：CalDAV 拉取日历失败 " + ex.Message);
            }
            finally
            {
                FetchCalendarsButton.IsEnabled = true;
            }
        }

        private CalendarRow BuildRow(string id, string label, int groupSeed)
        {
            var row = new CalendarRow { Id = id, DisplayName = label };

            // 一行 = [勾选框 + 显示名] 左侧、右侧一个「默认」单选。
            var panel = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.SyncBox = new CheckBox
            {
                Content = label + "  (" + id + ")",
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            row.DefaultRadio = new RadioButton
            {
                Content = "默认",
                GroupName = "qn-default-cal-" + groupSeed,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 0, 4, 0)
            };

            Grid.SetColumn(row.SyncBox, 0);
            Grid.SetColumn(row.DefaultRadio, 1);
            panel.Children.Add(row.SyncBox);
            panel.Children.Add(row.DefaultRadio);
            CalendarListPanel.Children.Add(panel);
            return row;
        }
    }
}
