using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickNote.Cs.Services;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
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
    /// </summary>
    public partial class CalendarPanelView : UserControl
    {
        private IPanelEventSource _source;
        private DateTime _month;                 // 当月 1 号
        private DateTime _selected;              // 选中日
        private PanelQueryResult _data;
        private readonly Dictionary<string, DayCell> _cells = new Dictionary<string, DayCell>(StringComparer.Ordinal);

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

        public CalendarPanelView()
        {
            InitializeComponent();

            var today = DateTime.Today;
            _month = new DateTime(today.Year, today.Month, 1);
            _selected = today;

            BuildDayCells();
            RenderMonth();
            RenderDay();
        }

        /// <summary>
        /// 装配数据源（**不触发加载**）。宿主每次显示面板前调用。
        /// 2026-11-28（①）：拆出 AttachSource，加载改由 ReloadAsync 单独负责，
        /// 避免 AttachAsync 与 NavigateAsync 各拉一遍数据。
        /// </summary>
        internal void AttachSource(IPanelEventSource source, string sourceKind)
        {
            _source = source;
            SourceKind = sourceKind;
        }

        /// <summary>装配并立即加载（兼容入口，selftest/一次性场景用）。</summary>
        internal async Task AttachAsync(IPanelEventSource source, string sourceKind)
        {
            AttachSource(source, sourceKind);
            await ReloadAsync().ConfigureAwait(true);
        }

        // ---------------- 月历格子 ----------------

        private sealed class DayCell
        {
            public Button Host;
            public TextBlock DayText;
            public Ellipse Dot;
            public DateTime Date;
        }

        private void BuildDayCells()
        {
            DayGrid.Children.Clear();
            _cells.Clear();

            for (int i = 0; i < 42; i++)
            {
                var day = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
                var dot = new Ellipse
                {
                    Width = 4,
                    Height = 4,
                    Margin = new Thickness(0, 2, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Fill = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
                    Visibility = Visibility.Collapsed
                };
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(day);
                stack.Children.Add(dot);

                var btn = new Button
                {
                    Content = stack,
                    Margin = new Thickness(1),
                    Padding = new Thickness(0),
                    MinHeight = 26,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brushes.Transparent,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Focusable = false
                };
                var cell = new DayCell { Host = btn, DayText = day, Dot = dot };
                btn.Tag = cell;
                btn.Click += OnDayClick;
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
                cell.DayText.Foreground = inMonth
                    ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                    : (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];

                bool isToday = d.Date == DateTime.Today;
                bool isSelected = d.Date == _selected.Date;

                cell.Host.BorderBrush = isSelected
                    ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
                    : Brushes.Transparent;
                cell.Host.Background = isSelected
                    ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                    : Brushes.Transparent;

                if (isToday && !isSelected)
                {
                    cell.Host.BorderBrush = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
                }

                // 事件小点：由后端 dots 决定
                int count = 0;
                if (_data != null && _data.Dots != null)
                {
                    _data.Dots.TryGetValue(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), out count);
                }
                cell.Dot.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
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

            if (items.Count == 0)
            {
                string empty = _data != null && _data.Configured == false
                    ? "后端没配置（设置 → 本地）"
                    : "这一天还没有安排";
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
        /// 下次显示会重新加载（ReloadAsync 本来就缓存优先）。
        /// </summary>
        internal void Release()
        {
            try
            {
                _data = null;
                if (EventList != null) EventList.Children.Clear();
                if (DayLabel != null) DayLabel.Text = string.Empty;
                Log.Info("日历面板：已释放数据与视图");
            }
            catch (Exception ex) { Log.Warn("日历面板：释放失败 " + ex.Message); }
        }

        // ---------------- 数据加载 ----------------

        internal async Task ReloadAsync()
        {
            if (_source == null)
            {
                RenderMonth();
                RenderDay();
                return;
            }

            // 2026-11-28（②）：**先出画面，再刷新** —— 有上次数据就先渲染（缓存优先），
            // 不等网络。抄日历壳的做法：UI 永远不等同步，数据回来再重画。
            if (_data != null)
            {
                RenderMonth();
                RenderDay();
            }

            try
            {
                DateTime from = _month.AddDays(-7);
                DateTime to = _month.AddMonths(1).AddDays(14);
                _data = await _source.ListAsync(from, to).ConfigureAwait(true);
                Log.Info("日历面板：加载完成 事件=" + (_data == null ? 0 : _data.Events.Count)
                         + " 区间=" + from.ToString("yyyy-MM-dd") + "~" + to.ToString("yyyy-MM-dd")
                         + " 源=" + (SourceKind ?? "?"));
            }
            catch (Exception ex)
            {
                Log.Warn("日历面板：加载失败 " + ex.Message);
                _data = null;
            }

            RenderMonth();
            RenderDay();
        }

        // ---------------- 交互 ----------------

        private async void OnPrevClick(object sender, RoutedEventArgs e)
        {
            _month = _month.AddMonths(-1);
            RenderMonth();
            await ReloadAsync().ConfigureAwait(true);
        }

        private async void OnNextClick(object sender, RoutedEventArgs e)
        {
            _month = _month.AddMonths(1);
            RenderMonth();
            await ReloadAsync().ConfigureAwait(true);
        }

        private async void OnTodayClick(object sender, RoutedEventArgs e)
        {
            _selected = DateTime.Today;
            _month = new DateTime(_selected.Year, _selected.Month, 1);
            await ReloadAsync().ConfigureAwait(true);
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

        private async Task QuickAddAsync()
        {
            string summary = (QuickAddBox.Text ?? string.Empty).Trim();
            if (summary.Length == 0) return;
            if (_source == null) { Log.Warn("日历面板：没有数据源，记一笔被忽略"); return; }

            try
            {
                string date = _selected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string uid = await _source.CreateAsync(date, summary, null).ConfigureAwait(true);
                Log.Info("日历面板：记一笔成功 date=" + date + " uid=" + uid + " summary=" + summary);
                QuickAddBox.Text = string.Empty;
                await ReloadAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error("日历面板：记一笔失败 " + ex);
            }
        }
    }
}
