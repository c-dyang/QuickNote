using System;
using System.Windows;
using System.Windows.Input;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 搜索结果的一行（列表只绑这两个字段，够用且不拖 TabDocument 进来）。
    /// </summary>
    public sealed class FileSearchRow
    {
        public FileSearchRow(EverythingHit hit)
        {
            FileName = hit.FileName;
            FullPath = hit.FullPath;
        }

        public string FileName { get; private set; }
        public string FullPath { get; private set; }
    }

    /// <summary>
    /// Everything 文件搜索弹窗（域 7）。
    ///
    /// 分工：
    ///   · 搜索 → <see cref="EverythingSdk.SearchAsync"/>（进程内单例，DLL 只加载一次）；
    ///   · 打开 → 构造时注入的 <c>openPath</c> 回调，由 EditorWindow 接到
    ///     OpenPath → TabManager.OpenAsync（批C 的打开链路，不新写一套）；
    ///   · Everything 不可用 → 明确弹「Everything 未运行」，不静默失败。
    ///
    /// 截断规则（与 handoff 一致）：超过上限只显示前 limit 条，并在底栏写「... 还有 N 条」。
    /// </summary>
    public partial class FileSearchPopup : Window
    {
        private const int Limit = 50;

        private readonly Action<string> _openPath;
        private bool _busy;

        public FileSearchPopup(Action<string> openPath)
        {
            InitializeComponent();
            _openPath = openPath;

            Loaded += delegate
            {
                try { QueryBox.Focus(); } catch { }
            };
        }

        /// <summary>当前关键字（selftest / 预填用）。</summary>
        public string Query
        {
            get { return QueryBox.Text; }
            set { QueryBox.Text = value ?? string.Empty; }
        }

        /// <summary>卡K1 §5：输入框本体（selftest 量 DesiredSize/ActualHeight 用）。</summary>
        internal System.Windows.Controls.TextBox QueryBoxForTest
        {
            get { return QueryBox; }
        }

        /// <summary>列表里的结果条数（selftest 用）。</summary>
        public int ResultCount
        {
            get { return ResultList.Items.Count; }
        }

        /// <summary>底栏提示文字（selftest / 排查用）。</summary>
        public string Hint
        {
            get { return HintText.Text; }
        }

        /// <summary>按当前关键字搜索一次（selftest 可绕过键盘直接调）。</summary>
        public async void RunSearch()
        {
            if (_busy) return;

            string query = (QueryBox.Text ?? string.Empty).Trim();
            if (query.Length == 0)
            {
                HintText.Text = "请输入关键字";
                return;
            }

            _busy = true;
            SearchButton.IsEnabled = false;
            try
            {
                HintText.Text = "搜索中...";
                ResultList.Items.Clear();

                var result = await EverythingSdk.SearchAsync(query, Limit).ConfigureAwait(true);

                if (!result.Available)
                {
                    HintText.Text = "Everything 未运行";
                    Log.Warn("FileSearchPopup：Everything 不可用：" + result.Error);
                    MessageBox.Show(this,
                        "Everything 未运行\n\n" + (string.IsNullOrEmpty(result.Error) ? "未拿到可用性结论" : result.Error),
                        "搜索文件", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                foreach (var hit in result.Hits)
                {
                    ResultList.Items.Add(new FileSearchRow(hit));
                }

                if (result.Hits.Count == 0)
                {
                    HintText.Text = "没有匹配的文件";
                }
                else if (result.MoreCount > 0)
                {
                    HintText.Text = "已显示 " + result.Hits.Count + " 条 ... 还有 " + result.MoreCount + " 条";
                }
                else
                {
                    HintText.Text = "共 " + result.Hits.Count + " 条";
                }

                Log.Info("FileSearchPopup：「" + query + "」→ " + result.Hits.Count + " 条（共 "
                         + result.TotalFiles + " 条命中）");
            }
            catch (Exception ex)
            {
                HintText.Text = "搜索失败：" + ex.Message;
                Log.Error("FileSearchPopup：搜索异常: " + ex);
            }
            finally
            {
                _busy = false;
                SearchButton.IsEnabled = true;
            }
        }

        // ---------------------------------------------------------------- 事件

        private void OnSearchClick(object sender, RoutedEventArgs e)
        {
            RunSearch();
        }

        private void OnQueryKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                RunSearch();
            }
        }

        private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
        {
            OpenSelected();
        }

        /// <summary>打开当前选中项（双击路径；selftest 也可直接调）。</summary>
        public bool OpenSelected()
        {
            var row = ResultList.SelectedItem as FileSearchRow;
            if (row == null)
            {
                HintText.Text = "请先选中一条结果";
                return false;
            }

            var sink = _openPath;
            if (sink == null)
            {
                HintText.Text = "未接入打开逻辑";
                return false;
            }

            try
            {
                sink(row.FullPath);
                Log.Info("FileSearchPopup：打开 " + row.FullPath);
                Close();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("FileSearchPopup：打开失败 " + row.FullPath + "：" + ex);
                HintText.Text = "打开失败：" + ex.Message;
                return false;
            }
        }
    }
}
