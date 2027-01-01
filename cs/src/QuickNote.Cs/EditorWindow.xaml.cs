using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FileStore;
using QuickNote.Cs.Native;
using QuickNote.Cs.Services;
using QuickNote.Cs.Views;

namespace QuickNote.Cs
{
    /// <summary>
    /// 编辑器主窗口 —— 布局 + 菜单/搜索条（批B）+ 文件树/标签页/打开保存（批C）。
    ///
    /// 职责边界：
    ///   · 菜单项的**行为**集中在 <see cref="MenuCommands"/>，这里只留一层 Click 转发；
    ///   · 文件树的状态机在 <see cref="FileTreePane"/>，标签页状态机在 <see cref="TabManager"/>，
    ///     本类只负责「把它们接起来」：树的双击 → TabManager.OpenAsync，状态栏 ← 两边的回调；
    ///   · Ctrl+O / Ctrl+S / Ctrl+R / Ctrl+W / Ctrl+N 在这里绑到真实动作。
    ///
    /// tree_position（文件树在左 / 在右）：
    ///   主区是**四列** Grid（树 / 编辑区 / 预览分隔条 / 预览面板），切边时只在列 0 / 列 1 之间对调、
    ///   不销毁任何控件：改子元素的 Grid.Column、把「固定的树宽」在两列之间对调（另一列保持 * 占满），
    ///   并把分隔条从列 0 的右边界挪到列 1 的左边界（HorizontalAlignment 对调，
    ///   ResizeBehavior=BasedOnAlignment 据此自动重分相邻两列）。预览两列固定在右侧，不受 tree_position 影响。
    /// </summary>
    public partial class EditorWindow : Wpf.Ui.Controls.FluentWindow
    {
        private const double DefaultTreeWidth = 240;
        /// <summary>cardF5：树列最小宽度（与 XAML TreeColumn.MinWidth 一致）。</summary>
        private const double MinTreeWidth = 160;
        /// <summary>cardF5：树列最多占窗口宽减这么多（给编辑区留位置）。</summary>
        private const double TreeWidthEditorReserve = 300;

        /// <summary>预览面板默认宽度（handoff §3：默认 420；判断权允许 ≥360）。</summary>
        private const double DefaultPreviewWidth = 420;

        /// <summary>预览面板最小宽度：再窄就只剩滚动条，不如收起。</summary>
        private const double MinPreviewWidth = 360;

        /// <summary>预览分隔条占宽（handoff §3：打开 6、收起 0）。</summary>
        private const double PreviewSplitterWidth = 6;

        private readonly MenuCommands _commands;
        private readonly QuickNoteConfig _config;
        private readonly OpenQueue _openQueue;

        // 卡I：外部投递的路径。窗口没 Loaded 时先压这里，Loaded 后统一消费；
        // _opening 用来挡住「同一路径在读到盘之前又被投一次」的重复标签。
        private readonly List<string> _pendingOpens = new List<string>();
        private readonly HashSet<string> _opening =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _pendingOpenGate = new object();

        /// <summary>图片缓存（域 12）：懒建；预览面板与它共用一份 WebDAV 白名单口径。</summary>
        private RemoteImageCache _imageCache;

        /// <summary>内嵌预览面板（批I）：懒建，收起即 Dispose 并置 null。
        /// 卡R：类型收成 <see cref="IPreviewPane"/> —— 具体是 MdXaml（native）还是 WebView2（web）
        /// 由配置 preview_engine 决定，宿主这段逻辑两边共用。</summary>
        private IPreviewPane _previewPane;

        private double _previewWidth = DefaultPreviewWidth;
        private bool _previewWidthFromUser;
        private bool _previewOpen;

        // 卡AF：实时预览（仅 web 路径）—— 150ms 防抖 + 单飞串行 + generation 作废旧渲染。
        private const int LivePreviewDebounceMs = 150;
        private System.Windows.Threading.DispatcherTimer _livePreviewTimer;
        private CodeEditor _livePreviewEditor;
        private bool _livePreviewDirty;
        private bool _livePreviewRendering;
        private Task _livePreviewLoopTask;
        private int _previewRenderCount;
        private int _livePreviewRenderCount;
        private int _previewRequestGeneration;
        private readonly SemaphoreSlim _previewRenderGate = new SemaphoreSlim(1, 1);

        private double _treeWidth = DefaultTreeWidth;
        private double _editorFontSize = 14;
        private bool _treeOnRight;
        private bool _allowClose;
        private bool _closed;
        private int _statusSetCount;

        // ---- cardF2：动态根（当前文档所在文件夹 = 文件树根）----
        private DynamicRootContext _dynamicRoot = DynamicRootContext.None;
        private bool _treeUserVisible = true;
        private bool _treeHiddenForNoRoot = true;
        private bool _treeManualOpenEmpty;   // 三区皆空时用户手动点开 → 显示空态而不是自动收起

        /// <summary>批J：Acrylic 是否真的落地（Win11 走 WPF-UI，Win10/7 走 AccentPolicy）。</summary>
        private bool _acrylicApplied;

        /// <summary>常态 legacy 亚克力底色的 alpha 字节（0x99 = 60%）。</summary>
        private const int NormalGradientAlpha = 0x99;

        /// <summary>常态根容器底色不透明度；必须与 EditorWindow.xaml 里 RootBackdrop 的 0.85 保持一致。</summary>
        private const double NormalBackdropOpacity = 0.85;

        /// <summary>
        /// 当前 legacy 亚克力 <c>GradientColor</c> 的 alpha 字节（默认 0x99）。
        /// 卡H 起主窗置顶不再动它；<see cref="AcrylicGradientAlpha"/> 仍供 selftest 断言常态值。
        /// </summary>
        private int _acrylicGradientAlpha = NormalGradientAlpha;

        /// <summary>
        /// 2026-11-27：全局关闭 Acrylic（--no-acrylic / QN_NO_ACRYLIC=1，Program.Main 在建窗前赋值）。
        /// 只影响真机观感，不动 selftest 的断言路径（selftest 不设它，仍按原逻辑拿 applied 值）。
        /// </summary>
        public static bool DisableAcrylic { get; set; }

        /// <summary>
        /// 2026-11-27 卡D：selftest 模式。置 true 后
        ///   · 启动不做 temp_cache TTL 维护（不写真实 data\quicknote_config.json）；
        ///   · 真关闭时不落 __scratch.md / __unsaved_*（自检不该污染真实 data）。
        /// 由 <see cref="SelfTestRunner.Run"/> 在建窗之前设置。
        /// </summary>
        public static bool SelfTestMode { get; set; }

        private bool _exitFlushed;

        /// <summary>
        /// 卡L D17-09：全局热键服务（AppShell 建好后注入；自检也可直接塞一个实例）。
        /// 为 null 时回落到 <see cref="AppShell.CurrentHotkeys"/>，再没有就静默跳过。
        /// </summary>
        public IHotkeyService Hotkeys { get; set; }

        /// <summary>selftest：替换设置窗的 ShowDialog（模态框会把无窗口自检挂死）。</summary>
        // ---- 2026-11-28：拖动/缩放的渲染缓存 --------------------------------------
        // 这台机器是软件渲染（GPU 呈现通道坏），自定义 chrome 又让 DWM 不做原生移动优化，
        // 于是拖动时每帧整窗 CPU 重绘，手感"窗口落在鼠标后面"。
        // 做法：拖动期间把根 Grid 冻结成位图（一次光栅化），静止 180ms 后解除。
        private System.Windows.Threading.DispatcherTimer _dragCacheTimer;
        private bool _dragCacheOn;

        /// <summary>
        /// 软件呈现时切回系统标题栏（老式 chrome）：Collapse 掉框架标题栏、关掉 ExtendsContentIntoTitleBar，
        /// 并把 backdrop 置 None —— 三者一起才能真正把「移动」交回 DWM，拖动才跟手。
        /// </summary>
        private void ApplyNativeTitleBarMode(bool native)
        {
            if (!native) return;
            try
            {
                if (CaptionBar != null) CaptionBar.Visibility = Visibility.Collapsed;
                // FluentWindow 在 ExtendsContentIntoTitleBar=true 时套了自己的 WindowChrome，
                // 光把它置 false 不足以还原系统非客户区 —— 必须把 chrome 摘掉并把 WindowStyle 复位。
                System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
                WindowStyle = WindowStyle.SingleBorderWindow;
                ExtendsContentIntoTitleBar = false;
                WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None;
                Log.Info("窗口 chrome：软件呈现 ⇒ 用系统标题栏（原生拖动）");
            }
            catch (Exception ex)
            {
                Log.Warn("窗口 chrome：切系统标题栏失败：" + ex.Message);
            }
        }
        private void BeginDragRenderCache()
        {
            if (WindowState != WindowState.Normal) return;
            if (!_dragCacheOn && RootGrid != null)
            {
                try
                {
                    RootGrid.CacheMode = new System.Windows.Media.BitmapCache();
                    _dragCacheOn = true;
                }
                catch (Exception ex) { Log.Warn("拖动位图缓存开启失败：" + ex.Message); }
            }

            if (_dragCacheTimer == null)
            {
                _dragCacheTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(180)
                };
                _dragCacheTimer.Tick += delegate
                {
                    _dragCacheTimer.Stop();
                    if (RootGrid != null) RootGrid.CacheMode = null;
                    _dragCacheOn = false;
                };
            }
            _dragCacheTimer.Stop();
            _dragCacheTimer.Start();
        }
        internal Action<SettingsWindow> SettingsDialogForTest { get; set; }

        public EditorWindow()
        {
            InitializeComponent();


            // 批J：Acrylic 必须等窗口有 HWND 再套。放 Loaded 而不是构造里，
            // 这样 ApplyBackdrop 能立刻返回真实结果（未 Loaded 时 WPF-UI 只会登记 Loaded 回调并返回 true）。
            // 卡H：置顶不再改任何 alpha（float_alpha 已改指悬浮速记窗），所以这里只套亚克力。
            // 卡I：窗口真显示之前收到的外部路径，在 Loaded 后统一消费。
            Loaded += delegate
            {
                ApplyAcrylicNow();
                FlushPendingOpens();
                LocationChanged += delegate { BeginDragRenderCache(); };
                SizeChanged += delegate { BeginDragRenderCache(); };
                // 卡K1 §3：打开文件后（以及首次显示后）各打一条几何，供真机取证对照
                LogWindowGeometry("loaded");
            };

            // 批J：全局工具栏接管「新建文件/新建目录/刷新」，折叠文件树自带的同名头，
            // 避免两排一模一样的按钮。只动可视化状态，不改 FileTreePane 源码（批C 边界）。
            HideRedundantTreeHeader();

            _commands = new MenuCommands(this);

            // 2026-11-28：窗口级快捷键统一由 RebuildWindowHotkeys() 按配置重建（见 ctor 后面）

            // 配置与数据层：local_root / webdav / temp_cache 全部来自 data/quicknote_config.json

            _config = QuickNoteConfig.Load();
            // cardF5：树列宽持久化（tree_width），启动按配置恢复并钳制
            _treeWidth = NormalizeTreeWidth(_config.TreeWidth);
            _openQueue = new OpenQueue();
            _openQueue.PathReceived += OpenPath;

            // 卡AA：日历面板的「这天有日记」标记按这份配置找日记目录（面板自己不读配置文件）。
            // 取函数而不是实例：设置窗保存后 _config 会被替换，面板下次扫目录自然跟上。
            CalendarPanelView.ConfigProvider = delegate { return _config; };

            // 卡S §2.2：把文件拖进窗口就打开（py 版有、C# 版一直缺）。
            // 判定与入队全在静态方法里（selftest 直接调），事件只做转发。
            AllowDrop = true;
            DragOver += OnWindowDragOver;
            Drop += OnWindowDrop;

            // 卡J D1-07：按配置里的 window_x/y/w/h 恢复位置，并做 margin=40 钳屏
            // （上次关在副屏/屏幕外时，本次启动必须可见）。必须在 Show 之前定下来。
            ApplyStartupGeometry();

            SearchPane.StatusSink = SetStatus;
            // 搜索导航（域 11）：跟随当前标签，切标签后自动指向新的编辑器，不用重新接线。
            SearchPane.SearchTarget = delegate
            {
                var doc = EditorPane.Manager.CurrentDocument;
                return doc == null ? null : doc.Editor;
            };
            WordWrapOn = _config.WordWrap;
            WrapItem.IsChecked = _config.WordWrap;
            _editorFontSize = _config.FontSize;

            // 卡F：把「只存不用」的行为配置真正下发到行为侧（默认值不变，行为与 91/91 时一致）
            ApplyBehaviorConfig();

            // 勾选状态用路由事件接，不用 XAML 属性 —— XAML 里的 IsChecked="True" 会在
            // InitializeComponent 期间触发一次，那时 EditorPane 还没准备好，没必要挨这一下。
            WrapItem.Checked += OnWrapChecked;
            WrapItem.Unchecked += OnWrapUnchecked;

            // ---- 文件树：三根 + 双击打开出口 ----
            FileTreePane.StatusSink = SetStatus;
            FileTreePane.OpenRequested = delegate(IFileStore store, string path, string name)
            {
                Run(OpenDocumentAsync(store, path, name));
            };

            // 2026-11-28：右键「绑定到日期…」→ 日期 + 日历（不分 event/day）→ 写 qn-date / qn-calendar
            FileTreePane.BindToDateRequested = delegate(IFileStore store, string path, string name)
            {
                Run(BindMdToDateAsync(store, path, name));
            };

            // 卡L D6-06 / D15-04：右键「设为追加目标」→ 写 append_targets 并立即落盘
            FileTreePane.AppendTargetRequested = delegate(string name, string type, string path)
            {
                SetAppendTargetFromTree(name, type, path);
            };

            // 卡L D6-13：右键「删除缓存记录」→ 同步 temp_cache 并写回配置
            FileTreePane.TempCacheDeleteRequested = delegate(string tempKey)
            {
                DeleteTempCacheRecord(tempKey);
            };

            // 卡U §2.3：临时根三类并列 —— 活跃临时标签 / __unsaved_* 存档 / temp_cache 缓存
            FileTreePane.UnsavedDir = EditorPane.Manager.DataDir;
            FileTreePane.ScratchTabsSource = delegate
            {
                var list = new List<ScratchTabItem>();
                foreach (TabDocument doc in EditorPane.Manager.Documents)
                {
                    if (doc == null || doc.IsDraft || !doc.IsScratch) continue;
                    if (doc.IsAutosaveRecovered) continue;   // 卡AC：它们归第四类，避免树里出现两条一样的
                    list.Add(new ScratchTabItem(doc.BaseHeader, doc.Editor != null && doc.Editor.IsDirty));
                }
                return list;
            };
            // 卡AC §2.3：临时根第四类「上次会话未保存」（异常退出后从 autosave 快照恢复的标签）
            FileTreePane.RecoveredSource = delegate
            {
                var list = new List<ScratchTabItem>();
                foreach (TabDocument doc in EditorPane.Manager.RecoveredAutosaveTabs)
                {
                    list.Add(new ScratchTabItem(doc.BaseHeader, doc.Editor != null && doc.Editor.IsDirty));
                }
                return list;
            };
            // 双击「(未保存)」= 切到那个标签（同名只取第一个，重名罕见且切错也是切回来）
            FileTreePane.ScratchTabActivateRequested = delegate(string name)
            {
                foreach (TabDocument doc in EditorPane.Manager.Documents)
                {
                    if (doc == null || doc.IsDraft || !doc.IsScratch) continue;
                    if (!string.Equals(doc.BaseHeader, name, StringComparison.Ordinal)) continue;
                    EditorPane.Manager.Select(doc);
                    SetStatus("已切到临时标签：" + name);
                    return;
                }
                SetStatus("临时标签已不在了：" + name);
            };
            // 双击「[存档]」= 读成临时标签（不消费存档，删不删由用户右键决定）
            FileTreePane.UnsavedArchiveOpenRequested = delegate(string fullPath)
            {
                try
                {
                    EditorPane.Manager.OpenUnsavedArchive(fullPath);
                    RefreshTempTree();
                }
                catch (Exception ex)
                {
                    Log.Warn("EditorWindow：打开存档失败 " + fullPath + "：" + ex.Message);
                    SetStatus("打开存档失败：" + ex.Message);
                }
            };

            // 卡L D6-14：临时条目双击 → Everything 命中后按绝对路径打开（本地/远端统一走 OpenPath）
            FileTreePane.TempEntryOpenRequested = delegate(string fullPath)
            {
                OpenPath(fullPath);
            };

            // B1/B2 的落盘根：与配置同目录（默认 <exe>\data），绝不能落到 local_root / WebDAV
            EditorPane.Manager.DataDir = _config.DataDir;

            // 卡AC：正式文件的实时快照（只写本地 data\autosave）。
            // 自检跑真实窗口时关掉 —— 否则会把测试标签的快照写进用户的 data\。
            EditorPane.Manager.AutosaveEnabled = !SelfTestMode;
            PruneAutosave(_config.TempTtlDays);

            // B3：TTL 清理必须在 FileTreePane.Configure 之前 —— Configure 拿的是清理后的 TempEntries
            PruneExpiredTempCache();
            FileTreePane.Configure(_config.LocalStore, _config.RemoteStore, _config.TempEntries);

            // ---- 编辑区：状态栏 / 光标 / 换行 ----
            EditorPane.Manager.StatusSink = SetStatus;
            EditorPane.Manager.CaretSink = SetCursorInfo;
            EditorPane.Manager.ContentChanged = RefreshEmptyState;   // 卡L D5-04：键入即退出空态
            EditorPane.SetWordWrap(WordWrapOn);

            // 新开标签沿用启动时的字号（TabManager 只负责换行，字号在宿主侧统一推）
            EditorPane.Manager.Items.CollectionChanged += delegate
            {
                ApplyFontSizeToDocuments();
                RefreshEmptyState();      // 卡L D5-04：标签数变化即刷新空态引导
                RefreshTempTree();        // 卡U §2.3：临时根的「活跃临时标签」跟着增删
            };

            // 加速键真绑定：InputGestureText 只管显示，这里才管按键。
            // F3 归「下一个」、Shift+F3 归「上一个」（域 11）；搜索条开关留在 Ctrl+F。
            InputBindings.Add(new KeyBinding(new ActionCommand(delegate { SearchPane.FindNext(); }), Key.F3, ModifierKeys.None));
            InputBindings.Add(new KeyBinding(new ActionCommand(delegate { SearchPane.FindPrev(); }), Key.F3, ModifierKeys.Shift));
            RebuildWindowHotkeys();   // 预览 / 悬浮速记：按配置建窗口级快捷键（可空=默认）
            InputBindings.Add(new KeyBinding(_commands.SearchCommand, Key.F, ModifierKeys.Control));
            // 域 7：搜索**文件**的入口已改为树面板顶部过滤框（卡VW），不再占快捷键

            InputBindings.Add(new KeyBinding(new ActionCommand(OpenFileDialog), Key.O, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new ActionCommand(delegate { Run(SaveCurrentAndRefreshPreviewAsync()); }),
                Key.S, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new ActionCommand(delegate { Run(EditorPane.Manager.ReloadCurrentAsync()); }),
                Key.R, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new ActionCommand(delegate { Run(EditorPane.Manager.CloseCurrentAsync()); }),
                Key.W, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new ActionCommand(NewScratchTab), Key.N, ModifierKeys.Control));
            // cardF4：文件树开关不再是写死的 Ctrl+B —— 统一走可配置热键 tree_hotkey（见 RebuildWindowHotkeys）

            // 卡U §2.1 兜底：AvalonEdit 会把窗口级 InputBindings 吞掉（Ctrl+W 用户实测「按不了」）。
            // 隧道阶段的 PreviewKeyDown 先于编辑器拿到按键，命中就自己处理。
            PreviewKeyDown += OnWindowPreviewKeyDown;

            PaneSplitter.DragCompleted += delegate
            {
                // cardF5：拖动结束后 ActualWidth 才是最新树宽 —— 更新 _treeWidth、写回配置，
                // 再按新宽度重排一次，避免下一次 ApplyTreeLayout 用旧值盖掉拖出来的宽度。
                double actual = TreeWidthActual();
                if (actual > 0)
                {
                    _treeWidth = ClampTreeWidth(actual);
                    _config.TreeWidth = (int)Math.Round(_treeWidth);
                    _config.SaveTreeWidth();
                }
                ApplyTreeLayout();
                UpdateTreeHandle();
            };
            if (MainArea != null) MainArea.SizeChanged += delegate { UpdateTreeHandle(); };

            PreviewSplitter.DragCompleted += delegate
            {
                // 记住用户拖出来的宽度，收起再展开时按这个恢复（下限 MinPreviewWidth）；
                // 用户拖过之后就不再拿配置 preview_w 覆盖他的选择
                if (PreviewColumn.ActualWidth >= MinPreviewWidth)
                {
                    _previewWidth = PreviewColumn.ActualWidth;
                    _previewWidthFromUser = true;
                }
            };

            // 面板开着时切标签：复用同一个 PreviewPane 只换内容（不重建 WebView2）。
            // SelectionChanged 会从内部的 Selector 冒泡上来，只认 TabControl 自己那一次。
            EditorPane.TabHost.SelectionChanged += OnTabSelectionChanged;

            ApplyTreePosition(_config.TreePosition);
            SetCursorInfo(1, 1);

            // 与 py 的 _init_draft_tab + _restore_unsaved 一致：先建唯一草稿（读 __scratch.md），
            // 再把 __unsaved_* 回收成临时标签。启动就有草稿可敲字，Ctrl+S 时再决定存到哪。
            RestoreStartupContents();
            // 卡L D8-10：有效 temp_cache 条目也要建「灰色标签」（过期条目已在 TTL 清理里剔除）
            RestoreTempEntryTabs();
            // 卡AC：这一轮已经开始 —— 打会话锁；正常退出时删掉它（残留 = 上次非正常退出）
            BeginAutosaveSession();
            // cardF2：动态根跟随当前文档（启动时是草稿 → 无根 → 文件树隐藏/空）
            RefreshDynamicRoot();
            RefreshEmptyState();
            ApplyFontSize(_config.FontSize);

            SetStatus("就绪");
        }

        /// <summary>
        /// 卡J D1-07：启动几何 —— 读配置 <c>window_x/y/w/h</c>，再按 margin=40 钳屏。
        /// 没有几何（老配置）就保持 XAML 的 CenterScreen，行为与改造前完全一致。
        /// </summary>
        private void ApplyStartupGeometry()
        {
            try
            {
                if (_config == null || !_config.HasWindowGeometry) return;

                double w = _config.WindowWidth > 0 ? _config.WindowWidth : Width;
                double h = _config.WindowHeight > 0 ? _config.WindowHeight : Height;
                var raw = new Rect(_config.WindowX, _config.WindowY, w, h);

                // WPF 的 Left/Top 是 DIP，Screen 给的是物理像素 —— PerMonitorV2 下必须换算，
                // 否则 200% 缩放的 4K 屏上「屏外」判据会差一倍（实测本机 3840x2160 / 200%）。
                double dpiScale = WindowClamp.CurrentDpiScale();

                Rect primary = WindowClamp.PrimaryWorkArea(dpiScale);
                var areas = WindowClamp.ScreenWorkAreas(dpiScale);
                if (areas.Count == 0)
                {
                    Log.Info("EditorWindow：没有可用显示器信息，跳过启动钳屏");
                    return;
                }

                Rect result;
                bool moved = WindowClamp.Clamp(raw, areas, primary, out result);

                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = result.Left;
                Top = result.Top;
                if (result.Width > 0) Width = result.Width;
                if (result.Height > 0) Height = result.Height;

                Log.Info("EditorWindow：启动几何 " + FmtRect(raw) + " → " + FmtRect(result)
                         + "（钳屏=" + moved + "，margin=" + WindowClamp.Margin
                         + "，dpi=" + dpiScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "）");
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：应用启动几何失败（保持默认居中）：" + ex.Message);
            }
        }

