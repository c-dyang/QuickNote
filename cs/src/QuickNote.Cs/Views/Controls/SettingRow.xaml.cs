using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QuickNote.Cs.Views.Controls
{
    /// <summary>
    /// 卡R §2.3：设置页唯一行模型 —— 左列固定 140（标题 + 12px 灰副描述），右侧控件 Stretch。
    ///
    /// 行高：无描述 40、有描述 56（MinHeight，不锁 Height —— 内容更高时允许撑开）。
    /// 分隔线：行底 1px；<see cref="IsLast"/>=true 时隐藏（Section 内最后一行无线）。
    ///
    /// 为什么继承 Grid 而不是 UserControl：
    ///   UserControl 的 XAML 根会另开 namescope，页面里
    ///   `&lt;c:SettingRow&gt;&lt;TextBox x:Name="RootBox"/&gt;` 的 x:Name 会注册到内层，
    ///   页面 code-behind 就摸不到 RootBox（实测 MC3093）。
    ///   Grid 的 Children 是内容属性 ⇒ 页面写的控件仍留在**页面自己的** namescope 里，
    ///   既有 x:Name（RootBox / FontSizeBox / TargetsList …）原样可用。
    /// </summary>
    public class SettingRow : Grid
    {
        public static readonly DependencyProperty TitleProperty =
            DependencyProperty.Register("Title", typeof(string), typeof(SettingRow),
                new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

        public static readonly DependencyProperty DescriptionProperty =
            DependencyProperty.Register("Description", typeof(string), typeof(SettingRow),
                new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

        public static readonly DependencyProperty IsLastProperty =
            DependencyProperty.Register("IsLast", typeof(bool), typeof(SettingRow),
                new PropertyMetadata(false, OnVisualPropertyChanged));

        private readonly StackPanel _label;
        private readonly TextBlock _titleText;
        private readonly TextBlock _descText;
        private readonly Border _divider;

        public SettingRow()
        {
            UseLayoutRounding = true;

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _titleText = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
            _titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

            _descText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _descText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

            _label = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 8, 12, 8)
            };
            _label.Children.Add(_titleText);
            _label.Children.Add(_descText);

            _divider = new Border { Height = 1 };
            _divider.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
            SetRow(_divider, 1);
            SetColumnSpan(_divider, 2);

            // 先放行底两条"自己的"子元素；页面内容稍后由 XAML 解析器追加，位置在 OnVisualChildrenChanged 里校正
            Children.Add(_label);
            Children.Add(_divider);
            SetColumn(_label, 0);
            SetRow(_label, 0);

            Refresh();
        }

        /// <summary>左列标题。</summary>
        public string Title
        {
            get { return (string)GetValue(TitleProperty); }
            set { SetValue(TitleProperty, value); }
        }

        /// <summary>标题下 12px 灰色说明；空串 = 不占位（行高回落 40）。</summary>
        public string Description
        {
            get { return (string)GetValue(DescriptionProperty); }
            set { SetValue(DescriptionProperty, value); }
        }

        /// <summary>Section 内最后一行：底部不画分隔线。</summary>
        public bool IsLast
        {
            get { return (bool)GetValue(IsLastProperty); }
            set { SetValue(IsLastProperty, value); }
        }

        /// <summary>
        /// 页面内容一律摆到右列、垂直居中、水平铺满。
        /// 这样页面里不需要写任何 Grid.Row/Grid.Column，也不会有人手写两列 Grid。
        /// </summary>
        protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
        {
            base.OnVisualChildrenChanged(visualAdded, visualRemoved);

            var element = visualAdded as FrameworkElement;
            if (element == null) return;
            if (ReferenceEquals(element, _label) || ReferenceEquals(element, _divider)) return;

            SetColumn(element, 1);
            SetRow(element, 0);
            element.VerticalAlignment = VerticalAlignment.Center;
            element.HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var row = d as SettingRow;
            if (row != null) row.Refresh();
        }

        private void Refresh()
        {
            _titleText.Text = Title ?? string.Empty;

            bool hasDesc = !string.IsNullOrWhiteSpace(Description);
            _descText.Text = hasDesc ? Description : string.Empty;
            _descText.Visibility = hasDesc ? Visibility.Visible : Visibility.Collapsed;

            // 行高：单行 40 / 带描述 56（MinHeight，不写死 Height —— 内容更高时自然撑开）
            MinHeight = hasDesc ? 56 : 40;
            _divider.Visibility = IsLast ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>
        /// 搜索（卡R §2.3）：标题 + 描述里是否包含关键词（不区分大小写）。
        /// 搜索是设置窗一处实现，各行只暴露「我是否命中」。
        /// </summary>
        public bool Matches(string keyword)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return true;
            string k = keyword.Trim();
            string hay = (Title ?? string.Empty) + "\n" + (Description ?? string.Empty);
            return hay.IndexOf(k, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
