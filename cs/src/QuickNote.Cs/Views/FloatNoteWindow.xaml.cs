using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 悬浮速记窗（卡H 起，卡K2 改成「单篇文件可编辑并写回」）。
    ///
    /// 为什么另开窗口而不是改主窗：
    ///   · WPF 在窗口构造后拒绝改 WS_EX_LAYERED（官方博客），主窗已经带着原生标题栏/亚克力，
    ///     走 Window.Opacity 只会「整体变暗」（用户已否决），走 AllowsTransparency 又要放弃原生标题栏；
    ///   · AllowsTransparency 只能在构造期决定，所以只能是一个**新窗**。
    ///
    /// 契约（卡K2）：
    ///   · 单例：重复触发只 Activate() 已有实例，不叠窗；开着时不换绑（避免把正在写的内容顶掉），
    ///     只在标题补「（绑定：xxx）」，关闭再呼出才重新绑定；
    ///   · 编辑模式（有标签即可）：磁盘文件 ⇒ 直接编辑那一个文件、保存写回原文件；
    ///     草稿 / 临时标签 ⇒ 同样可编辑，保存写回**标签缓冲**（不落盘，主窗 Ctrl+S 另存）；
    ///     内容 = <c>IFileStore.ReadTextAsync</c>（标签本身有未保存改动时用主窗当前文本，避免覆盖）；
    ///   · 保存三条路径（Ctrl+S / 失焦 / 关闭前）都走主窗注入的 <c>saveHandler</c> ——
    ///     即 <c>TabManager.SaveAsync</c> 同一条链路，绝不在这里拼第二套写盘逻辑；
    ///   · 没有可写回目标（草稿 / 无标签）⇒ 回落只读快照 + 「追加到目标」（保留卡H 原能力）；
    ///   · 关闭就 Close() 并释放静态引用（不用 Hide，避免实例/旧快照常驻）；
    ///   · 背景 = round(float_alpha × 255) 的 #AARRGGBB，RGB 跟着主题（浅 F9F9FB / 深 181818）；
    ///   · 不套 Acrylic/Mica —— 真透明与 DWM backdrop 不能叠。
    /// </summary>
    public partial class FloatNoteWindow : Window
    {
        /// <summary>selftest / 文档用的热键归属名（ctrl+shift+t → 本窗）。</summary>
        public const string HotkeyTarget = "floatwin";

        /// <summary>浅色主题的底色 RGB（与主窗的 F9F9FB 同源）。</summary>
        public const string LightRgb = "F9F9FB";

        /// <summary>深色主题的底色 RGB。</summary>
        public const string DarkRgb = "181818";

        private static readonly SolidColorBrush ErrorBrush = CreateErrorBrush();

        private static FloatNoteWindow _instance;

        private readonly AppendService _service;
        private readonly AppendTarget _target;
        private readonly string _label;
        private readonly string _text;
        private readonly TabDocument _document;                                  // 非 null = 编辑模式
        private readonly Func<TabDocument, string, Task<string>> _saveHandler;   // 主窗保存链路
        private readonly SemaphoreSlim _saveGate = new SemaphoreSlim(1, 1);

        private string _openedText;
        private string _baseline;
        private string _bindingNote;
        private bool _initializing;
        private bool _appending;
        private bool _allowClose;
        private Brush _statusDefaultBrush;

        internal FloatNoteWindow(string label, string text, double floatAlpha, bool dark,
                                 AppendService service, IList<AppendTarget> targets, AppendTarget lastTarget,
                                 TabDocument document, Func<TabDocument, string, Task<string>> saveHandler)
        {
            InitializeComponent();

            _label = string.IsNullOrWhiteSpace(label) ? "（无标签）" : label;
            _text = text ?? string.Empty;
            _openedText = _text;
            _baseline = _text;
            _service = service;
            _target = ResolveTarget(targets, lastTarget);
            _document = document;
            _saveHandler = saveHandler;
            _statusDefaultBrush = StatusText.Foreground;

            if (IsEditMode)
            {
                ContentBox.IsReadOnly = false;
                ContentBox.IsReadOnlyCaretVisible = true;
                ActionButton.Content = "保存（Ctrl+S）";
                ActionButton.IsEnabled = _saveHandler != null;
                // 2026-11-28：草稿也是编辑态，只是保存落在标签缓冲（不落盘）—— 状态栏如实说明。
                SetStatus(_document.IsScratch
                    ? "草稿 · 编辑中（保存写回标签，主窗 Ctrl+S 另存落盘）"
                    : "Ctrl+S 保存 · 失焦自动保存", false);
            }
            else
            {
                ContentBox.IsReadOnly = true;
                ContentBox.IsReadOnlyCaretVisible = false;
                ActionButton.Content = "追加到目标";
                if (_target == null)
                {
                    ActionButton.IsEnabled = false;
                    SetStatus("尚未配置追加目标", false);
                }
                else
                {
                    SetStatus("只读快照 · → " + _target.DisplayLabel, false);
                }
            }

            ContentBox.Text = _text;
            ContentBox.CaretIndex = 0;
            ContentBox.ScrollToHome();
            ContentBox.TextChanged += OnContentTextChanged;

            BackgroundAlpha = AlphaFor(floatAlpha);
            BackgroundRgb = RgbFor(dark);
            RootBorder.Background = new SolidColorBrush(ParseRgb(BackgroundRgb, BackgroundAlpha));

            RefreshTitle();

            Log.Info("悬浮速记：打开 mode=" + ModeText + " label=" + _label
                     + " target=" + (IsEditMode ? (_document.Path ?? string.Empty)
                                                 : (_target == null ? "<none>" : _target.Path)));

            Closed += OnClosedInternal;
            Closing += OnClosingInternal;
            Deactivated += OnDeactivatedInternal;

            // 编辑模式：内容以 ReadTextAsync 为准（标签自己有未保存改动时退回主窗文本，别吞掉用户的改动）。
            // 只有「有磁盘落点」的标签才需要从 store 读一遍；
            // 草稿/临时标签的内容由主窗编辑器现给（_text 已是当前内容），读 store 会拿到别人的文件。
            bool loadFromStore = IsEditMode && _document.Store != null && !_document.IsScratch;
            LoadTask = loadFromStore ? LoadFromStoreAsync() : Task.FromResult(true);
        }

        /// <summary>当前存活的速记窗数量（0/1；selftest 断言单例用）。</summary>
        public static int LiveInstanceCount
        {
            get { return _instance == null ? 0 : 1; }
        }

        /// <summary>外层 Border 背景的 alpha 字节（= round(float_alpha × 255)）。</summary>
        public int BackgroundAlpha { get; private set; }

        /// <summary>外层 Border 背景的 RGB（大写十六进制，不含 #）。</summary>
        public string BackgroundRgb { get; private set; }

        /// <summary>是否由用户/Close() 真正关闭（而不是只 Hide）。</summary>
        public bool ClosedByUser { get; private set; }

        /// <summary>打开时的标签名快照。</summary>
        public string LabelSnapshot
        {
            get { return _label; }
        }

        /// <summary>打开时的文本快照（只读模式的可追加内容）。</summary>
        public string TextSnapshot
        {
            get { return _text; }
        }

        /// <summary>true = 编辑模式（绑到一个磁盘文件，保存写回原文件）。</summary>
        public bool IsEditMode
        {
            get { return _document != null; }
        }

        /// <summary>编辑模式绑定的相对路径（读屏/断言用：title 里的那个文件名）。</summary>
        public string FileDisplayPath
        {
            get { return _document == null ? null : (_document.Path ?? string.Empty); }
        }

        /// <summary>selftest 文本口径：edit / readonly。</summary>
        public string ModeText
        {
            get { return IsEditMode ? "edit" : "readonly"; }
        }

        /// <summary>编辑区文本（get = 当前内容，set = 等价用户键入，会置脏并同步主窗）。</summary>
        public string ContentText
        {
            get { return ContentBox.Text ?? string.Empty; }
            set { ContentBox.Text = value ?? string.Empty; }
        }

        /// <summary>编辑区是否只读（回落态断言用）。</summary>
        public bool IsContentReadOnly
        {
            get { return ContentBox.IsReadOnly; }
        }

        /// <summary>底部按钮文案（编辑模式「保存（Ctrl+S）」/ 只读模式「追加到目标」）。</summary>
        public string ActionLabel
        {
            get { return Convert.ToString(ActionButton.Content); }
        }

        /// <summary>标题行当前文本（含 * 与（绑定：xxx））。</summary>
        public string TitleText
        {
            get { return LabelText.Text ?? string.Empty; }
        }

        /// <summary>状态行当前文本（错误时是红字）。</summary>
        public string StatusLine
        {
            get { return StatusText.Text ?? string.Empty; }
        }

        /// <summary>是否为「有未保存改动」（基线 = 上一次加载/保存成功时的内容）。</summary>
        public bool IsDirty
        {
            get { return !string.Equals(ContentBox.Text ?? string.Empty, _baseline ?? string.Empty, StringComparison.Ordinal); }
        }

        /// <summary>编辑模式的初始读盘任务（只读模式已 Completed；selftest 用它等 load 完成）。</summary>
        public Task LoadTask { get; private set; }

        /// <summary>float_alpha → alpha 字节：round(α × 255)，越界钳到 0..1。</summary>
        public static int AlphaFor(double floatAlpha)
        {
            if (double.IsNaN(floatAlpha)) return 255;
            if (floatAlpha < 0.0) floatAlpha = 0.0;
            if (floatAlpha > 1.0) floatAlpha = 1.0;
            return (int)Math.Round(floatAlpha * 255.0, MidpointRounding.AwayFromZero);
        }

        /// <summary>主题 → 底色 RGB。深色取 181818，浅色取 F9F9FB。</summary>
        public static string RgbFor(bool dark)
        {
            return dark ? DarkRgb : LightRgb;
        }

        /// <summary>
        /// 单例入口：已开着就只激活，不叠窗、不换绑；关闭后静态引用归零。
        /// <paramref name="document"/> 非 null ⇒ 编辑模式（写回它）；null ⇒ 只读快照 + 追加。
        /// <paramref name="forTest"/> 只给 selftest 用：屏外 Show、不抢焦点，避免闪烁。
        /// </summary>
        public static FloatNoteWindow ShowOrActivate(string label, string text, double floatAlpha, bool dark,
                                                     AppendService service, IList<AppendTarget> targets,
                                                     AppendTarget lastTarget, TabDocument document,
                                                     Func<TabDocument, string, Task<string>> saveHandler,
                                                     bool forTest = false)
        {
            if (_instance != null)
            {
                try
                {
                    if (_instance.WindowState == WindowState.Minimized)
                        _instance.WindowState = WindowState.Normal;
                    _instance.Activate();
                }
                catch { }
                return _instance;
            }

            var window = new FloatNoteWindow(label, text, floatAlpha, dark,
                                             service, targets, lastTarget, document, saveHandler);
            _instance = window;

            if (forTest)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowActivated = false;
                window.Left = -32000;
                window.Top = -32000;
            }

            window.Show();
            if (!forTest)
            {
                try { window.Activate(); } catch { }
                window.FocusEditor();
            }
            return window;
        }

        /// <summary>呼出后把焦点放进编辑区（编辑模式）：热键进来就能直接打字。</summary>
        internal void FocusEditor()
        {
            if (!IsEditMode) return;
            try
            {
                ContentBox.Focus();
                ContentBox.CaretIndex = (ContentBox.Text ?? string.Empty).Length;
            }
            catch { }
        }

        /// <summary>
        /// 主窗换了标签时由 <c>EditorWindow</c> 调：编辑模式不换绑，只在标题补「（绑定：xxx）」。
        /// current 就是绑定的那份时把标记去掉。
        /// </summary>
        public static void NotifyMainDocumentChanged(TabDocument current)
        {
            var window = _instance;
            if (window != null) window.OnMainDocumentChanged(current);
        }

        // ------------------------------------------------------------ 保存（三条触发路径共用）

        /// <summary>Ctrl+S / 「保存」按钮 / selftest 共用入口。返回是否写盘成功。</summary>
        public Task<bool> SaveNowAsync()
        {
            return PersistAsync();
        }

        /// <summary>失焦保存的同一入口（Deactivated 与 selftest 都走它）。</summary>
        public Task<bool> SaveOnBlurAsync()
        {
            if (!IsEditMode || !IsDirty) return Task.FromResult(false);
            return PersistAsync();
        }

        /// <summary>关闭（Esc / × / selftest）：脏就先保存，保存失败留在窗上。</summary>
        public async Task<bool> TryCloseAsync()
        {
            if (IsEditMode && IsDirty)
            {
                bool saved = await PersistAsync().ConfigureAwait(true);
                if (!saved) return false;
            }

            _allowClose = true;
            try { Close(); } catch { }
            return true;
        }

        /// <summary>
        /// 保存本体：把编辑框内容交给主窗的保存链路（TabManager.SaveAsync → 写 store → 清脏 → 刷预览）。
        /// 串行化：失焦保存和关闭保存同时打进来时排队，后一次拿到的是最新文本。
        /// </summary>
        private async Task<bool> PersistAsync()
        {
            if (!IsEditMode || _document == null || _saveHandler == null) return false;

            await _saveGate.WaitAsync().ConfigureAwait(true);
            try
            {
                string text = ContentBox.Text ?? string.Empty;
                SetStatus("保存中…", false);

                string error;
                try
                {
                    error = await _saveHandler(_document, text).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Log.Error("悬浮速记：写回异常 " + _document.FullLocation + "：" + ex);
                }

                if (!string.IsNullOrEmpty(error))
                {
                    SetStatus("保存失败：" + error, true);
                    Log.Error("悬浮速记：写回失败 " + _document.FullLocation + "：" + error);
                    return false;
                }

                _baseline = text;
                RefreshTitle();
                // 草稿/临时标签没有磁盘落点，别报成「已保存到 <路径>」——如实说写回标签缓冲。
                SetStatus(_document.IsScratch || string.IsNullOrEmpty(_document.Path)
                    ? "已写回标签（未落盘，主窗 Ctrl+S 另存）"
                    : "已保存到 " + DisplayNameOf(_document.Path), false);
                Log.Info("悬浮速记：已写回 " + _document.FullLocation + "（" + text.Length + " 字符）");
                return true;
            }
            finally
            {
                _saveGate.Release();
            }
        }

        // ------------------------------------------------------------ 追加（只读模式，卡H 原能力）

        /// <summary>「追加到目标」按钮与 selftest 共用入口。</summary>
        public async Task<bool> AppendNowAsync()
        {
            if (IsEditMode) return false;
            if (_appending) return false;

            if (_service == null || _target == null)
            {
                SetStatus("追加不可用：没有目标或服务", true);
                return false;
            }

            if (string.IsNullOrWhiteSpace(ContentBox.Text))
            {
                SetStatus("内容为空，未写入", true);
                return false;
            }

            _appending = true;
            ActionButton.IsEnabled = false;
            SetStatus("追加中…", false);
            try
            {
                string note = AppendService.RenderNote(_service.Template, ContentBox.Text, "QuickNote", _label, string.Empty);
                await _service.AppendAsync(_target, note).ConfigureAwait(true);
                SetStatus("已追加到 " + _target.DisplayLabel, false);
                Log.Info("悬浮速记：已追加到 " + _target.Path);
                return true;
            }
            catch (Exception ex)
            {
                SetStatus("追加失败：" + ex.Message, true);
                Log.Error("悬浮速记追加失败：" + ex);
                return false;
            }
            finally
            {
                _appending = false;
                ActionButton.IsEnabled = true;
            }
        }

        // ------------------------------------------------------------ 读盘

        private async Task<bool> LoadFromStoreAsync()
        {
            TabDocument doc = _document;
            if (doc == null || doc.Store == null) return false;

            try
            {
                // 主窗有未保存改动时以主窗为准 —— 拿磁盘旧内容会把用户刚写的东西吞掉。
                if (doc.Editor != null && doc.Editor.IsDirty)
                {
                    Log.Info("悬浮速记：主窗标签有未保存改动，编辑框沿用主窗文本（" + _text.Length + " 字符）");
                    return true;
                }

                string text = await doc.Store.ReadTextAsync(doc.Path).ConfigureAwait(true);
                if (!string.Equals(ContentBox.Text ?? string.Empty, _openedText ?? string.Empty, StringComparison.Ordinal))
                {
                    // 读盘期间用户已经动了键盘：不覆盖
                    Log.Info("悬浮速记：读盘返回时编辑框已被修改，保留用户内容");
                    return false;
                }

                _initializing = true;
                try { ContentBox.Text = text ?? string.Empty; }
                finally { _initializing = false; }

                _openedText = ContentBox.Text ?? string.Empty;
                _baseline = _openedText;
                ContentBox.CaretIndex = _baseline.Length;
                RefreshTitle();
                Log.Info("悬浮速记：已读取 " + doc.FullLocation + "（" + _baseline.Length + " 字符）");
                return true;
            }
            catch (Exception ex)
            {
                SetStatus("读取失败，暂用主窗内容：" + ex.Message, true);
                Log.Warn("悬浮速记：读取失败 " + doc.FullLocation + "：" + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------ 交互

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Run(TryCloseAsync());
                return;
            }

            if (IsEditMode
                && e.Key == Key.S
                && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                Run(PersistAsync());
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Run(TryCloseAsync());
        }

        private async void OnActionClick(object sender, RoutedEventArgs e)
        {
            if (IsEditMode) { await PersistAsync(); return; }
            await AppendNowAsync();
        }

        private void OnContentTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_initializing) return;

            RefreshTitle();

            // 编辑模式：实时写回主窗编辑器 → 主窗内容同步、脏标记走 CodeEditor.DirtyChanged 既有机制。
            if (!IsEditMode || _document == null || _document.Editor == null) return;
            try { _document.Editor.SetTextFromExternal(ContentBox.Text); }
            catch (Exception ex) { Log.Warn("悬浮速记：同步主窗文本失败：" + ex.Message); }
        }

        private void OnDeactivatedInternal(object sender, EventArgs e)
        {
            if (!IsEditMode || !IsDirty) return;
            Run(SaveOnBlurAsync());
        }

        private async void OnClosingInternal(object sender, CancelEventArgs e)
        {
            if (_allowClose) return;
            if (!IsEditMode || !IsDirty) return;

            e.Cancel = true;
            bool saved = await PersistAsync().ConfigureAwait(true);
            if (!saved) return;                 // 保存失败：留在窗上并保留红字

            _allowClose = true;
            try { Close(); } catch { }
        }

        private void OnChromeMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;

            // 点文本/按钮不拖窗（它们自己会处理鼠标；这里再兜一层，避免事件冒泡误拖）
            var source = e.OriginalSource as DependencyObject;
            if (IsInsideInteractive(source)) return;

            try { DragMove(); } catch { }
        }

        private bool IsInsideInteractive(DependencyObject node)
        {
            while (node != null && node != this)
            {
                if (node == ContentBox || node == ActionButton || node == CloseButton) return true;

                DependencyObject parent = null;
                try { parent = VisualTreeHelper.GetParent(node); } catch { }
                if (parent == null)
                {
                    try { parent = LogicalTreeHelper.GetParent(node); } catch { }
                }
                node = parent;
            }
            return false;
        }

        // ------------------------------------------------------------ 标题 / 状态

        private void OnMainDocumentChanged(TabDocument current)
        {
            if (!IsEditMode) return;

            string note = ReferenceEquals(current, _document)
                ? null
                : (_document.Path ?? _document.BaseHeader);

            if (string.Equals(note ?? string.Empty, _bindingNote ?? string.Empty, StringComparison.Ordinal)) return;
            _bindingNote = note;
            RefreshTitle();
        }

        private void RefreshTitle()
        {
            string title = IsEditMode ? (_document.Path ?? _label) : (_label + "（只读快照）");
            if (IsDirty) title += "*";
            if (!string.IsNullOrEmpty(_bindingNote)) title += "（绑定：" + _bindingNote + "）";
            LabelText.Text = title;
        }

        private void SetStatus(string text, bool error)
        {
            StatusText.Text = text ?? string.Empty;
            StatusText.Foreground = error ? ErrorBrush : _statusDefaultBrush;
        }

        private static string DisplayNameOf(string path)
        {
            string p = (path ?? string.Empty).Replace('\\', '/');
            int cut = p.LastIndexOf('/');
            return cut < 0 ? p : p.Substring(cut + 1);
        }

        // ------------------------------------------------------------ 生命周期

        private void OnClosedInternal(object sender, EventArgs e)
        {
            ClosedByUser = true;
            if (ReferenceEquals(_instance, this)) _instance = null;
            Log.Info("悬浮速记窗已关闭并释放实例");
        }

        private static void Run(Task task)
        {
            if (task == null) return;
            task.ContinueWith(
                t => Log.Error("悬浮速记：异步操作失败：" + t.Exception),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        private static SolidColorBrush CreateErrorBrush()
        {
            var brush = new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23));
            brush.Freeze();
            return brush;
        }

        private static AppendTarget ResolveTarget(IList<AppendTarget> targets, AppendTarget lastTarget)
        {
            if (targets == null || targets.Count == 0) return null;

            if (lastTarget != null && !string.IsNullOrEmpty(lastTarget.Path))
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    AppendTarget t = targets[i];
                    if (string.Equals(t.Type ?? string.Empty, lastTarget.Type ?? string.Empty,
                                      StringComparison.OrdinalIgnoreCase)
                        && string.Equals(t.Path ?? string.Empty, lastTarget.Path ?? string.Empty,
                                         StringComparison.OrdinalIgnoreCase))
                    {
                        return t;
                    }
                }
            }

            return targets[0];
        }

        private static Color ParseRgb(string rgb, int alpha)
        {
            byte r = 0xF9, g = 0xF9, b = 0xFB;
            if (rgb != null && rgb.Length == 6)
            {
                try
                {
                    r = Convert.ToByte(rgb.Substring(0, 2), 16);
                    g = Convert.ToByte(rgb.Substring(2, 2), 16);
                    b = Convert.ToByte(rgb.Substring(4, 2), 16);
                }
                catch { }
            }
            return Color.FromArgb((byte)(alpha & 0xFF), r, g, b);
        }
    }
}
