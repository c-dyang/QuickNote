using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileStore;
using QuickNote.Cs.Views;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 卡S §2.3：标签类型（决定标签底色）。
    ///
    /// 全部由 <see cref="TabDocument"/> 的既有字段推导，**不新增第二份状态**：
    ///   · <see cref="PinnedDraft"/> = 常驻草稿（IsDraft，启动后唯一、不可关、自动落盘）
    ///   · <see cref="TempDraft"/>   = 临时草稿（IsScratch 但不是 IsDraft，Ctrl+N 新建）
    ///   · <see cref="Local"/>       = 本地文件（Store.Root 是本地绝对路径）
    ///   · <see cref="Remote"/>      = 远端文件（WebDAV 等非本地根）
    /// </summary>
    public enum TabKind
    {
        PinnedDraft = 0,
        TempDraft = 1,
        Local = 2,
        Remote = 3
    }

    /// <summary>
    /// 卡S §2.3：四种标签类型的底色（浅色 / 深色两套）。
    ///
    /// 色值只在这里定义一处 —— 模板注入、开关关闭时的回落都由本类算，
    /// 免得 XAML、代码各写一份而漂移。顺序与 <see cref="TabKind"/> 的枚举值一一对应。
    /// </summary>
    public static class TabKindColors
    {
        /// <summary>浅色主题：四类统一明度、低饱和、色相拉开 —— 一眼能分，又不像彩条。</summary>
        private static readonly string[] LightPalette = { "#F7F0E4", "#EFEFF3", "#E6EDF8", "#E7F1EA" };

        /// <summary>深色主题：同色相压暗，避免在暗底上跳出来。</summary>
        private static readonly string[] DarkPalette = { "#3B3428", "#2D2D35", "#233044", "#23352B" };

        /// <summary>取一套（浅/深）的四个 hex 颜色，顺序 = <see cref="TabKind"/> 枚举值。</summary>
        public static string[] For(bool dark)
        {
            string[] src = dark ? DarkPalette : LightPalette;
            return new[] { src[0], src[1], src[2], src[3] };   // 拷贝出去，调用方改不坏面板
        }

        /// <summary>单个类型的颜色（配置关闭时返回 null ⇒ 不注入，走主题默认底色）。</summary>
        public static string ForKind(TabKind kind, bool dark, bool enabled)
        {
            if (!enabled) return null;
            string[] palette = For(dark);
            int index = (int)kind;
            return index >= 0 && index < palette.Length ? palette[index] : null;
        }

        internal static SolidColorBrush Brush(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            try
            {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch (Exception ex)
            {
                Log.Warn("标签配色：色值解析失败 " + hex + "：" + ex.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// 一个标签页的完整上下文。
    ///
    /// ⚠ 批C 的定案：<see cref="CodeEditor"/> 自己不知道文件路径，路径只能记在**外面**。
    ///   所以这里把「后端 + 相对路径」和编辑器实例绑在一起，TabItem.Tag 指回本对象。
    /// </summary>
    public sealed class TabDocument
    {
        internal TabDocument() { }

        /// <summary>数据层后端（草稿标签为 null）。</summary>
        public IFileStore Store { get; internal set; }

        /// <summary>相对后端的路径（草稿标签为 null）。</summary>
        public string Path { get; internal set; }

        /// <summary>不含脏标记 * 的显示名。</summary>
        public string BaseHeader { get; internal set; }

        /// <summary>草稿标签：Ctrl+S 走「另存」。</summary>
        public bool IsScratch { get; internal set; }

        /// <summary>
        /// 永久草稿标签（2026-11-27 卡D）：启动时唯一的那个「草稿」，内容变化后
        /// 防抖落盘 <c>&lt;data&gt;\__scratch.md</c>；真退出时不再另写 <c>__unsaved_*</c>。
        /// 与之相对，Ctrl+N 新建的临时标签 <see cref="IsScratch"/>=true 但 IsDraft=false。
        /// </summary>
        public bool IsDraft { get; internal set; }

        /// <summary>
        /// 卡L D8-10：这是 temp_cache 恢复出来的「灰色临时标签」。
        /// Header 带 <see cref="TabManager.TempTabPrefix"/> 前缀，TabItem 前景是灰字。
        /// </summary>
        public bool IsTempEntry { get; internal set; }

        /// <summary>
        /// 卡AC：这是「上次会话未保存」恢复出来的标签（<c>data\autosave</c> 的快照）。
        /// 恒为 <see cref="IsScratch"/>=true；<see cref="TabManager.RecoveredAutosaveTabs"/> 与临时树第四类都靠它。
        /// </summary>
        public bool IsAutosaveRecovered { get; internal set; }

        /// <summary>
        /// 卡AC：恢复出来的快照原来指向哪里（Ctrl+S 时用它问「覆盖原路径 / 另存为」）。
        /// **绝不自动写回** —— 只有用户显式保存才用到它。
        /// </summary>
        public AutosaveEntry RecoverTarget { get; internal set; }

        public CodeEditor Editor { get; internal set; }

        public TabItem Item { get; internal set; }

        /// <summary>完整位置：本地是绝对路径，远端是 URL，草稿是占位文案。</summary>
        public string FullLocation
        {
            get
            {
                if (IsScratch || Store == null) return "（未保存草稿）";
                string root = (Store.Root ?? string.Empty).TrimEnd('/', '\\');
                string rel = (Path ?? string.Empty).Replace('\\', '/').TrimStart('/');
                return rel.Length == 0 ? root : root + "/" + rel;
            }
        }

        /// <summary>是否本地后端（决定「打开定位」能不能走资源管理器）。</summary>
        public bool IsLocal
        {
            get { return Store != null && System.IO.Path.IsPathRooted(Store.Root ?? string.Empty); }
        }

        /// <summary>
        /// 卡S §2.3：标签类型（推导得来，不另存字段 —— <see cref="IsDraft"/> 等仍是唯一事实源）。
        /// 草稿优先于本地/远端：草稿的 Store 恒为 null。
        /// </summary>
        public TabKind Kind
        {
            get
            {
                if (IsDraft) return TabKind.PinnedDraft;
                if (IsScratch) return TabKind.TempDraft;
                return IsLocal ? TabKind.Local : TabKind.Remote;
            }
        }
    }

    /// <summary>
    /// 标签页状态机（域 8）。
    ///
    /// 职责：
    ///   · 打开去重（同一 后端+路径 只留一个 Tab）、选中、关闭；
    ///   · 脏标记**只做投影** —— <see cref="CodeEditor.DirtyChanged"/> 是唯一事实源，
    ///     这里不存第二份 bool，只把 Tab.Header 重新拼成 "*名称" / "名称"；
    ///   · 保存 / 另存 / 重载 / 关闭前询问。
    ///
    /// 宿主（EditorPane）负责把 <see cref="Items"/> 绑到 TabControl，并把双击 / 右键交给这里。
    /// </summary>
    public sealed class TabManager
    {
        /// <summary>永久草稿的落盘文件名（与 py 版 SCRATCH_PATH 一致：<b>单下划线</b>）。</summary>
        public const string ScratchFileName = "__scratch.md";

        /// <summary>未保存标签缓冲区的文件名前缀（py：<c>__unsaved_&lt;YYYYMMDD_HHMMSS&gt;_&lt;name&gt;.md</c>）。</summary>
        public const string UnsavedFilePrefix = "__unsaved_";

        /// <summary>卡L D8-10：灰色临时标签的 Header 前缀（py 用「·」示意「临时」）。</summary>
        public const string TempTabPrefix = "· ";

        /// <summary>文件名里的非法字符（B2 的「安全名」规则之一）。</summary>
        private const string InvalidNameChars = "\\/:*?\"<>|";

        /// <summary>回收 __unsaved_* 的路径口径（与 py 的 <c>re.compile(r'__unsaved_(\d{8}_\d{6})_(.+)\.md$')</c> 等价）。</summary>
        private static readonly Regex UnsavedFilePattern =
            new Regex(@"^__unsaved_(\d{8}_\d{6})_(.+)\.md$", RegexOptions.Compiled);

        private readonly ObservableCollection<TabItem> _items = new ObservableCollection<TabItem>();
        private bool _wordWrap;
        private bool _markdownAutocomplete = true;
        private bool _draftCalculation = true;
        private int _tempSeq;
        private DispatcherTimer _scratchTimer;
        private DispatcherTimer _autosaveTimer;
        private readonly List<TabDocument> _autosavePending = new List<TabDocument>();
        private AutosaveStore _autosave;
        private string _dataDir;
        private TabControl _host;
        private bool _tabColorByKind = true;   // 卡S：默认开（用户要「按标签类型区分底色」）

        public TabManager()
        {
            DataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            ScratchDebounceMs = 500;
            DraftAutoSave = true;
            AutosaveEnabled = true;
            AutosaveDebounceMs = 800;
        }

        /// <summary>
        /// B1/B2 的落盘目录（默认 <c>&lt;exe目录&gt;\data</c>，与 py 的 data_dir() 同口径）。
        /// 必须落在 data 下，**不能**写 local_root / WebDAV —— 否则会污染用户的笔记树。
        /// selftest 会把它指到临时目录。
        /// </summary>
        public string DataDir
        {
            get { return _dataDir; }
            set
            {
                _dataDir = value;
                _autosave = null;      // 目录换了 ⇒ 快照仓跟着换（自检会反复改）
            }
        }

        /// <summary>草稿落盘防抖时长（毫秒），默认 500（卡D 自定，规格书未写）。</summary>
        public int ScratchDebounceMs { get; set; }

        /// <summary>卡AC：正式文件实时快照的防抖时长（毫秒），规格书 §2 定 800。</summary>
        public int AutosaveDebounceMs { get; set; }

        /// <summary>卡AC：false = 不写实时快照（自检跑真实窗口时用，避免污染用户的 data\autosave）。</summary>
        public bool AutosaveEnabled { get; set; }

        /// <summary>卡AC：正式文件的实时快照仓（唯一写入方；只落本地 data\autosave）。</summary>
        public AutosaveStore Autosave
        {
            get { return _autosave ?? (_autosave = new AutosaveStore(DataDir)); }
        }

        /// <summary>false = 不自动落草稿（只读场景 / 极少数排障用）。</summary>
        public bool DraftAutoSave { get; set; }

        /// <summary>状态栏出口（EditorWindow.SetStatus）。</summary>
        public Action<string> StatusSink { get; set; }

        /// <summary>光标行列出口（EditorWindow.SetCursorInfo）。</summary>
        public Action<int, int> CaretSink { get; set; }

        /// <summary>
        /// 卡L D5-04：任一标签的脏状态发生变化（键入 / 保存 / 外部写回）。
        /// 宿主用它刷新空态提示（草稿一旦有内容就不再是空态）。
        /// </summary>
        public Action ContentChanged { get; set; }

        /// <summary>真正承载 Tab 的 TabControl（选中态来自它，不另存一份）。</summary>
        public TabControl Host
        {
            get { return _host; }
            set
            {
                _host = value;
                // 卡S：宿主刚接上时把标签底色的现状补齐（此时通常还没有标签，CreateDocument 会逐个贴）
                ApplyTabColors();
            }
        }

        /// <summary>
        /// 卡S §2.3：标签按类型配色开关（配置键 <c>tab_color_by_kind</c>，默认开）。
        /// 关闭 ⇒ 每个标签的 HeaderTemplate 置空，回到主题默认底色（不改任何别的样式）。
        /// </summary>
        public bool TabColorByKind
        {
            get { return _tabColorByKind; }
            set
            {
                if (_tabColorByKind == value) return;
                _tabColorByKind = value;
                ApplyTabColors();
            }
        }

        /// <summary>
        /// 卡S：把配色模板（重新）贴到全部已有标签上。开关关闭 ⇒ 模板置空 = 主题默认。
        /// 只用 <see cref="TabItem.HeaderTemplate"/>，**不动** TabControl.ItemTemplate ——
        /// 本工程的 ItemsSource 里放的是现成的 TabItem，ItemTemplate 会落到 Content（编辑器）上。
        /// </summary>
        public void ApplyTabColors()
        {
            DataTemplate template = BuildHeaderTemplate(_tabColorByKind, UiTheme.IsDark);
            foreach (TabItem item in _items)
            {
                if (item == null) continue;
                try { item.HeaderTemplate = template; }
                catch (Exception ex) { Log.Warn("TabManager：贴标签配色模板失败：" + ex.Message); }
            }
        }

        /// <summary>
        /// 卡S：造标签头的配色模板。<paramref name="enabled"/>=false 时返回 null（不注入任何背景色）。
        /// 背景走 <see cref="Border"/> + 4 个 <see cref="DataTrigger"/>（条件 = TabItem.Tag 上的 <see cref="TabDocument.Kind"/>）。
        /// </summary>
        internal static DataTemplate BuildHeaderTemplate(bool enabled, bool dark)
        {
            if (!enabled) return null;

            string[] palette = TabKindColors.For(dark);

            var border = new FrameworkElementFactory(typeof(Border), "KindBorder");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetValue(Border.PaddingProperty, new Thickness(8, 2, 8, 2));
            border.SetValue(Border.BackgroundProperty, TabKindColors.Brush(palette[(int)TabKind.Local]));

            var text = new FrameworkElementFactory(typeof(TextBlock));
            // 标签头模板的 DataContext 是 Header 字符串本身，回不到 TabItem ⇒ 必须按祖先取
            text.SetBinding(TextBlock.TextProperty, new Binding("Header")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(TabItem), 1)
            });
            border.AppendChild(text);

            var template = new DataTemplate(typeof(TabItem)) { VisualTree = border };

            foreach (TabKind kind in new[] { TabKind.PinnedDraft, TabKind.TempDraft, TabKind.Local, TabKind.Remote })
            {
                var trigger = new DataTrigger
                {
                    Binding = new Binding("Tag.Kind")
                    {
                        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(TabItem), 1)
                    },
                    Value = kind
                };
                trigger.Setters.Add(new Setter(Border.BackgroundProperty,
                    TabKindColors.Brush(palette[(int)kind]), "KindBorder"));
                template.Triggers.Add(trigger);
            }

            return template;
        }

        /// <summary>
        /// true = 不弹任何 MessageBox（selftest / 批处理用）。
        /// 关闭询问会按「否 = 丢弃」处理，错误只进日志与状态栏，保证不会卡住进程。
        /// </summary>
        public bool SuppressPrompts { get; set; }

        // ---------------------------------------------------------------- 卡U §2.1：可注入的交互出口
        //
        // 自检要「既不出真框，又能数调用次数、还能指定回答」，所以把两个 MessageBox 收口成委托。
        // 生产路径下三个属性都是 null ⇒ 走原来的 MessageBox / SaveFileDialog，行为逐字不变。

        /// <summary>非 null 时替代关闭询问框（YesNoCancel 语义不变）。</summary>
        internal Func<string, MessageBoxResult> ConfirmOverride { get; set; }

        /// <summary>非 null 时替代「仅告知」的警告框（草稿拒关 / 写盘失败等）。</summary>
        internal Action<string> WarnOverride { get; set; }

        /// <summary>非 null 时替代「草稿另存为」对话框（自检注入假实现，断言被调用次数）。</summary>
        internal Func<TabDocument, bool> SaveScratchAsOverride { get; set; }

        /// <summary>cardF2：当前动态根目录（宿主跟随当前文档更新；无根返回 null）。</summary>
        public Func<string> RootDirectoryProvider { get; set; }

        /// <summary>cardF2：上次另存目录（另存成功后记下）。</summary>
        public string LastSaveDirectory { get; internal set; }

        /// <summary>
        /// cardF2 §二.5：另存为默认目录 = 当前根目录 → 上次另存目录 → 桌面。
        /// 前两个不存在（空 / 目录不在）就顺延到下一档。
        /// </summary>
        internal static string ResolveSaveAsDefaultDirectory(string rootDir, string lastDir, string desktopDir)
        {
            string root = (rootDir ?? string.Empty).Trim();
            if (root.Length > 0 && Directory.Exists(root)) return Path.GetFullPath(root);

            string last = (lastDir ?? string.Empty).Trim();
            if (last.Length > 0 && Directory.Exists(last)) return Path.GetFullPath(last);

            string desktop = (desktopDir ?? string.Empty).Trim();
            if (desktop.Length > 0 && Directory.Exists(desktop)) return Path.GetFullPath(desktop);

            string fallback = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return string.IsNullOrEmpty(desktop) ? fallback : desktop;
        }

        /// <summary>当前另存为应使用的默认目录（自检可直接断言）。</summary>
        internal string SaveAsDefaultDirectory
        {
            get
            {
                string root = null;
                var provider = RootDirectoryProvider;
                if (provider != null)
                {
                    try { root = provider(); }
                    catch { root = null; }
                }
                return ResolveSaveAsDefaultDirectory(
                    root,
                    LastSaveDirectory,
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            }
        }

        /// <summary>换行开关：新开的编辑器实例沿用当前设置。</summary>
        public bool WordWrap
        {
            get { return _wordWrap; }
            set
            {
                _wordWrap = value;
                foreach (var doc in Documents) doc.Editor.WordWrap = value;
            }
        }

        /// <summary>
        /// Markdown 补全总开关（配置 <c>md_autocomplete</c>）：既推给已打开的标签，
        /// 也作为新标签的初值 —— 不在 EditorWindow 里再存一份。
        /// </summary>
        public bool MarkdownAutocomplete
        {
            get { return _markdownAutocomplete; }
            set
            {
                _markdownAutocomplete = value;
                foreach (var doc in Documents) doc.Editor.MarkdownAutocomplete = value;
            }
        }

        /// <summary>草稿行内计算总开关（配置 <c>draft_calc</c>），下发口径同 <see cref="MarkdownAutocomplete"/>。</summary>
        public bool DraftCalculation
        {
            get { return _draftCalculation; }
            set
            {
                _draftCalculation = value;
                foreach (var doc in Documents) doc.Editor.DraftCalculation = value;
            }
        }

        public ObservableCollection<TabItem> Items
        {
            get { return _items; }
        }

        public IReadOnlyList<TabDocument> Documents
        {
            get
            {
                return _items.Select(i => i.Tag as TabDocument)
                             .Where(d => d != null)
                             .ToList();
            }
        }

        /// <summary>当前选中的标签（TabControl.SelectedItem 是唯一事实源）。</summary>
        public TabDocument CurrentDocument
        {
            get
            {
                if (Host == null) return null;
                var item = Host.SelectedItem as TabItem;
                return item == null ? null : item.Tag as TabDocument;
            }
        }

        // ---------------------------------------------------------------- 打开

        /// <summary>
        /// 打开一个文件。已打开则只激活，不重复读盘。
        /// 读盘失败会抛出（由 EditorWindow 统一提示），这里不吞异常。
        /// </summary>
        public async Task<TabDocument> OpenAsync(IFileStore store, string path, string displayName = null)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));

            string relative = NormalizeRelative(path);

            var existing = FindByPath(store, relative);
            if (existing != null)
            {
                Select(existing);
                return existing;
            }

            string text = await store.ReadTextAsync(relative).ConfigureAwait(true);
            string header = string.IsNullOrWhiteSpace(displayName) ? NameOf(relative) : displayName;

            return CreateDocument(store, relative, header, text, false);
        }

        /// <summary>
        /// Ctrl+N 新建**临时**标签（Header = 未命名N，Ctrl+S 走另存）。
        /// 与 py 的 <c>_create_temp_tab</c> 对齐：真退出时脏内容落 __unsaved_*.md。
        /// </summary>
        public TabDocument NewScratch()
        {
            _tempSeq++;
            var doc = CreateDocument(null, null, "未命名" + _tempSeq, string.Empty, true, false);
            Report("新建临时标签：" + doc.BaseHeader);
            return doc;
        }

        /// <summary>
        /// 启动时的**永久草稿**标签（与 py 的 <c>_init_draft_tab</c> 对齐）：唯一一个，内容自动落盘。
        /// <paramref name="content"/> 为 null 时从 <c>__scratch.md</c> 读。
        /// </summary>
        public TabDocument NewDraft(string content = null)
        {
            string text = content ?? ReadScratchFile();
            var doc = CreateDocument(null, null, "草稿", text, true, true);
            Report(string.IsNullOrEmpty(text) ? "草稿 — 随时记录，自动保存" : "草稿已恢复（自动保存）");
            return doc;
        }

        /// <summary>
        /// 2026-11-28（用户纠正）：永久草稿标签。py 版是「开软件固定显示草稿、且不可关闭」，
        /// C# 重写时只保留了创建、没保留这两条约束。
        /// </summary>
        public TabDocument Draft
        {
            get { return Documents.FirstOrDefault(d => d != null && d.IsDraft); }
        }

        /// <summary>把草稿标签选中并显示（启动收尾 / 关闭其他 之后调用）。</summary>
        public void SelectDraft()
        {
            TabDocument doc = Draft;
            if (doc == null || doc.Item == null) return;
            try
            {
                Host.SelectedItem = doc.Item;
                doc.Editor.Focus();
            }
            catch (Exception ex) { Log.Warn("TabManager：选中草稿失败 " + ex.Message); }
        }

        /// <summary>没有草稿就补一个（防御：任何路径把标签清空后仍保证有草稿）。</summary>
        public TabDocument EnsureDraft()
        {
            TabDocument doc = Draft;
            if (doc != null) return doc;
            Log.Warn("TabManager：检测到没有草稿标签，补建一个");
            return NewDraft(null);
        }

        // ---------------------------------------------------------------- B1 永久草稿落盘

        /// <summary>草稿落盘路径：<c>&lt;data&gt;\__scratch.md</c>。</summary>
        public string ScratchPath
        {
            get { return Path.Combine(DataDir, ScratchFileName); }
        }

        /// <summary>读 __scratch.md；文件不存在 / 读失败一律返回空串（启动不能因为草稿读不出来就挂）。</summary>
        public string ReadScratchFile()
        {
            try
            {
                string path = ScratchPath;
                if (!File.Exists(path)) return string.Empty;
                string text = File.ReadAllText(path, Encoding.UTF8);
                Log.Info("TabManager：已读到草稿 " + path + "（" + text.Length + " 字符）");
                return text;
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：读草稿失败（按空草稿处理）：" + ex.Message);
                return string.Empty;
            }
        }

        /// <summary>
        /// B1：把永久草稿的内容写盘（UTF-8 **无 BOM**、<c>\n</c> 换行）。
        /// 返回是否真的写了。没有草稿标签时什么也不做。
        /// </summary>
        public bool FlushDraft()
        {
            TabDocument doc = Documents.FirstOrDefault(d => d != null && d.IsDraft);
            if (doc == null || doc.Editor == null) return false;

            try
            {
                Directory.CreateDirectory(DataDir);
                string text = NormalizeNewlines(doc.Editor.Text);
                File.WriteAllText(ScratchPath, text, new UTF8Encoding(false));
                Log.Info("TabManager：草稿已落盘 " + ScratchPath + "（" + text.Length + " 字符）");
                return true;
            }
            catch (Exception ex)
            {
                // 与 py 的 _save_scratch 一致：保存失败不打扰用户，只留日志
                Log.Warn("TabManager：草稿落盘失败：" + ex.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- B2 退出落盘 / 启动回收

        /// <summary>
        /// B2：真退出前，把所有「脏 + 没有磁盘落点 + 不是永久草稿」的标签写到
        /// <c>&lt;data&gt;\__unsaved_&lt;YYYYMMDD_HHMMSS&gt;_&lt;安全名&gt;.md</c>。返回写出的文件数。
        ///
        /// 与 B1 去重：草稿标签走 __scratch.md，这里直接跳过 —— 同一份内容绝不写两份。
        /// 空内容（只有空白）不写，与 py 的 <c>content.strip()</c> 判据一致。
        /// </summary>
        public int SaveUnsavedOnExit(DateTime? now = null)
        {
            string stamp = (now ?? DateTime.Now).ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            int written = 0;

            foreach (TabDocument doc in Documents.ToList())
            {
                if (doc == null || doc.Editor == null) continue;
                if (doc.IsDraft) continue;                                        // 草稿归 B1
                if (!doc.Editor.IsDirty) continue;

                if (doc.Store != null && !string.IsNullOrEmpty(doc.Path))
                {
                    // 卡AC §2.5：正式文件的实时快照是**唯一写入方** —— 这里不再写第二份内容，
                    // 只把它「升格」成存档（同一个文件换个名字），保证临时树三类显示不变。
                    if (PromoteSnapshotToArchive(doc, stamp)) written++;
                    continue;
                }

                string text = doc.Editor.Text ?? string.Empty;
                if (text.Trim().Length == 0) continue;

                try
                {
                    Directory.CreateDirectory(DataDir);
                    string name = SafeFileName(doc.BaseHeader);
                    string path = UniqueUnsavedPath(stamp, name);
                    File.WriteAllText(path, text, new UTF8Encoding(false));
                    written++;
                    Log.Info("TabManager：退出落盘 " + path + "（" + text.Length + " 字符）");
                }
                catch (Exception ex)
                {
                    Log.Warn("TabManager：退出落盘失败（" + doc.BaseHeader + "）：" + ex.Message);
                }
            }

            return written;
        }

        /// <summary>
        /// B2：启动时把 <c>__unsaved_*</c> 回收成临时标签（按时间戳从旧到新，最后一个获得焦点）。
        /// 返回回收的标签数。
        ///
        /// 卡U §2.4：恢复成功后「消费」掉存档（rename → .restored → 删）——
        /// 否则每次启动都把同一份内容再回收一遍，标签越积越多。
        /// 空文件仍不建标签、不动盘（沿用卡D 的保守口径）。
        /// </summary>
        public int RestoreUnsavedTabs()
        {
            if (!Directory.Exists(DataDir)) return 0;

            var found = new List<Tuple<string, string, string>>();   // (path, stamp, name)
            try
            {
                foreach (string file in Directory.GetFiles(DataDir, UnsavedFilePrefix + "*.md"))
                {
                    Match m = UnsavedFilePattern.Match(Path.GetFileName(file));
                    if (!m.Success)
                    {
                        Log.Warn("TabManager：跳过不合规的未保存文件 " + Path.GetFileName(file));
                        continue;
                    }
                    found.Add(Tuple.Create(file, m.Groups[1].Value, m.Groups[2].Value));
                }
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：扫描 __unsaved_* 失败：" + ex.Message);
                return 0;
            }

            if (found.Count == 0) return 0;

            found.Sort(delegate(Tuple<string, string, string> a, Tuple<string, string, string> b)
            {
                return string.CompareOrdinal(a.Item2, b.Item2);
            });

            int restored = 0;
            foreach (var entry in found)
            {
                string text;
                try { text = File.ReadAllText(entry.Item1, Encoding.UTF8); }
                catch (Exception ex)
                {
                    Log.Warn("TabManager：读未保存文件失败 " + entry.Item1 + "：" + ex.Message);
                    continue;
                }

                if (text.Trim().Length == 0)
                {
                    Log.Warn("TabManager：未保存文件为空，跳过（不删）" + entry.Item1);
                    continue;
                }

                _tempSeq++;
                var doc = CreateDocument(null, null, entry.Item3, text, true, false);
                doc.Editor.MarkSaved();     // 恢复出来的内容视为已落盘（脏标记只对本次会话的改动负责）
                ApplyHeader(doc);
                restored++;
                Log.Info("TabManager：已恢复未保存标签 " + entry.Item3 + "（" + entry.Item1 + "）");

                // 卡U §2.4：恢复成功才「消费」存档 —— 先 rename 成 .restored，再删。
                // 删不掉就留 .restored（不匹配 __unsaved_*.md，下次不会再恢复一遍）。
                ConsumeUnsavedFile(entry.Item1);
            }

            if (restored > 0) Report("已恢复 " + restored + " 个未保存的临时标签");
            return restored;
        }

        // ---------------------------------------------------------------- 卡U §2.2 / §2.3 / §2.4

        /// <summary>
        /// 卡U §2.2：退出时同步保存一个「有磁盘落点」的标签。
        ///
        /// 为什么不用 <see cref="SaveAsync(TabDocument)"/>：那边是 <c>await ... ConfigureAwait(true)</c>，
        /// 在退出路径（UI 线程同步阻塞）里等它会把续体排到已被占住的 Dispatcher 上 —— 直接死锁。
        /// 这里只等 store 的 Task（LocalFileStore 内部是 ConfigureAwait(false)），写完立刻回 UI 线程改脏标记。
        /// 失败不弹框（退出时不该再拦人），只 Log.Warn + 状态栏。
        /// </summary>
        public bool SaveOnExit(TabDocument doc)
        {
            if (doc == null || doc.Editor == null) return false;
            if (doc.IsScratch) return SaveScratchAs(doc);

            try
            {
                doc.Store.WriteTextAsync(doc.Path, doc.Editor.Text).GetAwaiter().GetResult();
                doc.Editor.MarkSaved();
                ApplyHeader(doc);
                ClearAutosave(doc);            // 卡AC：退出前保存成功同样要清快照
                Report("已保存：" + doc.BaseHeader);
                Log.Info("TabManager：退出前已保存 " + doc.FullLocation);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：退出前保存失败（" + doc.FullLocation + "）：" + ex.Message);
                Report("退出前保存失败：" + doc.BaseHeader + "（" + ex.Message + "）");
                return false;
            }
        }

        /// <summary>
        /// 卡U §2.4：消费掉一个已恢复的 <c>__unsaved_*.md</c> —— 先 rename 成 <c>.restored</c> 再删。
        /// 删不掉就留 <c>.restored</c>（不匹配恢复用的正则，下次不会再被回收），并记一条 Warn。
        /// 全程不抛：回收流程不能因为一个删不掉的旧文件就中断。
        /// </summary>
        private void ConsumeUnsavedFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;

            string parked = path + ".restored";
            try
            {
                if (File.Exists(parked)) File.Delete(parked);
                File.Move(path, parked);
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：未保存存档改名失败（保留原文件，下次会再恢复）：" + path + "：" + ex.Message);
                return;
            }

            try
            {
                File.Delete(parked);
                Log.Info("TabManager：已消费未保存存档 " + path);
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：.restored 删除失败（留着，不参与下次恢复）：" + parked + "：" + ex.Message);
                Report("未能清理存档文件：" + Path.GetFileName(parked));
            }
        }

        /// <summary>
        /// 卡U §2.3：把一条 <c>__unsaved_*.md</c> 存档打开成临时标签（树里「[存档]」节点双击/展开）。
        /// 名称取正则里的第二组（原始标题），内容原样读入并视为已落盘（脏标记只对本次会话的改动负责）。
        /// 读失败返回 null 并报状态栏 —— 不抛给树。
        /// </summary>
        public TabDocument OpenUnsavedArchive(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return null;

            string fileName;
            try { fileName = Path.GetFileName(fullPath); }
            catch (Exception ex)
            {
                Log.Warn("TabManager：存档路径非法：" + fullPath + "：" + ex.Message);
                return null;
            }

            Match m = UnsavedFilePattern.Match(fileName ?? string.Empty);
            string display = m.Success ? m.Groups[2].Value : Path.GetFileNameWithoutExtension(fileName);

            string text;
            try { text = File.ReadAllText(fullPath, Encoding.UTF8); }
            catch (Exception ex)
            {
                Log.Warn("TabManager：读存档失败 " + fullPath + "：" + ex.Message);
                Report("读存档失败：" + (fileName ?? fullPath) + "（" + ex.Message + "）");
                return null;
            }

            if (text.Trim().Length == 0)
            {
                Report("存档是空的：" + (fileName ?? fullPath));
                Log.Warn("TabManager：存档内容为空，不建标签 " + fullPath);
                return null;
            }

            _tempSeq++;
            var doc = CreateDocument(null, null, display, text, true, false);
            doc.Editor.MarkSaved();
            ApplyHeader(doc);
            Report("已打开存档：" + display);
            Log.Info("TabManager：从存档打开临时标签 " + display + "（" + fullPath + "）");
            return doc;
        }

        // ---------------------------------------------------------------- 卡L D8-10 灰色临时标签

        /// <summary>
        /// 卡L D8-10：为一条 temp_cache 条目建「灰色标签」。
        /// Header 加 <see cref="TempTabPrefix"/> 前缀、前景灰字、ToolTip 标「临时缓存」；
        /// 有 Store（temp 区本地根）+ 相对路径，所以 Ctrl+S 仍能写回原临时文件。
        /// 同名标签已存在时只激活，不重复建。
        /// </summary>
        public TabDocument NewTempEntryTab(string name, string text, IFileStore store)
        {
            // 2026-11-28（主 agent 修）：BaseHeader 只存**纯名字**，`· ` 前缀由 ApplyHeader 投影。
            // 原来把前缀拼进 BaseHeader，一旦变脏 ApplyHeader 会在最前面加 `*`，视觉上 `·` 被挤掉
            // （实拍见 _cb_out/cardL/calc-preview.png：`* cardl-ttl-demo.md`，临时标记消失）。
            string header = name ?? string.Empty;

            foreach (TabDocument existing in Documents)
            {
                if (existing == null || !existing.IsTempEntry) continue;
                if (!string.Equals(existing.BaseHeader, header, StringComparison.Ordinal)) continue;
                Select(existing);
                return existing;
            }

            TabDocument doc = CreateDocument(store, name, header, text ?? string.Empty, false, false);
            doc.IsTempEntry = true;
            doc.Editor.MarkSaved();          // 恢复出来的内容视为已落盘
            ApplyHeader(doc);                // 让 `· ` 前缀立刻出现在标题上

            try
            {
                doc.Item.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x96));
                doc.Item.ToolTip = "临时缓存：" + (name ?? string.Empty);
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：临时标签灰字设置失败（不影响功能）：" + ex.Message);
            }

            ApplyHeader(doc);
            Log.Info("TabManager：新建临时缓存标签 " + header + "（" + doc.FullLocation + "）");
            return doc;
        }

        /// <summary>
        /// 卡L D8-10：启动恢复 —— 把**有效**的 temp_cache 条目建成灰色标签。
        /// 只读 <c>&lt;tempDir&gt;\&lt;name&gt;</c>；文件不存在就跳过（不删缓存记录，交给下一次 TTL 清理）。
        /// 返回建出的标签数。
        /// </summary>
        public int RestoreTempTabs(IEnumerable<TempCacheItem> entries, string tempDir)
        {
            if (entries == null || string.IsNullOrWhiteSpace(tempDir)) return 0;

            IFileStore store;
            try
            {
                store = new FileStoreFactory().CreateLocal(tempDir);
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：临时区不可用，跳过临时标签恢复（" + tempDir + "）：" + ex.Message);
                return 0;
            }

            int restored = 0;
            foreach (TempCacheItem entry in entries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Name)) continue;

                string full;
                try { full = Path.Combine(tempDir, entry.Name); }
                catch (Exception ex)
                {
                    Log.Warn("TabManager：临时条目路径非法，跳过 " + entry.Name + "：" + ex.Message);
                    continue;
                }

                string text;
                try
                {
                    if (!File.Exists(full))
                    {
                        Log.Warn("TabManager：临时缓存文件不存在，跳过 " + full);
                        continue;
                    }
                    text = File.ReadAllText(full, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    Log.Warn("TabManager：读临时缓存失败 " + full + "：" + ex.Message);
                    continue;
                }

                NewTempEntryTab(entry.Name, text, store);
                restored++;
            }

            if (restored > 0) Report("已恢复 " + restored + " 个临时缓存标签（灰色）");
            return restored;
        }

        // ---------------------------------------------------------------- B1/B2 内部

        private void ScheduleDraftSave()
        {
            if (!DraftAutoSave) return;

            if (_scratchTimer == null)
            {
                _scratchTimer = new DispatcherTimer(DispatcherPriority.Background);
                _scratchTimer.Tick += delegate
                {
                    _scratchTimer.Stop();
                    FlushDraft();
                };
            }

            _scratchTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, ScratchDebounceMs));
            _scratchTimer.Stop();   // 重新计时（防抖，不是节流）
            _scratchTimer.Start();
        }

        /// <summary>
        /// 卡AC §2.5：正常退出时把正式文件的 RealTime 快照**升格**成 <c>__unsaved_*</c> 存档。
        ///
        /// 只做改名（同一个文件换个名字），不再写第二份内容 —— 否则「实时快照 + 退出存档」
        /// 两个写入方会让同一份内容在树里恢复出重影。
        /// 防抖窗口内就退出的极端情况（快照还没生成）才补写一次，仍然只有一个写入方。
        /// </summary>
        private bool PromoteSnapshotToArchive(TabDocument doc, string stamp)
        {
            string text = doc.Editor.Text ?? string.Empty;
            if (text.Trim().Length == 0) return false;

            string hash = AutosaveStore.HashOf(doc.Store, doc.Path);
            string snapshot = Autosave.SnapshotPath(hash);

            try
            {
                Directory.CreateDirectory(DataDir);
                string target = UniqueUnsavedPath(stamp, SafeFileName(doc.BaseHeader));

                if (File.Exists(snapshot))
                {
                    File.Move(snapshot, target);
                    Autosave.Remove(hash);          // 快照已经变成存档，索引条目跟着走
                    Log.Info("TabManager：快照升格为存档 " + target);
                }
                else
                {
                    File.WriteAllText(target, text, new UTF8Encoding(false));
                    Log.Info("TabManager：退出落盘（无快照，补写）" + target);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：快照升格存档失败（" + doc.FullLocation + "）：" + ex.Message);
                return false;
            }
        }

        private string UniqueUnsavedPath(string stamp, string name)
        {
            string path = Path.Combine(DataDir, UnsavedFilePrefix + stamp + "_" + name + ".md");
            int n = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(DataDir, UnsavedFilePrefix + stamp + "_" + name + "-" + n.ToString(CultureInfo.InvariantCulture) + ".md");
                n++;
            }
            return path;
        }

        /// <summary>安全名：去掉 \ / : * ? " &lt; &gt; | 与控制字符，截断 60 字符，空则 draft。</summary>
        internal static string SafeFileName(string raw)
        {
            string value = raw ?? string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char ch in value)
            {
                if (char.IsControl(ch)) continue;
                if (InvalidNameChars.IndexOf(ch) >= 0) continue;
                sb.Append(ch);
            }

            string safe = sb.ToString().Trim().TrimEnd('.');   // Windows 文件名不能以点结尾
            if (safe.Length > 60) safe = safe.Substring(0, 60);
            safe = safe.Trim();
            return safe.Length == 0 ? "draft" : safe;
        }

        private static string NormalizeNewlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        // ---------------------------------------------------------------- 卡AC 正式文件实时快照

        /// <summary>
        /// 卡AC §2.1：正式文件（有后端、非草稿、非临时标签）文本变化后重新计时，
        /// 防抖 <see cref="AutosaveDebounceMs"/> 毫秒把**当前全文**写进 <c>data\autosave</c>。
        /// 草稿 / 临时标签不在这里 —— 它们各有自己的落盘路径（<c>__scratch.md</c> / <c>__unsaved_*</c>）。
        /// </summary>
        private void ScheduleAutosave(TabDocument doc)
        {
            if (!AutosaveEnabled) return;
            if (!IsAutosaveCandidate(doc)) return;

            try
            {
                if (_autosaveTimer == null)
                {
                    _autosaveTimer = new DispatcherTimer(DispatcherPriority.Background);
                    _autosaveTimer.Tick += delegate
                    {
                        _autosaveTimer.Stop();
                        FlushAutosaveNow();
                    };
                }

                if (!_autosavePending.Contains(doc)) _autosavePending.Add(doc);
                _autosaveTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, AutosaveDebounceMs));
                _autosaveTimer.Stop();   // 防抖：每次变化都重新计时
                _autosaveTimer.Start();
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：排自动快照失败：" + ex.Message);
            }
        }

        /// <summary>这个标签该不该有实时快照（草稿 / 临时 / 无后端一律不写）。</summary>
        private static bool IsAutosaveCandidate(TabDocument doc)
        {
            return doc != null && doc.Editor != null && doc.Store != null
                   && !doc.IsScratch && !doc.IsDraft && !string.IsNullOrEmpty(doc.Path);
        }

        /// <summary>
        /// 立刻把所有「脏的正式文件」写成快照（正常由防抖定时器调；自检直接调，不等 800 ms）。
        /// 返回写成功的份数。
        /// </summary>
        public int FlushAutosaveNow()
        {
            if (!AutosaveEnabled) return 0;

            var targets = new List<TabDocument>(_autosavePending);
            _autosavePending.Clear();

            // 定时器之外的入口（退出 / 自检）也要覆盖到所有脏的正式标签
            foreach (TabDocument doc in Documents)
            {
                if (!IsAutosaveCandidate(doc)) continue;
                if (!targets.Contains(doc)) targets.Add(doc);
            }

            int written = 0;
            foreach (TabDocument doc in targets)
            {
                if (SnapshotDocument(doc)) written++;
            }
            return written;
        }

        /// <summary>给一个标签打快照。只有「脏」才写（已保存的内容没有恢复价值）。</summary>
        private bool SnapshotDocument(TabDocument doc)
        {
            if (!IsAutosaveCandidate(doc)) return false;
            if (!doc.Editor.IsDirty) return false;

            try
            {
                var entry = new AutosaveEntry
                {
                    TabHash = AutosaveStore.HashOf(doc.Store, doc.Path),
                    StoreKind = AutosaveStore.KindOf(doc.Store),
                    Path = doc.FullLocation,
                    BaseName = doc.BaseHeader,
                    OrigMtimeTicks = AutosaveStore.OriginalMtimeTicks(doc.Store, doc.Path),
                    SnapshotAt = DateTime.Now,
                    Dirty = true,
                    Caret = doc.Editor.Inner == null ? 0 : doc.Editor.Inner.CaretOffset
                };

                bool ok = Autosave.WriteSnapshot(entry, NormalizeNewlines(doc.Editor.Text));
                if (ok) Log.Info("TabManager：自动快照已落盘 " + doc.FullLocation);
                return ok;
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：写自动快照失败（" + doc.FullLocation + "）：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 卡AC §2.2：**写盘成功之后**才清快照（保存成功 / 另存成功 / 正常关闭丢弃）。
        /// 写失败一律不清 —— 清了就等于「远端没写成、本地也没了」。
        /// </summary>
        private void ClearAutosave(TabDocument doc)
        {
            if (doc == null || doc.Store == null) return;
            try
            {
                _autosavePending.Remove(doc);
                Autosave.Remove(AutosaveStore.HashOf(doc.Store, doc.Path));
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：清自动快照失败（" + doc.FullLocation + "）：" + ex.Message);
            }
        }

        /// <summary>卡AC：本次会话从快照恢复出来的标签（临时树第四类「上次会话未保存」用它）。</summary>
        public IReadOnlyList<TabDocument> RecoveredAutosaveTabs
        {
            get { return Documents.Where(d => d != null && d.IsAutosaveRecovered).ToList(); }
        }

        /// <summary>
        /// 卡AC §2.3：异常退出恢复。**只有 <c>session.lock</c> 还在**才做（正常退出会删锁）。
        ///
        /// 每条仍 dirty 的快照 → 一个临时标签（IsScratch=true，标题带「恢复·未保存」），
        /// 内容视为已落盘（脏标记只对本次会话的改动负责），快照随即「消费」掉（删文件 + 删条目），
        /// 保证同一次崩溃不会每次启动都恢复一遍。
        ///
        /// ⚠ 绝不自动写回原文件 —— 用户按 Ctrl+S 时才问他「覆盖原路径 / 另存为」。
        /// </summary>
        public int RecoverAutosaveAfterCrash()
        {
            if (!Autosave.HasSessionLock) return 0;

            List<AutosaveEntry> dirty;
            try { dirty = Autosave.LoadDirty(); }
            catch (Exception ex)
            {
                Log.Warn("TabManager：读自动快照索引失败（跳过恢复）：" + ex.Message);
                return 0;
            }

            int restored = 0;
            foreach (AutosaveEntry entry in dirty)
            {
                string snapshotPath = Autosave.SnapshotPath(entry.TabHash);
                string text;
                try
                {
                    if (!File.Exists(snapshotPath))
                    {
                        Log.Warn("TabManager：快照文件不在了，丢掉索引条目 " + snapshotPath);
                        Autosave.Remove(entry.TabHash);
                        continue;
                    }
                    text = File.ReadAllText(snapshotPath, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    Log.Warn("TabManager：读自动快照失败 " + snapshotPath + "：" + ex.Message);
                    continue;
                }

                if (text.Trim().Length == 0)
                {
                    Autosave.Remove(entry.TabHash);
                    continue;
                }

                string name = string.IsNullOrWhiteSpace(entry.BaseName) ? "未命名" : entry.BaseName;
                _tempSeq++;
                var doc = CreateDocument(null, null, name + " (恢复·未保存)", text, true, false);
                doc.IsAutosaveRecovered = true;
                doc.RecoverTarget = entry;
                // 刻意**不** MarkSaved：快照已被消费，磁盘上没有第二份了，
                // 标签保持「脏」才能再走一次正常退出的存档，不然用户不按 Ctrl+S 就真丢了。
                ApplyHeader(doc);

                Autosave.Remove(entry.TabHash);   // 消费掉，避免下次启动再来一遍
                restored++;
                Log.Info("TabManager：已从自动快照恢复 " + name + "（" + entry.StoreKind + " " + entry.Path + "）");
            }

            Autosave.EndSession();   // 这一轮的锁到此为止；宿主紧接着会写新的
            if (restored > 0) Report("已恢复 " + restored + " 个上次会话未保存的文件");
            return restored;
        }

        /// <summary>按「后端 + 相对路径」找已打开的标签（后端以 Root 标识）。</summary>
        public TabDocument FindByPath(IFileStore store, string path)
        {
            string key = KeyOf(store, path);
            return Documents.FirstOrDefault(d => KeyOf(d.Store, d.Path) == key);
        }

        // ---------------------------------------------------------------- 保存 / 重载

        /// <summary>Ctrl+S：保存当前标签。草稿标签转「另存」。</summary>
        public Task<bool> SaveCurrentAsync()
        {
            return SaveAsync(CurrentDocument);
        }

        /// <summary>保存指定标签：写盘成功 → MarkSaved() → 状态栏「已保存」。</summary>
        public Task<bool> SaveAsync(TabDocument doc)
        {
            return SaveAsync(doc, false);
        }

        /// <summary>
        /// 卡K2：<paramref name="quiet"/>=true 时**不弹**失败 MessageBox（错误原文交给调用方，
        /// 悬浮速记窗要把它显示成红字而不是再盖一层模态框）。写盘 / 清脏 / 状态栏逻辑完全一致。
        /// </summary>
        public async Task<bool> SaveAsync(TabDocument doc, bool quiet)
        {
            LastSaveError = null;

            if (doc == null)
            {
                Report("没有可保存的标签");
                return false;
            }

            if (doc.IsScratch) return SaveScratchOrRecovered(doc);

            try
            {
                await doc.Store.WriteTextAsync(doc.Path, doc.Editor.Text).ConfigureAwait(true);
                doc.Editor.MarkSaved();
                ApplyHeader(doc);
                ClearAutosave(doc);            // 卡AC §2.2：写盘成功之后才清快照
                Report("已保存：" + doc.BaseHeader);
                Log.Info("TabManager：已保存 " + doc.FullLocation);
                return true;
            }
            catch (Exception ex)
            {
                LastSaveError = ex.Message;
                Log.Error("TabManager：保存失败 " + doc.FullLocation + "：" + ex);
                Report("保存失败：" + doc.BaseHeader + "（" + ex.Message + "）");
                if (!quiet) Warn("保存失败：\n" + doc.FullLocation + "\n\n" + ex.Message);
                return false;
            }
        }

        /// <summary>卡K2：最近一次保存失败的错误原文（成功后清空；悬浮速记窗红字用它）。</summary>
        public string LastSaveError { get; private set; }

        /// <summary>Ctrl+R：重载当前文件；有未保存改动先问。</summary>
        public Task<bool> ReloadCurrentAsync()
        {
            return ReloadAsync(CurrentDocument);
        }

        public async Task<bool> ReloadAsync(TabDocument doc)
        {
            if (doc == null) return false;

            if (doc.IsScratch)
            {
                Report("草稿标签没有磁盘内容可重载");
                return false;
            }

            if (doc.Editor.IsDirty &&
                Confirm("「" + doc.BaseHeader + "」有未保存改动，重新加载会丢弃这些改动。继续？") != MessageBoxResult.Yes)
            {
                Report("已取消重载");
                return false;
            }

            try
            {
                string text = await doc.Store.ReadTextAsync(doc.Path).ConfigureAwait(true);
                doc.Editor.Text = text;      // 赋值不置脏（视为加载）
                ApplyHeader(doc);
                Report("已重载：" + doc.BaseHeader);
                Log.Info("TabManager：已重载 " + doc.FullLocation);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("TabManager：重载失败 " + doc.FullLocation + "：" + ex);
                Report("重载失败：" + doc.BaseHeader + "（" + ex.Message + "）");
                Warn("重载失败：\n" + doc.FullLocation + "\n\n" + ex.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- 关闭

        public Task<bool> CloseCurrentAsync()
        {
            return CloseAsync(CurrentDocument);
        }

        /// <summary>
        /// 关闭标签。有未保存改动时询问（是=保存后关，否=丢弃，取消=不关）。
        /// </summary>
        public async Task<bool> CloseAsync(TabDocument doc)
        {
            if (doc == null || !_items.Contains(doc.Item)) return false;

            // 2026-11-28（用户纠正）：**草稿不可关闭** —— py 版就有的特性，C# 重写时漏了。
            // 草稿是唯一常驻标签（IsDraft），关掉就等于「草稿丢了」，一律拒绝并给提示。
            // 所有关闭入口（Ctrl+W / 双击标签 / 右键「关闭」「关闭其他」「关闭全部」）都汇聚到这里，一处挡全。
            //
            // cardF2 §二.6：静默拒绝 + 状态栏一句（不再弹窗）。
            if (doc.IsDraft)
            {
                Report("草稿不可关闭（常驻标签）");
                Log.Info("TabManager：拒绝关闭草稿标签");
                return false;
            }

            if (doc.Editor.IsDirty)
            {
                var answer = Confirm("「" + doc.BaseHeader + "」有未保存改动，是否保存？");
                if (answer == MessageBoxResult.Cancel) return false;

                if (answer == MessageBoxResult.Yes && !await SaveAsync(doc).ConfigureAwait(true))
                {
                    return false;
                }
            }

            _items.Remove(doc.Item);
            ClearAutosave(doc);      // 卡AC：标签关掉了，快照跟着走（否则下次崩溃会把它恢复成幽灵标签）
            Log.Info("TabManager：已关闭标签 " + doc.BaseHeader);
            return true;
        }

        /// <summary>关闭除指定标签以外的所有标签（草稿不算「可关闭的标签」，直接跳过）。</summary>
        public async Task CloseOthersAsync(TabDocument keep)
        {
            if (keep == null) return;

            foreach (var doc in Documents.ToList())
            {
                if (ReferenceEquals(doc, keep)) continue;
                // 草稿恒不可关：以前走到它会返回 false 直接 return，导致「关闭其他」一个也没关掉
                if (doc.IsDraft) continue;
                if (!await CloseAsync(doc).ConfigureAwait(true)) return;
            }
        }

        /// <summary>
        /// 卡U §2.1：关闭**全部**标签（右键「关闭全部」入口）。
        /// 草稿跳过（它本来就不能关，也不该因为它在列表首位就把整轮关掉）；
        /// 任何一个标签被用户取消 ⇒ 立即停手，与「关闭其他」同语义。
        /// </summary>
        public async Task CloseAllAsync()
        {
            foreach (var doc in Documents.ToList())
            {
                if (doc == null || doc.IsDraft) continue;
                if (!await CloseAsync(doc).ConfigureAwait(true)) return;
            }
        }

        // ---------------------------------------------------------------- 标签右键菜单

        /// <summary>重命名标签（只改显示名，不重命名磁盘文件 —— 与 py 的 _rename_tab 一致）。</summary>
        public void RenameTab(TabDocument doc)
        {
            if (doc == null) return;

            string name = PromptDialog.Ask("重命名标签", "标签名称：", doc.BaseHeader);
            if (string.IsNullOrWhiteSpace(name)) return;

            doc.BaseHeader = name.Trim();
            ApplyHeader(doc);
            Report("标签已重命名：" + doc.BaseHeader);
        }

        /// <summary>复制完整路径到剪贴板。</summary>
        public void CopyFullPath(TabDocument doc)
        {
            if (doc == null) return;

            string text = doc.FullLocation;
            try
            {
                Clipboard.SetText(text);
                Report("已复制路径：" + text);
            }
            catch (Exception ex)
            {
                Log.Warn("TabManager：复制路径失败：" + ex.Message);
                Report("复制失败（剪贴板被占用）：" + ex.Message);
            }
        }

        /// <summary>切换到指定标签。</summary>
        public void Select(TabDocument doc)
        {
            if (doc == null || Host == null) return;
            Host.SelectedItem = doc.Item;
        }

        // ---------------------------------------------------------------- 内部

        private TabDocument CreateDocument(IFileStore store, string path, string header, string text, bool scratch, bool draft = false)
        {
            var editor = new CodeEditor();
            editor.WordWrap = _wordWrap;
            editor.MarkdownAutocomplete = _markdownAutocomplete;
            editor.DraftCalculation = _draftCalculation;
            editor.Text = text ?? string.Empty;   // Text 赋值不置脏，DirtyChanged 不会误报

            var doc = new TabDocument
            {
                Store = store,
                Path = path,
                BaseHeader = header,
                IsScratch = scratch,
                IsDraft = draft,
                Editor = editor
            };

            var item = new TabItem
            {
                Header = header,
                Content = editor,
                Tag = doc,
                ToolTip = doc.FullLocation
            };
            // 卡S §2.3：底色模板随标签一起贴（开关关闭时是 null ⇒ 主题默认底色）
            item.HeaderTemplate = BuildHeaderTemplate(_tabColorByKind, UiTheme.IsDark);
            doc.Item = item;
            item.ContextMenu = BuildTabMenu(doc);

            // 脏标记投影：CodeEditor 是唯一事实源，这里只重拼 Header
            editor.DirtyChanged += delegate(bool dirty)
            {
                ApplyHeader(doc);
                Report(dirty ? "未保存：" + doc.BaseHeader : "已保存：" + doc.BaseHeader);
                var changed = ContentChanged;
                if (changed != null) changed();
            };
            editor.CaretChanged += delegate(int line, int column)
            {
                var sink = CaretSink;
                if (sink != null) sink(line, column);
            };
            editor.StatusRequested = Report;

            // B1：永久草稿的每次文本变化都重新计时（500ms 后落盘）。
            // 订阅在 editor.Text 赋值之后 —— 启动恢复不会立刻触发一次写盘。
            if (draft)
            {
                editor.Inner.TextChanged += delegate { ScheduleDraftSave(); };
            }

            // 卡AC：正式文件（有后端、非草稿、非临时）的每次变化都重新计时（800ms 后写快照）。
            // 同样订阅在 editor.Text 赋值之后 —— 打开文件本身不该产生一份快照。
            if (!scratch && !draft && store != null)
            {
                editor.Inner.TextChanged += delegate { ScheduleAutosave(doc); };
            }

            _items.Add(item);
            Select(doc);
            Log.Info("TabManager：新建标签 " + header + "（" + doc.FullLocation + "）");
            return doc;
        }

        private void ApplyHeader(TabDocument doc)
        {
            if (doc == null || doc.Item == null) return;

            // 2026-11-28（主 agent 修）：两个标记**叠加**而不是互相顶掉 ——
            //   `*` = 脏（唯一事实源仍是 CodeEditor.IsDirty）
            //   `· ` = 临时缓存条目（D8-10）
            // 所以「临时 + 已改」显示成 `*· name.md`。
            string markers = (doc.Editor.IsDirty ? "*" : string.Empty)
                             + (doc.IsTempEntry ? TempTabPrefix : string.Empty);
            doc.Item.Header = markers + doc.BaseHeader;
            doc.Item.ToolTip = doc.FullLocation;
        }

        private ContextMenu BuildTabMenu(TabDocument doc)
        {
            var menu = new ContextMenu();

            menu.Items.Add(MenuItemFor("关闭", delegate { Run(CloseAsync(doc)); }));
            menu.Items.Add(MenuItemFor("关闭其他", delegate { Run(CloseOthersAsync(doc)); }));
            // 卡U §2.1：第 5 个关闭入口（关闭全部）—— 同样只在 CloseAsync 一处判态
            menu.Items.Add(MenuItemFor("关闭全部", delegate { Run(CloseAllAsync()); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItemFor("重命名", delegate { RenameTab(doc); }));
            menu.Items.Add(MenuItemFor("复制完整路径", delegate { CopyFullPath(doc); }));

            return menu;
        }

        private static MenuItem MenuItemFor(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += delegate { action(); };
            return item;
        }

        /// <summary>
        /// 卡AC §2.4：临时标签的 Ctrl+S。
        ///
        /// · 普通临时标签 ⇒ 老行为（另存为）；
        /// · 「上次会话未保存」恢复出来的标签 ⇒ **先问**「覆盖原路径 / 另存为」。
        ///   只有本地后端才给「覆盖」这一项（远端要用户显式保存，这一轮不新增远端写路径）；
        ///   取消 = 什么都不做。
        /// </summary>
        private bool SaveScratchOrRecovered(TabDocument doc)
        {
            AutosaveEntry target = doc == null ? null : doc.RecoverTarget;
            if (target == null) return SaveScratchAs(doc);

            bool local = string.Equals(target.StoreKind, "local", StringComparison.OrdinalIgnoreCase)
                         && !string.IsNullOrEmpty(target.Path);

            if (local)
            {
                string message = "「" + doc.BaseHeader + "」是上次会话未保存的版本。\n\n"
                                 + "原路径：" + target.Path + "\n\n"
                                 + "是 = 覆盖原路径\n否 = 另存为\n取消 = 不保存";
                MessageBoxResult answer = Confirm(message);

                if (answer == MessageBoxResult.Cancel) return false;
                if (answer == MessageBoxResult.Yes) return OverwriteRecovered(doc, target);
            }

            return SaveScratchAs(doc);
        }

        /// <summary>
        /// 卡AC §2.4：把恢复出来的内容**用户显式确认后**写回原路径（仅本地）。
        /// 写成之后这个标签就退化成普通文件标签（有 Store / 有相对路径 / 不再是临时）。
        /// </summary>
        private bool OverwriteRecovered(TabDocument doc, AutosaveEntry target)
        {
            try
            {
                if (string.IsNullOrEmpty(target.Path) || !Path.IsPathRooted(target.Path))
                {
                    Report("恢复内容的原后端不在本机，请用「另存为」");
                    return SaveScratchAs(doc);
                }

                string dir = Path.GetDirectoryName(target.Path);
                string name = Path.GetFileName(target.Path);
                var store = new FileStoreFactory().CreateLocal(dir);

                store.WriteTextAsync(name, doc.Editor.Text).GetAwaiter().GetResult();

                doc.Store = store;
                doc.Path = name;
                doc.IsScratch = false;
                doc.IsAutosaveRecovered = false;
                doc.RecoverTarget = null;
                doc.BaseHeader = name;
                doc.Editor.MarkSaved();
                ApplyHeader(doc);
                ClearAutosave(doc);
                Report("已覆盖原路径：" + target.Path);
                Log.Info("TabManager：恢复内容已写回原路径 " + target.Path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("TabManager：恢复内容写回原路径失败：" + ex);
                Report("写回失败：" + ex.Message);
                Warn("写回失败：\n" + target.Path + "\n\n" + ex.Message);
                return false;
            }
        }

        private bool SaveScratchAs(TabDocument doc)
        {
            // 卡U：自检注入假实现（真对话框会挂死无窗口的 --selftest 进程）
            var hook = SaveScratchAsOverride;
            if (hook != null)
            {
                try { return hook(doc); }
                catch (Exception ex)
                {
                    Log.Error("TabManager：草稿另存（注入实现）失败：" + ex);
                    Report("另存失败：" + ex.Message);
                    return false;
                }
            }

            if (SuppressPrompts)
            {
                Report("草稿另存需要交互，本轮已跳过");
                return false;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "草稿另存为",
                Filter = "Markdown (*.md)|*.md|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                FileName = "草稿.md",
                InitialDirectory = SaveAsDefaultDirectory,
                AddExtension = true,
                OverwritePrompt = true
            };

            if (dialog.ShowDialog() != true) return false;

            try
            {
                string full = dialog.FileName;
                string dir = System.IO.Path.GetDirectoryName(full);
                string name = System.IO.Path.GetFileName(full);
                var store = new FileStoreFactory().CreateLocal(dir);
                LastSaveDirectory = dir;   // cardF2：下次另存默认目录

                // 同步等待写盘：另存是一次性的用户动作，UI 线程短暂阻塞可接受
                store.WriteTextAsync(name, doc.Editor.Text).GetAwaiter().GetResult();

                doc.Store = store;
                doc.Path = name;
                doc.IsScratch = false;
                doc.IsAutosaveRecovered = false;
                doc.RecoverTarget = null;
                doc.BaseHeader = name;
                doc.Editor.MarkSaved();
                ApplyHeader(doc);
                Report("已另存：" + full);
                Log.Info("TabManager：草稿另存为 " + full);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("TabManager：草稿另存失败：" + ex);
                Report("另存失败：" + ex.Message);
                Warn("另存失败：\n" + ex.Message);
                return false;
            }
        }

        private MessageBoxResult Confirm(string message)
        {
            var hook = ConfirmOverride;
            if (hook != null)
            {
                try { return hook(message); }
                catch (Exception ex)
                {
                    Log.Warn("TabManager：关闭询问委托异常（按取消处理）：" + ex.Message);
                    return MessageBoxResult.Cancel;
                }
            }

            if (SuppressPrompts) return MessageBoxResult.No;

            var owner = Host != null ? Window.GetWindow(Host) : null;
            return owner == null
                ? MessageBox.Show(message, "QuickNote", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
                : MessageBox.Show(owner, message, "QuickNote", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        }

        private void Warn(string message)
        {
            var hook = WarnOverride;
            if (hook != null)
            {
                try { hook(message); }
                catch (Exception ex) { Log.Warn("TabManager：警告框委托异常：" + ex.Message); }
                return;
            }

            if (SuppressPrompts) return;

            var owner = Host != null ? Window.GetWindow(Host) : null;
            if (owner == null)
                MessageBox.Show(message, "QuickNote", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(owner, message, "QuickNote", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void Report(string text)
        {
            var sink = StatusSink;
            if (sink != null) sink(text);
        }

        private static void Run(Task task)
        {
            if (task == null) return;
            task.ContinueWith(
                t => Log.Error("TabManager：异步操作失败：" + t.Exception),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        private static string KeyOf(IFileStore store, string path)
        {
            if (store == null) return "<scratch>";
            return (store.Root ?? string.Empty).TrimEnd('/', '\\') + "|" + NormalizeRelative(path);
        }

        private static string NormalizeRelative(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/').TrimStart('/');
        }

        private static string NameOf(string path)
        {
            string p = NormalizeRelative(path);
            int slash = p.LastIndexOf('/');
            return slash < 0 ? p : p.Substring(slash + 1);
        }
    }

    /// <summary>
    /// 极简文本输入框。批C 不引入第三方对话框，也不新增独立文件 ——
    /// 新建/重命名都走这里。
    /// </summary>
    internal static class PromptDialog
    {
        public static string Ask(string title, string label, string initial)
        {
            var window = new Window
            {
                Title = title,
                Width = 380,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false
            };

            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(new TextBlock
            {
                Text = label,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var box = new TextBox { Text = initial ?? string.Empty, MinWidth = 320 };
            root.Children.Add(box);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };

            var ok = new Button
            {
                Content = "确定",
                Width = 76,
                IsDefault = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            ok.Click += delegate { window.DialogResult = true; };

            var cancel = new Button { Content = "取消", Width = 76, IsCancel = true };

            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            root.Children.Add(buttons);

            window.Content = root;

            bool? result = window.ShowDialog();
            if (result != true) return null;

            string text = (box.Text ?? string.Empty).Trim();
            return text.Length == 0 ? null : text;
        }
    }
}
