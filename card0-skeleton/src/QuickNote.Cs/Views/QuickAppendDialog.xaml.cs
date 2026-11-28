using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 快捷追加弹窗（域 15）。
    ///
    /// 行为对齐 py 版 QuickAppendDialog：
    ///   · 预填选中文本，可编辑；内容为空时点追加 = 直接关（不写空段）；
    ///   · 目标下拉来自配置 append_targets，默认选中上次用过的 append_target，否则第一个；
    ///   · 没有目标时点追加要明确提示「未选择追加目标」，不静默；
    ///   · Esc 立即关；Ctrl+Enter 追加。
    /// 渲染与写入交给 <see cref="AppendService"/>，本窗口不碰文件 IO。
    /// </summary>
    public partial class QuickAppendDialog : Window
    {
        private readonly AppendService _service;
        private readonly CaptureResult _capture;
        private readonly IList<AppendTarget> _targets;
        private readonly Action<string> _onAppended;

        private bool _appending;

        public QuickAppendDialog(AppendService service, CaptureResult capture,
                                 IList<AppendTarget> targets, AppendTarget lastTarget,
                                 Action<string> onAppended = null)
        {
            InitializeComponent();

            _service = service;
            _capture = capture ?? new CaptureResult();
            _targets = targets ?? new List<AppendTarget>();
            _onAppended = onAppended;

            ContentBox.Text = _capture.Content ?? string.Empty;

            if (!string.IsNullOrEmpty(_capture.Source))
            {
                SourceText.Text = "> 来自 " + _capture.Source
                    + (string.IsNullOrEmpty(_capture.Title) ? string.Empty : " | " + _capture.Title);
            }
            else
            {
                SourceText.Text = "未获取到来源窗口（可手动编辑内容）";
            }

            if (!string.IsNullOrEmpty(_capture.Url))
            {
                UrlText.Text = _capture.Url;
                UrlText.Visibility = Visibility.Visible;
            }

            foreach (var target in _targets)
            {
                TargetBox.Items.Add(target);
            }

            AppendTarget picked = null;
            if (lastTarget != null && !string.IsNullOrEmpty(lastTarget.Path))
            {
                foreach (var target in _targets)
                {
                    if (string.Equals(target.Type ?? string.Empty, lastTarget.Type ?? string.Empty,
                                      StringComparison.OrdinalIgnoreCase)
                        && string.Equals(target.Path ?? string.Empty, lastTarget.Path ?? string.Empty,
                                         StringComparison.OrdinalIgnoreCase))
                    {
                        picked = target;
                        break;
                    }
                }
            }
            if (picked == null && TargetBox.Items.Count > 0) picked = _targets[0];
            if (picked != null) TargetBox.SelectedItem = picked;

            if (TargetBox.Items.Count == 0)
            {
                TargetBox.IsEnabled = false;
                HintText.Text = "尚无追加目标：请在配置 append_targets 里添加";
            }

            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += delegate
            {
                try
                {
                    ContentBox.Focus();
                    ContentBox.CaretIndex = ContentBox.Text.Length;
                }
                catch { }
            };
        }

        /// <summary>编辑框当前文本（selftest 断言预填用）。</summary>
        public string ContentText
        {
            get { return ContentBox.Text; }
        }

        /// <summary>目标下拉的条目数（selftest 断言「有目标下拉」用）。</summary>
        public int TargetCount
        {
            get { return TargetBox.Items.Count; }
        }

        /// <summary>当前选中的目标；没选到时为 null。</summary>
        public AppendTarget SelectedTarget
        {
            get { return TargetBox.SelectedItem as AppendTarget; }
        }

        // ------------------------------------------------------------ 事件

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();                       // 关闭成本为零，不二次确认
                return;
            }

            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                Append();
            }
        }

        private void OnAppendClick(object sender, RoutedEventArgs e)
        {
            Append();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private async void Append()
        {
            if (_appending) return;

            string content = (ContentBox.Text ?? string.Empty).Trim();
            if (content.Length == 0)
            {
                Close();                       // 与 py 一致：空内容直接关，不写空段
                return;
            }

            AppendTarget target = SelectedTarget;
            if (target == null)
            {
                MessageBox.Show(this, "未选择追加目标", "快捷追加",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_service == null)
            {
                MessageBox.Show(this, "追加服务不可用", "快捷追加",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string note = AppendService.RenderNote(
                _service.Template, content, _capture.Source, _capture.Title, _capture.Url);

            _appending = true;
            try
            {
                await _service.AppendAsync(target, note).ConfigureAwait(true);
                Log.Info("快捷追加：→ " + target.Path);

                // 卡F：追加成功的提示交给宿主按 toast_append 决定（默认值与以前一致）
                var notify = _onAppended;
                if (notify != null)
                {
                    try { notify(System.IO.Path.GetFileName(target.Path ?? string.Empty)); }
                    catch (Exception ex) { Log.Warn("追加提示回调失败（不影响写入）：" + ex.Message); }
                }

                Close();
            }
            catch (Exception ex)
            {
                Log.Error("快捷追加失败：" + ex);
                MessageBox.Show(this, "追加失败：\n" + ex.Message, "快捷追加",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _appending = false;
            }
        }
    }
}
