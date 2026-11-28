using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 编辑区（域 8 的宿主）：把 <see cref="TabManager.Items"/> 绑到 TabControl，
    /// 并把「双击标签关闭」这类纯 UI 手势转给状态机。
    ///
    /// 标签页的打开/保存/脏标记全在 <see cref="TabManager"/>，这里不保存第二份状态。
    /// </summary>
    public partial class EditorPane : UserControl
    {
        private readonly TabManager _manager = new TabManager();

        public EditorPane()
        {
            InitializeComponent();

            _manager.Host = Tabs;
            Tabs.ItemsSource = _manager.Items;
            Tabs.PreviewMouseLeftButtonDown += OnTabPreviewLeftButtonDown;
        }

        /// <summary>宿主通过这个属性拿 TabControl。</summary>
        public TabControl TabHost
        {
            get { return Tabs; }
        }

        /// <summary>标签页状态机（EditorWindow / selftest 都从这里进）。</summary>
        public TabManager Manager
        {
            get { return _manager; }
        }

        /// <summary>换行开关下发给全部编辑器（含后续新开的）。</summary>
        public void SetWordWrap(bool on)
        {
            _manager.WordWrap = on;
        }

        // ---------------------------------------------------------------- 双击关闭

        private void OnTabPreviewLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;

            var source = e.OriginalSource as DependencyObject;
            var item = TabItemAt(source);
            if (item == null) return;

            // ★ 只在**标签头**上双击才关闭：TabItem 的 Content 就是 CodeEditor，
            //   若不过滤，编辑器里双击选词会把标签关掉。
            if (!IsInHeader(source, item)) return;

            var doc = item.Tag as TabDocument;
            if (doc == null) return;

            e.Handled = true;
            var task = _manager.CloseAsync(doc);
            task.ContinueWith(
                t => Log.Error("EditorPane：双击关闭标签失败：" + t.Exception),
                System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>点是否落在 TabItem 的 Header 呈现器里（而不是 Content 区）。</summary>
        private static bool IsInHeader(DependencyObject source, TabItem item)
        {
            var current = source;
            while (current != null && current != item)
            {
                var presenter = current as ContentPresenter;
                if (presenter != null &&
                    string.Equals(presenter.ContentSource, "Header", System.StringComparison.Ordinal))
                {
                    return true;
                }
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        private static TabItem TabItemAt(DependencyObject source)
        {
            while (source != null && !(source is TabItem))
            {
                source = VisualTreeHelper.GetParent(source);
            }
            return source as TabItem;
        }
    }
}
