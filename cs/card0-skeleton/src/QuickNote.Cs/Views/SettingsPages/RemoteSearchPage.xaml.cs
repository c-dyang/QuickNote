using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using QuickNote.Cs.Services;
using QuickNote.Cs.Services.Accelerators;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 设置 · 远端搜索（卡Z）。
    /// 勾选列表由 <see cref="AcceleratorRegistry.All"/> 遍历生成；每行 = DisplayName + Describe + 上次状态。
    /// 「立即检测」是唯一会真发请求的入口（不做自动探测 / 自动启用 / 自动禁用）。
    /// 勾选结果写回配置的 remote_search.accelerators（只替换这一个节点）。
    /// </summary>
    public partial class RemoteSearchPage : Page
    {
        private sealed class Row
        {
            public IRemoteNameSearch Impl;
            public CheckBox Check;
            public TextBlock Status;
        }

        private readonly List<Row> _rows = new List<Row>();
        private bool _loading;

        public RemoteSearchPage()
        {
            InitializeComponent();
            RemoteSearchOptions options = RemoteSearchOptions.Load();
            BuildRows();
            LoadSelection(options.Accelerators);
            LoadNasApiBase(options.NasApiBase);
        }

        /// <summary>当前填的 DSM 管理入口（<c>nas_api_base</c>；不是 WebDAV 地址）。空 = 群晖层不可用。</summary>
        public string NasApiBase
        {
            get { return NasApiBaseBox == null ? string.Empty : (NasApiBaseBox.Text ?? string.Empty).Trim(); }
        }

        /// <summary>把配置里的 nas_api_base 填进文本框。</summary>
        public void LoadNasApiBase(string apiBase)
        {
            if (NasApiBaseBox != null) NasApiBaseBox.Text = apiBase ?? string.Empty;
        }

        /// <summary>当前勾选的加速层 id（未勾选 = 空 = 全关）。</summary>
        public IReadOnlyList<string> EnabledIds
        {
            get
            {
                var ids = new List<string>();
                foreach (Row row in _rows)
                {
                    if (row.Check.IsChecked == true) ids.Add(row.Impl.Id);
                }
                return ids;
            }
        }

        /// <summary>按配置里的 id 勾选（未知 id 忽略）。</summary>
        public void LoadSelection(IEnumerable<string> ids)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (ids != null)
            {
                foreach (string id in ids)
                {
                    if (!string.IsNullOrWhiteSpace(id)) set.Add(id.Trim());
                }
            }

            _loading = true;
            try
            {
                foreach (Row row in _rows)
                {
                    row.Check.IsChecked = set.Contains(row.Impl.Id);
                    RefreshStatus(row);
                }
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>把当前勾选 + DSM 管理地址写回配置文件（设置窗保存后也调一次，防止整份重写把节点冲掉）。</summary>
        public bool PersistSelection()
        {
            return RemoteSearchOptions.SaveAccelerators(EnabledIds, NasApiBase, null);
        }

        private void BuildRows()
        {
            if (AcceleratorList == null) return;
            AcceleratorList.Children.Clear();
            _rows.Clear();

            IReadOnlyList<IRemoteNameSearch> all = AcceleratorRegistry.All;
            if (all.Count == 0)
            {
                AcceleratorList.Children.Add(new TextBlock
                {
                    Text = "没有已注册的加速层。",
                    FontSize = 12,
                    Margin = new Thickness(0, 4, 0, 4)
                });
                return;
            }

            foreach (IRemoteNameSearch impl in all)
            {
                var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };

                var check = new CheckBox
                {
                    Content = string.IsNullOrEmpty(impl.DisplayName) ? impl.Id : impl.DisplayName,
                    Tag = impl.Id,
                    FontSize = 13
                };
                check.Checked += OnRowToggled;
                check.Unchecked += OnRowToggled;

                var describe = new TextBlock
                {
                    Text = impl.Describe ?? string.Empty,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(22, 2, 0, 0),
                    Foreground = System.Windows.Media.Brushes.Gray
                };

                var status = new TextBlock
                {
                    Text = string.Empty,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(22, 2, 0, 0),
                    Foreground = System.Windows.Media.Brushes.Gray
                };

                panel.Children.Add(check);
                panel.Children.Add(describe);
                panel.Children.Add(status);
                AcceleratorList.Children.Add(panel);

                var row = new Row { Impl = impl, Check = check, Status = status };
                _rows.Add(row);
                RefreshStatus(row);
            }
        }

        private void OnRowToggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            PersistSelection();
        }

        /// <summary>DSM 管理地址失焦即写回（设置窗「保存」时还会再写一次）。</summary>
        private void OnNasApiBaseLostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            PersistSelection();
        }

        private void RefreshStatus(Row row)
        {
            if (row == null || row.Status == null) return;

            AcceleratorLastRun last = AcceleratorStatus.Get(row.Impl.Id);
            if (last == null)
            {
                row.Status.Text = "上次调用：未调用";
                return;
            }

            if (string.IsNullOrEmpty(last.Error))
            {
                row.Status.Text = "上次调用：成功（" + last.ElapsedMs + "ms，" + last.At.ToString("HH:mm:ss") + "）";
            }
            else
            {
                row.Status.Text = "上次调用：失败（" + last.Error + "，" + last.ElapsedMs + "ms）";
            }
        }

        private async void OnDetectClick(object sender, RoutedEventArgs e)
        {
            List<Row> checkedRows = new List<Row>();
            foreach (Row row in _rows)
            {
                if (row.Check.IsChecked == true) checkedRows.Add(row);
            }

            if (checkedRows.Count == 0)
            {
                DetectStatus.Text = "没有勾选任何加速层：默认全关，不会发请求。";
                return;
            }

            string keyword = (ProbeKeyword == null ? string.Empty : (ProbeKeyword.Text ?? string.Empty)).Trim();
            if (keyword.Length == 0) keyword = "a";

            DetectButton.IsEnabled = false;
            DetectStatus.Text = "检测中…（关键词「" + keyword + "」）";
            var sb = new StringBuilder();

            try
            {
                RemoteSearchOptions options = RemoteSearchOptions.Load();
                // 注意：row.Impl 是「描述实例」（无 base，仅供列表展示）。真正可调用的实例必须按当前配置现场构造，
                // 否则「立即检测」永远只回「未配置」（实测 5ms、零网络请求）。
                IReadOnlyList<IRemoteNameSearch> live = AcceleratorRegistry.Enabled(options);
                foreach (Row row in checkedRows)
                {
                    try
                    {
                        IRemoteNameSearch impl = null;
                        for (int i = 0; i < live.Count; i++)
                        {
                            if (string.Equals(live[i].Id, row.Impl.Id, StringComparison.OrdinalIgnoreCase))
                            {
                                impl = live[i];
                                break;
                            }
                        }

                        if (impl == null)
                        {
                            sb.Append(row.Impl.Id)
                              .Append("：未配置（需要 remote_search.nas_api_base 指向 DSM 管理入口，当前为空或不是 http(s) 地址）\n");
                            continue;
                        }

                        LayerOutcome outcome = await AcceleratorRegistry
                            .RunLayerAsync(impl, string.Empty, keyword, 50, options.PerLayerTimeoutMs,
                                           System.Threading.CancellationToken.None)
                            .ConfigureAwait(true);
                        AcceleratorStatus.Record(outcome);
                        RefreshStatus(row);

                        sb.Append(outcome.Id).Append("：");
                        if (string.IsNullOrEmpty(outcome.Error))
                        {
                            sb.Append("成功，").Append(outcome.Hits.Length).Append(" 条，")
                              .Append(outcome.ElapsedMs).Append("ms");
                        }
                        else
                        {
                            sb.Append("失败，").Append(outcome.Error);
                        }
                        sb.Append('\n');
                    }
                    catch (Exception ex)
                    {
                        sb.Append(row.Impl.Id).Append("：异常，").Append(ex.Message).Append('\n');
                    }
                }
            }
            finally
            {
                DetectButton.IsEnabled = true;
                DetectStatus.Text = sb.Length == 0 ? "检测没有返回结果。" : sb.ToString().TrimEnd();
            }
        }
    }
}