        private static string FmtRect(Rect r)
        {
            return "(" + ((int)Math.Round(r.Left)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                 + "," + ((int)Math.Round(r.Top)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                 + "," + ((int)Math.Round(r.Width)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                 + "x" + ((int)Math.Round(r.Height)).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
        }

        /// <summary>
        /// 卡K1 §3：窗口几何一行日志（用户报「外围留白 / 底部白带」，先让数字说话再改代码）。
        /// 字段：WPF 的 Width/Height/Actual*、HWND 的客户区（物理 + DIP）、根 Grid 的 Actual*、
        /// 当前 DPI 缩放、主屏物理尺寸。打开文件后自动打一条（tag=open）。
        /// </summary>
        internal void LogWindowGeometry(string tag)
        {
            if (!IsLoaded) { Log.Info("壳：窗口几何 tag=" + tag + " 跳过（窗口未 Loaded）"); return; }

            double dpi = WindowClamp.CurrentDpiScale();
            int clientW = 0, clientH = 0, winW = 0, winH = 0;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                NativeRect client;
                if (GetClientRect(hwnd, out client))
                {
                    clientW = client.Right - client.Left;
                    clientH = client.Bottom - client.Top;
                }
                NativeRect window;
                if (GetWindowRect(hwnd, out window))
                {
                    winW = window.Right - window.Left;
                    winH = window.Bottom - window.Top;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("壳：窗口几何取 HWND 尺寸失败：" + ex.Message);
            }

            System.Drawing.Rectangle sw = System.Windows.Forms.Screen.PrimaryScreen == null
                ? System.Drawing.Rectangle.Empty
                : System.Windows.Forms.Screen.PrimaryScreen.Bounds;

            string mode = System.Windows.Media.RenderOptions.ProcessRenderMode.ToString()
                          + "/tier" + System.Windows.Media.RenderCapability.Tier;

            // 窗口矩形是否完整落在虚拟屏里：真机截图若带「白边」，这行能直接区分
            // 「布局没铺满」还是「窗口有一截在屏外，抓屏拿不到」。
            bool onScreen = true;
            try
            {
                onScreen = Left >= SystemParameters.VirtualScreenLeft - 0.5
                           && Top >= SystemParameters.VirtualScreenTop - 0.5
                           && Left + ActualWidth <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 0.5
                           && Top + ActualHeight <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight + 0.5;
            }
            catch { }

            Log.Info("壳：窗口几何 tag=" + tag
                     + " Width=" + Fmt(Width) + " Height=" + Fmt(Height)
                     + " ActualW=" + Fmt(ActualWidth) + " ActualH=" + Fmt(ActualHeight)
                     + " ClientPx=" + clientW + "x" + clientH
                     + " ClientDip=" + Fmt(clientW / dpi) + "x" + Fmt(clientH / dpi)
                     + " WindowPx=" + winW + "x" + winH
                     + " RootW=" + Fmt(RootGrid == null ? 0 : RootGrid.ActualWidth)
                     + " RootH=" + Fmt(RootGrid == null ? 0 : RootGrid.ActualHeight)
                     + " DPI=" + dpi.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                     + " SW=" + sw.Width + "x" + sw.Height
                     + " Pos=" + Fmt(Left) + "," + Fmt(Top)
                     + " OnScreen=" + onScreen
                     + " Mode=" + mode);
        }

        private static string Fmt(double value)
        {
            return value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 卡J D1-07：真退出时把当前窗口几何记进配置对象，再只写回这四个键
        /// （不整份重写配置，避免丢掉程序不认识的键）。
        /// 最小化时用 <see cref="Window.RestoreBounds"/>，否则下次恢复出来是 0x0。
        /// </summary>
        private void CaptureWindowGeometry()
        {
            try
            {
                if (_config == null) return;

                double w, h, l, t;
                if (WindowState == WindowState.Normal && IsVisible)
                {
                    l = Left; t = Top;
                    w = ActualWidth; h = ActualHeight;
                }
                else
                {
                    Rect restore = RestoreBounds;
                    l = restore.Left; t = restore.Top;
                    w = restore.Width; h = restore.Height;
                }

                if (w < 1 || h < 1) return;

                _config.SetWindowGeometry((int)Math.Round(l), (int)Math.Round(t),
                    (int)Math.Round(w), (int)Math.Round(h));

                bool written = _config.SaveWindowGeometry();
                Log.Info("EditorWindow：窗口几何已记录 " + FmtRect(new Rect(l, t, w, h))
                         + "（写回=" + written + "）");
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：记录窗口几何失败：" + ex.Message);
            }
        }

        /// <summary>文件树当前所在侧："left"（默认）或 "right"。</summary>
        public string TreePosition
        {
            get { return _treeOnRight ? "right" : "left"; }
        }

        /// <summary>当前「自动换行（按单词）」开关状态。</summary>
        public bool WordWrapOn { get; private set; }

        /// <summary>SetStatus 被调用过的次数（selftest 用来断言"点了真的有反应"）。</summary>
        public int StatusSetCount
        {
            get { return _statusSetCount; }
        }

        /// <summary>Acrylic 是否已应用（RDP / 关透明效果时可能为 false，但调用本身不抛）。</summary>
        public bool AcrylicApplied
        {
            get { return _acrylicApplied; }
        }

        /// <summary>
        /// 根容器 <see cref="RootBackdrop"/> 当前的 Opacity（常态 0.85，悬浮态 = float_alpha）。
        /// 批G：悬浮透明度的主手段是这一层，而不是整窗 <see cref="Window.Opacity"/>。
        /// </summary>
        public double BackdropOpacity
        {
            get { return RootBackdrop == null ? NormalBackdropOpacity : RootBackdrop.Opacity; }
        }

        /// <summary>当前 legacy 亚克力底色用的 alpha 字节（常态 0x99=153，悬浮 = round(float_alpha×255)）。</summary>
        public int AcrylicGradientAlpha
        {
            get { return _acrylicGradientAlpha; }
        }

        /// <summary>
        /// selftest 专用：模拟「亚克力不可用」（RDP / 关透明特效 / legacy 通道失败），
        /// 让悬浮走整窗 Opacity 兜底分支。真机永远不置 true。
        /// </summary>
        internal bool SimulateAcrylicUnavailable { get; set; }

        /// <summary>
        /// 批J：套 Acrylic。幂等；失败静默（老系统 / 远程桌面下 DWM 可能不接受），
        /// 返回是否真的应用。selftest 用它拿到 applied=&lt;bool&gt;。
        ///
        /// Win11 22000+：<c>WindowBackdrop.ApplyBackdrop(Acrylic)</c> 直接走 DWM 的
        /// DWMWA_SYSTEMBACKDROP_TYPE。Win10 19044 上 WPF-UI 4.0.2 只会退回 legacy Mica
        /// （Acrylic 的实现被注释掉了），所以补一条 SetWindowCompositionAttribute 的
        /// ACCENT_ENABLE_ACRYLICBLURBEHIND —— 这才是 Win7+ 真正可用的亚克力通道。
        /// </summary>
        public bool ApplyAcrylicNow()
        {
            if (_acrylicApplied) return true;

            if (DisableAcrylic)
            {
                // 2026-11-27：Win10 19044 实机白屏的兜底开关（--no-acrylic / QN_NO_ACRYLIC=1）
                Log.Info("Acrylic 已跳过（--no-acrylic）：窗口保持不透明底色");
                return false;
            }

            bool wpfUi = false;
            bool legacy = false;

            try
            {
                wpfUi = Wpf.Ui.Controls.WindowBackdrop.ApplyBackdrop(
                    this, Wpf.Ui.Controls.WindowBackdropType.Acrylic);
            }
            catch (Exception ex)
            {
                Log.Info("Acrylic：WindowBackdrop 不可用（" + ex.Message + "）");
            }

            // Win10 上 WPF-UI 的返回值可能是 legacy Mica 的 S_OK（没有 Acrylic 效果），
            // 不能当成成功；版本号 < 22000 一律以 AccentPolicy 的结果为准。
            if (Environment.OSVersion.Version.Build < 22000)
            {
                legacy = TryApplyLegacyAcrylic();
                _acrylicApplied = legacy;
            }
            else
            {
                _acrylicApplied = wpfUi;
            }

            if (_acrylicApplied)
            {
                try
                {
                    // WPF-UI 的 RemoveBackground：窗口背景与 CompositionTarget 都置透明，
                    // 亚克力才透得出来。内容容器（根 Grid）自己铺半透明底色接住控件。
                    Wpf.Ui.Controls.WindowBackdrop.RemoveBackground(this);
                }
                catch (Exception ex)
                {
                    Log.Warn("Acrylic：RemoveBackground 失败：" + ex.Message);
                }
                Background = Brushes.Transparent;
            }

            Log.Info("Acrylic " + (_acrylicApplied ? "已应用" : "不可用")
                     + "（wpf-ui=" + wpfUi + " legacy=" + legacy + " build=" + Environment.OSVersion.Version.Build + "）");
            return _acrylicApplied;
        }

        /// <summary>
        /// 主题切换后重刷 legacy Acrylic（Win10）：WPF-UI 的主题切换会重设窗口背景，
        /// 而 legacy 通道的底色在 <see cref="TryApplyLegacyAcrylic"/> 里按明暗写死，必须重套一次。
        /// Win11 走 DWM 的 Acrylic，由 DWM 自己跟着主题走，不重套。
        /// </summary>
        private void RefreshAcrylicForTheme()
        {
            if (!_acrylicApplied || DisableAcrylic) return;
            if (Environment.OSVersion.Version.Build >= 22000) return;

            bool ok = TryApplyLegacyAcrylic();
            Log.Info("Acrylic 已按主题重刷（legacy=" + ok + "，dark=" + UiTheme.IsDark + "）");
        }

        private bool TryApplyLegacyAcrylic()
        {
            return TryApplyLegacyAcrylic(_acrylicGradientAlpha);
        }

        /// <summary>
        /// Win10 的亚克力通道：SetWindowCompositionAttribute + ACCENT_ENABLE_ACRYLICBLURBEHIND。
        /// <paramref name="gradientAlpha"/> 是 AABBGGRR 里的 AA 字节（常态 0x99，悬浮按 float_alpha）。
        /// 返回值非 0 表示 API 接受；关掉系统「透明效果」时可能仍是 true 但只留底色，这是系统行为。
        /// </summary>
        private bool TryApplyLegacyAcrylic(int gradientAlpha)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return false;

            // AABBGGRR：RGB 部分跟主题走（浅色 F9F9FB / 深色 181818），
            // alpha 由调用方给 —— 悬浮只淡背景，绝不能连 RGB 一起改（深色下会发白）。
            int rgb = UiTheme.IsDark ? 0x181818 : 0xFBF9F9;
            int aa = gradientAlpha & 0xFF;

            var accent = new AccentPolicy
            {
                AccentState = AccentState.AccentEnableAcrylicBlurBehind,
                AccentFlags = 2,
                GradientColor = (aa << 24) | rgb,
                AnimationId = 0
            };

            int size = Marshal.SizeOf(typeof(AccentPolicy));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, buffer, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WindowCompositionAttribute.AccentPolicy,
                    Data = buffer,
                    SizeOfData = size
                };
                return SetWindowCompositionAttribute(hwnd, ref data) != 0;
            }
            catch (Exception ex)
            {
                Log.Info("Acrylic：AccentPolicy 失败（" + ex.Message + "）");
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private enum AccentState
        {
            AccentEnableAcrylicBlurBehind = 4
        }

        private enum WindowCompositionAttribute
        {
            AccentPolicy = 19
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public AccentState AccentState;
            public int AccentFlags;
            public int GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public WindowCompositionAttribute Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(
            IntPtr hwnd, ref WindowCompositionAttributeData data);

        /// <summary>
        /// 批J：右下角瞬时反馈。状态栏仍保留持久信息，这里只补一眼就能看到的成功提示。
        /// 托盘气球不动（窗口隐藏时 Snackbar 看不见，气球才是唯一通道）。
        /// </summary>
        public void Toast(string title, string message = "")
        {
            try
            {
                var snack = new Wpf.Ui.Controls.Snackbar(SnackbarHost)
                {
                    Title = title ?? string.Empty,
                    Content = message ?? string.Empty,
                    Timeout = TimeSpan.FromSeconds(2.5),
                    IsCloseButtonEnabled = false,
                    Appearance = Wpf.Ui.Controls.ControlAppearance.Success,
                    Icon = new Wpf.Ui.Controls.SymbolIcon
                    {
                        Symbol = Wpf.Ui.Controls.SymbolRegular.CheckmarkCircle24
                    }
                };
                // true = 立刻替换当前那条（队列模式下连点会排队，反馈就慢了）
                snack.Show(true);
                // 与 TrayService.ShowInfo 的「气泡：…」对齐，真机排障时日志能证明弹过/没弹
                Log.Info("Snackbar：" + (title ?? string.Empty) + " — " + (message ?? string.Empty));
            }
            catch (Exception ex)
            {
                Log.Warn("Toast 失败（不影响主流程）：" + ex.Message);
            }
        }

        /// <summary>
        /// 卡F：追加成功提示的唯一出口。读 <see cref="QuickNoteConfig.ToastAppend"/>：
        /// false 时**不弹**任何气泡（状态栏由调用方另行处理），true 时与配置默认行为一致。
        /// 返回是否真的发了提示（selftest 用它对比开关前后）。
        /// </summary>
        public bool NotifyAppend(string targetName)
        {
            if (_config != null && !_config.ToastAppend)
            {
                Log.Info("追加提示：已按配置关闭（toast_append=false）");
                return false;
            }

            AppendNoticeCount++;
            Toast("已追加", targetName ?? string.Empty);
            return true;
        }

        /// <summary>累计发出过的「追加成功」提示次数（selftest 断言用）。</summary>
        public int AppendNoticeCount { get; private set; }

        /// <summary>清零追加提示计数（selftest 对比两段用）。</summary>
        public void ResetAppendNoticeCount()
        {
            AppendNoticeCount = 0;
        }

        /// <summary>菜单的事件集中点（selftest / 后续批次可直接调）。</summary>
        internal MenuCommands Commands
        {
            get { return _commands; }
        }

        /// <summary>外部打开队列（文件关联 / 第二实例 / 拖拽打开 / selftest 喂路径）。</summary>
        public OpenQueue OpenQueue
        {
            get { return _openQueue; }
        }

        // ============================================================
        // 卡S §2.2：拖拽打开
        //
        // 只做「认不认 + 入队」两件事，真正打开仍走 OpenQueue → OpenPath（外部打开链路），
        // 所以拖进来和第 2 实例 / 文件关联打开是同一条路，不会有两套打开逻辑。
        // 三个方法都是静态的，selftest 直接调，不需要真鼠标、不需要真 Drop 事件。
        // ============================================================

        /// <summary>拖拽默认认的扩展名（Shift 时放宽到任意文本文件）。</summary>
        internal static readonly string[] DropTextExtensions = { ".md", ".markdown", ".txt" };

        /// <summary>明显是二进制的扩展名 —— 即使按着 Shift 也不收（避免把 exe 当文本打开）。</summary>
        private static readonly string[] DropBinaryExtensions =
        {
            ".exe", ".dll", ".sys", ".msi", ".bin", ".ico", ".png", ".jpg", ".jpeg", ".gif",
            ".bmp", ".webp", ".zip", ".7z", ".rar", ".gz", ".mp3", ".mp4", ".mkv", ".avi",
            ".pdf", ".lnk", ".iso", ".dat"
        };

        /// <summary>
        /// 卡S：单个路径收不收。目录一律忽略（不做「加到树」）；
        /// 白名单外 + 按住 Shift ⇒ 当文本文件收下；白名单外 + 没按 Shift ⇒ 拒。
        /// 不抛异常（判定失败按「不收」处理并写 Warn，绝不把异常吞掉）。
        /// </summary>
        internal static bool CanDropPath(string path, bool shift)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;

            try
            {
                if (Directory.Exists(path)) return false;
                string ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
                if (Array.IndexOf(DropBinaryExtensions, ext) >= 0) return false;
                if (Array.IndexOf(DropTextExtensions, ext) >= 0) return true;
                return shift;
            }
            catch (Exception ex)
            {
                Log.Warn("拖拽打开：判定 " + path + " 失败（按不收处理）：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 卡S：按拖入顺序把可收的路径逐个丢进 <see cref="OpenQueue"/>。
        /// 返回是否收了至少一个；<paramref name="enqueued"/> 是实际入队条数（多文件顺序保持）。
        /// </summary>
        internal static bool TryDropPaths(IEnumerable<string> paths, bool shift, OpenQueue queue, out int enqueued)
        {
            enqueued = 0;
            if (queue == null || paths == null) return false;

            foreach (string path in paths)
            {
                if (!CanDropPath(path, shift)) continue;

                try
                {
                    queue.Enqueue(path);
                    enqueued++;
                }
                catch (Exception ex)
                {
                    Log.Warn("拖拽打开：入队 " + path + " 失败：" + ex.Message);
                    return enqueued > 0;
                }
            }

            return enqueued > 0;
        }

        /// <summary>卡S：从拖拽数据里取文件列表（只认 FileDrop；取不到给空数组）。</summary>
        internal static string[] ExtractDropPaths(IDataObject data)
        {
            try
            {
                if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return new string[0];
                string[] files = data.GetData(DataFormats.FileDrop) as string[];
                return files ?? new string[0];
            }
            catch (Exception ex)
            {
                Log.Warn("拖拽打开：解析拖拽数据失败：" + ex.Message);
                return new string[0];
            }
        }

        /// <summary>卡S：DragOver 只回一个光标效果（能不能放），不做任何打开动作。</summary>
        private void OnWindowDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;

            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool any = false;
            foreach (string path in ExtractDropPaths(e.Data))
            {
                if (!CanDropPath(path, shift)) continue;
                any = true;
                break;
            }

            e.Effects = any ? DragDropEffects.Copy : DragDropEffects.None;
        }

        /// <summary>卡S：Drop 只做转发（判定 + 入队交给静态方法）。</summary>
        private void OnWindowDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;

            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            int enqueued;
            if (TryDropPaths(ExtractDropPaths(e.Data), shift, _openQueue, out enqueued))
            {
                e.Effects = DragDropEffects.Copy;
                SetStatus("拖入 " + enqueued + " 个文件，正在打开…");
            }
            else
            {
                e.Effects = DragDropEffects.None;
                SetStatus("拖入的文件不支持打开（.md / .markdown / .txt，Shift 可放宽）");
            }
        }

        /// <summary>启动时解析出的配置（后续批次接设置窗口时会复用）。</summary>
        public QuickNoteConfig Config
        {
            get { return _config; }
        }

        /// <summary>状态栏左侧提示文字（后续批次调用）。</summary>
        public void SetStatus(string text)
        {
            _statusSetCount++;
            StatusText.Text = text ?? string.Empty;
        }

        /// <summary>状态栏右侧光标位置，渲染成 "Ln {line}, Col {column}"（后续批次调用）。</summary>
        public void SetCursorInfo(int line, int column)
        {
            CursorInfo.Text = "Ln " + line + ", Col " + column;
        }

        /// <summary>
        /// 应用「自动换行」：推给编辑区（EditorPane.SetWordWrap），再回报状态栏。
        /// </summary>
        public void ApplyWordWrap(bool on)
        {
            try
            {
                EditorPane.SetWordWrap(on);
            }
            catch (Exception ex)
            {
                Log.Warn("自动换行：下发 EditorPane.SetWordWrap 失败（开关=" + on + "）：" + ex.Message);
            }

            WordWrapOn = on;
            SetStatus("自动换行：" + (on ? "按单词" : "不换行"));
        }

        /// <summary>
        /// 卡F：把配置里的行为开关下发到行为侧（启动与设置保存共用这一条路径）。
        /// 当前覆盖 <c>md_autocomplete</c> / <c>draft_calc</c>（编辑器）与 <c>preview_h</c>（预览最大高）。
        /// <c>float_alpha</c> 不进本方法：悬浮开关每次直接读 <see cref="QuickNoteConfig.FloatAlpha"/>，
        /// 避免缓存第二份；<c>preview_w</c> 在展开预览时按需读配置。
        /// </summary>
        public void ApplyBehaviorConfig()
        {
            try
            {
                if (EditorPane != null && EditorPane.Manager != null)
                {
                    EditorPane.Manager.MarkdownAutocomplete = _config.MdAutocomplete;
                    EditorPane.Manager.DraftCalculation = _config.DraftCalc;
                    // 卡S §2.3：标签按类型配色（关掉 ⇒ 模板置空、回主题默认底色）
                    EditorPane.Manager.TabColorByKind = _config.TabColorByKind;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("行为配置：下发编辑器开关失败：" + ex.Message);
            }

            try
            {
                if (PreviewHost != null)
                {
                    // 2026-11-28（根因修复）：**停靠列里的预览面板不能用 MaxHeight 限高**。
                    // preview_h 默认 700，历史上是给"浮动预览窗"用的；但 PreviewHost 现在是主窗第 4 列的
                    // 停靠宿主 —— 一旦 MaxHeight=700，WPF 的 ArrangeCore 会把被限制后的内容在拉伸单元格里
                    // **垂直居中**（ComputeAlignmentOffset: (client - ink) / 2），于是视觉上就是
                    // "白色内容只占中间一段、上下对称露宿主灰"，且宽度完全正常。
                    // 高度必须由主窗 Grid 行 + 本控件 Stretch 决定，所以这里显式清掉高度约束。
                    PreviewHost.ClearValue(FrameworkElement.MaxHeightProperty);
                    PreviewHost.VerticalAlignment = System.Windows.VerticalAlignment.Stretch;

                    // 诊断一行：MaxHeight 与实测高度一起打，便于下次一眼判断"是限高还是别的原因"
                    Log.Info("预览宿主：MaxHeight=" + PreviewHost.MaxHeight
                             + " (preview_h=" + (_config == null ? 0 : _config.PreviewH) + " 已忽略)"
                             + " ActualHeight=" + PreviewHost.ActualHeight.ToString("0.#")
                             + " DesiredHeight=" + PreviewHost.DesiredSize.Height.ToString("0.#"));
                }
            }
            catch (Exception ex)
            {
                Log.Warn("行为配置：应用 preview_h 失败：" + ex.Message);
            }
        }

        /// <summary>当前编辑区字号（域 17：保存设置后立即作用于所有标签）。</summary>
        public double EditorFontSize
        {
            get { return _editorFontSize; }
        }

        /// <summary>
        /// 应用编辑区字号：钳到 8~48，推给当前与后续打开的标签。
        /// 设置窗保存后由宿主调用；启动时也用它把配置里的 font_size 落下去。
        /// </summary>
        public void ApplyFontSize(double size)
        {
            if (double.IsNaN(size)) size = 14;
            if (size < 8) size = 8;
            if (size > 48) size = 48;

            _editorFontSize = size;
            ApplyFontSizeToDocuments();
            SetStatus("字号 " + size.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        }

        private void ApplyFontSizeToDocuments()
        {
            try
            {
                foreach (TabDocument doc in EditorPane.Manager.Documents)
                {
                    if (doc == null || doc.Editor == null) continue;
                    if (Math.Abs(doc.Editor.FontSize - _editorFontSize) > 0.001)
                    {
                        doc.Editor.FontSize = _editorFontSize;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("字号：下发给编辑器失败：" + ex.Message);
            }
        }

        /// <summary>搜索条开关：已展开就收起，否则展开并聚焦输入框。</summary>
        public void ToggleSearchBar()
        {
            if (SearchPane.IsOpen)
            {
                SearchPane.Close();
                Log.Info("EditorWindow：搜索条收起");
            }
            else
            {
                SearchPane.Open();
                Log.Info("EditorWindow：搜索条展开");
            }
        }

        /// <summary>最近一次 <see cref="BringToFront"/> 的前台结果："ok" / "fallback"（selftest 断言用）。</summary>
        public string LastForegroundOutcome { get; private set; }

        /// <summary>累计 AttachThreadInput 次数（selftest 用它验 attach / detach 成对）。</summary>
        public int ForegroundAttachCount { get; private set; }

        /// <summary>累计 DetachThreadInput 次数。</summary>
        public int ForegroundDetachCount { get; private set; }

        /// <summary>
        /// 卡J D1-06：唤醒重试间隔（py 版 60ms）。首次置前后若没抢到前台，
        /// <see cref="WakeRetryDelayMs"/> 毫秒后再试一次，**共两次**。
        /// </summary>
        internal const int WakeRetryDelayMs = 60;

        /// <summary>最近一次 <see cref="BringToFront"/> 真正尝试了几次（自检断言 attempts&gt;=2）。</summary>
        public int BringToFrontAttempts { get; private set; }

        /// <summary>
        /// 重试调度器：默认走 <see cref="System.Windows.Threading.DispatcherTimer"/>；
        /// 自检注入同步执行版本，用假 attempt（第一次返回 false）验「会不会重试、间隔对不对」，
        /// **不碰真窗口、不抢焦点**。
        /// </summary>
        internal static Action<Action, int> WakeRetryScheduler;

        /// <summary>
        /// 唤醒（域 16）：显示 → 从最小化恢复 → **绕前台锁置前** → 激活 → 60ms 后再试一次。
        ///
        /// 托盘「显示主窗口」、<c>ctrl+alt+f1</c>、以及卡J 的「第二实例唤醒」都走这里
        /// （AppShell.ShowEditorWindow 调用），selftest 也调同一个方法。已是可见且非最小化时
        /// **不重复 Show**，避免闪一下。
        ///
        /// 2026-11-27 卡D 补：Win10 前台锁 —— 不 AttachThreadInput 到当前前台线程，
        /// SetForegroundWindow 只会闪任务栏。顺序照 py 的 <c>_force_foreground</c>：
        /// Attach → SetForegroundWindow → BringWindowToTop → Detach（**finally 里 detach**，
        /// 异常路径也不能把输入挂死）。
        ///
        /// 2026-11-27 卡J：首次没成功就 60ms 后重试一次（别的窗口抢焦点时 py 版也会再来一次）。
        /// 两次都失败不抛异常，只留日志。
        /// </summary>
        public void BringToFront()
        {
            BringToFrontAttempts = 0;

            Func<bool> attempt = delegate
            {
                BringToFrontAttempts++;
                if (!IsVisible) Show();
                if (WindowState == System.Windows.WindowState.Minimized)
                    WindowState = System.Windows.WindowState.Normal;

                string outcome = ForceForeground();
                LastForegroundOutcome = outcome;

                if (!string.Equals(outcome, "ok", StringComparison.Ordinal))
                {
                    // 前台锁策略不允许（或窗口还没 HWND）：退回最简单的 Activate，至少别什么都不做
                    try { Activate(); } catch { }
                    return false;
                }
                return true;
            };

            RunWakeRetryLoop(attempt, GetWakeRetryScheduler());

            Log.Info("EditorWindow：唤醒（visible=" + IsVisible + " state=" + WindowState
                     + " foreground=" + LastForegroundOutcome
                     + " attempts=" + BringToFrontAttempts + "）");
        }

        /// <summary>
        /// 卡J D1-06：执行第一次尝试，失败则按 <paramref name="scheduler"/> 排一次重试（共两次）。
        /// 生产与自检共用这一段，自检用同步 scheduler + 假 attempt 断言「attempts&gt;=2」。
        /// 返回实际尝试次数（异步重试时返回的是「已同步发生的次数」，真实次数看 attempt 自己的计数）。
        /// </summary>
        internal static int RunWakeRetryLoop(Func<bool> attempt, Action<Action, int> scheduler)
        {
            if (attempt == null) return 0;

            bool ok = false;
            try { ok = attempt(); }
            catch (Exception ex) { Log.Warn("唤醒：首次尝试异常：" + ex.Message); }

            if (!ok && scheduler != null)
            {
                scheduler(delegate
                {
                    try { attempt(); }
                    catch (Exception ex) { Log.Warn("唤醒：重试异常：" + ex.Message); }
                }, WakeRetryDelayMs);
                return 2;
            }

            return 1;
        }

        /// <summary>生产用调度器：60ms 后在本窗 Dispatcher 上跑一次，失败只留日志。</summary>
        private Action<Action, int> GetWakeRetryScheduler()
        {
            Action<Action, int> injected = WakeRetryScheduler;
            if (injected != null) return injected;

            return delegate (Action retry, int delayMs)
            {
                try
                {
                    var timer = new System.Windows.Threading.DispatcherTimer();
                    timer.Interval = TimeSpan.FromMilliseconds(delayMs);
                    timer.Tick += delegate
                    {
                        timer.Stop();
                        Log.Info("EditorWindow：唤醒重试（" + delayMs + "ms 后第二次置前）");
                        retry();
                    };
                    timer.Start();
                }
                catch (Exception ex)
                {
                    Log.Warn("EditorWindow：唤醒重试排队失败：" + ex.Message);
                }
            };
        }

        private string ForceForeground()
        {
            return ForceForegroundWindow(this);
        }

        /// <summary>
        /// 卡F6：把任意窗口绕前台锁置前（设置窗独立显示时也要能自己出现在前台）。
        /// 主窗沿用同一实现（<see cref="ForceForeground"/> 转调这里）。
        /// </summary>
        private string ForceForegroundWindow(Window target)
        {
            if (target == null) return "fallback";

            IntPtr hwnd;
            try { hwnd = new WindowInteropHelper(target).Handle; }
            catch { return "fallback"; }
            if (hwnd == IntPtr.Zero) return "fallback";

            uint currentThread = GetCurrentThreadId();
            uint foregroundThread = 0;
            bool attached = false;

            try
            {
                IntPtr foreground = GetForegroundWindow();
                if (foreground != IntPtr.Zero)
                {
                    uint pid;
                    foregroundThread = GetWindowThreadProcessId(foreground, out pid);
                }

                if (foregroundThread != 0 && foregroundThread != currentThread)
                {
                    attached = AttachThreadInput(currentThread, foregroundThread, true);
                    if (attached) ForegroundAttachCount++;
                }

                SetForegroundWindow(hwnd);
                BringWindowToTop(hwnd);

                return GetForegroundWindow() == hwnd ? "ok" : "fallback";
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：置前失败：" + ex.Message);
                return "fallback";
            }
            finally
            {
                if (attached)
                {
                    if (AttachThreadInput(currentThread, foregroundThread, false)) ForegroundDetachCount++;
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        // Win32 没有 DetachThreadInput 这个导出：**解除就是 AttachThreadInput(..., false)**。
        // 判据用「true 调用次数 == false 调用次数」，运行时再用 ForegroundAttachCount/DetachCount 复核。
        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        /// <summary>
        /// 置顶（域 16）：只切换 <see cref="Window.Topmost"/>。
        ///
        /// 卡H 口径：主窗置顶**不再改任何 alpha** ——
        ///   · float_alpha 改指「悬浮速记窗的背景不透明度」，由 <see cref="FloatNoteWindow"/> 消费；
        ///   · 主窗保持原本的不透明底色 + 亚克力，不做 Window.Opacity/RootBackdrop/AccentPolicy 切换
        ///     （批G 那套 ApplyFloatAppearance 已整体删除，选「直接删」而不是留死代码）；
        ///   · 热键也不再直达这里：Ctrl+Shift+T 打开速记窗，「视图 → 置顶」调用本方法。
        /// </summary>
        public bool ToggleTopmost()
        {
            Topmost = !Topmost;
            if (TopmostItem != null) TopmostItem.IsChecked = Topmost;

            SetStatus(Topmost ? "置顶已开" : "置顶已关");
            Toast(Topmost ? "已置顶" : "已取消置顶");
            Log.Info("EditorWindow：置顶 = " + Topmost
                     + "（opacity=" + Opacity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                     + "）");
            return Topmost;
        }

        /// <summary>
        /// 悬浮速记窗（单例，重复调用只激活已开的那个）。
        ///
        /// 2026-11-28 用户口径：**不再分离「只读快照 / 编辑」** —— 有标签就能编辑，本质都是本地文件/缓冲区：
        ///   · 磁盘文件标签 ⇒ 保存写回原文件（TabManager.SaveAsync 同一条链路）；
        ///   · 草稿 / 临时标签 ⇒ 保存写回标签缓冲（不落盘，主窗 Ctrl+S 时走既有另存）；
        ///   · 真正没有标签（兜底）⇒ 才回落「追加到目标」的只读快照。
        /// </summary>
        public FloatNoteWindow OpenFloatNoteWindow(bool forTest = false)
        {
            TabDocument doc = EditorPane == null || EditorPane.Manager == null
                ? null : EditorPane.Manager.CurrentDocument;

            bool editable = doc != null && doc.Editor != null;

            string label;
            string text;
            if (editable)
            {
                label = string.IsNullOrWhiteSpace(doc.BaseHeader)
                    ? (doc.IsScratch ? "草稿" : "（无标签）")
                    : doc.BaseHeader;
                text = doc.Editor.Text ?? string.Empty;
            }
            else
            {
                TryCaptureCurrentTab(out label, out text);
            }

            // 与摘录同一条链路：RenderNote + AppendAsync 都在 AppendService 里。
            var service = new AppendService(_config.LocalStore, _config.RemoteStore, _config.Template);
            return FloatNoteWindow.ShowOrActivate(
                label, text, _config.FloatAlpha, UiTheme.IsDark,
                service, _config.AppendTargets, _config.AppendTarget,
                editable ? doc : null, SaveFromFloatNoteAsync, forTest);
        }

        /// <summary>
        /// 卡K2：悬浮速记窗的写回入口（internal，只给 <see cref="FloatNoteWindow"/> 用）。
        ///
        /// 复用主窗 Ctrl+S 那条链路：<c>doc.Editor</c> 同步文本 → <c>TabManager.SaveAsync</c>
        /// （写 store → MarkSaved → Tab.Header 去星）→ 预览面板开着就重渲染 → 状态栏/气泡。
        /// 成功返回 null；失败返回错误原文（并回滚主窗编辑器文本，悬浮窗里的内容保持不动）。
        /// </summary>
        internal async Task<string> SaveFromFloatNoteAsync(TabDocument doc, string text)
        {
            if (doc == null || doc.Editor == null)
                return "当前没有可写回的标签";

            // 2026-11-28：草稿 / 临时标签也走这里 —— 只写回标签缓冲（不落盘）。
            // 置脏由 CodeEditor.SetTextFromExternal 走 Document.Text 自然完成，主窗 Ctrl+S 时既有另存链路落盘。
            if (doc.IsScratch || doc.Store == null)
            {
                doc.Editor.SetTextFromExternal(text ?? string.Empty);
                Log.Info("悬浮速记：草稿内容已写回标签缓冲（未落盘），等主窗另存");
                return null;
            }

            string previous = doc.Editor == null ? string.Empty : doc.Editor.Text;
            bool wasDirty = doc.Editor != null && doc.Editor.IsDirty;
            if (doc.Editor != null) doc.Editor.SetTextFromExternal(text);

            bool saved = await EditorPane.Manager.SaveAsync(doc, true).ConfigureAwait(true);
            if (!saved)
            {
                string error = EditorPane.Manager.LastSaveError;
                if (doc.Editor != null)
                {
                    doc.Editor.SetTextFromExternal(previous);
                    // 回滚到保存前的文本：如果之前本来就不脏，别留下一个假脏标记
                    if (!wasDirty) doc.Editor.MarkSaved();
                }
                Log.Error("悬浮速记：写回失败 " + doc.FullLocation + "：" + (error ?? "未知错误"));
                return string.IsNullOrEmpty(error) ? "保存失败（详见日志）" : error;
            }

            if (_previewOpen) await RenderPreviewAsync().ConfigureAwait(true);

            SetStatus("已保存到 " + doc.BaseHeader);
            Toast("已保存到 " + doc.BaseHeader);
            return null;
        }

        /// <summary>
        /// 当前标签的只读快照：标签名（BaseHeader）+ 编辑器全文。
        /// 没有标签时返回 false，但 label 会给一个可显示的占位（不抛异常给调用方）。
        /// </summary>
        public bool TryCaptureCurrentTab(out string label, out string text)
        {
            label = string.Empty;
            text = string.Empty;
            try
            {
                TabDocument doc = EditorPane == null || EditorPane.Manager == null
                    ? null : EditorPane.Manager.CurrentDocument;
                if (doc == null)
                {
                    label = "（无标签）";
                    return false;
                }

                label = string.IsNullOrWhiteSpace(doc.BaseHeader) ? "（草稿）" : doc.BaseHeader;
                text = doc.Editor == null ? string.Empty : (doc.Editor.Text ?? string.Empty);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("悬浮速记：取当前标签失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>selftest 用：HWND 客户区尺寸（物理像素）。</summary>
        internal bool TryGetClientSizePx(out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return false;
                NativeRect rect;
                if (!GetClientRect(hwnd, out rect)) return false;
                width = rect.Right - rect.Left;
                height = rect.Bottom - rect.Top;
                return width > 0 && height > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 卡U §2.1：窗口级 PreviewKeyDown —— Ctrl+W 兜底 + KeyGesture 表达不了的那几条。
        /// 命中才 Handled=true，其余按键原样放行（不抢 AvalonEdit 的 Ctrl+F/F3 等）。
        /// 卡VW：文件搜索热键已退役（入口 = 树面板顶部过滤框），这里不再认任何搜索组合。
        /// </summary>
        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Alt 组合键在 WPF 里 Key==System，真实键在 SystemKey（与 HotkeyEntry 同口径）
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            // 卡U §2.1：Ctrl+W 是同一类问题 —— AvalonEdit 拿到焦点后，
            // 窗口级 InputBindings 根本轮不到，用户按 Ctrl+W 没有任何反应（也就没有保存提示）。
            // 隧道阶段先认这一条，命中就自己关当前标签；走的是与 KeyBinding 完全相同的 CloseCurrentAsync。
            if (key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                Run(EditorPane.Manager.CloseCurrentAsync());
                return;
            }

            // 先跑 KeyGesture 表达不了的那几条（如 Shift+F）
            for (int i = 0; i < _windowHotkeyFallbacks.Count; i++)
            {
                var fb = _windowHotkeyFallbacks[i];
                if (fb.Item2 == key && fb.Item1 == Keyboard.Modifiers)
                {
                    e.Handled = true;
                    try { fb.Item3(); } catch (Exception ex) { Log.Warn("主窗：兜底快捷键「" + fb.Item4 + "」执行失败：" + ex.Message); }
                    return;
                }
            }
        }

        /// <summary>预览面板是否展开（selftest 与状态栏口径）。</summary>
        public bool PreviewOpen
        {
            get { return _previewOpen; }
        }

        /// <summary>当前预览面板（收起时为 null；selftest 拿它验 CoreReady / HTML / 释放）。</summary>
        public IPreviewPane CurrentPreviewPane
        {
            get { return _previewPane; }
        }

        /// <summary>
        /// 预览当前标签（域 12，批I 起是**开关**）：面板关 → 展开并渲染；面板开 → 收起并释放 WebView2。
        ///
        /// 菜单「视图 → 预览当前标签」、Ctrl+P 与全局 ctrl+p 热键都走这里。
        /// 草稿标签（没有磁盘位置）也能预览，只是相对图片路径没有基准目录，跳过图片改写。
        /// </summary>
        public void PreviewCurrentTab()
        {
            Run(PreviewCurrentTabAsync());
        }

        /// <summary>可等待版的开关（selftest 用：不用 SendKeys，直接调公开方法）。</summary>
        public async Task<bool> PreviewCurrentTabAsync()
        {
            if (_previewOpen)
            {
                ClosePreviewPane();
                return true;
            }
            return await OpenPreviewPaneAsync().ConfigureAwait(true);
        }

        /// <summary>
        /// 卡AE：打印当前标签为 A4 —— 取编辑器当前文本（含未保存修改，不读盘）→
        /// 自包含 HTML → Edge --app + 自动 window.print()。不依赖预览面板是否打开。
        /// </summary>
        public bool PrintCurrentTab()
        {
            try
            {
                TabDocument doc = EditorPane == null || EditorPane.Manager == null
                    ? null : EditorPane.Manager.CurrentDocument;
                if (doc == null)
                {
                    SetStatus("打印：没有打开的文档");
                    Log.Info("打印：无当前文档，跳过");
                    return false;
                }

                string markdown = doc.Editor == null ? string.Empty : (doc.Editor.Text ?? string.Empty);
                string title = string.IsNullOrWhiteSpace(doc.BaseHeader) ? "QuickNote" : doc.BaseHeader;
                string noteDir = ResolveNoteDir(doc);
                string dataDir = _config == null ? null : _config.DataDir;
                PrintExportService.PrintResult r =
                    PrintExportService.ExportAndOpen(markdown, title, noteDir, dataDir);

                if (!string.IsNullOrEmpty(r.Error))
                {
                    SetStatus("打印失败：" + r.Error);
                    return false;
                }
                SetStatus(r.EdgeLaunched
                    ? "打印页已生成，已交给 Edge 打开（自动弹打印）"
                    : "打印页已生成，已用默认程序打开");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("打印：异常：" + ex);
                SetStatus("打印失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>面板开着时重新渲染当前标签（切标签 / 保存后调用）。</summary>
        public Task<bool> RefreshPreviewAsync()
        {
            return RenderPreviewAsync();
        }

        private async Task<bool> OpenPreviewPaneAsync()
        {
            try
            {
                // 面板是主窗的一栏，窗口藏在托盘时什么都不显示 —— 先唤醒（批G2 的独立预览窗
                // 可以直接出窗，内嵌之后这一步必须由宿主补上，否则 ctrl+p 看起来没反应）。
                if (!IsVisible) BringToFront();

                // 先给列定宽，再塞控件：WebView2 需要有非零尺寸才会建 HWND
                _previewOpen = true;
                PreviewSplitterColumn.Width = new GridLength(PreviewSplitterWidth);
                PreviewColumn.Width = new GridLength(EffectivePreviewWidth());

                if (_previewPane == null)
                {
                    if (_imageCache == null)
                    {
                        _imageCache = new RemoteImageCache();
                        _imageCache.WebDavHost = HostOf(_config == null ? null : _config.WebDavUrl);
                    }

                    // 卡R §2.1：preview_engine = web 才建 WebView2 宿主；默认 native（MdXaml 留底）
                    IPreviewPane pane;
                    if (_config != null
                        && string.Equals(QuickNoteConfig.NormalizePreviewEngine(_config.PreviewEngine),
                                         "web", StringComparison.Ordinal))
                    {
                        pane = new PreviewPaneWeb(_config);
                        Log.Info("EditorWindow：预览引擎 = web（WebView2 + CSS 主题）");
                    }
                    else
                    {
                        pane = new PreviewPane(_imageCache);
                        // 2026-11-28：配置 previewer_embed=true 时改走 preview.exe 子窗口（无 airspace 缩放问题）
                        pane.UseShellPreviewer = _config != null && _config.PreviewerEmbed;
                    }
                    PreviewHost.Content = pane;
                    _previewPane = pane;
                    Log.Info("EditorWindow：预览面板已创建（懒建，第一次展开）");
                }

                // 让布局跑一轮，Load 事件才会来（WebView2 初始化挂在 Loaded 上）
                await Dispatcher.InvokeAsync(delegate { },
                    System.Windows.Threading.DispatcherPriority.Loaded).Task.ConfigureAwait(true);

                TabDocument current = EditorPane == null || EditorPane.Manager == null
                    ? null : EditorPane.Manager.CurrentDocument;
                AttachLivePreviewEditor(current == null ? null : current.Editor);

                return await RenderPreviewAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error("EditorWindow：展开预览面板失败：" + ex);
                SetStatus("预览失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>卡AF：实时预览防抖固定 150ms（不新增配置键）。</summary>
        public const int LivePreviewDebounceMilliseconds = LivePreviewDebounceMs;

        /// <summary>累计走过的渲染次数（selftest 断言用）。</summary>
        public int PreviewRenderCount { get { return _previewRenderCount; } }

        /// <summary>其中由实时预览驱动（含显式 Flush）的渲染次数（selftest 断言用）。</summary>
        public int LivePreviewRenderCount { get { return _livePreviewRenderCount; } }

        /// <summary>防抖定时器是否在跑（selftest 断言预览关闭后不残留定时器）。</summary>
        public bool LivePreviewTimerActive
        {
            get { return _livePreviewTimer != null && _livePreviewTimer.IsEnabled; }
        }

        private async Task<bool> RenderPreviewAsync()
        {
            if (!_previewOpen || _previewPane == null) return false;

            // 卡AF：显式刷新（打开/切标签/保存）立即渲染，并取消尚未到期的实时防抖。
            if (_previewPane is PreviewPaneWeb)
            {
                CancelLivePreviewTimer();
                _livePreviewDirty = false;
            }

            return await RenderPreviewInternalAsync(false).ConfigureAwait(true);
        }

        private async Task<bool> RenderPreviewInternalAsync(bool live)
        {
            if (!_previewOpen || _previewPane == null) return false;

            // generation：较新的请求会让排队的旧请求直接作废；同时用单飞闸串行化，
            // 确保旧渲染不会晚于新渲染返回并覆盖新画面。
            int requestGen = ++_previewRequestGeneration;
            await _previewRenderGate.WaitAsync().ConfigureAwait(true);
            try
            {
                if (requestGen != _previewRequestGeneration) return true;
                if (!_previewOpen || _previewPane == null) return false;

                IPreviewPane pane = _previewPane;
                TabDocument doc = EditorPane.Manager.CurrentDocument;
                string name = doc == null ? "草稿" : doc.BaseHeader;
                string markdown = doc == null || doc.Editor == null ? string.Empty : doc.Editor.Text;
                string noteDir = ResolveNoteDir(doc);
                // 2026-11-28（③-2）：把文档绝对路径也传给预览 —— 走查看器渲染时直接喂真实文件，
                // 图片相对路径能正常解析、也不需要临时副本。
                string docPath = ResolveDocPath(doc);

                Log.Info("EditorWindow：预览 " + name + "（基准目录=" + (noteDir ?? "<无>")
                         + " 文件=" + (docPath ?? "<无>") + "）");

                try
                {
                    pane.Title = "预览 - " + name;
                    _previewRenderCount++;
                    if (live) _livePreviewRenderCount++;
                    bool ok = await pane.RenderAsync(markdown, noteDir, docPath).ConfigureAwait(true);
                    if (!_previewOpen || !ReferenceEquals(_previewPane, pane)) return false;
                    SetStatus(ok ? "预览：" + name : "预览失败：" + name);
                    return ok;
                }
                catch (Exception ex)
                {
                    Log.Error("EditorWindow：预览失败 " + name + "：" + ex);
                    if (_previewOpen && ReferenceEquals(_previewPane, pane)) SetStatus("预览失败：" + name);
                    return false;
                }
            }
            finally
            {
                _previewRenderGate.Release();
            }
        }

        private void AttachLivePreviewEditor(CodeEditor editor)
        {
            if (ReferenceEquals(_livePreviewEditor, editor)) return;
            if (_livePreviewEditor != null) _livePreviewEditor.TextEdited -= OnLivePreviewEditorTextEdited;
            _livePreviewEditor = editor;
            if (_livePreviewEditor != null) _livePreviewEditor.TextEdited += OnLivePreviewEditorTextEdited;
        }

        private void OnLivePreviewEditorTextEdited(CodeEditor editor)
        {
            try
            {
                if (!_previewOpen || _previewPane == null)
                {
                    CancelLivePreviewTimer();
                    return;
                }
                // 范围：只改 web 预览路径；native MdXaml 兜底路径保持原样。
                if (!(_previewPane is PreviewPaneWeb)) return;
                if (editor == null) return;

                TabDocument doc = EditorPane == null || EditorPane.Manager == null
                    ? null : EditorPane.Manager.CurrentDocument;
                if (doc == null || !ReferenceEquals(doc.Editor, editor)) return;
                if (!ReferenceEquals(_livePreviewEditor, editor)) AttachLivePreviewEditor(editor);

                _livePreviewDirty = true;
                if (_livePreviewRendering) return;   // 渲染进行中：由循环合并最新文本
                ScheduleLivePreviewTimer();
            }
            catch (Exception ex)
            {
                Log.Warn("实时预览：键入调度失败：" + ex.Message);
            }
        }

        private void ScheduleLivePreviewTimer()
        {
            if (_livePreviewTimer == null)
            {
                _livePreviewTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(LivePreviewDebounceMs)
                };
                _livePreviewTimer.Tick += delegate
                {
                    if (_livePreviewTimer != null) _livePreviewTimer.Stop();
                    try
                    {
                        if (!_previewOpen || !(_previewPane is PreviewPaneWeb))
                        {
                            _livePreviewDirty = false;
                            return;
                        }
                        StartLivePreviewLoop();
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("实时预览：定时触发失败：" + ex.Message);
                    }
                };
            }
            _livePreviewTimer.Stop();
            _livePreviewTimer.Start();
        }

        private void CancelLivePreviewTimer()
        {
            if (_livePreviewTimer != null && _livePreviewTimer.IsEnabled) _livePreviewTimer.Stop();
        }

        private Task StartLivePreviewLoop()
        {
            if (_livePreviewRendering && _livePreviewLoopTask != null) return _livePreviewLoopTask;
            _livePreviewLoopTask = RunLivePreviewLoopAsync();
            return _livePreviewLoopTask;
        }

        private async Task RunLivePreviewLoopAsync()
        {
            _livePreviewRendering = true;
            try
            {
                while (_livePreviewDirty && _previewOpen && _previewPane is PreviewPaneWeb)
                {
                    _livePreviewDirty = false;
                    await RenderPreviewInternalAsync(true).ConfigureAwait(true);
                }
            }
            catch (Exception ex)
            {
                Log.Error("实时预览：渲染异常：" + ex);
            }
            finally
            {
                _livePreviewRendering = false;
                _livePreviewLoopTask = null;
                if (_livePreviewDirty && _previewOpen && _previewPane is PreviewPaneWeb)
                {
                    ScheduleLivePreviewTimer();
                }
            }
        }

        /// <summary>
        /// selftest 用：显式跑完一轮实时预览（不等真实时钟，也不依赖 sleep）。
        /// 预览关闭 / 非 web 引擎时返回 false 且不渲染；有在飞渲染时排队合并后等待完成。
        /// </summary>
        public async Task<bool> FlushLivePreviewAsync()
        {
            try
            {
                CancelLivePreviewTimer();
                if (!_previewOpen || _previewPane == null || !(_previewPane is PreviewPaneWeb))
                {
                    _livePreviewDirty = false;
                    return false;
                }
                _livePreviewDirty = true;
                Task loop = _livePreviewRendering ? _livePreviewLoopTask : null;
                if (loop == null) loop = StartLivePreviewLoop();
                if (loop != null) await loop.ConfigureAwait(true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("实时预览：Flush 失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 展开预览时的列宽：用户拖过就用他拖的，否则每次读配置 <c>preview_w</c>
        /// （首次展开因此不再是写死的 420）。下限仍是 <see cref="MinPreviewWidth"/>。
        /// </summary>
        private double EffectivePreviewWidth()
        {
            double width = _previewWidthFromUser
                ? _previewWidth
                : (_config != null && _config.PreviewW > 0 ? _config.PreviewW : DefaultPreviewWidth);
            return Math.Max(MinPreviewWidth, width);
        }

        /// <summary>
        /// 收起预览面板：列宽归 0，并**立刻 Dispose** WebView2（内存纪律，handoff §5）。
        /// 幂等：已经收起时什么也不做。
        /// </summary>
        public void ClosePreviewPane()
        {
            if (!_previewOpen && _previewPane == null) return;

            // 用户拖过的宽度已在 DragCompleted 记住；这里**不**再拿程序设定的列宽回写，
            // 否则配置 preview_w 会被当成"用户宽度"，改配置就再也不生效了。
            _previewOpen = false;
            // 卡AF：关闭预览 = 取消未到期定时器、作废在飞/排队渲染、摘掉编辑器订阅。
            CancelLivePreviewTimer();
            _livePreviewDirty = false;
            _previewRequestGeneration++;
            AttachLivePreviewEditor(null);
            PreviewColumn.Width = new GridLength(0);
            PreviewSplitterColumn.Width = new GridLength(0);

            IPreviewPane pane = _previewPane;
            _previewPane = null;
            PreviewHost.Content = null;
            // 2026-11-28（用户纠正）：宿主也要清干净，并强制一轮布局 + 延后一次 GC，
            // 否则「关掉预览内存还在」（FlowDocument 与 MdXaml 内部缓存要等 GC 才放）。
            try
            {
                PreviewHost.UpdateLayout();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    Native.NativeMemory.TrimWorkingSet();   // 把工作集还给系统，任务管理器里能看到掉回去
                    Log.Info("预览：已回收（force GC + trim working set）");
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { }

            if (pane != null)
            {
                try { pane.Dispose(); }
                catch (Exception ex) { Log.Warn("EditorWindow：释放预览面板异常：" + ex.Message); }
            }

            // 卡S：文案改对 —— 这里释放的是预览宿主（native = PreviewPane，web = PreviewPaneWeb），
            // 不是 WebView2 那个早已不存在的对象。
            Log.Info("EditorWindow：预览面板已收起（预览宿主 " + (pane == null ? "无" : pane.GetType().Name) + " 已释放）");
            SetStatus("预览已收起");
        }

        private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // 内部 Selector 冒泡上来的也走这里，只认 TabControl 自己那一次
            if (!ReferenceEquals(e.Source, EditorPane.TabHost)) return;

            // cardF2：切换标签 → 动态根跟随切换（不必手工打开文件夹）
            RefreshDynamicRoot();

            // 卡K2：悬浮速记窗开着时不换绑，只在标题补「（绑定：xxx）」
            FloatNoteWindow.NotifyMainDocumentChanged(EditorPane.Manager.CurrentDocument);

            // 卡L D5-04：草稿可能刚被编辑过（不再算空态）
            RefreshEmptyState();

            if (!_previewOpen) return;
            TabDocument current = EditorPane == null || EditorPane.Manager == null
                ? null : EditorPane.Manager.CurrentDocument;
            AttachLivePreviewEditor(current == null ? null : current.Editor);
            Run(RenderPreviewAsync());
        }

        /// <summary>Ctrl+S：保存当前标签；面板开着就顺手重渲染（内容变了）。</summary>
        private async Task SaveCurrentAndRefreshPreviewAsync()
        {
            TabDocument doc = EditorPane.Manager.CurrentDocument;
            bool saved = await EditorPane.Manager.SaveCurrentAsync().ConfigureAwait(true);
            if (saved) RefreshDynamicRoot();   // 草稿另存为 → 有了用户路径，根跟着变
            if (saved && _previewOpen) await RenderPreviewAsync().ConfigureAwait(true);
            if (saved)
            {
                SetStatus("已保存：" + (doc == null ? "草稿" : doc.BaseHeader));
                Toast("已保存", doc == null ? string.Empty : doc.BaseHeader);
            }
        }

        /// <summary>当前笔记所在目录（仅本地后端可解析；草稿 / 远端返 null）。</summary>
        /// <summary>当前文档的本地绝对路径（草稿/远端返回 null —— 查看器只能吃本地文件）。</summary>
        private static string ResolveDocPath(TabDocument doc)
        {
            if (doc == null || doc.IsScratch || doc.Store == null || !doc.IsLocal) return null;
            if (string.IsNullOrEmpty(doc.Path)) return null;
            try
            {
                return Path.GetFullPath(Path.Combine(doc.Store.Root, doc.Path.Replace('/', '\\')));
            }
            catch { return null; }
        }

        private static string ResolveNoteDir(TabDocument doc)
        {
            if (doc == null || doc.IsScratch || doc.Store == null || !doc.IsLocal) return null;

            try
            {
                string root = doc.Store.Root;
                string full = Path.GetFullPath(Path.Combine(root, (doc.Path ?? string.Empty).Replace('/', '\\')));
                return Path.GetDirectoryName(full);
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：解析笔记目录失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>从 WebDAV url 里取 host[:port]，供图片改写判断「哪些远端图归我下载」。</summary>
        private static string HostOf(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;

            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return null;
            return uri.Authority;
        }

        /// <summary>
        /// 切换文件树位置。position 取 "left"（默认）或 "right"（大小写不敏感）。
        /// 只换列 + 镜像列宽，不重建控件、不丢选中状态。
        /// </summary>
        public void ApplyTreePosition(string position)
        {
            bool right = string.Equals(position, "right", StringComparison.OrdinalIgnoreCase);

            // 切换前先记住当前实际树宽（用户可能拖过分隔条）；未布局时（ActualWidth=0）沿用上次记录
            if (FileTreePane.ActualWidth > 0) _treeWidth = FileTreePane.ActualWidth;

            Grid.SetColumn(FileTreePane, right ? 1 : 0);
            Grid.SetColumn(EditorPane, right ? 0 : 1);
            // 卡L D5-04：空态提示叠在编辑区上，树换边时必须跟着编辑区走
            if (EmptyStateHint != null) Grid.SetColumn(EmptyStateHint, right ? 0 : 1);
            Grid.SetColumn(PaneSplitter, right ? 1 : 0);
            PaneSplitter.HorizontalAlignment = right ? HorizontalAlignment.Left : HorizontalAlignment.Right;

            _treeOnRight = right;
            ApplyTreeLayout();
            UpdateTreeHandle();

            Log.Info("EditorWindow：文件树位置 = " + (right ? "right" : "left")
                     + "（树列宽 " + _treeWidth.ToString("0") + "）");
        }

        /// <summary>cardF2：动态根上下文（无根 = DynamicRootContext.None）。</summary>
        public DynamicRootContext DynamicRoot
        {
            get { return _dynamicRoot; }
        }

        /// <summary>cardF2：文件树当前是否真的显示（有根 + 用户未隐藏）。</summary>
        public bool TreeVisible
        {
            get
            {
                return FileTreePane != null
                       && FileTreePane.Visibility == Visibility.Visible
                       && TreeColumn != null && TreeColumn.Width.Value > 0;
            }
        }

        /// <summary>cardF2：文件树是否因「当前没有根」而被自动隐藏。</summary>
        public bool TreeHiddenByNoRoot
        {
            get { return _treeHiddenForNoRoot; }
        }

        /// <summary>cardF2：用户是否选择了显示文件树（打开文档回来时按它恢复显示）。</summary>
        public bool TreeUserVisible
        {
            get { return _treeUserVisible; }
        }

        /// <summary>cardF2/cardF4：设置用户偏好（true=显示 / false=隐藏）。三区皆空时仍自动收起。</summary>
        internal void SetTreeVisible(bool visible)
        {
            _treeUserVisible = visible;
            if (!visible) _treeManualOpenEmpty = false;
            ApplyTreeLayout();
        }

        /// <summary>cardF4：三区是否至少有一处内容可看（动态区有根 / 临时区非空 / WebDAV 已配置）。</summary>
        public bool TreeHasContent
        {
            get
            {
                bool hasRoot = _dynamicRoot != null && _dynamicRoot.HasRoot;
                bool hasTemp = FileTreePane != null && FileTreePane.TempZoneNonEmpty;
                bool hasRemote = FileTreePane != null && FileTreePane.HasRemoteZone;
                return hasRoot || hasTemp || hasRemote;
            }
        }

        /// <summary>cardF2/cardF4：切换文件树显示/隐藏（默认 Ctrl+B / 把手 / 可配置热键都走这里）。</summary>
        public void ToggleTreeVisible()
        {
            if (TreeVisible)
            {
                _treeUserVisible = false;
                _treeManualOpenEmpty = false;
            }
            else
            {
                _treeUserVisible = true;
                // 三区皆空时用户手动点开：显示空态提示，而不是被自动收起规则按回去
                _treeManualOpenEmpty = !TreeHasContent;
            }
            ApplyTreeLayout();
            SetStatus(TreeVisible ? "文件树：已显示" : "文件树：已隐藏");
        }

        /// <summary>cardF4：可见把手的点击出口。</summary>
        private void OnTreeHandleClick(object sender, RoutedEventArgs e)
        {
            ToggleTreeVisible();
        }

        /// <summary>
        /// cardF4：把可见把手挪到树面板/编辑区边界上（收起时贴窗口左/右缘）。
        /// 用 Margin.Left 精确对齐，按钮本身始终可见、可点。
        /// </summary>
        private void UpdateTreeHandle()
        {
            if (TreeHandle == null) return;
            double total = MainArea != null && MainArea.ActualWidth > 0 ? MainArea.ActualWidth : ActualWidth;
            const double handleWidth = 10;

            double boundary;
            bool shown = TreeVisible;
            if (!shown)
            {
                boundary = _treeOnRight && total > 0 ? total : 0;
            }
            else if (_treeOnRight)
            {
                double treeCol = EditorColumn != null ? EditorColumn.ActualWidth : _treeWidth;
                if (treeCol <= 0) treeCol = _treeWidth;
                boundary = total > 0 ? total - treeCol : 0;
            }
            else
            {
                double treeCol = TreeColumn != null ? TreeColumn.ActualWidth : _treeWidth;
                if (treeCol <= 0) treeCol = _treeWidth;
                boundary = treeCol;
            }

            // cardF5：把手不再压住分隔条命中区 —— 展开时放在分隔条外侧（编辑区一侧的边界旁），
            // 且只占顶部一小段（XAML VerticalAlignment=Top / Height=26）；收起时仍贴窗口边。
            double left;
            if (!shown)
            {
                left = _treeOnRight && total > 0 ? total - handleWidth : 0;
            }
            else if (_treeOnRight)
            {
                // 分隔条在右置树列左缘（[boundary, boundary+5]），把手放它左边
                left = boundary - handleWidth;
            }
            else
            {
                // 分隔条在左置树列右缘（[boundary-5, boundary]），把手放它右边
                left = boundary;
            }
            if (total > handleWidth)
            {
                if (left < 0) left = 0;
                if (left > total - handleWidth) left = total - handleWidth;
            }
            else if (left < 0)
            {
                left = 0;
            }
            TreeHandle.Margin = new Thickness(left, 0, 0, 0);

            if (TreeHandleGlyph != null)
            {
                TreeHandleGlyph.Text = shown ? (_treeOnRight ? "›" : "‹") : (_treeOnRight ? "‹" : "›");
            }
            TreeHandle.ToolTip = shown ? "隐藏文件树" : "显示文件树";
        }

        /// <summary>cardF5：树列实际宽度（左置看 TreeColumn / 右置看 EditorColumn，双保险取面板实际宽）。</summary>
        private double TreeWidthActual()
        {
            double w = 0;
            if (_treeOnRight && EditorColumn != null) w = EditorColumn.ActualWidth;
            else if (!_treeOnRight && TreeColumn != null) w = TreeColumn.ActualWidth;
            if (FileTreePane != null && FileTreePane.ActualWidth > w) w = FileTreePane.ActualWidth;
            return w;
        }

        /// <summary>cardF5：树列宽下限 160；明显非法（NaN/0/负）回落默认 240。</summary>
        private static double NormalizeTreeWidth(double width)
        {
            if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) return DefaultTreeWidth;
            return Math.Max(MinTreeWidth, width);
        }

        /// <summary>cardF5：按当前主区宽钳制树列宽（上限 = 窗口宽 - 300，至少保留 160）。</summary>
        private double ClampTreeWidth(double width)
        {
            double normalized = NormalizeTreeWidth(width);
            double total = MainArea != null && MainArea.ActualWidth > 0 ? MainArea.ActualWidth : ActualWidth;
            if (total > 0)
            {
                double max = Math.Max(MinTreeWidth, total - TreeWidthEditorReserve);
                if (normalized > max) normalized = max;
            }
            return normalized;
        }

        /// <summary>cardF5：selftest 读当前内存树宽 / 重新按配置恢复树宽。</summary>
        internal double CurrentTreeWidth { get { return _treeWidth; } }

        internal void LoadTreeWidthFromConfig()
        {
            _treeWidth = ClampTreeWidth(NormalizeTreeWidth(_config == null ? DefaultTreeWidth : _config.TreeWidth));
            ApplyTreeLayout();
        }

        /// <summary>
        /// cardF2/cardF4：按「三区是否有内容 + 用户显示偏好」摆两列与分隔条。
        /// 收起时 TreeColumn.Width = 0 **且 MinWidth = 0**（否则 WPF 的 MinWidth 会留一条灰列）；
        /// 展开时恢复 MinWidth = 160。三区皆空自动收起（用户手动点开则显示空态）。
        /// </summary>
        private void ApplyTreeLayout()
        {
            if (TreeColumn == null || EditorColumn == null) return;

            bool hasContent = TreeHasContent;
            bool autoHide = !hasContent && !_treeManualOpenEmpty;
            bool show = _treeUserVisible && !autoHide;
            _treeHiddenForNoRoot = autoHide;

            if (show)
            {
                double treeWidth = ClampTreeWidth(_treeWidth);
                TreeColumn.MinWidth = 160;
                EditorColumn.MinWidth = 0;
                TreeColumn.Width = _treeOnRight
                    ? new GridLength(1, GridUnitType.Star)
                    : new GridLength(treeWidth);
                EditorColumn.Width = _treeOnRight
                    ? new GridLength(treeWidth)
                    : new GridLength(1, GridUnitType.Star);
            }
            else
            {
                // 树收起：编辑器占满整行（树在哪一侧，哪一侧的列宽就是 0；MinWidth 一并归零 → 无残留灰条）
                TreeColumn.MinWidth = 0;
                EditorColumn.MinWidth = 0;
                if (_treeOnRight)
                {
                    TreeColumn.Width = new GridLength(1, GridUnitType.Star);
                    EditorColumn.Width = new GridLength(0);
                }
                else
                {
                    TreeColumn.Width = new GridLength(0);
                    EditorColumn.Width = new GridLength(1, GridUnitType.Star);
                }
            }

            if (PaneSplitter != null) PaneSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (FileTreePane != null) FileTreePane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            UpdateTreeHandle();
        }

        /// <summary>
        /// cardF2：当前激活标签 → 动态根上下文 → 文件树跟随。
        /// 草稿 / 临时标签 / 无后端 = 无根（清空并隐藏文件树，不暴露 data）。
        /// </summary>
        internal void RefreshDynamicRoot()
        {
            try
            {
                TabDocument current = EditorPane == null || EditorPane.Manager == null
                    ? null
                    : EditorPane.Manager.CurrentDocument;
                DynamicRootContext ctx = DynamicRootContext.ForDocument(current);
                _dynamicRoot = ctx ?? DynamicRootContext.None;

                if (EditorPane != null && EditorPane.Manager != null)
                {
                    EditorPane.Manager.RootDirectoryProvider = delegate
                    {
                        DynamicRootContext now = _dynamicRoot;
                        return now == null ? null : now.LocalDirectory;
                    };
                }

                if (FileTreePane != null) FileTreePane.SetDynamicRoot(_dynamicRoot);
                ApplyTreeLayout();
                Log.Info("EditorWindow：动态根 = " + _dynamicRoot.Location
                         + "（hasRoot=" + _dynamicRoot.HasRoot + " treeVisible=" + TreeVisible + "）");
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：刷新动态根失败：" + ex.Message);
            }
        }

        // ---------------------------------------------------------------- 打开（Ctrl+O / 队列 / 树）

        /// <summary>Ctrl+O：选一个本地文件打开。</summary>
        public void OpenFileDialog()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开文件",
                Filter = "Markdown (*.md)|*.md;*.markdown|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };

            bool? picked;
            try
            {
                picked = IsVisible ? dialog.ShowDialog(this) : dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                Log.Error("EditorWindow：打开对话框失败：" + ex);
                return;
            }

            if (picked != true) return;
            OpenPath(dialog.FileName);
        }

        /// <summary>
        /// 打开一条**绝对路径**（外部队列 / 文件关联 / 跨进程 pipe）。路径在本地根下就换算成相对路径，
        /// 否则在文件所在目录临时建一个本地后端 —— 仍然走 IFileStore，不自己写文件 IO。
        ///
        /// 卡I 幂等：同一路径重复投递时**激活已有标签**，不新开。TabManager.OpenAsync 本身会按
        /// 「后端 + 相对路径」查重，但两次投递挤在第一次读盘完成之前时两边都会查不到 ——
        /// 所以这里再压一层 _opening 闸。
        /// </summary>
        /// <summary>
        /// 2026-11-28（方案 1）：按 **store + 相对路径** 打开文件，local / webdav 同一套。
        /// 面板跳 md 用它 —— 传绝对路径给 OpenPath 只适用于本地，远端 md 会被当成本机路径找不到。
        /// </summary>
        /// <summary>
        /// 2026-11-28（④）：只拿到「文件名」时的兜底打开 —— 在本地根范围内按文件名找。
        /// 面板条目没有可解析路径（例如事件 DESCRIPTION 只留了 id 或文件名）时走这条。
        /// 搜索范围 = LocalStore.Root（不跨出笔记根），命中多条时优先完全同名。
        ///
        /// 卡VW：后端换成 <see cref="ILocalNameSearch"/> —— Everything 可用就用它，
        /// 没装 Everything 的用户回落文件枚举（以前这里是「Everything 不可用就直接失败」）。
        /// </summary>
        /// <summary>
        /// cardF3：只拿到「文件名」时的兜底打开 —— 默认范围 = 当前动态根（本地目录）。
        /// 无根时不静默回落全盘 / data 目录，直接提示「请选择搜索范围」。
        /// </summary>
        public void OpenByFileNameAsync(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                Log.Warn("OpenByFileName：文件名为空");
                return;
            }

            string root = null;
            try
            {
                DynamicRootContext ctx = _dynamicRoot;
                if (ctx != null && ctx.HasRoot && ctx.IsLocal) root = ctx.LocalDirectory;
            }
            catch { root = null; }
            Run(OpenByFileNameCoreAsync(fileName, root));
        }

        internal async Task OpenByFileNameCoreAsync(string fileName, string root)
        {
            try
            {
                string name = Path.GetFileName(fileName);
                string pick = await ResolveLocalByNameAsync(name, root).ConfigureAwait(true);
                if (pick == null) return;

                Log.Info("OpenByFileName：打开 " + pick);
                OpenPath(pick);
            }
            catch (Exception ex)
            {
                Log.Error("OpenByFileName 异常：" + ex);
                SetStatus("找不到文件：" + Path.GetFileName(fileName ?? string.Empty) + "（" + ex.Message + "）");
            }
        }

        /// <summary>
        /// 「名字 → 根下的绝对路径」这一段单独拆出来，日历回查与 selftest 共用（也便于断言选了哪个）。
        /// null = 没找到（状态栏已经写过原因）。
        /// </summary>
        internal async Task<string> ResolveLocalByNameAsync(string name, string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                Log.Warn("OpenByFileName：没有当前搜索范围，无法按文件名回查");
                SetStatus(FileSearchService.ScopeRequiredMessage + "：" + name);
                return null;
            }

            ILocalNameSearch search = LocalNameSearch.Create(root);
            IReadOnlyList<string> hits = await search.FindAsync(name, 20, CancellationToken.None)
                .ConfigureAwait(true);

            if (hits == null || hits.Count == 0)
            {
                Log.Warn("OpenByFileName：0 命中 name=" + name + " root=" + root);
                SetStatus("找不到文件：" + name);
                return null;
            }

            // 完全同名优先（同名文件散在多个子目录时别乱挑）
            for (int i = 0; i < hits.Count; i++)
            {
                if (string.Equals(Path.GetFileName(hits[i]), name, StringComparison.OrdinalIgnoreCase)) return hits[i];
            }
            return hits[0];
        }

        public void OpenStorePath(IFileStore store, string relPath)
        {
            if (store == null || string.IsNullOrWhiteSpace(relPath))
            {
                Log.Warn("OpenStorePath：参数为空 store=" + (store == null) + " rel=" + (relPath ?? "<null>"));
                return;
            }

            string rel = relPath.Replace('\\', '/').TrimStart('/');
            string name = Path.GetFileName(rel);
            string key = store.Root + "|" + rel;

            Log.Info("EditorWindow：OpenStorePath store=" + store.Root + " rel=" + rel);
            Run(TrackedOpenAsync(store, rel, name, key));
        }

        public void OpenPath(string fullPath)
        {
            // 卡K1 §2：入口与每个出口都打固定 reason —— 用户报「第二次双击没反应」而日志里
            // 只有「壳：投递」一行，说明链路在某处静默返回。先有日志再改代码。
            Log.Info("EditorWindow：OpenPath reason=enter path=" + (fullPath ?? "<null>")
                     + " loaded=" + IsLoaded + " visible=" + IsVisible);

            if (string.IsNullOrWhiteSpace(fullPath))
            {
                Log.Info("EditorWindow：OpenPath reason=blank");
                return;
            }

            string key;
            try { key = Path.GetFullPath(fullPath); }
            catch { key = fullPath; }

            lock (_pendingOpenGate)
            {
                if (!_opening.Add(key))
                {
                    Log.Info("EditorWindow：OpenPath reason=opening-dup path=" + key);
                    return;
                }
            }

            bool tracked = true;   // 交给异步任务后由它释放；同步分支自己释放
            try
            {
                string full;
                try { full = Path.GetFullPath(fullPath); }
                catch { full = fullPath; }

                string relative;
                if (TryMakeRelative(full, _config.LocalStore, out relative))
                {
                    TabDocument existing = EditorPane.Manager.FindByPath(_config.LocalStore, relative);
                    if (existing != null)
                    {
                        EditorPane.Manager.Select(existing);
                        SetStatus("已切换到：" + existing.BaseHeader);
                        Log.Info("EditorWindow：OpenPath reason=relative-existing tab=" + existing.BaseHeader
                                 + " path=" + full);
                        return;
                    }

                    tracked = false;
                    Log.Info("EditorWindow：OpenPath reason=dispatched store=local rel=" + relative);
                    Run(TrackedOpenAsync(_config.LocalStore, relative, Path.GetFileName(full), key));
                    return;
                }

                if (!File.Exists(full))
                {
                    SetStatus("无法打开（文件不存在）：" + full);
                    Log.Warn("EditorWindow：OpenPath reason=not-exist path=" + full);
                    return;
                }

                string dir = Path.GetDirectoryName(full);
                if (string.IsNullOrEmpty(dir))
                {
                    SetStatus("无法打开（路径异常）：" + full);
                    Log.Warn("EditorWindow：OpenPath reason=dir-invalid path=" + full);
                    return;
                }

                var adhoc = new FileStoreFactory().CreateLocal(dir);
                string name = Path.GetFileName(full);
                TabDocument opened = EditorPane.Manager.FindByPath(adhoc, name);
                if (opened != null)
                {
                    EditorPane.Manager.Select(opened);
                    SetStatus("已切换到：" + opened.BaseHeader);
                    Log.Info("EditorWindow：OpenPath reason=adhoc-existing tab=" + opened.BaseHeader
                             + " path=" + full);
                    return;
                }

                tracked = false;
                Log.Info("EditorWindow：OpenPath reason=dispatched store=adhoc dir=" + dir + " name=" + name);
                Run(TrackedOpenAsync(adhoc, name, name, key));
            }
            catch (Exception ex)
            {
                Log.Error("EditorWindow：OpenPath reason=error path=" + fullPath + "：" + ex);
                SetStatus("打开失败：" + fullPath + "（" + ex.Message + "）");
            }
            finally
            {
                if (tracked) ReleaseOpening(key);
            }
        }

        private async Task<TabDocument> TrackedOpenAsync(IFileStore store, string path, string name, string key)
        {
            Log.Info("EditorWindow：TrackedOpen reason=start path=" + path
                     + " root=" + (store == null ? "<null>" : store.Root));
            try
            {
                TabDocument doc = await OpenDocumentAsync(store, path, name).ConfigureAwait(true);
                if (doc == null)
                {
                    Log.Warn("EditorWindow：TrackedOpen reason=null-store path=" + path
                             + "（OpenDocumentAsync 返回空，未建标签）");
                }
                else
                {
                    Log.Info("EditorWindow：TrackedOpen reason=done tab=" + doc.BaseHeader
                             + " path=" + path + " tabs=" + EditorPane.Manager.Documents.Count);
                }
                return doc;
            }
            catch (Exception ex)
            {
                Log.Error("EditorWindow：TrackedOpen reason=error path=" + path + "：" + ex);
                throw;
            }
            finally
            {
                ReleaseOpening(key);
                Log.Info("EditorWindow：TrackedOpen reason=released path=" + path);
            }
        }

        private void ReleaseOpening(string key)
        {
            lock (_pendingOpenGate) { _opening.Remove(key); }
        }

        /// <summary>
        /// 卡I 外部投递入口：窗口还没 Loaded 就先压待处理队列（Loaded 时统一消费），
        /// 已 Loaded 则直接开。只能在 UI 线程调用。
        /// </summary>
        public void OpenPathDeferred(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return;

            if (!IsLoaded)
            {
                lock (_pendingOpenGate) { _pendingOpens.Add(fullPath); }
                Log.Info("EditorWindow：窗口未 Loaded，路径先入待处理队列（" + fullPath + "）");
                return;
            }

            OpenPath(fullPath);
        }

        /// <summary>待处理路径条数（selftest / 诊断）。</summary>
        public int PendingOpenCount
        {
            get { lock (_pendingOpenGate) { return _pendingOpens.Count; } }
        }

        /// <summary>消费待处理路径（Loaded 时自动调；selftest 手动调）。</summary>
        public void FlushPendingOpens()
        {
            string[] pending;
            lock (_pendingOpenGate)
            {
                if (_pendingOpens.Count == 0) return;
                pending = _pendingOpens.ToArray();
                _pendingOpens.Clear();
            }

            Log.Info("EditorWindow：消费待处理路径 " + pending.Length + " 条");
            for (int i = 0; i < pending.Length; i++) OpenPath(pending[i]);
        }

        /// <summary>打开一个文件到标签页（树双击 / 队列 / selftest 共用）。</summary>
        public async Task<TabDocument> OpenDocumentAsync(IFileStore store, string path, string displayName = null)
        {
            if (store == null)
            {
                // 卡K1 §2：这里原来是**静默 return null**，外部投递链路一旦拿到空 store 就完全
                // 无声无息 —— 用户看到的就是「双击没反应」。至少要在日志里留下证据。
                Log.Warn("EditorWindow：OpenDocumentAsync store == null，放弃打开 path=" + path);
                return null;
            }

            try
            {
                var doc = await EditorPane.Manager.OpenAsync(store, path, displayName).ConfigureAwait(true);
                RefreshDynamicRoot();
                SetStatus("已打开：" + doc.BaseHeader);
                Log.Info("EditorWindow：打开 " + doc.FullLocation);
                // 卡K1 §3：用户报「外围留白是打开文件后才有的」——复现前提就是先打开一个文件
                LogWindowGeometry("open");
                return doc;
            }
            catch (Exception ex)
            {
                Log.Error("EditorWindow：打开失败 " + path + "：" + ex);
                SetStatus("打开失败：" + path + "（" + ex.Message + "）");

                if (!EditorPane.Manager.SuppressPrompts)
                {
                    MessageBox.Show(this, "打开失败：\n" + path + "\n\n" + ex.Message,
                        "QuickNote", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return null;
            }
        }

        /// <summary>卡U §2.3：让「临时」根跟上当前状态（标签增删 / 存档变化后调用，失败不影响主流程）。</summary>
        internal void RefreshTempTree()
        {
            try
            {
                if (FileTreePane != null) FileTreePane.RebuildTempRoot();
                ApplyTreeLayout();   // cardF4：临时区增删会影响“三区是否有内容”的自动收起判断
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：刷新临时根失败：" + ex.Message);
            }
        }

        /// <summary>Ctrl+N：新建临时标签（Header = 未命名N，Ctrl+S 走另存；退出时落 __unsaved_*）。</summary>
        public void NewScratchTab()
        {
            EditorPane.Manager.NewScratch();
        }

        /// <summary>
        /// B1+B2 的启动恢复：先建永久草稿（读 <c>__scratch.md</c>），再回收 <c>__unsaved_*</c>。
        /// 两者都不删磁盘文件（回收的文件等下次真退出按新状态重写）。
        /// </summary>
        public void RestoreStartupContents()
        {
            string draft = string.Empty;
            try { draft = EditorPane.Manager.ReadScratchFile(); }
            catch (Exception ex) { Log.Warn("EditorWindow：读草稿失败：" + ex.Message); }

            EditorPane.Manager.NewDraft(draft);
            if (!string.IsNullOrEmpty(draft))
            {
                Log.Info("EditorWindow：草稿已恢复（" + draft.Length + " 字符）");
            }

            int restored = 0;
            try { restored = EditorPane.Manager.RestoreUnsavedTabs(); }
            catch (Exception ex) { Log.Warn("EditorWindow：回收未保存标签失败：" + ex.Message); }

            if (restored > 0)
            {
                SetStatus("已恢复 " + restored + " 个未保存的临时标签");
                Log.Info("EditorWindow：已恢复 " + restored + " 个未保存标签");
            }

            // 卡AC §2.3：上次非正常退出（session.lock 还在）⇒ 把 dirty 快照恢复成「上次会话未保存」
            int recovered = 0;
            try
            {
                if (EditorPane.Manager.AutosaveEnabled) recovered = EditorPane.Manager.RecoverAutosaveAfterCrash();
            }
            catch (Exception ex) { Log.Warn("EditorWindow：自动快照恢复失败：" + ex.Message); }

            if (recovered > 0)
            {
                SetStatus("已恢复 " + recovered + " 个上次会话未保存的文件");
                Log.Info("EditorWindow：从自动快照恢复 " + recovered + " 个标签");
                RefreshTempTree();
            }

            // 2026-11-28（用户纠正）：py 版行为 = 开软件**固定显示草稿**。
            // 回收临时标签会把选中项挪走，这里收尾再选回草稿。
            EditorPane.Manager.SelectDraft();
        }

        /// <summary>
        /// 卡AC：autosave 的 TTL / 总量清理（构造时、恢复之前跑，避免把过期快照恢复出来）。
        /// 自检模式跳过 —— 不碰真实 <c>data\autosave</c>。
        /// </summary>
        private void PruneAutosave(int ttlDays)
        {
            if (SelfTestMode) return;

            try
            {
                int removed = EditorPane.Manager.Autosave.Prune(ttlDays <= 0 ? 7 : ttlDays, DateTime.Now);
                if (removed > 0)
                {
                    Log.Info("EditorWindow：自动快照清理 " + removed + " 条（TTL=" + ttlDays + " 天）");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：自动快照清理失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 卡AC：写会话锁 —— 它在 ⇒ 下次启动认定「上次非正常退出」，据此恢复 dirty 快照。
        /// 正常退出在 <see cref="FlushExitStateCore"/> 末尾删掉它。
        /// </summary>
        private void BeginAutosaveSession()
        {
            if (SelfTestMode) return;

            try
            {
                if (EditorPane.Manager.AutosaveEnabled) EditorPane.Manager.Autosave.BeginSession();
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：写 session.lock 失败：" + ex.Message);
            }
        }

        /// <summary>
        /// B3：启动时的 temp_cache TTL 清理（构造后、FileTreePane.Configure 之前调用）。
        /// 清理后必须把 temp_cache 写回配置，否则下次启动又回来。
        /// </summary>
        private void PruneExpiredTempCache()
        {
            if (SelfTestMode) return;

            try
            {
                int removed = _config.PruneExpiredTempEntries(DateTime.Now);
                if (removed <= 0) return;

                bool written = _config.SaveTempCache();
                Log.Info("EditorWindow：temp_cache 清理 " + removed + " 条（TTL=" + _config.TempTtlDays
                         + " 天，写回=" + written + "）");
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：temp_cache 清理失败：" + ex.Message);
            }
        }

        // ---------------------------------------------------------------- 卡L D5-04 空态提示

        /// <summary>空态引导当前是否可见（selftest 断言用）。</summary>
        internal bool EmptyStateVisible
        {
            get { return EmptyStateHint != null && EmptyStateHint.Visibility == Visibility.Visible; }
        }

        /// <summary>空态引导的文案（selftest 断言三个入口都在）。</summary>
        internal string EmptyStateText
        {
            get { return EmptyStateHint == null ? string.Empty : (EmptyStateHint.Text ?? string.Empty); }
        }

        /// <summary>
        /// 刷新空态引导：标签数 == 0，或只剩一个**未编辑的空草稿**时显示。
        /// 纯提示（IsHitTestVisible=False），不拦事件、不改 Ctrl+N。
        /// </summary>
        public void RefreshEmptyState()
        {
            if (EmptyStateHint == null) return;

            bool show = false;
            try
            {
                var docs = EditorPane.Manager.Documents;
                if (docs.Count == 0)
                {
                    show = true;
                }
                else if (docs.Count == 1)
                {
                    TabDocument only = docs[0];
                    show = only != null && only.IsDraft && only.Editor != null
                           && !only.Editor.IsDirty
                           && string.IsNullOrWhiteSpace(only.Editor.Text);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：刷新空态失败：" + ex.Message);
            }

            EmptyStateHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- 卡L D6-06 / D6-13 / D8-10

        /// <summary>
        /// 卡L D6-06 / D15-04：文件树右键「设为追加目标」的落点 ——
        /// 写进 <c>append_targets</c>（同名更新、不重复）并立即落盘；下一次追加就用得上。
        /// </summary>
        public bool SetAppendTargetFromTree(string name, string type, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                SetStatus("设为追加目标失败：路径为空");
                return false;
            }

            bool added = _config.AddOrUpdateAppendTarget(name, type, path);
            bool written = _config.SaveAppendTargets();

            int count = _config.AppendTargets == null ? 0 : _config.AppendTargets.Count;
            string display = string.IsNullOrWhiteSpace(name) ? path : name;
            SetStatus((added ? "已设为追加目标：" : "已更新追加目标：") + display
                      + "（" + (string.Equals(type, "webdav", StringComparison.OrdinalIgnoreCase) ? "远端" : "本地")
                      + "，共 " + count + " 个）");
            Log.Info("EditorWindow：追加目标 " + (added ? "新增" : "更新") + " " + display
                     + " type=" + type + " path=" + path + " 写回=" + written);
            return written;
        }

        /// <summary>卡L D6-13：树右键「删除缓存记录」→ 同步 temp_cache 并写回配置文件。</summary>
        public bool DeleteTempCacheRecord(string tempKey)
        {
            bool removed = _config.RemoveTempEntry(tempKey);
            bool written = removed && _config.SaveTempCache();

            SetStatus(removed
                ? (written ? "已删除缓存记录：" + tempKey + "（已写回配置）" : "已删除缓存记录：" + tempKey + "（写配置失败）")
                : "缓存记录不存在：" + tempKey);
            Log.Info("EditorWindow：删除缓存记录 " + tempKey + " removed=" + removed + " written=" + written);
            return removed && written;
        }

        /// <summary>
        /// 卡L D8-10：启动恢复时，把**有效**（TTL 清理后剩下的）temp_cache 条目建成灰色标签。
        /// 文件读不到就不建（不抛异常，不让启动挂）。
        /// </summary>
        internal int RestoreTempEntryTabs()
        {
            // 与 PruneExpiredTempCache 同一口径：自检模式不碰真实 temp_cache / 真实临时文件
            if (SelfTestMode) return 0;
            return RestoreTempEntryTabs(_config);
        }

        /// <summary>
        /// 卡L D8-10：用指定配置恢复临时缓存标签（自检传临时配置，避免污染真实 data\）。
        /// </summary>
        internal int RestoreTempEntryTabs(QuickNoteConfig cfg)
        {
            if (cfg == null) return 0;

            try
            {
                string tempDir = Path.Combine(cfg.DataDir, "notes");
                int n = EditorPane.Manager.RestoreTempTabs(cfg.TempEntries, tempDir);
                if (n > 0)
                {
                    SetStatus("已恢复 " + n + " 个临时缓存标签");
                    Log.Info("EditorWindow：temp_cache 恢复出 " + n + " 个灰色标签");
                }
                RefreshEmptyState();
                return n;
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：恢复临时缓存标签失败：" + ex.Message);
                return 0;
            }
        }

        /// <summary>卡U §2.2：退出汇总询问的出口（自检注入，避免真弹框；null = 走 MessageBox）。</summary>
        internal Func<string, MessageBoxResult> ExitPromptOverride { get; set; }

        /// <summary>
        /// B1+B2 的真退出落盘。只在真关闭（<see cref="RequestClose"/> / 托盘「退出」/ 进程收尾）时调；
        /// 点 × 走 <see cref="OnClosing"/> 的 Hide 分支，不会到这里。
        ///
        /// 卡U §2.2：返回 false = 用户在「本地/远端有未保存改动」那一步选了**取消**，
        /// 此时**一个字节都没写**，调用方必须中止退出（不关窗、不 Shutdown）。
        /// </summary>
        public bool FlushExitState()
        {
            if (_exitFlushed || SelfTestMode) return true;
            if (!FlushExitStateCore(true)) return false;
            _exitFlushed = true;
            return true;
        }

        /// <summary>
        /// 自检用：跳过 SelfTestMode / 幂等守卫，直接跑一次退出分流（可以反复跑，用来看「取消」路径）。
        /// 不写窗口几何 —— 自检用的是真实配置，不该因为一次退出演练改动用户配置。
        /// </summary>
        internal bool FlushExitStateForTest()
        {
            return FlushExitStateCore(false);
        }

        /// <summary>
        /// 卡U §2.2 的三步分流。顺序是契约，不许反：
        ///   ① 先问本地 / 远端（有则汇总一次；取消 ⇒ 立刻返回 false，**不落任何盘**）
        ///   ② 再静默落临时标签（__unsaved_*.md，不弹框）
        ///   ③ 最后落草稿（__scratch.md）
        ///   ④ 卡AC：删 session.lock（正常退出的标记）
        /// </summary>
        private bool FlushExitStateCore(bool captureGeometry)
        {
            // 卡J D1-07：顺手把窗口几何写回配置（下次启动按 margin=40 钳屏用）
            if (captureGeometry) CaptureWindowGeometry();

            TabManager manager = EditorPane == null ? null : EditorPane.Manager;
            if (manager == null) return true;

            // ---- ① 本地 / 远端：有未保存改动就先问 ----
            var dirtyFiles = new List<TabDocument>();
            foreach (TabDocument doc in manager.Documents)
            {
                if (doc == null || doc.Editor == null) continue;
                TabKind kind = doc.Kind;
                if (kind != TabKind.Local && kind != TabKind.Remote) continue;   // 草稿 / 临时走 ②③
                if (!doc.Editor.IsDirty) continue;
                dirtyFiles.Add(doc);
            }

            if (dirtyFiles.Count > 0)
            {
                var list = new StringBuilder();
                foreach (TabDocument doc in dirtyFiles)
                {
                    list.Append("· ").Append(doc.BaseHeader).Append('\n');
                    list.Append("  ").Append(doc.FullLocation).Append('\n');
                }

                string message = "以下 " + dirtyFiles.Count + " 个文件有未保存改动，退出前保存吗？\n\n"
                                 + list + "\n是 = 保存后退出\n否 = 丢弃改动退出\n取消 = 不退出";
                MessageBoxResult answer = ConfirmExit(message);

                if (answer == MessageBoxResult.Cancel)
                {
                    SetStatus("已取消退出：仍有未保存的文件");
                    Log.Info("EditorWindow：退出询问选了「取消」，未写任何盘（" + dirtyFiles.Count + " 个脏文件）");
                    return false;
                }

                if (answer == MessageBoxResult.Yes)
                {
                    int failed = 0;
                    foreach (TabDocument doc in dirtyFiles)
                    {
                        if (!manager.SaveOnExit(doc)) failed++;
                    }
                    Log.Info("EditorWindow：退出前保存 " + (dirtyFiles.Count - failed) + "/" + dirtyFiles.Count + " 个文件");
                }
                else
                {
                    Log.Info("EditorWindow：退出时丢弃 " + dirtyFiles.Count + " 个文件的改动（用户选「否」）");
                }
            }

            // ---- ② 临时标签：静默落 __unsaved_*.md，绝不弹框 ----
            int unsaved = 0;
            try
            {
                unsaved = manager.SaveUnsavedOnExit();
                if (unsaved > 0) SetStatus("已自动存档 " + unsaved + " 个临时标签");
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：退出落临时标签失败：" + ex.Message);
                SetStatus("临时标签自动存档失败：" + ex.Message);
            }

            // ---- ③ 草稿：最后落 __scratch.md ----
            bool draft = false;
            try
            {
                draft = manager.FlushDraft();
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：退出落草稿失败：" + ex.Message);
                SetStatus("草稿落盘失败：" + ex.Message);
            }

            if (draft || unsaved > 0)
            {
                Log.Info("EditorWindow：退出落盘（草稿=" + draft + " 未保存标签=" + unsaved + "）");
            }

            // ---- ④ 卡AC：正常退出 ⇒ 删 session.lock ----
            // 它还在 = 下次启动认为上次是崩溃，会把 dirty 快照恢复出来（正常退出不该出现这种情况）。
            try
            {
                if (manager.AutosaveEnabled) manager.Autosave.EndSession();
            }
            catch (Exception ex)
            {
                Log.Warn("EditorWindow：删 session.lock 失败：" + ex.Message);
            }

            return true;
        }

        /// <summary>退出汇总询问：自检注入优先，否则真 MessageBox（YesNoCancel）。</summary>
        private MessageBoxResult ConfirmExit(string message)
        {
            var hook = ExitPromptOverride;
            if (hook != null)
            {
                try { return hook(message); }
                catch (Exception ex)
                {
                    Log.Warn("EditorWindow：退出询问委托异常（按取消处理）：" + ex.Message);
                    return MessageBoxResult.Cancel;
                }
            }

            try
            {
                return MessageBox.Show(this, message, "QuickNote", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            }
            catch (Exception ex)
            {
                // 窗口还没显示（自检 / 收尾阶段）时 MessageBox 需要 owner 可见
                Log.Warn("EditorWindow：退出询问弹框失败，按取消处理：" + ex.Message);
                return MessageBoxResult.Cancel;
            }
        }

        /// <summary>
        /// 卡J D4-04：菜单「退出」与托盘「退出」共用的**真退出**入口。
        /// 顺序固定：落盘（FlushExitState）→ 关窗（RequestClose，OnClosed 兜底再落一次）→
        /// Application.Shutdown（触发 App.Exit → AppShell.Dispose 撤托盘图标）。
        ///
        /// 卡U §2.2：落盘那一步被用户「取消」时**整条链中止**，窗口不关、进程不退。
        ///
        /// 窗口的 × 不走这里 —— <see cref="OnClosing"/> 里仍然是「隐藏到托盘」，语义别混。
        /// </summary>
        public void RequestApplicationExit()
        {
            // 自检模式：只验路由，不真关窗、不退进程（否则后续批次全废）
            Action injected = ShutdownForTest;
            if (injected != null)
            {
                try { injected(); }
                catch (Exception ex) { Log.Warn("退出：自检 Shutdown 桩异常：" + ex.Message); }
                return;
            }

            if (!FlushExitState())
            {
                Log.Info("退出：用户取消，收尾链中止");
                return;
            }

            string error;
            RunExitSequence(null, RequestClose, ShutdownApplication, out error);
            if (error != null) Log.Error("退出：" + error);
        }

        /// <summary>自检用：非 null 时 <see cref="RequestApplicationExit"/> 只调它（不关窗、不退出）。</summary>
        internal static Action ShutdownForTest;

        /// <summary>
        /// 退出收尾链的可断言版本（卡J D4-04）：三步都做成委托，自检能数调用次数与顺序。
        /// 任一环节异常都不阻断后续（落盘失败也必须能退出）。
        /// </summary>
        internal static bool RunExitSequence(Action flush, Action close, Action shutdown, out string error)
        {
            error = null;

            try { if (flush != null) flush(); }
            catch (Exception ex) { Log.Warn("退出：落盘失败（继续退出）：" + ex.Message); }

            try { if (close != null) close(); }
            catch (Exception ex) { Log.Warn("退出：关窗失败（继续退出）：" + ex.Message); }

            try
            {
                if (shutdown != null) shutdown();
                Log.Info("退出：收尾链完成（落盘 → 关窗 → Shutdown）");
                return true;
            }
            catch (Exception ex)
            {
                error = "Shutdown 失败：" + ex.Message;
                return false;
            }
        }

        private static void ShutdownApplication()
        {
            System.Windows.Application app = System.Windows.Application.Current;
            if (app != null) app.Shutdown();
        }

        /// <summary>菜单命令集（selftest 用它直接触发「退出」，不模拟鼠标）。</summary>
        internal MenuCommands Menu
        {
            get { return _commands; }
        }

        private static bool TryMakeRelative(string fullPath, IFileStore store, out string relative)
        {
            relative = null;
            if (store == null || string.IsNullOrEmpty(store.Root)) return false;
            if (!Path.IsPathRooted(store.Root)) return false;

            string root;
            try { root = Path.GetFullPath(store.Root).TrimEnd('\\', '/'); }
            catch { return false; }

            string full;
            try { full = Path.GetFullPath(fullPath); }
            catch { return false; }

            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;

            string tail = full.Substring(root.Length).TrimStart('\\', '/');
            if (tail.Length == 0) return false;

            relative = tail.Replace('\\', '/');
            return true;
        }

        /// <summary>真关闭（托盘「退出」/进程收尾用）。用户点窗口 × 只会隐藏，见 OnClosing。</summary>
        public void RequestClose()
        {
            if (_closed) return;
            _closed = true;
            _allowClose = true;
            Close();
        }

        /// <summary>托盘常驻：点 × 只隐藏窗口，App 不退出（ShutdownMode=OnExplicitShutdown）。</summary>
        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                Hide();
                Log.Info("EditorWindow：隐藏（托盘仍常驻）");
                return;
            }
            _closed = true;
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            // B1+B2：真关闭才落盘（点 × 走 OnClosing 的 Hide 分支，不会走到这里）
            FlushExitState();

            try { ClosePreviewPane(); } catch { }
            try { if (_openQueue != null) _openQueue.Dispose(); } catch { }
            base.OnClosed(e);
        }

        // ---------------------------------------------------------------- 工具栏（批J）

        /// <summary>
        /// 折叠 FileTreePane 自带的「新建文件 / 新建目录 / 刷新」头（它在批C 就存在）。
        /// 全局工具栏已经提供同样三个动作，两排并排观感很差；这里只改 Visibility，
        /// 不触碰 Views/FileTreePane.* 的源码与行为（树、右键菜单、公开方法都不变）。
        /// </summary>
        private void HideRedundantTreeHeader()
        {
            try
            {
                var grid = FileTreePane.Content as Grid;
                if (grid == null || grid.Children.Count < 2) return;

                var header = grid.Children[0] as UIElement;
                if (header == null) return;

                header.Visibility = Visibility.Collapsed;
                Log.Info("批J：已折叠文件树自带的按钮头（全局工具栏接管）");
            }
            catch (Exception ex)
            {
                // 结构变了就退回显示、不影响功能
                Log.Warn("批J：折叠文件树按钮头失败：" + ex.Message);
            }
        }

        private void OnNewFileClick(object sender, RoutedEventArgs e) { CreateInLocalRoot(false); }

        private void OnNewFolderClick(object sender, RoutedEventArgs e) { CreateInLocalRoot(true); }

        private void OnRefreshClick(object sender, RoutedEventArgs e) { Run(RefreshTreeAsync()); }

        /// <summary>cardF2：新建文件 / 目录 —— 有根时落到动态根目录；无根时禁用并 Toast「没有根」。</summary>
        private void CreateInLocalRoot(bool directory)
        {
            DynamicRootContext ctx = _dynamicRoot;
            FileTreeNode root = FileTreePane == null ? null : FileTreePane.DynamicRootNode;
            if (ctx == null || !ctx.HasRoot || root == null || root.Store == null)
            {
                SetStatus("没有根，无法新建");
                Toast("无法新建", "当前文档没有所在文件夹");
                return;
            }

            string name = PromptText(
                directory ? "新建目录" : "新建文件",
                directory ? "目录名" : "文件名（含扩展名）",
                directory ? "新建目录" : "未命名.md");
            if (string.IsNullOrWhiteSpace(name)) return;

            if (directory) Run(CreateDirectoryAsync(root, name.Trim()));
            else Run(CreateFileAndOpenAsync(root, name.Trim()));
        }

        private async Task CreateFileAndOpenAsync(FileTreeNode dir, string name)
        {
            bool created = await FileTreePane.CreateFileAsync(dir, name).ConfigureAwait(true);
            if (!created)
            {
                Toast("新建文件失败", name);
                return;
            }

            try
            {
                string path = CombinePath(dir.Path, name);
                await OpenDocumentAsync(dir.Store, path, name).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error("工具栏：新建后打开失败 " + name + "：" + ex);
            }

            Toast("已新建文件", name);
        }

        private async Task CreateDirectoryAsync(FileTreeNode dir, string name)
        {
            bool created = await FileTreePane.CreateDirectoryAsync(dir, name).ConfigureAwait(true);
            Toast(created ? "已新建目录" : "新建目录失败", name);
        }

        /// <summary>
        /// 2026-11-28：「绑定到日期」——日期 + 日历 + 模式写进 md 的 front matter（只改文件头，正文不动）。
        /// 面板按 qn-date 归到那一天，不再靠文件名猜日期。
        /// </summary>
        private async Task BindMdToDateAsync(IFileStore store, string path, string name)
        {
            if (store == null || string.IsNullOrWhiteSpace(path)) return;

            var dialog = new Window
            {
                Title = "绑定到日期 — " + (name ?? path),
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            var grid = new Grid { Margin = new Thickness(16) };
            for (int r = 0; r < 3; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var datePicker = new DatePicker { SelectedDate = DateTime.Today, Margin = new Thickness(0, 0, 0, 8) };
            var calBox = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
            // 2026-12-01：下拉显示「日历名（id）」而不是裸 id；默认选中设置里的默认日历。
            // 名字来源 = CalDAV ListCalendarsAsync（和面板同一条链路）；拉不到就退回裸 id，不阻断绑定。
            var calIds = new List<string> { string.Empty };   // 与 calBox 项一一对应，索引 0 = 不绑日历
            calBox.Items.Add("（只绑日期，不绑日历）");

            Dictionary<string, string> calNames = await TryGetCalendarNamesAsync().ConfigureAwait(true);
            if (_config.CalDavSyncIds != null)
            {
                foreach (string id in _config.CalDavSyncIds)
                {
                    string nm;
                    string text = calNames.TryGetValue(id, out nm) && !string.IsNullOrWhiteSpace(nm)
                        ? nm + "（" + id + "）"
                        : id;
                    calBox.Items.Add(text);
                    calIds.Add(id);
                }
            }

            int selIndex = 0;
            string defCal = (_config.CalDavDefaultId ?? string.Empty).Trim();
            if (defCal.Length > 0)
            {
                int k = calIds.IndexOf(defCal);
                if (k > 0) selIndex = k;
            }
            if (selIndex == 0 && calBox.Items.Count > 1) selIndex = 1;
            calBox.SelectedIndex = selIndex;

            var ok = new Button { Content = "写入", Width = 88, Height = 32, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "取消", Width = 88, Height = 32, IsCancel = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            // 2026-12-01：删掉「模式」下拉 —— 它从来没生效过（Write 的第 4 参数一直传 null，
            // 事件一律按 event 写、md 也只记日期与日历），留着只会让人以为能选。
            AddSettingRow(grid, 0, "日期", datePicker);
            AddSettingRow(grid, 1, "日历", calBox);
            Grid.SetRow(buttons, 2);
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
            dialog.Content = grid;

            bool wrote = false;
            ok.Click += delegate { wrote = true; dialog.Close(); };
            dialog.ShowDialog();
            if (!wrote) return;

            DateTime when = datePicker.SelectedDate ?? DateTime.Today;
            string dateText = when.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            // 显示文本是「名字（id）」，真正写进 front matter / 建事件的是纯 id
            string calendar = calBox.SelectedIndex > 0 && calBox.SelectedIndex < calIds.Count
                ? calIds[calBox.SelectedIndex]
                : string.Empty;

            try
            {
                string text = await store.ReadTextAsync(path).ConfigureAwait(true);
                // 2026-11-28：绑定时把事件真的写进日历（模型：一个日历事件 + 一个 md 链接）
                string eventUid = null;
                if (!string.IsNullOrEmpty(calendar))
                {
                    eventUid = await TryCreateCalendarEventAsync(calendar, dateText, text, path).ConfigureAwait(true);
                }
                string updated = MdFrontMatter.Write(text, dateText, calendar, null, eventUid);
                await store.WriteTextAsync(path, updated).ConfigureAwait(true);

                var doc = EditorPane.Manager.CurrentDocument;
                if (doc != null && doc.Editor != null && string.Equals(doc.Path, path, StringComparison.OrdinalIgnoreCase))
                    doc.Editor.SetTextFromExternal(updated);

                SetStatus("已绑定到 " + dateText + (calendar.Length > 0 ? " / " + calendar : ""));
                Toast("已绑定", dateText + (calendar.Length > 0 ? " · " + calendar : ""));
                Log.Info("绑定到日期：" + path + " date=" + dateText + " cal=" + (calendar.Length > 0 ? calendar : "-"));
            }
            catch (Exception ex)
            {
                Log.Error("绑定到日期失败：" + ex);
                Toast("绑定失败", ex.Message);
            }
        }

        /// <summary>
        /// 2026-12-01：日历 id → 显示名，给「绑定到日期」下拉用。
        /// 拉不到返回空表（调用方退回裸 id，不阻断绑定）；5s 上限，避免群晖慢响应卡住对话框
        /// （列日历实测约 2.4s）。
        /// </summary>
        private async Task<Dictionary<string, string>> TryGetCalendarNamesAsync()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                string url = (_config.CalDavUrl ?? string.Empty).Trim();
                string user = (_config.CalDavUser ?? string.Empty).Trim();
                string password = _config.CalDavPassword ?? string.Empty;
                if (url.Length == 0 || user.Length == 0 || password.Length == 0)
                {
                    url = (_config.WebDavUrl ?? string.Empty).Trim();
                    user = (_config.WebDavUser ?? string.Empty).Trim();
                    password = _config.WebDavPassword ?? string.Empty;
                }
                if (url.Length == 0 || user.Length == 0 || password.Length == 0) return map;

                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    CalDavService.ICalendarService cal =
                        new CalDavService.CalDavServiceFactory().Create(url, user, password);
                    IReadOnlyList<CalDavService.CalendarInfo> list =
                        await cal.ListCalendarsAsync(cts.Token).ConfigureAwait(true);
                    if (list != null)
                    {
                        foreach (CalDavService.CalendarInfo ci in list)
                        {
                            if (!string.IsNullOrWhiteSpace(ci.Id)) map[ci.Id] = ci.DisplayName ?? string.Empty;
                        }
                    }
                }
                Log.Info("绑定到日期：取到 " + map.Count + " 个日历名");
            }
            catch (Exception ex)
            {
                Log.Warn("绑定到日期：取日历名失败，下拉回退显示 id：" + ex.Message);
            }
            return map;
        }

        /// <summary>
        /// 绑定日期时把事件写进 CalDAV（全天事件，summary = md 标题，DESCRIPTION = md 路径）。
        /// 返回事件 uid；失败返回 null 并留日志（不阻断 md 写入）。
        /// </summary>
        private async Task<string> TryCreateCalendarEventAsync(string calendarId, string dateText, string mdText, string mdPath)
        {
            try
            {
                string url = (_config.CalDavUrl ?? string.Empty).Trim();
                string user = (_config.CalDavUser ?? string.Empty).Trim();
                string password = _config.CalDavPassword ?? string.Empty;
                bool own = url.Length > 0 && user.Length > 0 && password.Length > 0;
                if (!own)
                {
                    url = (_config.WebDavUrl ?? string.Empty).Trim();
                    user = (_config.WebDavUser ?? string.Empty).Trim();
                    password = _config.WebDavPassword ?? string.Empty;
                }
                if (url.Length == 0 || user.Length == 0 || password.Length == 0)
                {
                    Log.Warn("绑定到日期：CalDAV 三键不全，跳过建事件（cal=" + calendarId + "）");
                    return null;
                }

                DateTime when;
                if (!DateTime.TryParse(dateText, out when)) when = DateTime.Today;
                var start = new DateTimeOffset(when.Year, when.Month, when.Day, 0, 0, 0, TimeSpan.FromHours(8));

                string summary = FirstLineTitle(mdText);
                if (string.IsNullOrWhiteSpace(summary)) summary = System.IO.Path.GetFileNameWithoutExtension(mdPath ?? "速记");

                Log.Info("绑定到日期：准备建事件 cal=" + calendarId + " date=" + dateText
                         + " summary=" + summary + " url=" + url + " own=" + own);

                CalDavService.ICalendarService cal = new CalDavService.CalDavServiceFactory().Create(url, user, password);
                var dto = new CalDavService.CalendarEventDto
                {
                    Summary = summary,
                    Start = start,
                    End = start.AddDays(1),
                    IsAllDay = true,
                    Description = EventDescriptionFor(mdPath)
                };
                string uid = await cal.CreateEventAsync(calendarId, dto).ConfigureAwait(true);
                Log.Info("绑定到日期：日历事件已建 uid=" + uid + " cal=" + calendarId);
                return uid;
            }
            catch (Exception ex)
            {
                Log.Error("绑定到日期：建日历事件失败 cal=" + calendarId + "：" + ex);
                return null;
            }
        }

        /// <summary>
        /// 卡Q：写进日历事件的 DESCRIPTION。
        ///   规则：md 在 store 里的**相对路径**能拼出绝对链接 ⇒ 写完整 URL（手机只能读事件详情，
        ///   相对路径点不开）；拼不出来（没配 webdav / base，或拿到的是本机绝对路径）⇒ 退回老的
        ///   <c>QuickNote md: &lt;path&gt;</c>，保证 PC 端点开不退化。
        /// 链接一律经 <see cref="PanelApiBridge.EventUrlFor"/>（与 bindings.json 的 dav.url 同一个构造点）。
        /// </summary>
        private string EventDescriptionFor(string mdPath)
        {
            string rel = (mdPath ?? string.Empty).Replace('\\', '/').Trim();
            while (rel.StartsWith("/", StringComparison.Ordinal)) rel = rel.Substring(1);

            bool storeRelative = rel.Length > 0
                                 && (rel.Length < 2 || rel[1] != ':')      // 不是 C:/...
                                 && rel.IndexOf("://", StringComparison.Ordinal) < 0;

            if (storeRelative)
            {
                string link = PanelApiBridge.EventUrlFor(_config, rel);
                if (!string.IsNullOrEmpty(link)) return link;
            }

            return "QuickNote md: " + (mdPath ?? string.Empty);
        }

        /// <summary>取 markdown 第一个非空行当标题（去掉 # 前缀）。</summary>
        private static string FirstLineTitle(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim().TrimStart('#').Trim();
                if (line.Length == 0) continue;
                if (line == "---") continue;
                if (line.StartsWith("qn-", StringComparison.OrdinalIgnoreCase)) continue;
                return line.Length > 60 ? line.Substring(0, 60) : line;
            }
            return string.Empty;
        }
        private static void AddSettingRow(Grid grid, int row, string label, FrameworkElement control)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 8) };
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 0);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(text);
            grid.Children.Add(control);
        }
        private async Task RefreshTreeAsync()
        {
            if (_dynamicRoot == null || !_dynamicRoot.HasRoot)
            {
                Toast("无法刷新", "当前没有根");
                return;
            }

            try
            {
                int count = await FileTreePane.LoadDynamicRootAsync().ConfigureAwait(true);
                SetStatus("文件树已刷新（" + count + " 项）");
                Toast("已刷新", count + " 个条目");
            }
            catch (Exception ex)
            {
                Log.Error("工具栏：刷新文件树失败：" + ex);
                Toast("刷新失败", ex.Message);
            }
        }

        /// <summary>
        /// 极简输入框（新建文件/目录用）。不引 WinForms 的 InputBox：它会拉进
        /// System.Windows.Forms 的模态消息泵，在 WebView2 常驻的进程里容易和 WPF 抢焦点。
        /// </summary>
        private string PromptText(string title, string label, string initial)
        {
            var dialog = new Window
            {
                Title = title,
                Width = 380,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = IsVisible
                    ? WindowStartupLocation.CenterOwner
                    : WindowStartupLocation.CenterScreen,
                Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xF9, 0xFB)),
                FontFamily = FontFamily,
                UseLayoutRounding = true
            };
            if (IsVisible) dialog.Owner = this;

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8) });

            var box = new TextBox
            {
                Text = initial ?? string.Empty,
                Height = 28,
                Padding = new Thickness(4, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            panel.Children.Add(box);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            var ok = new Button
            {
                Content = "确定", Width = 84, Height = 28,
                IsDefault = true, Margin = new Thickness(0, 0, 8, 0)
            };
            var cancel = new Button { Content = "取消", Width = 84, Height = 28, IsCancel = true };
            ok.Click += delegate { dialog.DialogResult = true; };
            row.Children.Add(ok);
            row.Children.Add(cancel);
            panel.Children.Add(row);

            dialog.Content = panel;
            dialog.Loaded += delegate { box.Focus(); box.SelectAll(); };

            bool? result = dialog.ShowDialog();
            return result == true ? (box.Text ?? string.Empty).Trim() : null;
        }

        private static string CombinePath(string left, string right)
        {
            string a = (left ?? string.Empty).Replace('\\', '/').Trim('/');
            string b = (right ?? string.Empty).Replace('\\', '/').Trim('/');
            if (a.Length == 0) return b;
            if (b.Length == 0) return a;
            return a + "/" + b;
        }

        // ---------------------------------------------------------------- 菜单 Click 转发

        private void OnOpenFileClick(object sender, RoutedEventArgs e) { OpenFileDialog(); }

        private void OnSettingsClick(object sender, RoutedEventArgs e) { OpenSettings(); }

        /// <summary>
        /// 打开设置窗（域 17，模态）。保存成功后：字号/换行/树位置立即生效；
        /// 热键按「下次启动生效」处理 —— 不在运行中重新注册，避免旧键没注销导致新键静默失败。
        /// </summary>
        public void OpenSettings()
        {
            var win = new SettingsWindow(_config);
            win.Saved += delegate
            {
                try { ApplyFontSize(_config.FontSize); }
                catch (Exception ex) { Log.Warn("设置：应用字号失败：" + ex.Message); }

                try
                {
                    if (WrapItem.IsChecked != _config.WordWrap) WrapItem.IsChecked = _config.WordWrap;
                    else ApplyWordWrap(_config.WordWrap);
                }
                catch (Exception ex) { Log.Warn("设置：应用换行失败：" + ex.Message); }

                try { ApplyTreePosition(_config.TreePosition); }
                catch (Exception ex) { Log.Warn("设置：应用树位置失败：" + ex.Message); }

                // 2026-11-28：预览 / 悬浮 / 查找 三条窗口级快捷键按新配置重建（改键即时生效）
                try { RebuildWindowHotkeys(); }
                catch (Exception ex) { Log.Warn("设置：重建窗口级快捷键失败：" + ex.Message); }

                // 卡F：行为开关（md_autocomplete / draft_calc / preview_h）保存后立即生效
                try { ApplyBehaviorConfig(); }
                catch (Exception ex) { Log.Warn("设置：应用行为开关失败：" + ex.Message); }

                // HANDOFF C：主题即时生效（不必重启）。QM_THEME 存在时 UiTheme 会拒绝覆盖，只记日志。
                bool themeApplied = true;
                try { themeApplied = UiTheme.ApplyFromConfig(_config.Theme); }
                catch (Exception ex) { Log.Warn("设置：应用主题失败：" + ex.Message); themeApplied = false; }

                // 2026-11-28：设置里改了 WebDAV / 本地根后，文件树必须按**新后端**重建，
                // 否则树里还是旧 store —— 表现就是「配置对了但目录刷不出来」（用户报的就是这个）。
                try
                {
                    PruneExpiredTempCache();
                    // cardF4：WebDAV / 本地根改完要重建 store 与三区（远端树按新配置显示/隐藏）
                    _config.RebuildBackends();
                    FileTreePane.Configure(_config.LocalStore, _config.RemoteStore, _config.TempEntries);
                    RefreshDynamicRoot();
                    SetStatus("文件树已按新配置重建");
                }
                catch (Exception ex) { Log.Warn("设置：重建文件树失败：" + ex.Message); }

                // 深色下的 legacy acrylic 底色要重刷（不然窗口发灰白）
                try { RefreshAcrylicForTheme(); }
                catch (Exception ex) { Log.Warn("设置：重刷 Acrylic 失败：" + ex.Message); }

                string extra = themeApplied ? "" : "（主题被 QM_THEME 环境变量接管）";
                SetStatus("设置已保存" + extra);
                Toast("设置已保存", "字号 / 换行 / 树位置 / 主题已生效" + extra
                                    + "；软件呈现需重启");
            };

            try
            {
                // 卡F6：主窗可见且非最小化才挂 Owner；隐藏/最小化/从未显示时设置窗独立显示
                // （不设 Owner、进任务栏、屏幕居中），主窗的可见性/窗口状态/激活状态一个都不变。
                bool attachOwner = IsVisible && WindowState != WindowState.Minimized;
                if (attachOwner)
                {
                    win.Owner = this;
                }
                else
                {
                    win.ShowInTaskbar = true;
                    win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }

                // 卡F6：设置窗自己置前并激活（不再借道 BringToFront 唤醒主窗）
                win.Loaded += delegate
                {
                    try
                    {
                        win.Activate();
                        string outcome = ForceForegroundWindow(win);
                        Log.Info("设置：设置窗置前 outcome=" + outcome
                                 + " owner=" + (win.Owner != null ? "main" : "null")
                                 + " taskbar=" + win.ShowInTaskbar);
                    }
                    catch (Exception ex) { Log.Warn("设置：设置窗置前失败：" + ex.Message); }
                };

                ShowSettingsWithHotkeysPaused(win);
            }
            catch (Exception ex)
            {
                Log.Error("设置：打开设置窗失败：" + ex);
                SetStatus("设置窗口打开失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 卡L D17-09：设置窗打开期间暂停全局热键（录热键时摘录小窗仍可能盖上来）。
        /// 恢复走**双保险**：<c>Closed</c> 事件先到就恢复；异常/直接关窗则由 finally 兜底，
        /// 两条路径共用一次性闸门，绝不会 Resume 两次。
        /// </summary>
        private void ShowSettingsWithHotkeysPaused(SettingsWindow win)
        {
            IHotkeyService hotkeys = Hotkeys;
            if (hotkeys == null) hotkeys = AppShell.CurrentHotkeys;

            bool suspended = false;
            bool resumed = false;

            Action resume = delegate
            {
                if (resumed || !suspended) return;
                resumed = true;
                try
                {
                    hotkeys.Resume();
                    Log.Info("设置：已恢复全局热键");
                }
                catch (Exception ex)
                {
                    Log.Warn("设置：恢复热键失败：" + ex.Message);
                }
            };

            if (hotkeys != null)
            {
                try
                {
                    hotkeys.Suspend();
                    suspended = true;
                    Log.Info("设置：已暂停全局热键（设置窗打开期间）");
                }
                catch (Exception ex)
                {
                    Log.Warn("设置：暂停热键失败（继续打开设置窗）：" + ex.Message);
                }
            }

            win.Closed += delegate { resume(); };
            try
            {
                var hook = SettingsDialogForTest;
                if (hook != null) hook(win);
                else win.ShowDialog();
            }
            finally
            {
                resume();
            }
        }

        private void OnExitClick(object sender, RoutedEventArgs e) { _commands.Exit(); }

        private void OnPreviewClick(object sender, RoutedEventArgs e) { PreviewCurrentTab(); }

        private void OnPrintClick(object sender, RoutedEventArgs e) { PrintCurrentTab(); }

        /// <summary>
        /// 卡AA：工具栏「日记」。取今天 → 确保 <c>&lt;journal_dir&gt;/&lt;YYYY-MM-DD&gt;.md</c> 存在
        /// （存在则原样复用，mtime 不变）→ 用主窗打开。幂等，可反复点。
        /// </summary>
        private async void OnTodayDiaryClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await OpenTodayDiaryAsync(DateTime.Today).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error("日记：打开失败 " + ex);
                SetStatus("日记：打开失败（详见日志）");
            }
        }

        /// <summary>
        /// 卡AA：确保这一天的日记 md 存在并打开。未配置日记目录 ⇒ 返回 null（只提示，不落盘）。
        /// selftest 也走这条路（换一份临时配置即可断言「建/复用」）。
        /// </summary>
        internal async Task<DailyNoteResult> OpenTodayDiaryAsync(DateTime day)
        {
            DailyNoteResult note = await DailyNoteService.EnsureForConfigAsync(_config, day).ConfigureAwait(true);
            if (note == null)
            {
                SetStatus("日记：未启用（设置 → 连接 → 日记目录 填绝对目录）");
                Log.Warn("日记：未配置（journal_dir 为空 / store 不可用），不写任何文件");
                return null;
            }

            OpenStorePath(note.Store, note.Path);
            SetStatus((note.Created ? "已新建日记：" : "已打开日记：") + note.Path);
            Log.Info("日记：" + (note.Created ? "新建" : "复用") + " " + note.Path
                     + " backend=" + note.Backend);
            return note;
        }

        /// <summary>卡H：「视图 → 置顶」——Ctrl+Shift+T 让位给速记窗后，置顶能力保留在这里。</summary>
        private void OnTopmostClick(object sender, RoutedEventArgs e) { ToggleTopmost(); }

        private void OnAboutClick(object sender, RoutedEventArgs e) { _commands.About(); }

        private void OnWrapChecked(object sender, RoutedEventArgs e) { _commands.ToggleWordWrap(true); }

        private void OnWrapUnchecked(object sender, RoutedEventArgs e) { _commands.ToggleWordWrap(false); }

        // ---------------------------------------------------------------- 内部

        private static void Run(Task task)
        {
            if (task == null) return;
            task.ContinueWith(
                t => Log.Error("EditorWindow：异步操作失败：" + t.Exception),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        // ---- 2026-11-28：窗口级快捷键（按配置重建） ----------------------------
        private readonly List<InputBinding> _windowHotkeyBindings = new List<InputBinding>();

        // WPF 的 KeyGesture **不允许** Shift+字母/数字（"对 KeyGesture 尚不支持 Shift+F 键和修改者组合"），
        // 但用户配置里合法（RegisterHotKey 支持）。这类键改用 PreviewKeyDown 手动匹配，别静默丢。
        private readonly List<Tuple<ModifierKeys, Key, Action, string>> _windowHotkeyFallbacks
            = new List<Tuple<ModifierKeys, Key, Action, string>>();

        /// <summary>
        /// 按配置重建「预览 / 悬浮速记 / 文件树」三条窗口级快捷键。
        /// 复用自己的 HotkeySpec 解析（mods+vk）→ KeyGesture；设置保存后调用即可生效
        /// （WPF 没有“改单条 Gesture”的接口，只能摘旧的再挂新的）。
        /// </summary>
        internal void RebuildWindowHotkeys()
        {
            foreach (InputBinding binding in _windowHotkeyBindings) InputBindings.Remove(binding);
            _windowHotkeyBindings.Clear();
            _windowHotkeyFallbacks.Clear();

            AddWindowHotkey(_config == null ? null : _config.PreviewHotkey, "预览", PreviewCurrentTab);
            AddWindowHotkey(_config == null ? null : _config.FloatHotkey, "悬浮速记", delegate { OpenFloatNoteWindow(); });
            // cardF4：树面板开关快捷键由 tree_hotkey 驱动（默认 ctrl+b；留空 = 禁用）
            AddWindowHotkey(_config == null ? null : _config.TreeHotkey, "文件树", ToggleTreeVisible);

            Log.Info("主窗：窗口级快捷键已按配置重建（预览=" + Describe(_config == null ? null : _config.PreviewHotkey)
                     + " 悬浮=" + Describe(_config == null ? null : _config.FloatHotkey)
                     + " 文件树=" + Describe(_config == null ? null : _config.TreeHotkey) + "）");
        }

        /// <summary>
        /// 窗口级快捷键条数（selftest：cardF4 起应恒为 3 —— 预览 / 悬浮速记 / 文件树）。
        /// KeyBinding 装不下的组合落在兜底表里，两条路径都算。
        /// </summary>
        internal int WindowHotkeyCount
        {
            get { return _windowHotkeyBindings.Count + _windowHotkeyFallbacks.Count; }
        }

        private static string Describe(string spec)
        {
            return string.IsNullOrWhiteSpace(spec) ? "<默认>" : spec.Trim();
        }

        /// <summary>挂一条窗口级快捷键；spec 为空/非法时记 Warn 并跳过（菜单点击仍可用）。</summary>
        private void AddWindowHotkey(string spec, string label, Action action)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(spec))
                {
                    // 留空 = 该窗口级快捷键禁用（cardF4：tree_hotkey 明确支持留空禁用）
                    Log.Info("主窗：窗口级快捷键「" + label + "」留空 = 禁用，本条不挂");
                    return;
                }

                HotkeySpec parsed;
                string error = null;
                if (!HotkeySpec.TryParse(spec, out parsed, out error))
                {
                    Log.Warn("主窗：窗口级快捷键「" + label + "」配置无效（" + (error ?? "空") + "），本条不挂");
                    return;
                }

                ModifierKeys mods = ModifierKeys.None;
                if ((parsed.Modifiers & HotkeySpec.MOD_CONTROL) != 0) mods |= ModifierKeys.Control;
                if ((parsed.Modifiers & HotkeySpec.MOD_ALT) != 0) mods |= ModifierKeys.Alt;
                if ((parsed.Modifiers & HotkeySpec.MOD_SHIFT) != 0) mods |= ModifierKeys.Shift;
                if ((parsed.Modifiers & HotkeySpec.MOD_WIN) != 0) mods |= ModifierKeys.Windows;

                Key key = KeyInterop.KeyFromVirtualKey((int)parsed.Vk);
                if (key == Key.None) { Log.Warn("主窗：窗口级快捷键「" + label + "」解析出的键无效：" + spec); return; }

                try
                {
                    var binding = new KeyBinding(new ActionCommand(action), key, mods);
                    InputBindings.Add(binding);
                    _windowHotkeyBindings.Add(binding);
                }
                catch (ArgumentException)
                {
                    // Shift+字母这类 KeyGesture 表达不了组合：改由 PreviewKeyDown 兜底匹配
                    _windowHotkeyFallbacks.Add(Tuple.Create(mods, key, action, label));
                    Log.Info("主窗：窗口级快捷键「" + label + "」用 PreviewKeyDown 兜底（KeyGesture 不支持该组合）：" + spec);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("主窗：挂窗口级快捷键「" + label + "」失败：" + ex.Message);
            }
        }

        /// <summary>最小 ICommand 包装：只为让 KeyBinding 能挂到上面，没有 CanExecute 逻辑。</summary>
        private sealed class ActionCommand : ICommand
        {
            private readonly Action _action;

            public ActionCommand(Action action) { _action = action; }

            public event EventHandler CanExecuteChanged { add { } remove { } }

            public bool CanExecute(object parameter) { return true; }

            public void Execute(object parameter) { _action(); }
        }
    }

    /// <summary>
    /// 配置（域 17：规格书 §1 的 21 个字段全表）。
    ///
    /// 读取仍用**最小 JSON 读取器**：只认 `"key": "value"`、数字/布尔、`"key": {...}` 与
    /// `"key": [{...}]`，读不到就走默认值，绝不因为配置格式细节把启动搞挂（配置坏了也要能开窗口修）。
    /// 写入由 <see cref="SaveTo"/> 负责：UTF-8 无 BOM、缩进 2、`\n` 换行，键序与 §1 表一致。
    ///
    /// 字段口径：
    ///   · `local_root` 为旧配置兼容键：空 ⇒ LocalRoot 仍回退 data/notes（仅取 store 兼容旧相对子目录），
    ///     但 LocalRootRaw 保持空；cardF3 起 local_root 不再是必须项，本地保存/日记/日历/追加都不依赖它；
    ///   · `webdav` 的四个键独立保存，url + root 齐全才建 RemoteStore；
    ///   · `font_size` 是 C# 侧为了「字号立即生效」补的编辑偏好（py 版无此键，JSON 里多一个键不影响兼容）。
    ///   · `panel_hotkey` 同为 C# 侧扩展（py 版没有面板热键）：默认 ctrl+alt+c，**留空 = 禁用**（不是回落默认）。
    /// </summary>
    public sealed partial class QuickNoteConfig
    {
        private static readonly Regex TempEntryPattern =
            new Regex("\"([^\"\\\\]+)\"\\s*:\\s*\\{([^}]*)\\}", RegexOptions.Compiled);

        /// <summary>§1 的 21 个字段名（设置窗与 selftest 共用这一份口径）。</summary>
        public static readonly string[] SpecFieldKeys =
        {
            "local_root", "webdav", "append_targets", "append_target", "template",
            "hotkey", "wake_hotkey", "preview_hotkey", "float_hotkey",
            "toast_append", "autostart", "preview_w", "preview_h", "register_md",
            "word_wrap", "md_autocomplete", "draft_calc", "tree_position",
            "float_alpha", "temp_ttl_days", "temp_cache"
        };

        /// <summary>
        /// C# 侧扩展字段总表（不在规格书 §1 的 21 字段里，py 版没有）：
        /// <c>font_size</c>（块1 编辑器字号）、<c>panel_hotkey</c>（批L 日历面板热键）、
        /// <c>software_render</c> / <c>theme</c>（批M 软件呈现 / 主题）。
        /// 不去动 <see cref="SpecFieldKeys"/> —— 既有 selftest 断言 fields=21 不许改数值。
        /// 2026-11-27 补：原先只登记了后两个，漏了 font_size 与 panel_hotkey（本表是扩展字段的
        /// 唯一登记处，漏登不算功能 bug，但字段审计会数错）。
        /// </summary>
        public static readonly string[] ExtraFieldKeys =
        {
            "font_size", "panel_hotkey", "software_render", "theme",
            // 2026-11-29：日记自己的模板（一天一页的骨架），与追加模板 template 语义不同，不共用配置键。
            "diary_template",
            // 卡J（D1-07）：窗口几何。四个键都存在才按它恢复位置，缺一个就用 XAML 的居中默认。
            "window_x", "window_y", "window_w", "window_h",
            // 卡VW：search_hotkey 已退役（读得进、写得出、不再注册热键；只留兼容）。
            "search_hotkey",
            // 卡K1 §3：Tier==0 时自动切软件呈现（默认 true；写 false 关闭）。
            "auto_software_render",
            // 卡P：日历 ↔ md 面板后端。journal_dir 空 = 默认不启用（零影响）；journal_source 预留 caldav。
            // 卡P2：命名口径（event/day）与正文口径（note/body），默认值 = 卡P 现状。
            // 卡P3：落盘后端（local/webdav），默认 local = 卡P/P2 现状。
            // 卡T：日历层（none/local/caldav）与它在日历侧用的日历 id；缺键 = none = 卡P/P3 现状。
            // 卡N：本机日历库放哪（calendar_location=local/webdav）与相对目录（calendar_dir）；
            //      缺键 = local/calendar，与「本机 ICS 为主」的终态一致。
            "journal_dir", "journal_source", "journal_naming", "journal_body", "journal_backend",
            "calendar_backend", "calendar_id", "calendar_location", "calendar_dir",
            // 卡Q：写进日历事件 DESCRIPTION 的绝对链接前缀（空 = 按 webdav.public_url → webdav.url → 外网常量推导）
            "calendar_link_base",
            // 卡R：预览引擎 / 预览主题 / 标签配色开关（字段实体在 Services\QuickNoteConfig.Preview.cs）
            "preview_engine", "preview_theme", "tab_color_by_kind",
            // 卡AB：配置备份/还原（一个嵌套节，与 webdav / caldav / temp_cache 同级）
            "backup",
            // cardF4：文件树面板开关窗口级快捷键（默认 ctrl+b；留空 = 禁用）
            "tree_hotkey",
            // cardF5：文件树侧栏宽度（像素，默认 240；拖动分隔条后写回）
            "tree_width"
        };

        public string ConfigPath { get; private set; }

        /// <summary>
        /// 数据目录 = 配置所在目录（默认 <c>&lt;exe目录&gt;\data</c>）。
        /// B1/B2 的 __scratch.md / __unsaved_* 与 B3 的临时区 <c>data\notes</c> 都以它为根。
        /// </summary>
        public string DataDir
        {
            get
            {
                string dir = null;
                try { dir = Path.GetDirectoryName(ConfigPath ?? string.Empty); }
                catch { dir = null; }
                if (string.IsNullOrEmpty(dir)) dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                return dir;
            }
        }
        /// <summary>local_root 解析后的绝对路径（空配置时是 data/notes）。</summary>
        public string LocalRoot { get; private set; }
        /// <summary>local_root 的原始文本（空 = 未配置）。设置窗显示这个。</summary>
        public string LocalRootRaw { get; set; }

        /// <summary>WebDAV 根 URL（预览图片靠它判断「哪些远端图归我下载」）。未配置为空串。</summary>
        public string WebDavUrl { get; set; }
        public string WebDavUser { get; set; }
        public string WebDavPassword { get; set; }
        public string WebDavRoot { get; set; }

        /// <summary>
        /// 卡Q：WebDAV 的**公开入口**（手机/外网可达）。只在配置里手写 <c>webdav.public_url</c> 时存在，
        /// 用于推导写进日历事件的绝对链接前缀（优先于 <see cref="WebDavUrl"/>）。未配置为空串。
        /// </summary>
        public string WebDavPublicUrl { get; set; }

        /// <summary>
        /// 卡Q：写进日历事件 DESCRIPTION 的绝对链接前缀（缺省空 = 按 webdav.public_url → webdav.url → 外网常量推导）。
        /// 例：<c>https://cdn.sirenyp.cn:5055/Webdavmini/Notes</c>（含 dav 根）。
        /// </summary>
        public string CalendarLinkBase { get; set; }

        public IFileStore LocalStore { get; private set; }
        public IFileStore RemoteStore { get; private set; }
        public List<TempCacheItem> TempEntries { get; private set; }
        /// <summary>temp_cache 的原始 JSON 对象块（设置窗不编辑，保存时原样写回）。</summary>
        public string TempCacheRaw { get; set; }

        /// <summary>追加摘录的候选目标（配置缺失时至少含一个默认目标）。</summary>
        public List<AppendTarget> AppendTargets { get; set; }

        /// <summary>
        /// 卡L D17-03：配置里的 <c>append_targets</c> 不是数组（写成了对象/字符串/数字）时为 true。
        /// 此时 <see cref="AppendTargets"/> 被重置为空数组，且**不补默认目标**。
        /// </summary>
        public bool AppendTargetsReset { get; private set; }

        /// <summary>
        /// 卡L D17-03：读取时被显式跳过的废弃键（目前只有 <c>append_dir</c>）。
        /// </summary>
        public List<string> SkippedDeprecatedKeys { get; private set; }
        /// <summary>上次用过的追加目标（配置里 append_target；无则 null）。</summary>
        public AppendTarget AppendTarget { get; set; }
        /// <summary>追加模板（默认值与 py 版 DEFAULT_TEMPLATE 逐字一致）。</summary>
        public string Template { get; set; }
        /// <summary>
        /// 日记模板（<c>diary_template</c>）：一天一页的骨架，**与追加模板 <see cref="Template"/> 语义不同**，
        /// 缺省 = <see cref="AppendService.DefaultDiaryTemplate"/>（日期标题 + 章节），不复用追加模板。
        /// </summary>
        public string DiaryTemplate { get; set; }
        /// <summary>摘录热键（默认 ctrl+alt+q）。</summary>
        public string Hotkey { get; set; }
        public string WakeHotkey { get; set; }
        public string PreviewHotkey { get; set; }
        public string FloatHotkey { get; set; }
        /// <summary>日历面板热键（C# 侧扩展，默认 ctrl+alt+c；**空串 = 禁用该热键**）。</summary>
        public string PanelHotkey { get; set; }

        /// <summary>cardF4：文件树面板开关窗口级热键（默认 ctrl+b；**空串 = 禁用**）。</summary>
        public string TreeHotkey { get; set; }

        /// <summary>
        /// 文件搜索热键（卡K1 §1，默认 ctrl+shift+f）。与 panel_hotkey 相反：缺键 / 空串 / 非法值
        /// 一律回落默认（搜索必须有入口，不能被配置清空成哑键）。
        /// </summary>
        public string SearchHotkey { get; set; }

        public bool ToastAppend { get; set; }
        public bool Autostart { get; set; }
        public int PreviewW { get; set; }
        public int PreviewH { get; set; }
        public bool RegisterMd { get; set; }
        public bool WordWrap { get; set; }
        public bool MdAutocomplete { get; set; }
        public bool DraftCalc { get; set; }
        public string TreePosition { get; set; }
        /// <summary>cardF5：文件树侧栏宽度（px，默认 240；clamp [160, 窗口宽-300]）。</summary>
        public int TreeWidth { get; set; }
        /// <summary>
        /// 悬浮速记窗的背景不透明度（0.1~1.0，默认 0.88）。
        /// 卡H 语义：只给 <see cref="FloatNoteWindow"/> 算 <c>#AARRGGBB</c> 的 AA 字节
        /// （<c>round(α × 255)</c>）；主窗置顶**不再**消费它，也不再改任何 alpha。
        /// </summary>
        public double FloatAlpha { get; set; }
        public int TempTtlDays { get; set; }

        /// <summary>编辑区字号（C# 侧扩展；默认 14，与 AvalonEdit 默认一致）。</summary>
        public double FontSize { get; set; }

        /// <summary>
        /// 禁用硬件加速（软件呈现）。C# 侧扩展：默认 false = 与以前一样走硬件呈现。
        /// 启动时由 <see cref="Program"/> 用 <see cref="StartupOptions.PeekSoftwareRender"/> 轻量读这个键，
        /// 与 --software-render / QN_SOFTWARE_RENDER 并列成为第三条触发源（改后需重启生效）。
        /// </summary>
        public bool SoftwareRender { get; set; }

        /// <summary>
        /// 2026-11-28：预览是否用 previewer（外部 Go 进程）当壳。
        /// false（默认）= 内嵌 WebView2；true = preview.exe --embed-hwnd 子窗口（无 airspace 缩放问题）。
        /// </summary>
        public bool PreviewerEmbed { get; set; }

        /// <summary>
        /// 卡K1 §3：Tier==0 时是否自动切软件呈现（默认 true）。
        /// 只由 <see cref="Program"/> 用 <see cref="StartupOptions.PeekAutoSoftwareRender"/> 轻量读取；
        /// 设置窗不改它（保持「排障开关」的定位，写在配置文件里即可）。
        /// </summary>
        public bool AutoSoftwareRender { get; set; }

        /// <summary>
        /// 主题：<c>light</c> / <c>dark</c> / <c>system</c>（C# 侧扩展，默认 light）。
        /// 优先级：QM_THEME 环境变量 &gt; 本字段 &gt; light（见 <see cref="UiTheme"/>）。
        /// </summary>
        public string Theme { get; set; }

        /// <summary>
        /// 卡P：md 日志目录（相对本地根；空 = 面板后端不启用）。
        /// 空串是**默认值**，不是「未配置的错误」—— 本卡对既有行为零影响就靠这一条。
        /// </summary>
        public string JournalDir { get; set; }

        /// <summary>
        /// 卡P：面板事件源。<c>md</c>（本卡实现）= 扫 journal_dir 下的 md；
        /// <c>caldav</c> 是架构 A 的预留位，现在选了只会返回「未实现」。
        /// </summary>
        public string JournalSource { get; set; }

        /// <summary>
        /// 卡AA：<b>已废弃</b>。日记恒为一天一个 <c>&lt;date&gt;.md</c>，这个键不再影响任何行为，
        /// 保留只为旧配置文件不报错（读到 <c>event</c> 时打一条 WARN）。默认值与写回值都是 <c>day</c>。
        /// </summary>
        public string JournalNaming { get; set; }

        /// <summary>
        /// 卡AA：<b>已废弃</b>。日记正文恒为「标题行 + config.template 渲染结果」，
        /// 这个键不再影响任何行为，保留只为旧配置不报错。
        /// </summary>
        public string JournalBody { get; set; }

        /// <summary>
        /// 卡P3：journal 落盘后端。<c>local</c>（默认，= 卡P/P2 现状）写本地根下；
        /// <c>webdav</c> 写 WebDAV 根下（此时 md 里那行才是真正可点开的 http 链接）。
        /// 非法值在 <see cref="LoadFrom"/> 里回落 local 并 Warn。
        /// </summary>
        public string JournalBackend { get; set; }

        /// <summary>
        /// 卡T：日历层。<c>none</c>（默认，= 卡P/P2/P3 现状：md 即源，日历层零调用）；
        /// <c>local</c> = 本机 ICS（本卡只留注入点，由集成卡接本机日历服务）；
        /// <c>caldav</c> = 用 <c>webdav.*</c> 同源的 url/user/password 构造 <c>CalDavCalendarService</c>。
        /// 非法值在 <see cref="LoadFrom"/> 里回落 none 并 Warn。
        /// </summary>
        public string CalendarBackend { get; set; }

        // ---- 2026-11-28：CalDAV 独立凭据（与 WebDAV 分开配） --------------------
        // 起因：原来 calendar_backend=caldav 直接复用 webdav.* 的 url/user/password，
        // 但两台服务的端口/账号/根路径本来就不同（WebDAV=5005/另一个账号，CalDAV=5000/DSM 账号），
        // 复用会导致「能用 WebDAV 但日历 401」或反之。三键任一为空 ⇒ 回落 webdav.*（兼容旧配置）。
        public string CalDavUrl { get; set; }
        public string CalDavUser { get; set; }
        public string CalDavPassword { get; set; }

        /// <summary>2026-11-28：参与同步的日历 id 列表（勾选的都显示）。空 = 用 CalendarId 单值（旧行为）。</summary>
        public List<string> CalDavSyncIds { get; set; }

        /// <summary>2026-11-28：新建事件落到哪个日历；空 = 同步列表第一个。</summary>
        public string CalDavDefaultId { get; set; }
        /// <summary>卡T：日历层用的日历 id（caldav / local 生效；空 = 用事件源默认的 "journal"）。</summary>
        public string CalendarId { get; set; }

        // ---- 卡AB：配置备份（backup 节；与 webdav / caldav / temp_cache 同级） ----
        /// <summary>备份包在 WebDAV 根下的相对路径；空 = 只备份到本地。</summary>
        public string BackupRemotePath { get; set; }
        /// <summary>上次导出时间（ISO 文本，仅展示，不参与任何逻辑）。</summary>
        public string BackupLastExport { get; set; }
        /// <summary>导出备份是否包含凭据（true 时必须主口令加密，否则拒绝导出）。</summary>
        public bool BackupIncludeSecrets { get; set; }
        /// <summary>本地 backups 目录保留份数（1~50，默认 5）。</summary>
        public int BackupKeepLocalCopies { get; set; }

        /// <summary>
        /// 卡N：仅 <c>calendar_backend=local</c> 时有意义 —— ICS 放哪。
        /// <c>local</c>（默认）= 本机日历库（<c>local_root/calendar_dir</c>）；
        /// <c>webdav</c> = 同一套 ICS 放 WebDAV 根下（跨设备），此时 webdav 三键必须齐。
        /// 非法值在 <see cref="LoadFrom"/> 里回落 local 并 Warn。
        /// </summary>
        public string CalendarLocation { get; set; }

        /// <summary>
        /// 卡N：日历根相对 store 根的目录（默认 <c>calendar</c>），其下每个子目录 = 一个日历。
        /// 空 / 非法值回落 <c>calendar</c>。
        /// </summary>
        public string CalendarDir { get; set; }

        /// <summary>
        /// 卡J D1-07：上次退出时的窗口矩形（C# 侧扩展，py 版没有）。
        /// 四个键都缺省时 <see cref="HasWindowGeometry"/> 为 false，启动保持 XAML 的 CenterScreen。
        /// </summary>
        public int WindowX { get; private set; }
        public int WindowY { get; private set; }
        public int WindowWidth { get; private set; }
        public int WindowHeight { get; private set; }

        /// <summary>配置里 window_x/y/w/h 是否齐全（四个都在才算，避免半截几何把窗口挪到 0,0）。</summary>
        public bool HasWindowGeometry
        {
            get
            {
                return WindowX != int.MinValue && WindowY != int.MinValue
                       && WindowWidth > 0 && WindowHeight > 0;
            }
        }

        /// <summary>记录窗口几何（真退出时由 EditorWindow 调用）。</summary>
        public void SetWindowGeometry(int x, int y, int width, int height)
        {
            WindowX = x;
            WindowY = y;
            WindowWidth = width;
            WindowHeight = height;
        }

        private QuickNoteConfig()
        {
            TempEntries = new List<TempCacheItem>();
            AppendTargets = new List<AppendTarget>();
            SkippedDeprecatedKeys = new List<string>();

            LocalRootRaw = string.Empty;
            WebDavUrl = string.Empty;
            WebDavUser = string.Empty;
            WebDavPassword = string.Empty;
            WebDavPublicUrl = string.Empty;
            CalendarLinkBase = string.Empty;
        CalDavUrl = string.Empty;
        CalDavUser = string.Empty;
        CalDavPassword = string.Empty;
        CalDavSyncIds = new List<string>();
        CalDavDefaultId = string.Empty;
            WebDavRoot = string.Empty;

            Template = AppendService.DefaultTemplate;
            DiaryTemplate = AppendService.DefaultDiaryTemplate;
            Hotkey = "ctrl+alt+q";
            WakeHotkey = "ctrl+alt+f1";
            PreviewHotkey = "ctrl+p";
            FloatHotkey = "ctrl+shift+t";
            PanelHotkey = "ctrl+alt+c";
            TreeHotkey = "ctrl+b";
            SearchHotkey = "ctrl+shift+f";

            ToastAppend = true;
            Autostart = false;
            PreviewW = 540;
            PreviewH = 700;
            RegisterMd = false;
            WordWrap = true;
            MdAutocomplete = true;
            DraftCalc = true;
            TreePosition = "left";
            TreeWidth = 240;
            FloatAlpha = 0.88;
            TempTtlDays = 7;
            FontSize = 14;
            SoftwareRender = false;      // 默认与改造前完全一致：硬件呈现
            AutoSoftwareRender = true;   // 卡K1：Tier==0 时自动降级（可配置关闭）
            Theme = "light";             // 默认与改造前完全一致：浅色
            JournalDir = string.Empty;   // 卡P：默认不启用（面板行为与今天完全一致）
            JournalSource = "md";        // 卡P：md 是本卡唯一实现；caldav 只预留
            JournalNaming = "day";       // 卡AA：日记恒为一天一文件（键保留只为旧配置不报错，不再影响行为）
            JournalBody = "note";        // 卡AA：同上，已废弃（旧配置里可能还是 note / body）
            JournalBackend = "local";    // 卡P3：默认写本地（= 卡P/P2 现状，链接/落点一致）
            CalendarBackend = "none";    // 卡T：默认不接日历层（面板结果与卡P/P3 逐条一致）
            CalendarId = string.Empty;   // 卡T：空 = 用事件源默认日历 id
            CalendarLocation = "local";  // 卡N：本机日历库（有 CalDAV/WebDAV 时再切 webdav）
            CalendarDir = "calendar";    // 卡N：相对 store 根的日历目录
            // 卡AB：备份默认只写本地、不含凭据、保留 5 份
            BackupRemotePath = string.Empty;
            BackupLastExport = string.Empty;
            BackupIncludeSecrets = false;
            BackupKeepLocalCopies = 5;
            TempCacheRaw = "{}";

            // 卡J：没用过就没几何（int.MinValue 是「未设置」哨兵，HasWindowGeometry 为 false）
            WindowX = int.MinValue;
            WindowY = int.MinValue;
            WindowWidth = 0;
            WindowHeight = 0;
        }

        /// <summary>全新默认配置（不读盘；设置窗「恢复默认」用）。</summary>
        public static QuickNoteConfig CreateDefault()
        {
            var config = new QuickNoteConfig();
            config.ConfigPath = DefaultConfigPath();
            return config;
        }

        public static string DefaultConfigPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "quicknote_config.json");
        }

        public static QuickNoteConfig Load()
        {
            return LoadFrom(DefaultConfigPath());
        }

        /// <summary>从指定路径读配置（selftest 用临时路径，避免污染真实配置）。</summary>
        public static QuickNoteConfig LoadFrom(string configPath)
        {
            var config = new QuickNoteConfig();
            config.ConfigPath = string.IsNullOrWhiteSpace(configPath)
                ? DefaultConfigPath()
                : Path.GetFullPath(configPath);

            string dataDir = Path.GetDirectoryName(config.ConfigPath);
            if (string.IsNullOrEmpty(dataDir))
            {
                dataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            }

            string json = null;
            try
            {
                if (File.Exists(config.ConfigPath))
                {
                    json = File.ReadAllText(config.ConfigPath);
                    Log.Info("配置：已读取 " + config.ConfigPath);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("配置：读取失败（走默认值）：" + ex.Message);
            }

            // ---- 本地根 ----
            string localRoot = ReadString(json, "local_root");
            config.LocalRootRaw = string.IsNullOrWhiteSpace(localRoot) ? string.Empty : localRoot;
            if (string.IsNullOrWhiteSpace(localRoot))
            {
                localRoot = Path.Combine(dataDir, "notes");
                Log.Info("配置：local_root 未设置，回退到 " + localRoot);
            }

            try
            {
                config.LocalRoot = Path.GetFullPath(localRoot);
                config.LocalStore = new FileStoreFactory().CreateLocal(config.LocalRoot);
                Log.Info("配置：本地根 = " + config.LocalRoot);
            }
            catch (Exception ex)
            {
                Log.Error("配置：本地根不可用（" + localRoot + "）：" + ex.Message);
            }

            // ---- 远端栈：四键都留在配置对象里，url + root 齐全才建 RemoteStore ----
            string webdav = ExtractObject(json, "webdav");
            string url = ReadString(webdav, "url");
            string user = ReadString(webdav, "user");
            string password = ReadString(webdav, "password");
            string remoteRoot = ReadString(webdav, "root");

            config.WebDavUrl = url ?? string.Empty;
            config.WebDavUser = user ?? string.Empty;
            config.WebDavPassword = password ?? string.Empty;
            config.WebDavRoot = remoteRoot ?? string.Empty;
            // 卡Q：可选键（只读不写）—— 手机可达的公开入口，用于推导事件链接前缀
            config.WebDavPublicUrl = (ReadString(webdav, "public_url") ?? string.Empty).Trim();

            // 2026-11-28：CalDAV 独立三键（缺省 ⇒ 空，运行时回落 webdav.*）
            string caldav = ExtractObject(json, "caldav");
            config.CalDavUrl = (ReadString(caldav, "url") ?? string.Empty).Trim();
            config.CalDavUser = (ReadString(caldav, "user") ?? string.Empty).Trim();
            config.CalDavPassword = ReadString(caldav, "password") ?? string.Empty;
            config.CalDavDefaultId = (ReadString(caldav, "default") ?? string.Empty).Trim();
            config.CalDavSyncIds = ReadStringArray(caldav, "sync");

            if (!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(remoteRoot))
            {
                try
                {
                    config.RemoteStore = new FileStoreFactory()
                        .CreateWebDav(url, user ?? string.Empty, password ?? string.Empty, remoteRoot);
                    Log.Info("配置：远端栈 = " + url + " / " + remoteRoot);
                }
                catch (Exception ex)
                {
                    Log.Warn("配置：远端栈无效（" + url + "）：" + ex.Message);
                }
            }
            else
            {
                Log.Info("配置：远端栈未配置（url/root 缺一）");
            }

            // ---- 临时缓存条目（只取 key 与 saved 用于显示；原始块保存时原样写回） ----
            string tempCache = ExtractObject(json, "temp_cache");
            if (!string.IsNullOrEmpty(tempCache))
            {
                config.TempCacheRaw = tempCache;
                foreach (Match match in TempEntryPattern.Matches(tempCache))
                {
                    config.TempEntries.Add(new TempCacheItem(
                        Unescape(match.Groups[1].Value),
                        ReadString(match.Groups[2].Value, "saved") ?? string.Empty));
                }
            }

            // ---- 追加摘录（域 15）：目标列表 / 上次目标 / 模板 / 热键 ----
            config.AppendTargets = ParseAppendTargets(json);

            // 卡L D17-03：append_targets 必须是数组。写成对象/字符串/数字时不能再「原样带着跑」，
            // 一律重置为空数组并告警；**这种情况不补默认目标**（用户显式写坏了就该看得见）。
            if (IsNonArrayAppendTargets(json))
            {
                config.AppendTargetsReset = true;
                config.AppendTargets.Clear();
                Log.Warn("配置：append_targets 不是数组（已重置为空数组），请按 [{\"name\",\"type\",\"path\"}] 修正");
            }
            else if (config.AppendTargets.Count == 0)
            {
                // 配置缺失也必须能用：一个默认本地目标，路径相对 local_store 根。
                config.AppendTargets.Add(new AppendTarget("默认", "local", "notes/inbox.md"));
                Log.Info("配置：append_targets 未设置，使用默认目标 notes/inbox.md");
            }

            // 卡L D17-03：废弃键 append_dir 显式跳过（py 早期版本用它；直接忽略会让
            // 「设置了却没生效」毫无线索）。只告警，不进 AppendTargets。
            if (HasJsonKey(json, "append_dir"))
            {
                config.SkippedDeprecatedKeys.Add("append_dir");
                Log.Warn("配置：废弃键 append_dir 已跳过（请改用 append_targets / append_target）");
            }

            string lastTarget = ExtractObject(json, "append_target");
            if (!string.IsNullOrEmpty(lastTarget))
            {
                AppendTarget parsed = ParseAppendTarget(lastTarget);
                if (parsed != null) config.AppendTarget = parsed;
            }

            string template = ReadString(json, "template");
            if (!string.IsNullOrWhiteSpace(template)) config.Template = template;

            // 日记模板是独立键：老配置没有它 ⇒ 用缺省日记骨架（不复用追加模板）
            string diaryTemplate = ReadString(json, "diary_template");
            if (!string.IsNullOrWhiteSpace(diaryTemplate)) config.DiaryTemplate = diaryTemplate;

            string hotkey = ReadString(json, "hotkey");
            if (!string.IsNullOrWhiteSpace(hotkey)) config.Hotkey = hotkey;

            // ---- 域 17：其余 16 个字段（读不到就保留构造函数里的 py 默认值） ----
            config.WakeHotkey = ReadStringOr(json, "wake_hotkey", config.WakeHotkey);
            config.PreviewHotkey = ReadStringOr(json, "preview_hotkey", config.PreviewHotkey);
            config.FloatHotkey = ReadStringOr(json, "float_hotkey", config.FloatHotkey);

            // panel_hotkey 是 C# 侧扩展字段，语义与其余热键不同：**留空 = 禁用**，
            // 所以不能走 ReadStringOr（它把空串也当缺字段回落到默认）。缺字段才保留默认值。
            string panelHotkey = ReadString(json, "panel_hotkey");
            if (panelHotkey != null) config.PanelHotkey = panelHotkey;

            // cardF4：tree_hotkey 同 panel_hotkey 语义 —— 缺字段保留默认 ctrl+b，显式空串 = 禁用
            string treeHotkey = ReadString(json, "tree_hotkey");
            if (treeHotkey != null) config.TreeHotkey = treeHotkey.Trim();

            // 卡VW：search_hotkey 已退役（入口 = 文件树顶部过滤框，不再注册任何热键）。
            // 旧配置里仍有这个键 —— 读了不许崩，值原样留住（下次写回不丢用户配过的串），
            // 只 Log.Warn 一条说明它被忽略。
            string searchHotkey = ReadString(json, "search_hotkey");
            if (!string.IsNullOrWhiteSpace(searchHotkey))
            {
                config.SearchHotkey = searchHotkey.Trim();
                Log.Warn("配置：search_hotkey 已退役，忽略（文件搜索改为文件树顶部过滤框，不再注册热键）："
                         + config.SearchHotkey);
            }

            config.ToastAppend = ReadBool(json, "toast_append", config.ToastAppend);
            config.Autostart = ReadBool(json, "autostart", config.Autostart);
            config.RegisterMd = ReadBool(json, "register_md", config.RegisterMd);
            config.WordWrap = ReadBool(json, "word_wrap", config.WordWrap);
            config.MdAutocomplete = ReadBool(json, "md_autocomplete", config.MdAutocomplete);
            config.DraftCalc = ReadBool(json, "draft_calc", config.DraftCalc);

            config.PreviewW = ReadInt(json, "preview_w", config.PreviewW);
            config.PreviewH = ReadInt(json, "preview_h", config.PreviewH);
            config.TempTtlDays = Clamp(ReadInt(json, "temp_ttl_days", config.TempTtlDays), 1, 30);
            config.FloatAlpha = Clamp(ReadDouble(json, "float_alpha", config.FloatAlpha), 0.1, 1.0);
            config.FontSize = Clamp(ReadDouble(json, "font_size", config.FontSize), 8, 48);

            // ---- HANDOFF C：两个软件级设置项（缺字段 / 非法值都保留默认，不动观感）----
            config.SoftwareRender = ReadBool(json, "software_render", config.SoftwareRender);
            config.PreviewerEmbed = ReadBool(json, "previewer_embed", config.PreviewerEmbed);
            config.AutoSoftwareRender = ReadBool(json, "auto_software_render", config.AutoSoftwareRender);

            // 卡R：preview_engine / preview_theme / tab_color_by_kind（实现见 QuickNoteConfig.Preview.cs）
            config.LoadCardR(json);

            // ---- 卡J D1-07：窗口几何（四个键都读到才算有；缺任一保持「未设置」）----
            int wx = ReadInt(json, "window_x", int.MinValue);
            int wy = ReadInt(json, "window_y", int.MinValue);
            int ww = ReadInt(json, "window_w", 0);
            int wh = ReadInt(json, "window_h", 0);
            if (wx != int.MinValue && wy != int.MinValue && ww > 0 && wh > 0)
            {
                config.WindowX = wx;
                config.WindowY = wy;
                config.WindowWidth = ww;
                config.WindowHeight = wh;
                Log.Info("配置：窗口几何 = (" + wx + "," + wy + " " + ww + "x" + wh + ")");
            }

            string theme = ReadString(json, "theme");
            if (!string.IsNullOrWhiteSpace(theme))
            {
                string t = theme.Trim().ToLowerInvariant();
                if (t == "light" || t == "dark" || t == "system") config.Theme = t;
                else Log.Warn("配置：theme 取值非法（" + theme + "），按默认 light 处理");
            }

            string treePosition = ReadString(json, "tree_position");
            if (string.Equals(treePosition, "right", StringComparison.OrdinalIgnoreCase)) config.TreePosition = "right";
            else if (string.Equals(treePosition, "left", StringComparison.OrdinalIgnoreCase)) config.TreePosition = "left";

            // cardF5：侧栏宽度（树列）；缺字段保留默认 240，非法值/越界钳到 [160, 4000]
            config.TreeWidth = (int)Clamp(ReadInt(json, "tree_width", config.TreeWidth), 160, 4000);

            // ---- 卡P：日历面板后端（缺键 = 不启用；写坏了也只是不启用，不拦启动）----
            string journalDir = ReadString(json, "journal_dir");
            config.JournalDir = NormalizeJournalDir(journalDir);

            string journalSource = ReadString(json, "journal_source");
            if (!string.IsNullOrWhiteSpace(journalSource))
            {
                string js = journalSource.Trim().ToLowerInvariant();
                if (js == "md" || js == "caldav") config.JournalSource = js;
                else Log.Warn("配置：journal_source 取值非法（" + journalSource + "），按 md 处理");
            }

            // 卡AA：两个契约开关**已废弃**——日记恒为一天一文件、正文恒为「标题 + 模板」。
            // 键仍照读（旧配置不报错），但只用于打一条 WARN，绝不改变行为。
            string journalNaming = ReadString(json, "journal_naming");
            if (!string.IsNullOrWhiteSpace(journalNaming))
            {
                string jn = journalNaming.Trim().ToLowerInvariant();
                if (jn == "event")
                {
                    config.JournalNaming = jn;
                    Log.Warn("配置：journal_naming 已废弃（event），日记改为一天一文件（<date>.md），"
                             + "该键不再影响行为；事件不再落盘");
                }
                else if (jn == "day") config.JournalNaming = jn;
                else
                {
                    config.JournalNaming = "event";   // 旧口径的回落值（键已废弃，仅为旧断言/旧配置保持可读）
                    Log.Warn("配置：journal_naming 取值非法（" + journalNaming + "），按 event 处理");
                }
            }

            string journalBody = ReadString(json, "journal_body");
            if (!string.IsNullOrWhiteSpace(journalBody))
            {
                string jb = journalBody.Trim().ToLowerInvariant();
                if (jb == "note" || jb == "body") config.JournalBody = jb;
                else Log.Warn("配置：journal_body 取值非法（" + journalBody + "），按 note 处理");
            }

            // 卡P3：落盘后端（缺键 = 默认 local；写坏了回落 local 并 Warn）
            string journalBackend = ReadString(json, "journal_backend");
            if (!string.IsNullOrWhiteSpace(journalBackend))
            {
                string jbe = journalBackend.Trim().ToLowerInvariant();
                if (jbe == "local" || jbe == "webdav") config.JournalBackend = jbe;
                else Log.Warn("配置：journal_backend 取值非法（" + journalBackend + "），按 local 处理");
            }

            // 卡T：日历层（缺键 = 默认 none；非法值回落 none 并 Warn —— 不因为写错一个键就拦住启动）
            string calendarBackend = ReadString(json, "calendar_backend");
            if (!string.IsNullOrWhiteSpace(calendarBackend))
            {
                string cb = calendarBackend.Trim().ToLowerInvariant();
                if (cb == "none" || cb == "local" || cb == "caldav") config.CalendarBackend = cb;
                else Log.Warn("配置：calendar_backend 取值非法（" + calendarBackend + "），按 none 处理");
            }

            string calendarId = ReadString(json, "calendar_id");
            if (!string.IsNullOrWhiteSpace(calendarId)) config.CalendarId = calendarId.Trim();

            // 卡N：本机日历库位置（缺键 = 默认 local；写坏了回落 local 并 Warn —— 不拦住启动）
            string calendarLocation = ReadString(json, "calendar_location");
            if (!string.IsNullOrWhiteSpace(calendarLocation))
            {
                string cl = calendarLocation.Trim().ToLowerInvariant();
                if (cl == "local" || cl == "webdav") config.CalendarLocation = cl;
                else Log.Warn("配置：calendar_location 取值非法（" + calendarLocation + "），按 local 处理");
            }

            // 卡N：日历根相对目录（缺键 / 空 / 带 .. 的越界路径都回落 calendar）
            string calendarDir = ReadString(json, "calendar_dir");
            if (!string.IsNullOrWhiteSpace(calendarDir))
            {
                string cd = NormalizeCalendarDir(calendarDir);
                if (cd.Length > 0) config.CalendarDir = cd;
                else Log.Warn("配置：calendar_dir 取值非法（" + calendarDir + "），按 calendar 处理");
            }

            // 卡Q：事件链接前缀（缺键 / 空 = 按 webdav 配置推导；只收 http(s)，写别的等于没写）
            string linkBase = ReadString(json, "calendar_link_base");
            if (!string.IsNullOrWhiteSpace(linkBase))
            {
                string lb = linkBase.Trim();
                if (lb.IndexOf("://", StringComparison.Ordinal) > 0) config.CalendarLinkBase = lb.TrimEnd('/');
                else Log.Warn("配置：calendar_link_base 不是绝对 URL（缺 scheme），忽略");
            }

            // 卡AB：配置备份/还原节（缺键 = 只备份本地 / 不含凭据 / 保留 5 份）
            string backup = ExtractObject(json, "backup");
            if (!string.IsNullOrEmpty(backup))
            {
                config.BackupRemotePath = NormalizeBackupRemotePath(ReadString(backup, "remote_path"));
                config.BackupLastExport = (ReadString(backup, "last_export") ?? string.Empty).Trim();
                config.BackupIncludeSecrets = ReadBool(backup, "include_secrets", config.BackupIncludeSecrets);
                config.BackupKeepLocalCopies =
                    Clamp(ReadInt(backup, "keep_local_copies", config.BackupKeepLocalCopies), 1, 50);
            }

            return config;
        }

        /// <summary>卡AB：备份远端路径规范化（正斜杠、去首尾空白与斜杠）；空 = 只备份本地。</summary>
        public static string NormalizeBackupRemotePath(string value)
        {
            string t = (value ?? string.Empty).Trim().Replace('\\', '/');
            return t.Trim('/');
        }

        /// <summary>cardF4：设置保存后按当前 url/root 重建后端 store（远端树随之显示/隐藏）。</summary>
        public void RebuildBackends()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(LocalRoot))
                {
                    LocalStore = new FileStoreFactory().CreateLocal(LocalRoot);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("配置：重建本地根失败：" + ex.Message);
            }

            if (!string.IsNullOrWhiteSpace(WebDavUrl) && !string.IsNullOrWhiteSpace(WebDavRoot))
            {
                try
                {
                    RemoteStore = new FileStoreFactory()
                        .CreateWebDav(WebDavUrl, WebDavUser ?? string.Empty,
                            WebDavPassword ?? string.Empty, WebDavRoot);
                    Log.Info("配置：远端栈已按新配置重建 " + WebDavUrl + " / " + WebDavRoot);
                }
                catch (Exception ex)
                {
                    RemoteStore = null;
                    Log.Warn("配置：远端栈无效（" + WebDavUrl + "）：" + ex.Message);
                }
            }
            else
            {
                RemoteStore = null;
                Log.Info("配置：远端栈未配置（url/root 缺一）");
            }
        }

        /// <summary>把配置写到 <see cref="ConfigPath"/>（UTF-8 无 BOM、缩进 2、\n 换行）。</summary>
        public void Save()
        {
            SaveTo(ConfigPath);
        }

        /// <summary>写到指定路径（selftest 用临时文件；写成功后把 ConfigPath 指向它）。</summary>
        public void SaveTo(string path)
        {
            string target = path;
            if (string.IsNullOrWhiteSpace(target)) target = ConfigPath;
            if (string.IsNullOrWhiteSpace(target)) target = DefaultConfigPath();

            target = Path.GetFullPath(target);
            string dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // 2026-11-28：防口令被误清空 —— 内存里 WebDavPassword 为空、而磁盘上那份有口令时，
            // 保留磁盘值（Load→Reset→Save 这类链路曾把 NAS 口令写成空串，导致 WebDAV/CalDAV 全 401）。
            if (string.IsNullOrEmpty(WebDavPassword))
            {
                string onDisk = ReadStoredPassword(target);
                if (!string.IsNullOrEmpty(onDisk))
                {
                    WebDavPassword = onDisk;
                    Log.Warn("配置：内存里的 WebDAV 口令为空，已沿用磁盘上的既有口令（防止误清空）");
                }
            }

            File.WriteAllText(target, ToJson(), new UTF8Encoding(false));
            ConfigPath = target;
            Log.Info("配置：已保存 " + target);
        }

        /// <summary>只读磁盘配置里 webdav.password 一项（文件不存在/读不了返回 null）。</summary>
        private static string ReadStoredPassword(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                QuickNoteConfig existing = QuickNoteConfig.LoadFrom(path);
                return existing == null ? null : existing.WebDavPassword;
            }
            catch (Exception ex)
            {
                Log.Warn("配置：读取既有口令失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 卡J D1-07：只把 <c>window_x/y/w/h</c> 四个整数键写回配置文件 —— 已有的就地替换，
        /// 缺的在末尾补上，**其余文本一个字节都不动**（不整份重写，避免丢掉不认识的键）。
        /// 配置文件不存在时**不新建**（用户从没保存过设置的话，不该因为退出就多出一个配置文件）。
        /// </summary>
        public bool SaveWindowGeometry()
        {
            try
            {
                if (!HasWindowGeometry) return false;

                string path = ConfigPath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    Log.Info("配置：没有配置文件，跳过窗口几何写回");
                    return false;
                }

                string json = File.ReadAllText(path);
                string[] keys = { "window_x", "window_y", "window_w", "window_h" };
                int[] values = { WindowX, WindowY, WindowWidth, WindowHeight };

                var missing = new StringBuilder();
                for (int i = 0; i < keys.Length; i++)
                {
                    string pattern = "\"" + keys[i] + "\"\\s*:\\s*-?\\d+";
                    string replacement = "\"" + keys[i] + "\": "
                                         + values[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (Regex.IsMatch(json, pattern))
                    {
                        json = Regex.Replace(json, pattern, replacement);
                    }
                    else
                    {
                        missing.Append("  ").Append(replacement).Append(",\n");
                    }
                }

                if (missing.Length > 0)
                {
                    int close = json.LastIndexOf('}');
                    if (close < 0) return false;
                    string head = json.Substring(0, close).TrimEnd();
                    string sep = head.EndsWith("{", StringComparison.Ordinal) ? "\n" : ",\n";
                    // 补的键后面已经带逗号，最后一项会被 JSON 容忍吗？不 —— 去掉末尾逗号再拼右括号
                    string block = missing.ToString().TrimEnd('\n').TrimEnd(',');
                    json = head + sep + block + "\n" + json.Substring(close);
                }

                File.WriteAllText(path, json, new UTF8Encoding(false));
                Log.Info("配置：窗口几何已写回 " + path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("配置：窗口几何写回失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// cardF5：只把 <c>tree_width</c> 一个整数键写回配置文件（已有就地替换，缺则补在末尾），
        /// **其余文本一个字节都不动**。配置文件不存在时整份写一份（默认值 + 当前树宽）。
        /// </summary>
        public bool SaveTreeWidth()
        {
            try
            {
                string path = ConfigPath;
                if (string.IsNullOrWhiteSpace(path))
                {
                    Log.Info("配置：无配置路径，跳过 tree_width 写回");
                    return false;
                }
                if (!File.Exists(path))
                {
                    SaveTo(path);
                    return File.Exists(path);
                }

                int value = (int)Math.Max(160, Math.Min(4000, TreeWidth));
                string json = File.ReadAllText(path);
                string pattern = "\"tree_width\"\\s*:\\s*-?\\d+";
                string replacement = "\"tree_width\": "
                                     + value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (Regex.IsMatch(json, pattern))
                {
                    json = Regex.Replace(json, pattern, replacement);
                }
                else
                {
                    int close = json.LastIndexOf('}');
                    if (close < 0) return false;
                    string head = json.Substring(0, close).TrimEnd();
                    string sep = head.EndsWith("{", StringComparison.Ordinal) ? "\n" : ",\n";
                    json = head + sep + "  " + replacement + "\n" + json.Substring(close);
                }

                File.WriteAllText(path, json, new UTF8Encoding(false));
                Log.Info("配置：tree_width = " + value + " 已写回 " + path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("配置：tree_width 写回失败：" + ex.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- B3 临时缓存 TTL

        /// <summary>
        /// B3：按 <see cref="TempTtlDays"/> 清掉 temp_cache 里「保存时间 + TTL &lt; now」的条目，
        /// 时间解析失败也清（与 py 的 <c>_restore_temp_cache</c> 判据一致）。
        /// 返回移除的条目数；调用方负责 <see cref="SaveTempCache"/> 写回配置。
        ///
        /// **硬约束**：只处理 temp_cache 登记过的条目，绝不遍历目录删文件；
        /// 文件只有确认落在临时区 <c>data\notes</c> 内才删，否则只移除记录并告警。
        /// </summary>
        public int PruneExpiredTempEntries(DateTime now)
        {
            if (TempEntries == null || TempEntries.Count == 0) return 0;

            string tempArea = Path.Combine(DataDir, "notes");
            var keep = new List<TempCacheItem>();
            var drop = new List<TempCacheItem>();

            foreach (TempCacheItem item in TempEntries)
            {
                DateTime saved;
                if (!TryParseTempSaved(item.Saved, out saved) || saved.AddDays(TempTtlDays) < now)
                {
                    drop.Add(item);
                }
                else
                {
                    keep.Add(item);
                }
            }

            if (drop.Count == 0) return 0;

            foreach (TempCacheItem item in drop)
            {
                TryDeleteTempFile(tempArea, item.Name);
            }

            TempEntries = keep;
            TempCacheRaw = BuildTempCacheJson(keep);
            Log.Info("temp_cache：按 TTL=" + TempTtlDays + " 天清理 " + drop.Count + " 条（保留 " + keep.Count + " 条）");
            return drop.Count;
        }

        /// <summary>
        /// 只重写配置文件里的 <c>temp_cache</c> 对象块，其余文本一个字节都不动
        /// （比整份 <see cref="SaveTo"/> 安全：不会丢掉本程序不认识的键）。
        /// </summary>
        public bool SaveTempCache()
        {
            try
            {
                string path = ConfigPath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

                string json = File.ReadAllText(path);
                string block = BuildTempCacheJson(TempEntries ?? new List<TempCacheItem>());
                string updated = ReplaceJsonObjectBlock(json, "temp_cache", block);
                if (updated == null)
                {
                    Log.Warn("配置：找不到 temp_cache 块，未能写回 " + path);
                    return false;
                }

                File.WriteAllText(path, updated, new UTF8Encoding(false));
                TempCacheRaw = block;
                Log.Info("配置：temp_cache 已写回 " + path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("配置：temp_cache 写回失败：" + ex.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- 卡L：追加目标写回 / 单条缓存删除

        /// <summary>
        /// 卡L D6-06 / D15-04 / D17-03：把一条文件目标写进 <see cref="AppendTargets"/>。
        /// 同名（或同路径）已存在就**更新**，不重复追加。返回 true = 新增，false = 更新（或参数非法）。
        /// </summary>
        public bool AddOrUpdateAppendTarget(string name, string type, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;

            if (AppendTargets == null) AppendTargets = new List<AppendTarget>();

            string cleanPath = path.Trim().Replace('\\', '/').TrimStart('/');
            string cleanName = string.IsNullOrWhiteSpace(name) ? LeafOf(cleanPath) : name.Trim();
            string cleanType = string.IsNullOrWhiteSpace(type) ? "local" : type.Trim();

            for (int i = 0; i < AppendTargets.Count; i++)
            {
                AppendTarget current = AppendTargets[i];
                if (current == null) continue;

                bool sameName = string.Equals(current.Name, cleanName, StringComparison.OrdinalIgnoreCase);
                bool samePath = string.Equals((current.Path ?? string.Empty).Replace('\\', '/').TrimStart('/'),
                                              cleanPath, StringComparison.OrdinalIgnoreCase);
                if (!sameName && !samePath) continue;

                AppendTargets[i] = new AppendTarget(cleanName, cleanType, cleanPath);
                Log.Info("配置：append_targets 已更新 " + cleanName + "（" + cleanType + " / " + cleanPath + "）");
                return false;
            }

            AppendTargets.Add(new AppendTarget(cleanName, cleanType, cleanPath));
            Log.Info("配置：append_targets 已新增 " + cleanName + "（" + cleanType + " / " + cleanPath + "）");
            return true;
        }

        /// <summary>
        /// 只重写配置文件里的 <c>append_targets</c> 数组块，其余文本一个字节都不动。
        /// 配置文件不存在时退化成整份 <see cref="Save"/>（首次设置时才可能出现）。
        /// </summary>
        public bool SaveAppendTargets()
        {
            try
            {
                string path = ConfigPath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    Save();
                    return true;
                }

                string json = File.ReadAllText(path);
                string block = BuildAppendTargetsJson(AppendTargets);
                string updated = ReplaceJsonArrayBlock(json, "append_targets", block);

                if (updated == null)
                {
                    // 键不存在：补在最后一个右括号之前（与 SaveWindowGeometry 的补键思路一致）
                    int close = json.LastIndexOf('}');
                    if (close < 0) { Save(); return true; }

                    string head = json.Substring(0, close).TrimEnd();
                    string sep = head.EndsWith("{", StringComparison.Ordinal) ? "\n" : ",\n";
                    updated = head + sep + "  \"append_targets\": " + block + "\n" + json.Substring(close);
                }

                File.WriteAllText(path, updated, new UTF8Encoding(false));
                Log.Info("配置：append_targets 已写回 " + path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("配置：append_targets 写回失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>卡L D6-13：从 temp_cache 里删掉一条（调用方随后 <see cref="SaveTempCache"/> 落盘）。</summary>
        public bool RemoveTempEntry(string name)
        {
            if (TempEntries == null || string.IsNullOrWhiteSpace(name)) return false;

            int removed = TempEntries.RemoveAll(
                x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (removed <= 0) return false;

            TempCacheRaw = BuildTempCacheJson(TempEntries);
            Log.Info("配置：temp_cache 已移除 " + name + "（剩 " + TempEntries.Count + " 条）");
            return true;
        }

        /// <summary>append_targets 的 JSON 数组文本（缩进与 <see cref="ToJson"/> 内联块一致）。</summary>
        internal static string BuildAppendTargetsJson(IEnumerable<AppendTarget> items)
        {
            var list = new List<AppendTarget>();
            if (items != null)
            {
                foreach (AppendTarget item in items) if (item != null) list.Add(item);
            }

            if (list.Count == 0) return "[]";

            var sb = new StringBuilder();
            sb.Append("[\n");
            for (int i = 0; i < list.Count; i++)
            {
                AppendTarget t = list[i];
                sb.Append("    { \"name\": ").Append(JsonString(t.Name))
                  .Append(", \"type\": ").Append(JsonString(string.IsNullOrEmpty(t.Type) ? "local" : t.Type))
                  .Append(", \"path\": ").Append(JsonString(t.Path))
                  .Append(" }")
                  .Append(i == list.Count - 1 ? "\n" : ",\n");
            }
            sb.Append("  ]");
            return sb.ToString();
        }

        /// <summary>把 json 里 <c>"key": [ ... ]</c> 的数组块替换成 <paramref name="block"/>。找不到返回 null。</summary>
        internal static string ReplaceJsonArrayBlock(string json, string key, string block)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return null;

            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:");
            if (!m.Success) return null;

            int i = m.Index + m.Length;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length || json[i] != '[') return null;

            int start = i;
            int depth = 0;
            bool inString = false;

            for (; i < json.Length; i++)
            {
                char ch = json[i];
                if (inString)
                {
                    if (ch == '\\') { i++; continue; }
                    if (ch == '"') inString = false;
                    continue;
                }

                if (ch == '"') { inString = true; continue; }
                if (ch == '[') depth++;
                else if (ch == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return json.Substring(0, start) + block + json.Substring(i + 1);
                    }
                }
            }

            return null;
        }

        /// <summary>json 里是否有这个键（不看值形态，废弃键告警用）。</summary>
        private static bool HasJsonKey(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return false;
            return Regex.IsMatch(json, "\"" + Regex.Escape(key) + "\"\\s*:");
        }

        /// <summary>卡L D17-03：<c>append_targets</c> 存在但下一个非空白字符不是 '['（写坏成对象/字符串/数字）。</summary>
        private static bool IsNonArrayAppendTargets(string json)
        {
            if (string.IsNullOrEmpty(json)) return false;

            Match m = Regex.Match(json, "\"append_targets\"\\s*:");
            if (!m.Success) return false;

            int i = m.Index + m.Length;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length) return false;
            return json[i] != '[';
        }

        private static string LeafOf(string path)
        {
            string p = (path ?? string.Empty).Replace('\\', '/');
            int cut = p.LastIndexOf('/');
            return cut >= 0 ? p.Substring(cut + 1) : p;
        }

        /// <summary>temp_cache 的保存时间口径：py 只用 <c>%Y-%m-%d %H:%M</c>，其它格式一律视为解析失败。</summary>
        public static bool TryParseTempSaved(string text, out DateTime value)        {
            return DateTime.TryParseExact(
                (text ?? string.Empty).Trim(), "yyyy-MM-dd HH:mm",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out value);
        }

        /// <summary>把条目列表序列化成 <c>{ "name": { "saved": "..." }, ... }</c>（单行，便于整块替换）。</summary>
        internal static string BuildTempCacheJson(IEnumerable<TempCacheItem> items)
        {
            var sb = new StringBuilder();
            sb.Append("{");
            bool first = true;
            foreach (TempCacheItem item in items ?? new TempCacheItem[0])
            {
                if (item == null || string.IsNullOrEmpty(item.Name)) continue;
                if (!first) sb.Append(", ");
                first = false;
                sb.Append(JsonString(item.Name)).Append(": { \"saved\": ").Append(JsonString(item.Saved ?? string.Empty)).Append(" }");
            }
            sb.Append("}");
            return sb.ToString();
        }

        /// <summary>
        /// 删一个过期临时文件，但**只在路径确实落在临时区内**时删。
        /// 注意：临时区只认 <c>&lt;data&gt;\notes</c>；local_root 被用户指到真实笔记目录时，
        /// 这里的包含判断会失败 → 只删缓存记录，绝不碰用户文件。
        /// </summary>
        private static void TryDeleteTempFile(string tempArea, string name)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name)) return;

                string area = Path.GetFullPath(tempArea).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                string candidate = Path.GetFullPath(Path.Combine(tempArea, name));

                if (!candidate.StartsWith(area, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warn("temp_cache：" + name + " 不在临时区（" + tempArea + "），只移除缓存记录，不删文件");
                    return;
                }

                if (!File.Exists(candidate)) return;
                File.Delete(candidate);
                Log.Info("temp_cache：已删除过期临时文件 " + candidate);
            }
            catch (Exception ex)
            {
                Log.Warn("temp_cache：处理临时文件 " + name + " 失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 把 json 里 <c>"key": { ... }</c> 的对象块替换成 <paramref name="block"/>。
        /// 手写扫描（不是正则）：要正确跳过字符串里的花括号与转义。找不到返回 null。
        /// </summary>
        internal static string ReplaceJsonObjectBlock(string json, string key, string block)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return null;

            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:");
            if (!m.Success) return null;

            int i = m.Index + m.Length;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length || json[i] != '{') return null;

            int start = i;
            int depth = 0;
            bool inString = false;

            for (; i < json.Length; i++)
            {
                char ch = json[i];
                if (inString)
                {
                    if (ch == '\\') { i++; continue; }
                    if (ch == '"') inString = false;
                    continue;
                }

                if (ch == '"') { inString = true; continue; }
                if (ch == '{') depth++;
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return json.Substring(0, start) + block + json.Substring(i + 1);
                    }
                }
            }

            return null;
        }

        /// <summary>设置窗「恢复默认」：只重置可编辑字段，不动 ConfigPath / 已建后端 / 临时缓存。</summary>
        public void ResetEditableToDefaults()
        {
            var d = new QuickNoteConfig();

            LocalRootRaw = d.LocalRootRaw;
            WebDavUrl = d.WebDavUrl;
            WebDavUser = d.WebDavUser;
            WebDavPassword = d.WebDavPassword;
            WebDavRoot = d.WebDavRoot;
            AppendTargets = new List<AppendTarget>(d.AppendTargets);
            AppendTargetsReset = false;
            SkippedDeprecatedKeys.Clear();
            AppendTarget = null;
            Template = d.Template;
            Hotkey = d.Hotkey;
            WakeHotkey = d.WakeHotkey;
            PreviewHotkey = d.PreviewHotkey;
            FloatHotkey = d.FloatHotkey;
            PanelHotkey = d.PanelHotkey;
            TreeHotkey = d.TreeHotkey;
            SearchHotkey = d.SearchHotkey;
            ToastAppend = d.ToastAppend;
            Autostart = d.Autostart;
            PreviewW = d.PreviewW;
            PreviewH = d.PreviewH;
            RegisterMd = d.RegisterMd;
            WordWrap = d.WordWrap;
            MdAutocomplete = d.MdAutocomplete;
            DraftCalc = d.DraftCalc;
            TreePosition = d.TreePosition;
            TreeWidth = d.TreeWidth;
            FloatAlpha = d.FloatAlpha;
            TempTtlDays = d.TempTtlDays;
            FontSize = d.FontSize;
            SoftwareRender = d.SoftwareRender;
            Theme = d.Theme;
            JournalDir = d.JournalDir;
            JournalSource = d.JournalSource;
            JournalNaming = d.JournalNaming;
            JournalBody = d.JournalBody;
            JournalBackend = d.JournalBackend;
            CalendarBackend = d.CalendarBackend;
            CalendarId = d.CalendarId;
            CalendarLocation = d.CalendarLocation;
            CalendarDir = d.CalendarDir;
            CalendarLinkBase = d.CalendarLinkBase;
            WebDavPublicUrl = d.WebDavPublicUrl;
            BackupRemotePath = d.BackupRemotePath;
            BackupLastExport = d.BackupLastExport;
            BackupIncludeSecrets = d.BackupIncludeSecrets;
            BackupKeepLocalCopies = d.BackupKeepLocalCopies;
        }

        private string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            Line(sb, 1, "local_root", JsonString(LocalRootRaw), true);

            sb.Append("  \"webdav\": {\n");
            Line(sb, 2, "url", JsonString(WebDavUrl), true);
            Line(sb, 2, "user", JsonString(WebDavUser), true);
            Line(sb, 2, "password", JsonString(WebDavPassword), true);
            Line(sb, 2, "root", JsonString(WebDavRoot), false);
            sb.Append("  },\n");

            // 2026-11-28：CalDAV 独立凭据（三键空 = 回落到上面 webdav.* 的同源值）
            sb.Append("  \"caldav\": {\n");
            Line(sb, 2, "url", JsonString(CalDavUrl), true);
            Line(sb, 2, "user", JsonString(CalDavUser), true);
            Line(sb, 2, "password", JsonString(CalDavPassword), true);
            Line(sb, 2, "default", JsonString(CalDavDefaultId ?? string.Empty), true);
            sb.Append("    \"sync\": [");
            if (CalDavSyncIds != null)
            {
                for (int i = 0; i < CalDavSyncIds.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(JsonString(CalDavSyncIds[i] ?? string.Empty));
                }
            }
            sb.Append("]\n");
            sb.Append("  },\n");

            sb.Append("  \"append_targets\": ");
            if (AppendTargets == null || AppendTargets.Count == 0)
            {
                sb.Append("[],\n");
            }
            else
            {
                sb.Append("[\n");
                for (int i = 0; i < AppendTargets.Count; i++)
                {
                    AppendTarget t = AppendTargets[i];
                    sb.Append("    { \"name\": ").Append(JsonString(t == null ? "" : t.Name))
                      .Append(", \"type\": ").Append(JsonString(t == null ? "local" : t.Type))
                      .Append(", \"path\": ").Append(JsonString(t == null ? "" : t.Path))
                      .Append(" }")
                      .Append(i == AppendTargets.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("  ],\n");
            }

            sb.Append("  \"append_target\": { \"type\": ")
              .Append(JsonString(AppendTarget == null ? "" : AppendTarget.Type))
              .Append(", \"path\": ")
              .Append(JsonString(AppendTarget == null ? "" : AppendTarget.Path))
              .Append(" },\n");

            Line(sb, 1, "template", JsonString(Template), true);
            Line(sb, 1, "diary_template", JsonString(DiaryTemplate), true);
            Line(sb, 1, "hotkey", JsonString(Hotkey), true);
            Line(sb, 1, "wake_hotkey", JsonString(WakeHotkey), true);
            Line(sb, 1, "preview_hotkey", JsonString(PreviewHotkey), true);
            Line(sb, 1, "float_hotkey", JsonString(FloatHotkey), true);
            Line(sb, 1, "panel_hotkey", JsonString(PanelHotkey), true);
            Line(sb, 1, "tree_hotkey", JsonString(TreeHotkey), true);
            Line(sb, 1, "search_hotkey", JsonString(SearchHotkey), true);

            Line(sb, 1, "toast_append", BoolText(ToastAppend), true);
            Line(sb, 1, "autostart", BoolText(Autostart), true);
            Line(sb, 1, "preview_w", PreviewW.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
            Line(sb, 1, "preview_h", PreviewH.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
            Line(sb, 1, "register_md", BoolText(RegisterMd), true);
            Line(sb, 1, "word_wrap", BoolText(WordWrap), true);
            Line(sb, 1, "md_autocomplete", BoolText(MdAutocomplete), true);
            Line(sb, 1, "draft_calc", BoolText(DraftCalc), true);
            Line(sb, 1, "tree_position", JsonString(string.IsNullOrEmpty(TreePosition) ? "left" : TreePosition), true);
            Line(sb, 1, "tree_width", TreeWidth.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
            Line(sb, 1, "float_alpha", FloatAlpha.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), true);
            Line(sb, 1, "temp_ttl_days", TempTtlDays.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
            Line(sb, 1, "font_size", FontSize.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), true);

            // HANDOFF C：C# 侧扩展的两个软件级设置项（py 版没有；多两个键不影响兼容）
            Line(sb, 1, "software_render", BoolText(SoftwareRender), true);
            Line(sb, 1, "previewer_embed", BoolText(PreviewerEmbed), true);
            Line(sb, 1, "auto_software_render", BoolText(AutoSoftwareRender), true);
            Line(sb, 1, "theme", JsonString(NormalizeTheme(Theme)), true);

            // 卡P：日历面板后端（journal_dir 空 = 不启用；journal_source 预留 caldav）
            Line(sb, 1, "journal_dir", JsonString(NormalizeJournalDir(JournalDir)), true);
            Line(sb, 1, "journal_source", JsonString(NormalizeJournalSource(JournalSource)), true);
            // 卡P2：命名 / 正文两个契约开关（默认值 = 卡P 现状）
            Line(sb, 1, "journal_naming", JsonString(NormalizeJournalNaming(JournalNaming)), true);
            Line(sb, 1, "journal_body", JsonString(NormalizeJournalBody(JournalBody)), true);
            // 卡P3：落盘后端（local 默认 / webdav）
            Line(sb, 1, "journal_backend", JsonString(NormalizeJournalBackend(JournalBackend)), true);
            // 卡T：日历层（none 默认 / local / caldav）+ 日历 id
            Line(sb, 1, "calendar_backend", JsonString(NormalizeCalendarBackend(CalendarBackend)), true);
            Line(sb, 1, "calendar_id", JsonString((CalendarId ?? string.Empty).Trim()), true);
            // 卡N：本机日历库位置与相对目录（仅 backend=local 时生效）
            Line(sb, 1, "calendar_location", JsonString(NormalizeCalendarLocation(CalendarLocation)), true);
            Line(sb, 1, "calendar_dir", JsonString(NormalizeCalendarDir(CalendarDir)), true);
            // 卡Q：事件 DESCRIPTION 的绝对链接前缀（空 = 推导；不写 webdav.public_url 以免覆盖用户手写的键）
            Line(sb, 1, "calendar_link_base", JsonString((CalendarLinkBase ?? string.Empty).Trim().TrimEnd('/')), true);

            // 卡R：预览引擎 / 预览主题 / 标签配色开关（实现见 QuickNoteConfig.Preview.cs）
            AppendCardR(sb);

            // 卡AB：配置备份节（与 webdav / caldav 同级的嵌套对象）
            sb.Append("  \"backup\": {\n");
            Line(sb, 2, "remote_path", JsonString(NormalizeBackupRemotePath(BackupRemotePath)), true);
            Line(sb, 2, "last_export", JsonString(BackupLastExport ?? string.Empty), true);
            Line(sb, 2, "include_secrets", BoolText(BackupIncludeSecrets), true);
            Line(sb, 2, "keep_local_copies",
                Math.Max(1, Math.Min(50, BackupKeepLocalCopies)).ToString(System.Globalization.CultureInfo.InvariantCulture), false);
            sb.Append("  },\n");

            string raw = string.IsNullOrWhiteSpace(TempCacheRaw) ? "{}" : TempCacheRaw.Trim();
            if (!raw.StartsWith("{", StringComparison.Ordinal)) raw = "{}";
            sb.Append("  \"temp_cache\": ").Append(raw).Append("\n");

            sb.Append("}\n");
            return sb.ToString();
        }

        private static void Line(StringBuilder sb, int indent, string key, string value, bool comma = false)
        {
            sb.Append(' ', indent * 2)
              .Append('"').Append(key).Append("\": ").Append(value)
              .Append(comma ? ",\n" : "\n");
        }

        private static string BoolText(bool value)
        {
            return value ? "true" : "false";
        }

        /// <summary>theme 只允许三个值；其它（含 null / 空）一律当 light（默认观感不变）。</summary>
        public static string NormalizeTheme(string value)
        {
            string t = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (t == "dark" || t == "system") return t;
            return "light";
        }

        /// <summary>读对象里的字符串数组（如 caldav.sync）；缺键 / 解析失败 ⇒ 空列表。</summary>
        private static List<string> ReadStringArray(string json, string key)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return list;
            try
            {
                Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\\[(.*?)\\]",
                    RegexOptions.Singleline);
                if (!m.Success) return list;
                foreach (Match item in Regex.Matches(m.Groups[1].Value, "\"([^\"]*)\""))
                {
                    string v = item.Groups[1].Value.Trim();
                    if (v.Length > 0) list.Add(v);
                }
            }
            catch (Exception ex) { Log.Warn("配置：解析数组 " + key + " 失败：" + ex.Message); }
            return list;
        }
        /// <summary>journal_source 只允许 md / caldav；其它（含 null / 空）一律当 md（本卡的实现）。</summary>
        public static string NormalizeJournalSource(string value)
        {
            string t = (value ?? string.Empty).Trim().ToLowerInvariant();
            return t == "caldav" ? "caldav" : "md";
        }

        /// <summary>卡P：journal_dir 规范化（正斜杠、去首尾空白与斜杠）；空 = 不启用。</summary>
        public static string NormalizeJournalDir(string value)
        {
            string t = (value ?? string.Empty).Trim().Replace('\\', '/');
            return t.Trim('/');
        }

        /// <summary>卡P2：journal_naming 只允许 event / day；其它（含 null / 空）一律当 event（= 现状）。</summary>
        public static string NormalizeJournalNaming(string value)
        {
            string t = (value ?? string.Empty).Trim().ToLowerInvariant();
            return t == "day" ? "day" : "event";
        }

        /// <summary>卡P2：journal_body 只允许 note / body；其它（含 null / 空）一律当 note（= 现状）。</summary>
        public static string NormalizeJournalBody(string value)
        {
            string t = (value ?? string.Empty).Trim().ToLowerInvariant();
            return t == "body" ? "body" : "note";
        }

        /// <summary>卡P3：journal_backend 只允许 local / webdav；其它（含 null / 空）一律当 local（= 现状）。</summary>
        public static string NormalizeJournalBackend(string value)
        {
            string t = (value ?? string.Empty).Trim().ToLowerInvariant();
            return t == "webdav" ? "webdav" : "local";
        }

        /// <summary>卡T：calendar_backend 只允许 none / local / caldav；其它（含 null / 空）一律当 none（= 现状）。</summary>
        public static string NormalizeCalendarBackend(string value)
        {
            string t = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (t == "local" || t == "caldav") return t;
            return "none";
        }

        /// <summary>卡N：calendar_location 只允许 local / webdav；其它（含 null / 空）一律当 local。</summary>
        public static string NormalizeCalendarLocation(string value)
        {
            string t = (value ?? string.Empty).Trim().ToLowerInvariant();
            return t == "webdav" ? "webdav" : "local";
        }

        /// <summary>
        /// 卡N + cardF3：calendar_dir 规范化。
        ///   · 绝对本地目录（盘符 / UNC）原样保留（正斜杠），作为独立保存路径（不依赖 local_root）；
        ///     含 <c>..</c> 段或非法字符仍回落 <c>calendar</c>；
        ///   · 相对路径：正斜杠、去首尾空白与斜杠；空 / 含 <c>..</c> / 带非盘符冒号 ⇒ 回落 <c>calendar</c>
        ///     （旧配置口径，仅显式 local_root 时按旧根解析；新配置请填绝对目录）。
        /// </summary>
        public static string NormalizeCalendarDir(string value)
        {
            string raw = (value ?? string.Empty).Trim();
            if (raw.Length == 0) return "calendar";

            bool absolute = raw.Length >= 3 && char.IsLetter(raw[0]) && raw[1] == ':'
                            && (raw[2] == '\\' || raw[2] == '/')
                            || raw.StartsWith("\\\\", StringComparison.Ordinal);
            if (absolute)
            {
                string abs = raw.Replace('\\', '/').TrimEnd('/');
                string[] absSegs = abs.Substring(abs.IndexOf('/')).Split('/');
                for (int i = 0; i < absSegs.Length; i++)
                {
                    string seg = absSegs[i];
                    if (seg.Length == 0) continue;
                    if (seg == "." || seg == "..") return "calendar";
                    if (seg.IndexOfAny(new[] { '<', '>', '|', '?', '*' }) >= 0) return "calendar";
                }
                return abs;
            }

            string t = raw.Replace('\\', '/').Trim('/');
            if (t.Length == 0) return "calendar";

            string[] segments = t.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Length == 0 || segments[i] == "." || segments[i] == "..") return "calendar";
            }
            if (t.IndexOf(':') >= 0) return "calendar";
            return t;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (double.IsNaN(value)) return min;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        // ---------------------------------------------------------------- 最小 JSON 读取

        private static string ReadString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return null;

            var match = Regex.Match(
                json,
                "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            return match.Success ? Unescape(match.Groups[1].Value) : null;
        }

        private static string ReadStringOr(string json, string key, string fallback)
        {
            string value = ReadString(json, key);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }

        private static bool ReadBool(string json, string key, bool fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;

            var match = Regex.Match(
                json,
                "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)",
                RegexOptions.IgnoreCase);
            if (!match.Success) return fallback;
            return string.Equals(match.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static int ReadInt(string json, string key, int fallback)
        {
            double value = ReadDouble(json, key, double.NaN);
            if (double.IsNaN(value)) return fallback;
            return (int)Math.Round(value);
        }

        private static double ReadDouble(string json, string key, double fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;

            var match = Regex.Match(
                json,
                "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+(?:\\.\\d+)?)");
            if (!match.Success) return fallback;

            double value;
            if (double.TryParse(match.Groups[1].Value,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out value))
            {
                return value;
            }
            return fallback;
        }

        /// <summary>JSON 字符串字面量：转义引号/反斜杠/控制字符，非 ASCII 原样保留（同 py ensure_ascii=False）。</summary>
        private static string JsonString(string value)
        {
            if (value == null) return "\"\"";

            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>取出 key 对应的对象字面量（含花括号），跳过字符串里的花括号。</summary>
        private static string ExtractObject(string json, string key)
        {
            return ExtractBlock(json, key, '{', '}');
        }

        /// <summary>取出 key 对应的数组字面量（含方括号），跳过字符串里的方括号。</summary>
        private static string ExtractArray(string json, string key)
        {
            return ExtractBlock(json, key, '[', ']');
        }

        private static string ExtractBlock(string json, string key, char open, char close)
        {
            if (string.IsNullOrEmpty(json)) return null;

            var match = Regex.Match(
                json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*" + Regex.Escape(open.ToString()));
            if (!match.Success) return null;

            int start = match.Index + match.Length - 1;   // 指向开括号
            int depth = 0;
            bool inString = false;
            bool escape = false;

            for (int i = start; i < json.Length; i++)
            {
                char c = json[i];

                if (inString)
                {
                    if (escape) { escape = false; continue; }
                    if (c == '\\') { escape = true; continue; }
                    if (c == '"') inString = false;
                    continue;
                }

                if (c == '"') { inString = true; continue; }
                if (c == open) { depth++; continue; }

                if (c == close)
                {
                    depth--;
                    if (depth == 0) return json.Substring(start, i - start + 1);
                }
            }

            return null;
        }

        /// <summary>从 text[openIndex]（'{'）开始截出配对的对象字面量。</summary>
        private static string ExtractBraceBlock(string text, int openIndex)
        {
            if (text == null || openIndex < 0 || openIndex >= text.Length || text[openIndex] != '{')
            {
                return null;
            }

            int depth = 0;
            bool inString = false;
            bool escape = false;

            for (int i = openIndex; i < text.Length; i++)
            {
                char c = text[i];

                if (inString)
                {
                    if (escape) { escape = false; continue; }
                    if (c == '\\') { escape = true; continue; }
                    if (c == '"') inString = false;
                    continue;
                }

                if (c == '"') { inString = true; continue; }
                if (c == '{') { depth++; continue; }

                if (c == '}')
                {
                    depth--;
                    if (depth == 0) return text.Substring(openIndex, i - openIndex + 1);
                }
            }

            return null;
        }

        /// <summary>解析 append_targets 数组；跳过没有 path 的项。</summary>
        private static List<AppendTarget> ParseAppendTargets(string json)
        {
            var list = new List<AppendTarget>();

            string array = ExtractArray(json, "append_targets");
            if (string.IsNullOrEmpty(array)) return list;

            int cursor = 0;
            while (cursor < array.Length)
            {
                int open = array.IndexOf('{', cursor);
                if (open < 0) break;

                string obj = ExtractBraceBlock(array, open);
                if (obj == null) break;

                AppendTarget target = ParseAppendTarget(obj);
                if (target != null) list.Add(target);

                cursor = open + obj.Length;
            }

            return list;
        }

        /// <summary>解析单个 {"name","type","path"}；path 为空返回 null。</summary>
        private static AppendTarget ParseAppendTarget(string obj)
        {
            if (string.IsNullOrEmpty(obj)) return null;

            string path = ReadString(obj, "path");
            if (string.IsNullOrWhiteSpace(path)) return null;

            string type = ReadString(obj, "type");
            if (string.IsNullOrWhiteSpace(type)) type = "local";

            string name = ReadString(obj, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                string file = path.Replace('\\', '/');
                int cut = file.LastIndexOf('/');
                name = cut >= 0 ? file.Substring(cut + 1) : file;
            }

            return new AppendTarget(name, type, path);
        }

        /// <summary>
        /// JSON 字符串反转义（单遍扫描）。
        ///
        /// 卡L：旧实现是链式 Replace（先把 <c>\\</c> 换成 <c>\</c>，再把 <c>\n</c> 换成换行），
        /// 于是 Windows 路径里「<c>\notes</c>」这种片段会在第二步被当成换行 —— 本地根直接变成
        /// 非法路径。单遍扫描按 JSON 语义逐字符处理，路径里的 <c>\n</c>（反斜杠 + n）不再误伤。
        /// </summary>
        private static string Unescape(string value)
        {
            if (string.IsNullOrEmpty(value) || value.IndexOf('\\') < 0) return value;

            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c != '\\') { sb.Append(c); continue; }

                if (i + 1 >= value.Length) { sb.Append(c); break; }
                char n = value[++i];

                switch (n)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 < value.Length)
                        {
                            int code;
                            if (int.TryParse(value.Substring(i + 1, 4),
                                    System.Globalization.NumberStyles.HexNumber,
                                    System.Globalization.CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                                break;
                            }
                        }
                        sb.Append("\\u");
                        break;
                    default:
                        sb.Append(n);
                        break;
                }
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// 启动钳屏（卡J D1-07）。
    ///
    /// 判据（D1-07 原文）：窗口矩形与**任一**显示器工作区无交集，或露出来的部分不足
    /// <see cref="Margin"/> 像素（贴边太浅，等于看不见），就挪回**主屏**工作区内并留 40px 边距。
    /// 显示器枚举走 <c>System.Windows.Forms.Screen.AllScreens</c>（工程已 UseWindowsForms）；
    /// 纯计算部分接受注入的工作区列表，自检用合成屏验证，不依赖真机分辨率。
    /// </summary>
    internal static class WindowClamp
    {
        internal const int Margin = 40;

        /// <summary>
        /// 当前 DPI 缩放（物理像素 / DIP）。WPF 的 Left/Top 是 DIP，<c>Screen</c> 给物理像素，
        /// PerMonitorV2 下两者差一个 scale，钳屏前必须换算。取不到就按 100% 处理。
        /// </summary>
        internal static double CurrentDpiScale()
        {
            try
            {
                double dip = System.Windows.SystemParameters.PrimaryScreenWidth;
                System.Windows.Forms.Screen primary = System.Windows.Forms.Screen.PrimaryScreen;
                int physical = primary == null ? 0 : primary.Bounds.Width;
                if (dip > 0 && physical > 0)
                {
                    double scale = physical / dip;
                    if (scale >= 0.5 && scale <= 8) return scale;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("钳屏：取 DPI 缩放失败（按 100% 处理）：" + ex.Message);
            }
            return 1.0;
        }

        /// <summary>所有显示器的工作区，换算成 DIP（与 WPF 的 Left/Top 同口径）。</summary>
        internal static List<Rect> ScreenWorkAreas(double scale)
        {
            double s = scale > 0.1 ? scale : 1.0;
            var list = new List<Rect>();
            try
            {
                System.Windows.Forms.Screen[] screens = System.Windows.Forms.Screen.AllScreens;
                if (screens != null)
                {
                    for (int i = 0; i < screens.Length; i++)
                    {
                        System.Drawing.Rectangle r = screens[i].WorkingArea;
                        list.Add(new Rect(r.X / s, r.Y / s,
                            Math.Max(1, r.Width / s), Math.Max(1, r.Height / s)));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("钳屏：枚举显示器失败：" + ex.Message);
            }
            return list;
        }

        /// <summary>主屏工作区（DIP）；拿不到时给 1920x1080 兜底。</summary>
        internal static Rect PrimaryWorkArea(double scale)
        {
            double s = scale > 0.1 ? scale : 1.0;
            try
            {
                System.Windows.Forms.Screen primary = System.Windows.Forms.Screen.PrimaryScreen;
                if (primary != null)
                {
                    System.Drawing.Rectangle r = primary.WorkingArea;
                    return new Rect(r.X / s, r.Y / s,
                        Math.Max(1, r.Width / s), Math.Max(1, r.Height / s));
                }
            }
            catch (Exception ex)
            {
                Log.Warn("钳屏：取主屏失败：" + ex.Message);
            }
            return new Rect(0, 0, 1920, 1080);
        }

        /// <summary>
        /// 需要挪动时返回 true，<paramref name="result"/> 是钳后的矩形（落在主屏工作区内、四边各留 40px）。
        /// 只要窗口在任一屏上「露得够多」（宽高都 ≥ 40px 的交集），就原样返回 false。
        /// </summary>
        internal static bool Clamp(Rect rect, IList<Rect> workAreas, Rect primary, out Rect result)
        {
            result = rect;
            if (rect.Width <= 0 || rect.Height <= 0) return false;

            if (workAreas != null)
            {
                for (int i = 0; i < workAreas.Count; i++)
                {
                    if (VisibleEnough(rect, workAreas[i])) return false;
                }
            }

            // 尺寸先收进工作区（超大窗口不能钳出屏外），再按 40px 边距定位
            double maxW = Math.Max(1, primary.Width - 2 * Margin);
            double maxH = Math.Max(1, primary.Height - 2 * Margin);
            double w = Math.Min(rect.Width, maxW);
            double h = Math.Min(rect.Height, maxH);

            double left = ClampValue(rect.Left, primary.Left + Margin, primary.Right - Margin - w);
            double top = ClampValue(rect.Top, primary.Top + Margin, primary.Bottom - Margin - h);

            result = new Rect(left, top, w, h);
            return Math.Abs(left - rect.Left) > 0.5 || Math.Abs(top - rect.Top) > 0.5
                   || Math.Abs(w - rect.Width) > 0.5 || Math.Abs(h - rect.Height) > 0.5;
        }

        /// <summary>交集宽高都不小于 margin 才算「看得见」。</summary>
        private static bool VisibleEnough(Rect window, Rect work)
        {
            Rect inter = Rect.Intersect(window, work);
            if (inter.IsEmpty) return false;
            return inter.Width >= Margin && inter.Height >= Margin;
        }

        private static double ClampValue(double value, double min, double max)
        {
            if (max < min) return min;   // 工作区比窗口还小：贴左上角，至少保证左上可见
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}