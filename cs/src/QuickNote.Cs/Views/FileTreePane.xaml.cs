using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileStore;
using QuickNote.Cs.Services;
using QuickNote.Cs.Services.Accelerators;

namespace QuickNote.Cs.Views
{
    /// <summary>临时栈的一个缓存条目（来自配置 temp_cache，key = 文件名，saved = "YYYY-MM-DD HH:MM"）。</summary>
    public sealed class TempCacheItem
    {
        public TempCacheItem(string name, string saved)
        {
            Name = name ?? string.Empty;
            Saved = saved ?? string.Empty;
        }

        public string Name { get; private set; }
        public string Saved { get; private set; }
    }

    /// <summary>
    /// 卡U §2.3：树上「活跃临时标签」那一条（来自 <c>TabManager.Documents</c> 里 IsScratch 且非 IsDraft 的标签）。
    /// 只是一份展示快照，不持有 TabDocument —— 树不该反向依赖标签状态机。
    /// </summary>
    public sealed class ScratchTabItem
    {
        public ScratchTabItem(string name, bool dirty)
        {
            Name = name ?? string.Empty;
            Dirty = dirty;
        }

        public string Name { get; private set; }
        public bool Dirty { get; private set; }
    }

    /// <summary>
    /// 树节点的完整上下文。Tag 指回本对象 —— Repository 与本卡都靠它定位「这是哪个后端的哪条路径」。
    /// </summary>
    public sealed class FileTreeNode
    {
        internal FileTreeNode() { }

        /// <summary>数据层后端；虚拟节点（未配置根 / 临时条目）为 null。</summary>
        public IFileStore Store { get; internal set; }

        /// <summary>相对后端的路径；根为 ""。</summary>
        public string Path { get; internal set; }

        public string Name { get; internal set; }

        public bool IsDirectory { get; internal set; }

        public bool IsRoot { get; internal set; }

        public bool IsTempEntry { get; internal set; }

        /// <summary>temp_cache 的 key（仅临时条目）。</summary>
        public string TempKey { get; internal set; }

        /// <summary>卡U §2.3：这是「活跃临时标签」（IsScratch 且非 IsDraft），双击 = 切到那个标签。</summary>
        public bool IsScratchTab { get; internal set; }

        /// <summary>卡U §2.3：活跃临时标签的显示名（对应 TabDocument.BaseHeader）。</summary>
        public string ScratchKey { get; internal set; }

        /// <summary>卡U §2.3：这是 <c>data\__unsaved_*.md</c> 存档，双击 = 打开为临时标签。</summary>
        public bool IsUnsavedArchive { get; internal set; }

        /// <summary>卡AC：这是「上次会话未保存」的自动恢复条目，双击 = 切到那个恢复标签。</summary>
        public bool IsRecoveredTab { get; internal set; }

        /// <summary>卡U §2.3：存档的绝对路径（「删除存档」直接删它）。</summary>
        public string UnsavedPath { get; internal set; }

        /// <summary>cardF2：动态根节点（当前文档所在目录）；无根为 null。</summary>
        public bool IsDynamicRoot { get; internal set; }

        /// <summary>cardF2：动态根 generation（旧根异步加载结果不得覆盖新根；0 = 旧的三根模式）。</summary>
        internal int Generation { get; set; }

        /// <summary>已加载的子项数（selftest 断言用）。</summary>
        public int ChildCount
        {
            get { return Item == null ? 0 : Item.Items.Count; }
        }

        internal TreeViewItem Item { get; set; }
        internal bool Loaded { get; set; }
        internal bool Loading { get; set; }
    }

    /// <summary>
    /// 文件树（域 6）：一个 TreeView 的三个顶级节点。
    ///
    ///   本地 —— IFileStore.CreateLocal(cfg.localRoot)
    ///   远端 —— IFileStore.CreateWebDav(...)，未配置时显示「未配置」且不可展开
    ///   临时 —— **卡U §2.3 起三类并列**（以前只看 temp_cache，退出存档完全看不见）：
    ///           ① 活跃临时标签（TabManager 里 IsScratch 且非 IsDraft）→ 名称 + (未保存)
    ///           ② 未保存存档 <c>data\__unsaved_*.md</c>            → 名称 + [存档]
    ///           ③ 缓存条目（配置 temp_cache）                      → 名称 + [缓存]
    ///           ④ 卡AC：上次会话未保存（异常退出后从 autosave 快照恢复的标签）→ 名称带「恢复·未保存」
    ///
    /// 懒加载：节点首次展开才 ListAsync；右键 9 项的动作全部走 IFileStore，不自己写文件 IO。
    /// 例外：临时根的「删除存档」删的是 data 目录里的存档文件，不走任何后端（它们不属于用户的笔记树）。
    /// </summary>
    public partial class FileTreePane : UserControl
    {
        /// <summary>与 <c>TabManager.UnsavedFilePattern</c> 同一个口径（这里不引用标签状态机，避免反向依赖）。</summary>
        private static readonly Regex UnsavedArchivePattern =
            new Regex(@"^__unsaved_(\d{8}_\d{6})_(.+)\.md$", RegexOptions.Compiled);

        // ---- 卡VW：树内过滤（过滤即检索，用结果重建一棵带祖先链的树）----
        /// <summary>单个根的命中上限；超过就截断并在状态栏说「已截断」（本地/远端各自独立计数）。</summary>
        internal const int FilterHitLimit = 200;

        private readonly List<TempCacheItem> _tempEntries = new List<TempCacheItem>();
        private readonly DispatcherTimer _filterDebounce;
        private CancellationTokenSource _filterCts;
        // cardF4：三区各自记过滤前的根（复位时原样放回，不重新拉）
        private List<TreeViewItem> _filterSavedDynamic;
        private List<TreeViewItem> _filterSavedTemp;
        private List<TreeViewItem> _filterSavedRemote;
        private bool _filterActive;
        private int _filterSearchCount;
        private int _filterHitCount;
        private int _filterNodeCount;
        private TreeView _activeTree;   // 右键/操作当前所在的 TreeView（动态/临时/远端）
        private int _tempEntryCount;    // 临时区实际条目数（不含占位符）

        // ---- 卡Z：远端文件名索引 ----
        private WebDavNameIndex _remoteIndex;
        private string _remoteIndexRoot;
        private bool _lastLocalTruncated;
        private bool _lastRemoteTruncated;
        private string _remoteIndexNotice;

        // ---- cardF2：动态根（当前文档所在文件夹 = 根）----
        private DynamicRootContext _dynamicRoot = DynamicRootContext.None;
        private bool _dynamicMode;
        private int _rootGeneration;
        private Task _rootLoadTask = Task.CompletedTask;

        // ---- cardF5：三区高度可拖（两条横向 GridSplitter）----
        // 各区的比例权重（默认 1:1:1 三等分）；拖动结束后按实际高度归一化写回，
        // 过滤 / 切文档 / 重填树只按权重还原，不把用户拖过的高度重置。
        private readonly double[] _sectionWeights = { 1.0, 1.0, 1.0 };
        private const double MinSectionHeight = 56;

        /// <summary>
        /// cardF3：一次性搜索范围覆盖（手选目录 / 显式「全部」）；null = 默认当前动态根。
        /// 只对下一次检索生效，不持久化。
        /// </summary>
        public SearchScope PendingSearchScope { get; set; }

        public FileTreePane()
        {
            InitializeComponent();
            // 三棵 TreeView 共用同一个右键菜单（临时区 / 远端树也走同一套动作）
            if (Tree != null && Tree.ContextMenu != null)
            {
                TempTree.ContextMenu = Tree.ContextMenu;
                RemoteTree.ContextMenu = Tree.ContextMenu;
            }
            TreeContextMenu.Opened += OnContextMenuOpened;

            _filterDebounce = new DispatcherTimer();
            _filterDebounce.Tick += delegate
            {
                _filterDebounce.Stop();
                Run(ApplyFilterNowAsync());
            };
            if (FilterPlaceholder != null) FilterPlaceholder.Visibility = Visibility.Visible;
            // cardF5：两条横向分隔条拖完 → 记录比例；之后的区显隐/重填都按这个比例还原
            if (DynamicTempSplitter != null)
            {
                DynamicTempSplitter.DragCompleted += OnSectionSplitterDragCompleted;
            }
            if (TempRemoteSplitter != null)
            {
                TempRemoteSplitter.DragCompleted += OnSectionSplitterDragCompleted;
            }
            UpdateSections();
        }

        /// <summary>双击 / 「打开」后的出口：(后端, 相对路径, 显示名)。由 EditorWindow 接到 TabManager。</summary>
        public Action<IFileStore, string, string> OpenRequested { get; set; }

        /// <summary>
        /// 卡L D6-06 / D15-04：右键「设为追加目标」的出口 (name, type, path)。
        /// type 按节点所属后端取 <c>local</c> / <c>webdav</c>；path 是**相对后端根**的路径。
        /// </summary>
        public Action<string, string, string> AppendTargetRequested { get; set; }

        /// <summary>2026-11-28：右键「绑定到日期…」的出口（store / 路径 / 显示名）。</summary>
        public Action<IFileStore, string, string> BindToDateRequested { get; set; }

        /// <summary>卡L D6-13：右键「删除缓存记录」的出口（temp_cache 的 key）。</summary>
        public Action<string> TempCacheDeleteRequested { get; set; }

        /// <summary>卡L D6-14：临时条目唯一命中时，用绝对路径打开（EditorWindow 走 OpenPath）。</summary>
        public Action<string> TempEntryOpenRequested { get; set; }

        /// <summary>
        /// 卡L D6-14：Everything 查询入口（selftest 注入假结果；null = 走真实 <see cref="EverythingSdk"/>）。
        /// </summary>
        public Func<string, Task<EverythingSearchResult>> TempEntrySearch { get; set; }

        /// <summary>状态栏出口。</summary>
        public Action<string> StatusSink { get; set; }

        // ---------------------------------------------------------------- 卡U §2.3：临时根的三类来源

        /// <summary>活跃临时标签的快照来源（EditorWindow 接到 <c>TabManager.Documents</c>；null = 不显示这一类）。</summary>
        public Func<IEnumerable<ScratchTabItem>> ScratchTabsSource { get; set; }

        /// <summary><c>data</c> 目录（存放 <c>__unsaved_*.md</c>）；null/空 = 不显示存档这一类。</summary>
        public string UnsavedDir { get; set; }

        /// <summary>
        /// 卡AC：第四类「上次会话未保存」的来源（EditorWindow 接到
        /// <c>TabManager.RecoveredAutosaveTabs</c>；null = 不显示这一类）。
        /// </summary>
        public Func<IEnumerable<ScratchTabItem>> RecoveredSource { get; set; }

        /// <summary>双击「(未保存)」节点 → 切到那个临时标签（参数 = 标签显示名）。</summary>
        public Action<string> ScratchTabActivateRequested { get; set; }

        /// <summary>双击「[存档]」节点 → 打开为临时标签（参数 = 存档绝对路径）。</summary>
        public Action<string> UnsavedArchiveOpenRequested { get; set; }

        /// <summary>true = 不弹确认框（selftest）。</summary>
        public bool SuppressPrompts { get; set; }

        public FileTreeNode LocalRoot { get; private set; }
        public FileTreeNode RemoteRoot { get; private set; }
        public FileTreeNode TempRoot { get; private set; }

        /// <summary>cardF2：当前动态根上下文（无根 = <see cref="DynamicRootContext.None"/>）。</summary>
        public DynamicRootContext DynamicRoot { get { return _dynamicRoot; } }

        /// <summary>cardF2：当前动态根节点（旧的三根模式下可能为 null）。</summary>
        public FileTreeNode DynamicRootNode { get; private set; }

        /// <summary>cardF2：当前是否处于动态根模式。</summary>
        public bool IsDynamicMode { get { return _dynamicMode; } }

        /// <summary>cardF2：当前根 generation（异步加载作废旧结果用）。</summary>
        public int RootGeneration { get { return _rootGeneration; } }

        /// <summary>cardF2：非文本文件「用系统默认程序打开」的可注入出口（selftest 用；null = 真 ShellExecute）。</summary>
        public Func<string, bool> ShellOpenOverride { get; set; }

        /// <summary>宿主通过这个属性拿 TreeView（动态区 / 兼容旧 selftest 的“主树”）。</summary>
        public TreeView TreeControl
        {
            get { return Tree; }
        }

        /// <summary>cardF4：临时区 TreeView。</summary>
        public TreeView TempTreeControl { get { return TempTree; } }

        /// <summary>cardF4：远端树 TreeView。</summary>
        public TreeView RemoteTreeControl { get { return RemoteTree; } }

        /// <summary>cardF4：动态区是否有内容（有根 / Configure 的本地根）。</summary>
        public bool DynamicSectionVisible
        {
            get { return _dynamicMode ? DynamicRootNode != null : LocalRoot != null; }
        }

        /// <summary>cardF4：临时分区常驻显示（空时显示占位）。</summary>
        public bool TempSectionVisible { get { return TempSection != null; } }

        /// <summary>cardF4：远端树是否显示（配置了 WebDAV 才显示）。</summary>
        public bool RemoteSectionVisible
        {
            get { return RemoteRoot != null && RemoteRoot.Store != null; }
        }

        /// <summary>cardF4：是否配置了 WebDAV 根。</summary>
        public bool HasRemoteZone { get { return RemoteSectionVisible; } }

        /// <summary>cardF4：临时区是否有实际条目（决定自动收起规则里的“临时区非空”）。</summary>
        public bool TempZoneNonEmpty { get { return _tempEntryCount > 0; } }

        /// <summary>cardF4：临时区条目数。</summary>
        public int TempEntryCount { get { return _tempEntryCount; } }

        internal FrameworkElement EmptyHintForTest { get { return EmptyHint; } }

        // ---------------------------------------------------------------- 卡VW：树内过滤（过滤即检索）

        /// <summary>过滤框本体（selftest 按逻辑树找控件用）。</summary>
        internal TextBox FilterBoxForTest { get { return FilterBox; } }

        /// <summary>防抖间隔（ms）。默认 300；selftest 可调小。</summary>
        public int FilterDebounceMilliseconds { get; set; }

        /// <summary>当前是否处于「结果树」状态（过滤生效中）。</summary>
        public bool FilterActive { get { return _filterActive; } }

        /// <summary>累计发起过多少次检索（selftest 数防抖是否合并）。</summary>
        public int FilterSearchCount { get { return _filterSearchCount; } }

        /// <summary>最近一次结果的文件节点数（≤ <see cref="FilterHitLimit"/>）。</summary>
        public int FilterHitCount { get { return _filterHitCount; } }

        /// <summary>最近一次结果树建出来的节点总数（含祖先目录）。</summary>
        public int FilterNodeCount { get { return _filterNodeCount; } }

        /// <summary>卡Z：最近一次检索里本地是否触到 <see cref="FilterHitLimit"/>（与远端截断分开）。</summary>
        public bool LastLocalTruncated { get { return _lastLocalTruncated; } }

        /// <summary>卡Z：最近一次检索里远端索引是否触到上限（本地满不再阻止远端）。</summary>
        public bool LastRemoteTruncated { get { return _lastRemoteTruncated; } }

        /// <summary>卡Z：远端索引未就绪时的提示（"远端索引建立中"）；正常为 null。</summary>
        public string RemoteIndexNotice { get { return _remoteIndexNotice; } }

        /// <summary>
        /// 卡Z：当前使用的远端索引。宿主不设置时按远端 store.Root 懒建；
        /// selftest 注入已建好的表以离线验证。
        /// </summary>
        public WebDavNameIndex RemoteNameIndex
        {
            get { return _remoteIndex; }
            set
            {
                _remoteIndex = value;
                _remoteIndexRoot = value == null ? null : value.RootKey;
            }
        }

        /// <summary>过滤框文本（读写都走同一条防抖链；写空串 = 立即复位）。</summary>
        public string FilterText
        {
            get { return FilterBox == null ? string.Empty : (FilterBox.Text ?? string.Empty); }
            set { if (FilterBox != null) FilterBox.Text = value ?? string.Empty; }
        }

        /// <summary>把关键词塞进过滤框（与手输同一条链：防抖 → 检索 → 结果落地）。</summary>
        public void FilterByKeyword(string keyword)
        {
            FilterText = keyword;
        }

        private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
        {
            if (FilterPlaceholder != null)
            {
                bool empty = string.IsNullOrEmpty(FilterBox.Text);
                FilterPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            }

            if (string.IsNullOrWhiteSpace(FilterBox.Text))
            {
                // 清空 = 立即复位：不等 300ms，也不再发一次检索
                ResetFilter();
                return;
            }

            _filterDebounce.Stop();
            int ms = FilterDebounceMilliseconds > 0 ? FilterDebounceMilliseconds : 300;
            _filterDebounce.Interval = TimeSpan.FromMilliseconds(ms);
            _filterDebounce.Start();
        }

        /// <summary>Esc：清空过滤（与「手动删空」同一个出口）。返回 true = 这次按键被吃掉了。</summary>
        internal bool TryHandleFilterKey(Key key)
        {
            if (key != Key.Escape) return false;
            if (string.IsNullOrEmpty(FilterText)) return false;
            ResetFilter();
            return true;
        }

        private void OnFilterKeyDown(object sender, KeyEventArgs e)
        {
            if (TryHandleFilterKey(e.Key)) e.Handled = true;
        }

        /// <summary>
        /// 复位：把过滤前三区的根原样放回各自的 TreeView（**不重新拉一次** —— 远端会卡死）。
        /// 幂等：反复调用只做第一次。
        /// </summary>
        public void ResetFilter()
        {
            _filterDebounce.Stop();

            var cts = _filterCts;
            _filterCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }

            if (FilterBox != null && !string.IsNullOrEmpty(FilterBox.Text))
            {
                FilterBox.Text = string.Empty;   // 会再进来一次，下面幂等
            }

            if (!_filterActive) return;

            _filterActive = false;
            RestoreSavedItems(Tree, _filterSavedDynamic);
            RestoreSavedItems(TempTree, _filterSavedTemp);
            RestoreSavedItems(RemoteTree, _filterSavedRemote);
            _filterSavedDynamic = null;
            _filterSavedTemp = null;
            _filterSavedRemote = null;
            _filterHitCount = 0;
            _filterNodeCount = 0;
            UpdateSections();

            Log.Info("FileTreePane：过滤已清空，恢复原树（未重新拉取）");
            Report("过滤已清空");
        }

        private static void RestoreSavedItems(TreeView tree, List<TreeViewItem> saved)
        {
            if (tree == null) return;
            tree.Items.Clear();
            if (saved == null) return;
            foreach (TreeViewItem item in saved) tree.Items.Add(item);
        }

        /// <summary>
        /// 立即跑一次检索（跳过防抖；selftest 与防抖计时器共用）。只有最后一次的结果会落地：
        /// 新检索先 Cancel 旧的 CancellationTokenSource，落地前再比一次「我还是不是最新的」。
        /// </summary>
        public async Task ApplyFilterNowAsync()
        {
            _filterDebounce.Stop();

            string keyword = (FilterText ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                ResetFilter();
                return;
            }

            var previous = _filterCts;
            var cts = new CancellationTokenSource();
            _filterCts = cts;
            if (previous != null)
            {
                try { previous.Cancel(); } catch { }
                try { previous.Dispose(); } catch { }
            }

            _filterSearchCount++;
            Report("检索中…");

            // cardF3：动态根模式 —— 默认 scope = 当前动态根；无根不静默全盘，必须先显式选范围。
            if (_dynamicMode)
            {
                SearchScope scope = PendingSearchScope ?? SearchScope.FromDynamicRoot(_dynamicRoot);
                PendingSearchScope = null;   // 一次性，不持久化
                if (scope == null)
                {
                    _lastLocalTruncated = false;
                    _lastRemoteTruncated = false;
                    _remoteIndexNotice = null;
                    _filterHitCount = 0;
                    _filterNodeCount = 0;
                    Report(FileSearchService.ScopeRequiredMessage);
                    Log.Info("FileTreePane：动态模式无根且未显式选范围 → 不检索（不静默全盘）");
                    return;
                }

                var scopedHits = new List<FilterHit>();
                string scopeError = null;
                try
                {
                    IReadOnlyList<SearchHit> found = await FileSearchService
                        .SearchAsync(scope, keyword, FilterHitLimit, cts.Token).ConfigureAwait(true);
                    foreach (SearchHit hit in found)
                    {
                        if (hit == null) continue;
                        scopedHits.Add(new FilterHit
                        {
                            Store = hit.Store,
                            Path = hit.RelativePath,
                            Name = hit.Name,
                            Group = hit.IsRemote ? FilterGroup.Remote : FilterGroup.Local
                        });
                        if (scopedHits.Count >= FilterHitLimit) break;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    scopeError = ex.Message ?? ex.GetType().Name;
                    Log.Warn("FileTreePane：动态范围检索「" + keyword + "」失败：" + ex);
                }

                if (cts.IsCancellationRequested || !ReferenceEquals(_filterCts, cts)) return;
                if (scopeError != null)
                {
                    Report("检索失败：" + scopeError);
                    return;
                }

                bool scopedTruncated = scopedHits.Count >= FilterHitLimit;

                // cardF4：共享过滤 —— 同一个词同时筛临时区与远端树（远端只查本地索引表，零网络）
                bool dynRemoteTruncated = false;
                string dynNotice = null;
                try
                {
                    CollectTempHits(keyword, scopedHits, cts.Token);
                    dynRemoteTruncated = CollectRemoteIndexHits(keyword, scopedHits, cts.Token, out dynNotice);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    dynNotice = "远端索引失败：" + (ex.Message ?? ex.GetType().Name);
                    Log.Warn("FileTreePane：共享过滤收集临时/远端命中失败：" + ex);
                }
                if (cts.IsCancellationRequested || !ReferenceEquals(_filterCts, cts)) return;

                _lastLocalTruncated = !scope.IsRemote && scopedTruncated;
                _lastRemoteTruncated = dynRemoteTruncated;
                _remoteIndexNotice = dynNotice;
                RenderFilterResults(scopedHits);
                _filterHitCount = scopedHits.Count;
                Report(scopedHits.Count == 0
                    ? "无匹配" + (dynNotice == null ? string.Empty : " · " + dynNotice)
                    : (scopedTruncated || dynRemoteTruncated
                        ? "检索「" + keyword + "」：已截断，只显示前 " + FilterHitLimit + " 条"
                          + (dynNotice == null ? string.Empty : " · " + dynNotice)
                        : "检索「" + keyword + "」：" + scopedHits.Count + " 条"
                          + (dynNotice == null ? string.Empty : " · " + dynNotice)));
                return;
            }

            var hits = new List<FilterHit>();
            bool localTruncated = false;
            string error = null;

            // ① 本地 + 临时：先渲染，首屏不等远端（卡Z）
            try
            {
                localTruncated = await CollectLocalHitsAsync(keyword, hits, cts.Token).ConfigureAwait(true);
                CollectTempHits(keyword, hits, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                error = ex.Message ?? ex.GetType().Name;
                Log.Warn("FileTreePane：过滤「" + keyword + "」失败：" + ex);
                Report("检索失败：" + error);
            }

            // 只有最后一次结果落地：被取消 / 已经被更新的检索顶掉，一律丢弃
            if (cts.IsCancellationRequested || !ReferenceEquals(_filterCts, cts)) return;

            if (error != null)
            {
                // 不许静默变空树：保留上一次的结果树与计数，只在状态栏说清楚
                return;
            }

            _lastLocalTruncated = localTruncated;
            _lastRemoteTruncated = false;
            _remoteIndexNotice = null;
            RenderFilterResults(hits);
            _filterHitCount = hits.Count;
            Report("检索中… 本地 " + hits.Count + " 条");

            // ② 远端：查本地索引表（零网络）；表未就绪只起后台扫描
            bool remoteTruncated = false;
            string notice = null;
            try
            {
                remoteTruncated = CollectRemoteIndexHits(keyword, hits, cts.Token, out notice);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                notice = "远端索引失败：" + (ex.Message ?? ex.GetType().Name);
                Log.Warn("FileTreePane：远端索引检索失败：" + ex);
            }

            if (cts.IsCancellationRequested || !ReferenceEquals(_filterCts, cts)) return;
            _remoteIndexNotice = notice;

            // ③ 加速层：默认全关；每层独立超时，失败只少几条
            try
            {
                await CollectAcceleratorHitsAsync(keyword, hits, cts.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：加速层调用失败（不影响主结果）：" + ex);
            }

            if (cts.IsCancellationRequested || !ReferenceEquals(_filterCts, cts)) return;

            _lastRemoteTruncated = remoteTruncated;
            RenderFilterResults(hits);
            _filterHitCount = hits.Count;

            bool truncated = localTruncated || remoteTruncated;
            if (hits.Count == 0)
            {
                Report("无匹配" + (notice == null ? string.Empty : " · " + notice));
            }
            else if (truncated)
            {
                Report("过滤「" + keyword + "」：已截断，只显示前 " + FilterHitLimit + " 条"
                       + (notice == null ? string.Empty : " · " + notice));
            }
            else
            {
                Report("过滤「" + keyword + "」：" + hits.Count + " 条"
                       + (notice == null ? string.Empty : " · " + notice));
            }

            Log.Info("FileTreePane：过滤「" + keyword + "」→ " + hits.Count + " 条"
                     + (localTruncated ? "（本地已截断）" : string.Empty)
                     + (remoteTruncated ? "（远端已截断）" : string.Empty)
                     + (notice == null ? string.Empty : " · " + notice));
        }

        /// <summary>一条命中：哪个后端、相对路径、显示名。</summary>
        private sealed class FilterHit
        {
            public IFileStore Store;
            public string Path;      // 相对后端根，正斜杠
            public string Name;
            public FilterGroup Group;
            /// <summary>临时根专用：直接复用树上那个节点（它没有相对路径，靠 IsTempEntry / IsScratchTab 等标记定位）。</summary>
            public FileTreeNode Node;
        }

        private enum FilterGroup { Local, Remote, Temp }

        /// <summary>
        /// ① 本地：Everything 优先，没装就枚举（都封在 <see cref="ILocalNameSearch"/> 里）。
        /// 返回 true = 本地触到上限（**不再阻止**远端继续跑 —— 卡Z 拆掉共用 truncated）。
        /// </summary>
        private async Task<bool> CollectLocalHitsAsync(string keyword, List<FilterHit> hits, CancellationToken ct)
        {
            if (LocalRoot == null || LocalRoot.Store == null) return false;

            string root = _dynamicMode && _dynamicRoot != null && _dynamicRoot.IsLocal
                ? _dynamicRoot.LocalDirectory
                : LocalRoot.Store.Root;
            if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root))
            {
                Log.Warn("FileTreePane：本地根不是文件系统路径，过滤跳过它：" + (root ?? "<null>"));
                return false;
            }

            ILocalNameSearch search = LocalNameSearch.Create(root);
            IReadOnlyList<string> found = await search.FindAsync(keyword, FilterHitLimit, ct).ConfigureAwait(true);

            int added = 0;
            foreach (string abs in found)
            {
                ct.ThrowIfCancellationRequested();
                string rel = ToRelative(root, abs);
                if (rel.Length == 0) continue;
                hits.Add(new FilterHit
                {
                    Store = LocalRoot.Store,
                    Path = rel,
                    Name = System.IO.Path.GetFileName(abs),
                    Group = FilterGroup.Local
                });
                added++;
                if (added >= FilterHitLimit) return true;
            }
            return false;
        }

        /// <summary>③ 临时：只过滤 temp_cache + __unsaved_* + 活跃临时标签这三类已加载项（不落盘）。</summary>
        private void CollectTempHits(string keyword, List<FilterHit> hits, CancellationToken ct)
        {
            if (TempRoot == null || TempRoot.Item == null) return;

            int added = 0;
            foreach (object o in TempRoot.Item.Items)
            {
                ct.ThrowIfCancellationRequested();
                var item = o as TreeViewItem;
                var node = item == null ? null : item.Tag as FileTreeNode;
                if (node == null || string.IsNullOrWhiteSpace(node.Name)) continue;
                if (node.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;

                hits.Add(new FilterHit
                {
                    Store = node.Store,
                    Path = node.Path ?? string.Empty,
                    Name = node.Name,
                    Group = FilterGroup.Temp,
                    Node = node
                });
                added++;
                if (added >= FilterHitLimit) break;
            }
        }

        /// <summary>
        /// ② 远端：只查 <see cref="WebDavNameIndex"/> 的表（零网络、全深度）。
        /// 表未就绪（首次启动）⇒ 起后台扫描，本次只显示本地 + 一行提示。
        /// </summary>
        private bool CollectRemoteIndexHits(string keyword, List<FilterHit> hits, CancellationToken ct, out string notice)
        {
            notice = null;

            IFileStore store = RemoteRoot == null ? null : RemoteRoot.Store;
            if (store == null) return false;

            WebDavNameIndex index = EnsureRemoteIndex(store);
            if (!index.IsReady)
            {
                index.StartBackgroundBuild();
                notice = "远端索引建立中";
                return false;
            }
            if (index.IsStale) index.StartBackgroundBuild();   // 用旧表，后台重建

            ct.ThrowIfCancellationRequested();
            IReadOnlyList<NameIndexHit> found = index.Search(keyword, FilterHitLimit);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FilterHit hit in hits)
            {
                if (hit.Group == FilterGroup.Remote) seen.Add(hit.Path);
            }

            int added = 0;
            foreach (NameIndexHit entry in found)
            {
                if (entry.IsDirectory) continue;
                if (!seen.Add(entry.Path)) continue;
                hits.Add(new FilterHit
                {
                    Store = store,
                    Path = entry.Path,
                    Name = entry.Name,
                    Group = FilterGroup.Remote
                });
                added++;
                if (added >= FilterHitLimit) return true;
            }
            return false;
        }

        /// <summary>按远端 store.Root 懒建索引（宿主注入过且根一致就沿用它）。</summary>
        private WebDavNameIndex EnsureRemoteIndex(IFileStore store)
        {
            string root = store.Root ?? string.Empty;
            if (_remoteIndex != null && string.Equals(_remoteIndexRoot ?? string.Empty, root, StringComparison.OrdinalIgnoreCase))
            {
                return _remoteIndex;
            }

            RemoteSearchOptions options = RemoteSearchOptions.Load();
            var index = new WebDavNameIndex(store, root, WebDavNameIndex.DefaultCachePath,
                                            options.IndexTtl, options.MaxIndexEntries);
            string ignored;
            index.TryLoadCache(out ignored);

            _remoteIndex = index;
            _remoteIndexRoot = root;
            return index;
        }

        /// <summary>
        /// ③ 加速层：只把各自命中去重后追加到「远端」组；默认全关时一次调用都不发。
        /// 返回追加条数（selftest 用）。
        /// </summary>
        private async Task<int> CollectAcceleratorHitsAsync(string keyword, List<FilterHit> hits, CancellationToken ct)
        {
            RemoteSearchOptions options = RemoteSearchOptions.Load();
            IReadOnlyList<IRemoteNameSearch> layers = AcceleratorRegistry.Enabled(options);
            if (layers.Count == 0) return 0;

            IFileStore store = RemoteRoot == null ? null : RemoteRoot.Store;
            if (store == null) return 0;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FilterHit hit in hits)
            {
                if (hit.Group == FilterGroup.Remote) seen.Add(hit.Path);
            }

            int added = 0;
            foreach (IRemoteNameSearch layer in layers)
            {
                ct.ThrowIfCancellationRequested();
                LayerOutcome outcome = await AcceleratorRegistry
                    .RunLayerAsync(layer, string.Empty, keyword, FilterHitLimit, options.PerLayerTimeoutMs, ct)
                    .ConfigureAwait(true);
                AcceleratorStatus.Record(outcome);

                if (!string.IsNullOrEmpty(outcome.Error))
                {
                    Log.Warn("FileTreePane：加速层 " + layer.Id + " 未给出结果：" + outcome.Error);
                }

                IReadOnlyList<RemoteNameHit> fresh = AcceleratorRegistry.Dedupe(outcome.Hits, seen);
                foreach (RemoteNameHit hit in fresh)
                {
                    if (hit.IsDirectory) continue;
                    hits.Add(new FilterHit
                    {
                        Store = store,
                        Path = hit.RelativePath,
                        Name = FileNameOfPath(hit.RelativePath),
                        Group = FilterGroup.Remote
                    });
                    added++;
                    if (added >= FilterHitLimit) return added;
                }
            }
            return added;
        }

        private static string FileNameOfPath(string path)
        {
            string p = (path ?? string.Empty).Replace('\\', '/');
            int slash = p.LastIndexOf('/');
            return slash < 0 ? p : p.Substring(slash + 1);
        }

        /// <summary>
        /// 把命中列表渲染成三区各自的结果树：动态区（本地/动态命中）、临时区（临时命中）、
        /// 远端树（远端命中）。同一次过滤同一个关键词同时作用于三区。
        /// </summary>
        private void RenderFilterResults(List<FilterHit> hits)
        {
            if (!_filterActive)
            {
                _filterSavedDynamic = SnapshotItems(Tree);
                _filterSavedTemp = SnapshotItems(TempTree);
                _filterSavedRemote = SnapshotItems(RemoteTree);
                _filterActive = true;
            }

            Tree.Items.Clear();
            TempTree.Items.Clear();
            RemoteTree.Items.Clear();
            _filterNodeCount = 0;

            TreeViewItem localItem = AddGroupRoot(hits, FilterGroup.Local, "本地");
            TreeViewItem remoteItem = AddGroupRoot(hits, FilterGroup.Remote, "远端");
            TreeViewItem tempItem = AddGroupRoot(hits, FilterGroup.Temp, "临时");

            if (localItem != null) Tree.Items.Add(localItem);
            if (tempItem != null) TempTree.Items.Add(tempItem);
            if (remoteItem != null) RemoteTree.Items.Add(remoteItem);

            Log.Info("FileTreePane：结果树已建（动态=" + (localItem != null)
                     + " 临时=" + (tempItem != null) + " 远端=" + (remoteItem != null)
                     + " 节点=" + _filterNodeCount + "）");
        }

        private static List<TreeViewItem> SnapshotItems(TreeView tree)
        {
            var list = new List<TreeViewItem>();
            if (tree == null) return list;
            foreach (object o in tree.Items)
            {
                var item = o as TreeViewItem;
                if (item != null) list.Add(item);
            }
            return list;
        }

        private TreeViewItem AddGroupRoot(List<FilterHit> hits, FilterGroup group, string label)
        {
            TreeViewItem rootItem = null;
            IFileStore store = null;

            foreach (FilterHit hit in hits)
            {
                if (hit.Group != group) continue;

                if (rootItem == null)
                {
                    store = hit.Store;
                    var rootNode = new FileTreeNode
                    {
                        Store = store,
                        Path = string.Empty,
                        Name = label,
                        IsDirectory = true,
                        IsRoot = true
                    };
                    rootItem = new TreeViewItem
                    {
                        Header = label,
                        Tag = rootNode,
                        ToolTip = "过滤结果",
                        IsExpanded = true
                    };
                    rootNode.Item = rootItem;
                    _filterNodeCount++;
                }

                if (hit.Node != null)
                {
                    // 临时条目没有相对路径：直接把原节点挂上来（双击语义仍按 IsScratchTab /
                    // IsUnsavedArchive / IsTempEntry 走，不会被当成普通文件）
                    rootItem.Items.Add(new TreeViewItem
                    {
                        Header = hit.Node.Name,
                        Tag = hit.Node,
                        ToolTip = "临时"
                    });
                    _filterNodeCount++;
                }
                else
                {
                    AddChain(rootItem, hit.Store ?? store, hit.Path);
                }
            }

            return rootItem;
        }

        /// <summary>把「相对路径」作为祖先链挂到 parent 上；同一条目录只出现一次（不同命中共享）。</summary>
        private void AddChain(TreeViewItem parent, IFileStore store, string rel)
        {
            string path = (rel ?? string.Empty).Replace('\\', '/').Trim('/');
            if (path.Length == 0) return;

            string[] segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            TreeViewItem cursor = parent;
            string acc = string.Empty;

            for (int i = 0; i < segments.Length; i++)
            {
                acc = acc.Length == 0 ? segments[i] : acc + "/" + segments[i];
                bool leaf = i == segments.Length - 1;

                TreeViewItem existing = FindChildByPath(cursor, acc);
                if (existing == null)
                {
                    var node = new FileTreeNode
                    {
                        Store = store,
                        Path = acc,
                        Name = segments[i],
                        IsDirectory = !leaf,
                        Loaded = leaf
                    };
                    existing = new TreeViewItem
                    {
                        Header = segments[i],
                        Tag = node,
                        ToolTip = leaf ? acc : "目录",
                        IsExpanded = true
                    };
                    node.Item = existing;
                    cursor.Items.Add(existing);
                    _filterNodeCount++;
                }

                cursor = existing;
            }
        }

        private static TreeViewItem FindChildByPath(TreeViewItem parent, string path)
        {
            foreach (object o in parent.Items)
            {
                var item = o as TreeViewItem;
                var node = item == null ? null : item.Tag as FileTreeNode;
                if (node == null) continue;
                if (string.Equals(node.Path, path, StringComparison.Ordinal)) return item;
            }
            return null;
        }

        /// <summary>绝对路径 → 相对当前本地根的正斜杠路径（不在根下返回空串）。</summary>
        private static string ToRelative(string root, string abs)
        {
            string prefix = LocalNameSearch.NormalizeRoot(root);
            if (!LocalNameSearch.UnderRoot(prefix, abs)) return string.Empty;
            string rel = abs.Substring(prefix.Length).Trim('\\', '/');
            return rel.Replace('\\', '/');
        }

        // ---------------------------------------------------------------- 组装三根

        /// <summary>
        /// 重建三个根。local 为 null 表示未配置；remote 为 null 同理；temp 为 temp_cache 条目。
        /// 反复调用是安全的（selftest 会用它指向临时目录）。
        /// </summary>
        public void Configure(IFileStore local, IFileStore remote, IEnumerable<TempCacheItem> temp)
        {
            // 过滤态下重建三根：先把过滤复位（否则保存的根列表指着即将被扔掉的老根）
            ResetFilter();

            _rootGeneration++;
            _dynamicMode = false;
            _dynamicRoot = DynamicRootContext.None;
            DynamicRootNode = null;
            _rootLoadTask = Task.CompletedTask;

            _tempEntries.Clear();
            if (temp != null) _tempEntries.AddRange(temp);

            Tree.Items.Clear();
            TempTree.Items.Clear();
            RemoteTree.Items.Clear();
            LocalRoot = null;
            RemoteRoot = null;
            TempRoot = null;

            // cardF4：三区。动态区在 Configure（旧的本地根模式）下显示本地根；远端树只在配置了 WebDAV 时出现；
            // 临时区常驻，由 RebuildTempRoot 填四类条目。
            if (local != null) LocalRoot = BuildRoot("本地", local, local.Root);
            if (remote != null) RemoteRoot = BuildRoot("远端", remote, remote.Root);
            TempRoot = BuildTempRoot();

            if (LocalRoot != null) Tree.Items.Add(LocalRoot.Item);
            if (RemoteRoot != null) RemoteTree.Items.Add(RemoteRoot.Item);
            TempTree.Items.Add(TempRoot.Item);
            UpdateSections();

            Log.Info("FileTreePane：三区已重建（本地=" + (local != null) + " 远端=" + (remote != null)
                     + " 临时条目=" + _tempEntries.Count + "）");
        }

        /// <summary>
        /// cardF2：动态根 —— 当前文档所在文件夹 = 根。无根（草稿 / 临时标签）时清空树，
        /// 由宿主隐藏文件树；绝不回落到 data 目录。
        /// </summary>
        public void SetDynamicRoot(DynamicRootContext ctx)
        {
            if (ctx == null) ctx = DynamicRootContext.None;

            ResetFilter();
            _rootGeneration++;
            int gen = _rootGeneration;

            _dynamicMode = true;
            _dynamicRoot = ctx;
            DynamicRootNode = null;
            LocalRoot = null;
            // cardF4：不再清掉 RemoteRoot / TempRoot —— WebDAV 根与临时区在三区里必须一直在。
            Tree.Items.Clear();

            if (TempRoot == null)
            {
                TempRoot = BuildTempRoot();
                if (!TempTree.Items.Contains(TempRoot.Item)) TempTree.Items.Add(TempRoot.Item);
            }
            else
            {
                RebuildTempRoot();
                if (!TempTree.Items.Contains(TempRoot.Item))
                {
                    TempTree.Items.Clear();
                    TempTree.Items.Add(TempRoot.Item);
                }
            }

            if (!ctx.HasRoot)
            {
                _rootLoadTask = Task.CompletedTask;
                UpdateSections();
                Log.Info("FileTreePane：动态根 = 无（不暴露 data）");
                return;
            }

            var node = new FileTreeNode
            {
                Store = ctx.Store,
                Path = ctx.FolderPath,
                Name = ctx.DisplayName,
                IsDirectory = true,
                IsRoot = true,
                IsDynamicRoot = true,
                Generation = gen
            };

            var item = new TreeViewItem
            {
                Header = ctx.DisplayName,
                Tag = node,
                ToolTip = ctx.Location,
                IsExpanded = true
            };
            node.Item = item;
            DynamicRootNode = node;
            if (ctx.IsLocal) LocalRoot = node;   // 远端 WebDAV 文档只在动态区展示，不占用“远端树”槽位

            // 根节点直接铺开子项（不走占位符；子目录仍懒加载）
            Tree.Items.Add(item);
            item.Items.Add(new TreeViewItem { Header = "加载中…", IsEnabled = false });
            _rootLoadTask = LoadChildrenAsync(node, true);
            Run(_rootLoadTask);
            UpdateSections();

            Log.Info("FileTreePane：动态根 = " + ctx.Location + "（本地=" + ctx.IsLocal + " gen=" + gen + "）");
        }

        /// <summary>cardF2：重新加载当前动态根的直接子项，返回子项数。</summary>
        public async Task<int> LoadDynamicRootAsync()
        {
            if (!_dynamicMode) return await LoadLocalRootAsync().ConfigureAwait(true);
            FileTreeNode node = DynamicRootNode;
            if (node == null || node.Store == null) return 0;
            if (_rootLoadTask != null) await _rootLoadTask.ConfigureAwait(true);
            return node.ChildCount;
        }

        /// <summary>cardF4：加载远端树根的直接子项，返回子项数。</summary>
        public async Task<int> LoadRemoteRootAsync()
        {
            FileTreeNode node = RemoteRoot;
            if (node == null || node.Store == null) return 0;
            await LoadChildrenAsync(node, true).ConfigureAwait(true);
            return node.ChildCount;
        }

        /// <summary>
        /// cardF4：按「动态区是否有根 / 临时区 / 远端树是否配置」维护三区可见性与空态提示。
        /// </summary>
        private void UpdateSections()
        {
            if (DynamicSection == null || TempSection == null || RemoteSection == null) return;

            bool dynamicVisible = DynamicSectionVisible;
            bool remoteVisible = RemoteSectionVisible;
            const bool tempVisible = true;   // 临时区常驻（空时显示占位）

            DynamicSection.Visibility = dynamicVisible ? Visibility.Visible : Visibility.Collapsed;
            TempSection.Visibility = tempVisible ? Visibility.Visible : Visibility.Collapsed;
            RemoteSection.Visibility = remoteVisible ? Visibility.Visible : Visibility.Collapsed;

            ApplySectionLayout(dynamicVisible, tempVisible, remoteVisible);

            if (EmptyHint != null)
            {
                bool hasAny = dynamicVisible || remoteVisible || _tempEntryCount > 0 || _filterActive;
                EmptyHint.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        /// <summary>
        /// cardF5：按三区可见性与用户权重摆行高 + 两条分隔条的显隐。
        /// 隐藏区行高 0、MinHeight 0，不占拖拽空间；分隔条只在两侧区都显示时才可见。
        /// </summary>
        private void ApplySectionLayout(bool dynamicVisible, bool tempVisible, bool remoteVisible)
        {
            bool[] visible = { dynamicVisible, tempVisible, remoteVisible };
            RowDefinition[] rows = { DynamicRow, TempRow, RemoteRow };
            for (int i = 0; i < rows.Length; i++)
            {
                RowDefinition row = rows[i];
                if (row == null) continue;
                row.MinHeight = visible[i] ? MinSectionHeight : 0;
                row.Height = visible[i]
                    ? new GridLength(Math.Max(0.01, _sectionWeights[i]), GridUnitType.Star)
                    : new GridLength(0);
            }

            if (DynamicTempSplitter != null)
            {
                DynamicTempSplitter.Visibility = dynamicVisible && tempVisible
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            if (TempRemoteSplitter != null)
            {
                TempRemoteSplitter.Visibility = tempVisible && remoteVisible
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void OnSectionSplitterDragCompleted(
            object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            CaptureSectionWeightsFromLayout();
        }

        /// <summary>
        /// cardF5：把当前三区实际高度归一化成比例权重，并立即按权重重新落成星号行高
        /// （窗口缩放时三区按比例缩放，而不是被钉死在像素）。
        /// </summary>
        internal void CaptureSectionWeightsFromLayout()
        {
            RowDefinition[] rows = { DynamicRow, TempRow, RemoteRow };
            bool[] visible = { DynamicSectionVisible, TempSection != null, RemoteSectionVisible };
            double[] heights = new double[rows.Length];
            double sum = 0;
            int visibleCount = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i] == null || !visible[i]) continue;
                visibleCount++;
                heights[i] = rows[i].ActualHeight;
                if (heights[i] > 0) sum += heights[i];
            }
            if (sum <= 0 || visibleCount == 0) return;

            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i] == null || !visible[i]) continue;
                double h = heights[i] > 0 ? heights[i] : MinSectionHeight;
                _sectionWeights[i] = h / sum * visibleCount;
            }
            ApplySectionLayout(DynamicSectionVisible, TempSection != null, RemoteSectionVisible);
        }

        internal GridSplitter DynamicTempSplitterForTest { get { return DynamicTempSplitter; } }
        internal GridSplitter TempRemoteSplitterForTest { get { return TempRemoteSplitter; } }
        internal double[] SectionWeightsForTest { get { return _sectionWeights; } }

        private FileTreeNode BuildRoot(string label, IFileStore store, string tip)
        {
            var node = new FileTreeNode
            {
                Store = store,
                Path = string.Empty,
                Name = label,
                IsDirectory = true,
                IsRoot = true
            };

            string header = store == null ? label + "（未配置）" : label;
            var item = new TreeViewItem
            {
                Header = header,
                Tag = node,
                ToolTip = tip,
                IsExpanded = false
            };
            node.Item = item;

            if (store == null)
            {
                // 未配置：不可展开
                item.IsEnabled = false;
                return node;
            }

            AttachLazy(item, node);
            return node;
        }

        private FileTreeNode BuildTempRoot()
        {
            var node = new FileTreeNode
            {
                Name = "临时",
                IsDirectory = true,
                IsRoot = true
            };

            var item = new TreeViewItem
            {
                Header = "临时",
                Tag = node,
                ToolTip = "临时标签(未保存) / 未保存存档[存档] / 缓存条目[缓存] / 上次会话未保存"
            };
            node.Item = item;
            node.Loaded = true;

            // 卡U §2.3：三类并列 —— 之前的实现只读 temp_cache，退出存档在树里完全不可见
            TempRoot = node;
            RebuildTempRoot();

            return node;
        }

        private TreeViewItem CreateTempEntryItem(TempCacheItem entry)
        {
            var node = new FileTreeNode
            {
                Name = entry.Name,
                IsTempEntry = true,
                TempKey = entry.Name,
                IsDirectory = false
            };

            string header = string.IsNullOrEmpty(entry.Saved)
                ? entry.Name + " [缓存]"
                : entry.Name + "（" + entry.Saved + "） [缓存]";

            var item = new TreeViewItem { Header = header, Tag = node, ToolTip = entry.Name };
            node.Item = item;
            return item;
        }

        /// <summary>卡U §2.3：「(未保存)」节点 —— 当前打开的临时标签（它们还没有磁盘落点）。</summary>
        private TreeViewItem CreateScratchTabItem(ScratchTabItem scratch)
        {
            var node = new FileTreeNode
            {
                Name = scratch.Name,
                IsScratchTab = true,
                ScratchKey = scratch.Name,
                IsDirectory = false
            };

            var item = new TreeViewItem
            {
                Header = scratch.Name + " (未保存)",
                Tag = node,
                ToolTip = "当前打开的临时标签（退出时静默存档到 data\\__unsaved_*.md）"
            };
            node.Item = item;
            return item;
        }

        /// <summary>卡U §2.3：「[存档]」节点 —— <c>data\__unsaved_*.md</c> 里的退出存档。</summary>
        private TreeViewItem CreateUnsavedArchiveItem(string fullPath, string displayName)
        {
            var node = new FileTreeNode
            {
                Name = Path.GetFileName(fullPath),
                IsUnsavedArchive = true,
                UnsavedPath = fullPath,
                IsDirectory = false
            };

            var item = new TreeViewItem
            {
                Header = displayName + " [存档]",
                Tag = node,
                ToolTip = fullPath
            };
            node.Item = item;
            return item;
        }

        /// <summary>
        /// 卡AC：「上次会话未保存」节点 —— 异常退出后从 autosave 快照恢复出来的临时标签。
        /// 双击 = 切到那个标签（内容只在内存里，绝不自动写回原文件）。
        /// </summary>
        private TreeViewItem CreateRecoveredItem(ScratchTabItem recovered)
        {
            var node = new FileTreeNode
            {
                Name = recovered.Name,
                IsRecoveredTab = true,
                ScratchKey = recovered.Name,
                IsDirectory = false
            };

            var item = new TreeViewItem
            {
                Header = recovered.Name,
                Tag = node,
                ToolTip = "上次会话未保存的版本（已恢复为临时标签，Ctrl+S 时再决定覆盖还是另存）"
            };
            node.Item = item;
            return item;
        }

        // ---------------------------------------------------------------- 懒加载

        private void AttachLazy(TreeViewItem item, FileTreeNode node)
        {
            // 必须有子项，否则 WPF 不显示展开箭头（默认模板按 HasItems 决定）
            item.Items.Add(new TreeViewItem { Header = "加载中…", IsEnabled = false });
            item.Expanded += async delegate
            {
                try
                {
                    if (!node.Loaded) await LoadChildrenAsync(node, false).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    Log.Error("FileTreePane：展开 " + node.Name + " 失败：" + ex);
                }
            };
        }

        /// <summary>展开本地根并返回直接子项数（--batchc 用）。</summary>
        public async Task<int> LoadLocalRootAsync()
        {
            if (_dynamicMode) return await LoadDynamicRootAsync().ConfigureAwait(true);
            if (LocalRoot == null || LocalRoot.Store == null) return 0;
            await LoadChildrenAsync(LocalRoot, true).ConfigureAwait(true);
            return LocalRoot.ChildCount;
        }

        private async Task LoadChildrenAsync(FileTreeNode node, bool force)
        {
            if (node == null || node.Store == null || node.Item == null) return;
            if (!force && node.Loaded) return;
            if (node.Loading) return;

            int gen = node.Generation;
            if (gen != 0 && gen != _rootGeneration) return;   // 旧根：直接作废

            node.Loading = true;
            var item = node.Item;
            item.Items.Clear();

            IReadOnlyList<FileEntry> entries;
            try
            {
                entries = await node.Store.ListAsync(node.Path).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                node.Loaded = true;
                Log.Warn("FileTreePane：列出「" + node.Name + "」失败：" + ex.Message);
                Report("无法列出「" + node.Name + "」：" + ex.Message);
                return;
            }
            finally
            {
                node.Loading = false;
            }

            // 异步返回时根可能已经切到别的目录/后端：旧结果不得覆盖新根
            if (gen != 0 && gen != _rootGeneration) return;
            if (!ReferenceEquals(node.Item, item)) return;

            foreach (var entry in entries)
            {
                var child = new FileTreeNode
                {
                    Store = node.Store,
                    Path = entry.Path,
                    Name = entry.Name,
                    IsDirectory = entry.IsDirectory,
                    Generation = gen
                };

                var childItem = new TreeViewItem
                {
                    Header = entry.Name,
                    Tag = child,
                    ToolTip = entry.IsDirectory ? "目录" : "文件"
                };
                child.Item = childItem;

                if (entry.IsDirectory) AttachLazy(childItem, child);

                item.Items.Add(childItem);
            }

            node.Loaded = true;
        }

        // ---------------------------------------------------------------- 新建（公开给 selftest 与按钮）

        /// <summary>在指定目录节点下新建文件并刷新该节点。</summary>
        public async Task<bool> CreateFileAsync(FileTreeNode dir, string name)
        {
            if (dir == null || dir.Store == null)
            {
                Report("没有可用于新建文件的根");
                return false;
            }

            name = (name ?? string.Empty).Trim();
            if (name.Length == 0) return false;

            string path = Combine(dir.Path, name);
            try
            {
                await dir.Store.WriteTextAsync(path, string.Empty).ConfigureAwait(true);
                Log.Info("FileTreePane：新建文件 " + path);
                Report("已新建文件：" + name);
            }
            catch (Exception ex)
            {
                Log.Error("FileTreePane：新建文件失败 " + path + "：" + ex);
                Report("新建文件失败：" + ex.Message);
                return false;
            }

            await LoadChildrenAsync(dir, true).ConfigureAwait(true);
            dir.Item.IsExpanded = true;
            return true;
        }

        /// <summary>在指定目录节点下新建目录并刷新该节点。</summary>
        public async Task<bool> CreateDirectoryAsync(FileTreeNode dir, string name)
        {
            if (dir == null || dir.Store == null)
            {
                Report("没有可用于新建目录的根");
                return false;
            }

            name = (name ?? string.Empty).Trim();
            if (name.Length == 0) return false;

            string path = Combine(dir.Path, name);
            try
            {
                await dir.Store.MkDirAsync(path).ConfigureAwait(true);
                Log.Info("FileTreePane：新建目录 " + path);
                Report("已新建目录：" + name);
            }
            catch (Exception ex)
            {
                Log.Error("FileTreePane：新建目录失败 " + path + "：" + ex);
                Report("新建目录失败：" + ex.Message);
                return false;
            }

            await LoadChildrenAsync(dir, true).ConfigureAwait(true);
            dir.Item.IsExpanded = true;
            return true;
        }

        // ---------------------------------------------------------------- 事件：双击 / 右键定位

        /// <summary>
        /// 容器级双击（2026-11-28）：TreeView 级的 MouseDoubleClick 会被 TreeViewItem 自己先处理掉，
        /// 所以双击目录名只有箭头能用、标题点不开。挂到 ItemContainerStyle 上才是可靠入口。
        /// 只在目录节点上切换展开；文件/临时条目仍走 TreeView 那条（打开 / Everything 定位）。
        /// </summary>
        /// <summary>
        /// 双击（2026-11-28，按 MSDN 官方指引）：**不能用 MouseDoubleClick**。
        /// <c>MouseDoubleClick</c> 是 direct 路由事件 —— 由每个 UIElement 各自沿元素树抛，不是冒泡；
        /// 挂在 TreeView 上只在「双击点正好落在 TreeView 自己的背景」时才触发，点在子项标题上永远收不到。
        /// MSDN 明确：要处理双击就用 <c>PreviewMouseLeftButtonDown</c> + <c>ClickCount == 2</c>。
        /// （ItemContainerStyle 的 EventSetter 也不行：本树是手工 new TreeViewItem 加进 Items，
        ///   静态项只对直接子项套样式，嵌套层级根本不走容器生成，所以那版必然无效。）
        /// </summary>
        private void OnTreePreviewLeftDown(object sender, MouseButtonEventArgs e)
        {
            _activeTree = sender as TreeView;
            if (e.ClickCount != 2) return;

            var node = NodeAt(e.OriginalSource);
            if (node == null) return;

            if (node.IsDirectory && !node.IsTempEntry)
            {
                var item = ItemAt(e.OriginalSource);
                if (item != null) item.IsExpanded = !item.IsExpanded;
                e.Handled = true;
                return;
            }

            // 文件 / 临时条目：沿用原双击语义（临时条目 = Everything 定位打开）
            OnTreeMouseDoubleClick(sender, e);
        }


        private void OnTreeMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var node = NodeAt(e.OriginalSource);
            if (node == null) return;

            if (node.IsDirectory)
            {
                if (node.Item != null) node.Item.IsExpanded = !node.Item.IsExpanded;
                e.Handled = true;
                return;
            }

            // 卡U §2.3：活跃临时标签 → 切到那个标签（不新建、不读盘）
            if (node.IsScratchTab)
            {
                var activate = ScratchTabActivateRequested;
                if (activate == null)
                {
                    Report("未接入标签切换：" + node.ScratchKey);
                }
                else
                {
                    try { activate(node.ScratchKey); }
                    catch (Exception ex)
                    {
                        Log.Warn("FileTreePane：切到临时标签失败 " + node.ScratchKey + "：" + ex.Message);
                        Report("切到临时标签失败：" + ex.Message);
                    }
                }
                e.Handled = true;
                return;
            }

            // 卡U §2.3：未保存存档 → 打开为临时标签
            if (node.IsUnsavedArchive)
            {
                var openArchive = UnsavedArchiveOpenRequested;
                if (openArchive == null)
                {
                    Report("未接入存档打开：" + node.Name);
                }
                else
                {
                    try { openArchive(node.UnsavedPath); }
                    catch (Exception ex)
                    {
                        Log.Warn("FileTreePane：打开存档失败 " + node.UnsavedPath + "：" + ex.Message);
                        Report("打开存档失败：" + ex.Message);
                    }
                }
                e.Handled = true;
                return;
            }

            // 卡AC：上次会话未保存 → 切到那个恢复出来的临时标签（不新建、不写盘）
            if (node.IsRecoveredTab)
            {
                var activateRecovered = ScratchTabActivateRequested;
                if (activateRecovered == null)
                {
                    Report("未接入标签切换：" + node.ScratchKey);
                }
                else
                {
                    try { activateRecovered(node.ScratchKey); }
                    catch (Exception ex)
                    {
                        Log.Warn("FileTreePane：切到恢复标签失败 " + node.ScratchKey + "：" + ex.Message);
                        Report("切到恢复标签失败：" + ex.Message);
                    }
                }
                e.Handled = true;
                return;
            }

            // 卡L D6-14：临时条目双击 = Everything 定位打开（不是建标签）
            if (node.IsTempEntry)
            {
                Run(OpenTempEntryAsync(node.TempKey));
                e.Handled = true;
                return;
            }

            Open(node);
            e.Handled = true;
        }

        private void OnTreeRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            _activeTree = sender as TreeView;
            // 右键先选中，否则 ContextMenu 会作用在上一次的选中项上（经典串台）
            var item = ItemAt(e.OriginalSource);
            if (item != null)
            {
                item.IsSelected = true;
                e.Handled = false;
            }
        }

        private void OnContextMenuOpened(object sender, RoutedEventArgs e)
        {
            var node = SelectedNode();

            CtxOpen.IsEnabled = node != null && !node.IsDirectory && node.Store != null;
            // 卡L D6-06：只有「文件 + 有后端」才可设为追加目标；目录项置灰
            CtxSetAppendTarget.IsEnabled = IsAppendTargetCandidate(node);
            CtxNewFile.IsEnabled = node != null && node.Store != null && node.IsDirectory;
            CtxNewFolder.IsEnabled = node != null && node.Store != null && node.IsDirectory;
            CtxRename.IsEnabled = node != null && node.Store != null && !node.IsRoot;
            CtxDelete.IsEnabled = node != null && node.Store != null && !node.IsRoot;
            CtxRefresh.IsEnabled = node != null && (node.Store != null || node.IsRoot);
            CtxOpenLocation.IsEnabled = node != null && node.Store != null && node.Store.Root != null
                                        && Path.IsPathRooted(node.Store.Root);
            CtxDeleteCache.IsEnabled = node != null && node.IsTempEntry;
            // 卡U §2.3：「删除存档」只对 __unsaved_*.md 节点亮
            CtxDeleteArchive.IsEnabled = node != null && node.IsUnsavedArchive;
        }

        // ---------------------------------------------------------------- 右键菜单 handler

        private void OnCtxOpenClick(object sender, RoutedEventArgs e)
        {
            var node = SelectedNode();
            if (node == null) return;

            if (node.IsDirectory)
            {
                if (node.Item != null) node.Item.IsExpanded = true;
                return;
            }

            Open(node);
        }

        private void OnCtxSetAppendTargetClick(object sender, RoutedEventArgs e)
        {
            InvokeSetAppendTarget(SelectedNode());
        }

        /// <summary>右键「绑定到日期…」——只对文件生效。</summary>
        private void OnCtxBindToDateClick(object sender, RoutedEventArgs e)
        {
            FileTreeNode node = SelectedNode();
            if (node == null || node.IsDirectory)
            {
                StatusSink?.Invoke("绑定到日期：请先选中一个 md 文件");
                return;
            }
            if (BindToDateRequested == null) { StatusSink?.Invoke("绑定到日期：未接线"); return; }
            BindToDateRequested(node.Store, node.Path, node.Name);
        }


        /// <summary>
        /// 卡L D6-06 / D15-04：右键「设为追加目标」的真实现（菜单点击与自检共用）。
        /// 只接受**文件**节点；type 按节点所属后端取 local / webdav；path 是相对后端根的路径。
        /// </summary>
        internal bool InvokeSetAppendTarget(FileTreeNode node)
        {
            if (!IsAppendTargetCandidate(node))
            {
                Report(node != null && node.IsDirectory ? "目录不能设为追加目标" : "没有可设为追加目标的文件");
                return false;
            }

            var sink = AppendTargetRequested;
            if (sink == null)
            {
                Report("未接入追加目标写入：" + node.Name);
                return false;
            }

            string type = IsRemoteNode(node) ? "webdav" : "local";
            string path = (node.Path ?? string.Empty).Replace('\\', '/').TrimStart('/');

            try
            {
                sink(node.Name, type, path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("FileTreePane：写入追加目标失败 " + node.Name + "：" + ex);
                Report("设为追加目标失败：" + ex.Message);
                return false;
            }
        }

        private void OnCtxNewFileClick(object sender, RoutedEventArgs e)
        {
            RunNewFile(SelectedNode());
        }

        private void OnCtxNewFolderClick(object sender, RoutedEventArgs e)
        {
            RunNewDirectory(SelectedNode());
        }

        private void OnCtxRenameClick(object sender, RoutedEventArgs e)
        {
            RunRename(SelectedNode());
        }

        private void OnCtxDeleteClick(object sender, RoutedEventArgs e)
        {
            RunDelete(SelectedNode());
        }

        private void OnCtxRefreshClick(object sender, RoutedEventArgs e)
        {
            RunRefresh(SelectedNode());
        }

        private void OnCtxOpenLocationClick(object sender, RoutedEventArgs e)
        {
            var node = SelectedNode();
            if (node == null || node.Store == null) return;

            if (!Path.IsPathRooted(node.Store.Root ?? string.Empty))
            {
                Report("远端条目不支持本地定位");
                return;
            }

            string full = Path.Combine(node.Store.Root, (node.Path ?? string.Empty).Replace('/', '\\'));
            try
            {
                if (File.Exists(full))
                {
                    Process.Start("explorer.exe", "/select,\"" + full + "\"");
                }
                else if (Directory.Exists(full))
                {
                    Process.Start("explorer.exe", "\"" + full + "\"");
                }
                else
                {
                    Report("路径已不存在：" + full);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：打开定位失败：" + ex.Message);
                Report("打开定位失败：" + ex.Message);
            }
        }

        private void OnCtxDeleteCacheClick(object sender, RoutedEventArgs e)
        {
            InvokeDeleteCache(SelectedNode());
        }

        /// <summary>
        /// 卡L D6-13：删除一条缓存记录 —— 内存树移除 + 交给宿主写回 temp_cache（菜单点击与自检共用）。
        /// </summary>
        internal bool InvokeDeleteCache(FileTreeNode node)
        {
            if (node == null || !node.IsTempEntry) return false;

            string key = node.TempKey;
            _tempEntries.RemoveAll(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase));
            RebuildTempRoot();

            var sink = TempCacheDeleteRequested;
            if (sink == null)
            {
                Report("已删除缓存记录：" + key + "（未接入配置写回）");
                Log.Warn("FileTreePane：TempCacheDeleteRequested 未接线，temp_cache 未写回");
                return false;
            }

            try
            {
                sink(key);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("FileTreePane：写回 temp_cache 失败 " + key + "：" + ex);
                Report("删除缓存记录失败：" + ex.Message);
                return false;
            }
        }

        private void OnCtxDeleteArchiveClick(object sender, RoutedEventArgs e)
        {
            InvokeDeleteArchive(SelectedNode());
        }

        /// <summary>
        /// 卡U §2.3：删除一条未保存存档（右键「删除存档」）。
        /// 存档在 <c>data</c> 里、不属于任何后端，所以直接走 File.Delete（**需确认**）。
        /// 删不掉必须 Log.Warn + 状态栏，绝不静默（护栏 3）；成功/失败都重建临时根让树跟上。
        /// </summary>
        internal bool InvokeDeleteArchive(FileTreeNode node)
        {
            if (node == null || !node.IsUnsavedArchive) return false;

            string path = node.UnsavedPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                Report("存档已不存在：" + node.Name);
                Log.Warn("FileTreePane：删除存档失败（文件不存在）" + (path ?? string.Empty));
                RebuildTempRoot();
                return false;
            }

            if (!SuppressPrompts)
            {
                string message = "确定删除存档「" + node.Name + "」？\n\n删除后这份未保存内容无法恢复。";
                var owner = Window.GetWindow(this);
                var answer = owner == null
                    ? MessageBox.Show(message, "QuickNote", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                    : MessageBox.Show(owner, message, "QuickNote", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes) return false;
            }

            try
            {
                File.Delete(path);
                Log.Info("FileTreePane：已删除存档 " + path);
                Report("已删除存档：" + node.Name);
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：删除存档失败 " + path + "：" + ex.Message);
                Report("删除存档失败：" + ex.Message);
                return false;
            }

            RebuildTempRoot();
            return true;
        }

        /// <summary>
        /// 卡L D6-14：临时条目「Everything 定位打开」。
        ///   唯一命中 → 用绝对路径打开（<see cref="TempEntryOpenRequested"/>，走 EditorWindow.OpenPath）；
        ///   多命中   → 打开文件搜索弹窗并预填关键词；
        ///   零命中   → 状态栏提示。
        /// 返回命中条数（0 = 没找到 / Everything 不可用，&gt;1 = 多命中）。
        /// 查询失败绝不抛到 UI。
        /// </summary>
        public async Task<int> OpenTempEntryAsync(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;

            // py 按「去扩展名的文件名」搜（临时条目多为 xxx.md）
            string keyword = Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrWhiteSpace(keyword)) keyword = name;

            EverythingSearchResult result;
            try
            {
                var search = TempEntrySearch;
                result = search != null
                    ? await search(keyword).ConfigureAwait(true)
                    : await EverythingSdk.SearchAsync(keyword, 50).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：Everything 查询「" + keyword + "」失败：" + ex.Message);
                Report("Everything 查询失败：" + ex.Message);
                return 0;
            }

            if (result == null || !result.Available)
            {
                string reason = result == null ? "查询没有返回结果" : result.Error;
                Log.Warn("FileTreePane：临时条目无法定位「" + keyword + "」：" + reason);
                Report("Everything 不可用：" + (string.IsNullOrEmpty(reason) ? "未拿到可用性结论" : reason));
                return 0;
            }

            if (result.Hits.Count == 0)
            {
                Report("没有找到「" + keyword + "」");
                Log.Info("FileTreePane：临时条目「" + keyword + "」零命中");
                return 0;
            }

            if (result.Hits.Count == 1)
            {
                string full = result.Hits[0].FullPath;
                var open = TempEntryOpenRequested;
                if (open == null)
                {
                    Report("未接入打开逻辑：" + full);
                    return 0;
                }

                try
                {
                    open(full);
                    Log.Info("FileTreePane：临时条目唯一命中，打开 " + full);
                    return 1;
                }
                catch (Exception ex)
                {
                    Log.Error("FileTreePane：打开临时条目失败 " + full + "：" + ex);
                    Report("打开失败：" + ex.Message);
                    return 0;
                }
            }

            // 卡VW：多命中不再开独立搜索窗（已退役）—— 把关键词写进树内过滤框，同一个入口给人挑。
            FilterByKeyword(keyword);

            Log.Info("FileTreePane：临时条目「" + keyword + "」多命中 " + result.Hits.Count + " 条");
            return result.Hits.Count;
        }

        private bool IsRemoteNode(FileTreeNode node)
        {
            if (node == null || node.Store == null) return false;
            if (RemoteRoot != null && ReferenceEquals(node.Store, RemoteRoot.Store)) return true;
            return _dynamicMode && _dynamicRoot != null && _dynamicRoot.IsRemote
                   && DynamicRootNode != null && ReferenceEquals(node.Store, DynamicRootNode.Store);
        }

        private static bool IsAppendTargetCandidate(FileTreeNode node)
        {
            return node != null && !node.IsDirectory && !node.IsTempEntry && !node.IsRoot && node.Store != null;
        }

        // ---------------------------------------------------------------- 工具栏按钮

        private void OnNewFileClick(object sender, RoutedEventArgs e)
        {
            RunNewFile(DirectoryNodeOrDefault());
        }

        private void OnNewFolderClick(object sender, RoutedEventArgs e)
        {
            RunNewDirectory(DirectoryNodeOrDefault());
        }

        private void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            RunRefresh(SelectedNode() ?? LocalRoot);
        }

        // ---------------------------------------------------------------- 具体动作

        private void RunNewFile(FileTreeNode node)
        {
            var dir = DirectoryNodeOrDefault(node);
            if (dir == null)
            {
                Report("请先选中一个目录");
                return;
            }

            string name = PromptDialog.Ask("新建文件", "文件名：", "新建笔记.md");
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!name.Contains(".")) name += ".md";

            Run(CreateFileAsync(dir, name));
        }

        private void RunNewDirectory(FileTreeNode node)
        {
            var dir = DirectoryNodeOrDefault(node);
            if (dir == null)
            {
                Report("请先选中一个目录");
                return;
            }

            string name = PromptDialog.Ask("新建目录", "目录名：", "新建目录");
            if (string.IsNullOrWhiteSpace(name)) return;

            Run(CreateDirectoryAsync(dir, name));
        }

        private void RunRename(FileTreeNode node)
        {
            if (node == null || node.Store == null || node.IsRoot) return;

            string name = PromptDialog.Ask("重命名", "新名称：", node.Name);
            if (string.IsNullOrWhiteSpace(name) || name == node.Name) return;

            Run(RenameAsync(node, name));
        }

        private async Task RenameAsync(FileTreeNode node, string newName)
        {
            string to = Combine(ParentOf(node.Path), newName);
            try
            {
                bool ok = await node.Store.RenameAsync(node.Path, to).ConfigureAwait(true);
                if (!ok)
                {
                    Report("重命名失败：目标不存在");
                    return;
                }
                Log.Info("FileTreePane：重命名 " + node.Path + " → " + to);
                Report("已重命名：" + newName);
            }
            catch (Exception ex)
            {
                Log.Error("FileTreePane：重命名失败 " + node.Path + "：" + ex);
                Report("重命名失败：" + ex.Message);
                return;
            }

            await RefreshParentAsync(node).ConfigureAwait(true);
        }

        private void RunDelete(FileTreeNode node)
        {
            if (node == null || node.Store == null || node.IsRoot) return;

            if (!SuppressPrompts)
            {
                var owner = Window.GetWindow(this);
                var answer = owner == null
                    ? MessageBox.Show("确定删除「" + node.Name + "」？", "QuickNote",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning)
                    : MessageBox.Show(owner, "确定删除「" + node.Name + "」？", "QuickNote",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes) return;
            }

            Run(DeleteAsync(node));
        }

        private async Task DeleteAsync(FileTreeNode node)
        {
            try
            {
                bool ok = await node.Store.DeleteAsync(node.Path).ConfigureAwait(true);
                if (!ok)
                {
                    Report("删除失败：条目不存在");
                    return;
                }
                Log.Info("FileTreePane：删除 " + node.Path);
                Report("已删除：" + node.Name);
            }
            catch (Exception ex)
            {
                Log.Error("FileTreePane：删除失败 " + node.Path + "：" + ex);
                Report("删除失败：" + ex.Message);
                return;
            }

            await RefreshParentAsync(node).ConfigureAwait(true);
        }

        private void RunRefresh(FileTreeNode node)
        {
            if (node == null) return;

            if (!node.IsDirectory)
            {
                var parent = (node.Item != null ? node.Item.Parent as TreeViewItem : null);
                var parentNode = parent == null ? null : parent.Tag as FileTreeNode;
                if (parentNode != null)
                {
                    Run(LoadChildrenAsync(parentNode, true));
                    return;
                }
            }

            if (node.Store != null) Run(LoadChildrenAsync(node, true));
            else if (node.IsRoot) RebuildTempRoot();
        }

        private async Task RefreshParentAsync(FileTreeNode node)
        {
            var parentItem = node.Item != null ? node.Item.Parent as TreeViewItem : null;
            var parentNode = parentItem != null ? parentItem.Tag as FileTreeNode : null;

            if (parentNode != null && parentNode.Store != null)
            {
                await LoadChildrenAsync(parentNode, true).ConfigureAwait(true);
                return;
            }

            if (LocalRoot != null && LocalRoot.Store != null)
            {
                await LoadChildrenAsync(LocalRoot, true).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// 卡U §2.3：重建「临时」根（三类：活跃临时标签 → 未保存存档 → 缓存条目）。
        /// 公开是因为宿主在标签增删 / 退出落盘后要让树跟上；三类都空时才显示占位文案。
        /// </summary>
        public void RebuildTempRoot()
        {
            var tempRoot = TempRoot;
            if (tempRoot == null || tempRoot.Item == null) return;

            tempRoot.Item.Items.Clear();

            int scratch = AddScratchTabNodes(tempRoot.Item.Items);
            int archives = AddUnsavedArchiveNodes(tempRoot.Item.Items);
            int caches = AddCacheNodes(tempRoot.Item.Items);
            int recovered = AddRecoveredNodes(tempRoot.Item.Items);
            _tempEntryCount = scratch + archives + caches + recovered;

            if (_tempEntryCount == 0)
            {
                tempRoot.Item.Items.Add(new TreeViewItem { Header = "（暂无临时内容）", IsEnabled = false });
            }

            UpdateSections();
            Log.Info("FileTreePane：临时根重建（活跃标签=" + scratch + " 存档=" + archives
                     + " 缓存=" + caches + " 上次会话=" + recovered + "）");
        }

        /// <summary>④ 卡AC：上次会话未保存（异常退出后从 autosave 恢复出来的标签）。</summary>
        private int AddRecoveredNodes(ItemCollection items)
        {
            var source = RecoveredSource;
            if (source == null) return 0;

            IEnumerable<ScratchTabItem> raw;
            try { raw = source(); }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：取上次会话恢复条目失败（这一类留空）：" + ex.Message);
                return 0;
            }
            if (raw == null) return 0;

            int n = 0;
            try
            {
                foreach (ScratchTabItem item in raw)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Name)) continue;
                    items.Add(CreateRecoveredItem(item));
                    n++;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：枚举上次会话恢复条目失败：" + ex.Message);
            }
            return n;
        }

        /// <summary>① 活跃临时标签：来自 <see cref="ScratchTabsSource"/>，取不到就这一类为空（不影响另两类）。</summary>
        private int AddScratchTabNodes(ItemCollection items)
        {
            var source = ScratchTabsSource;
            if (source == null) return 0;

            IEnumerable<ScratchTabItem> raw;
            try { raw = source(); }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：取活跃临时标签失败（这一类留空）：" + ex.Message);
                return 0;
            }
            if (raw == null) return 0;

            int n = 0;
            try
            {
                foreach (ScratchTabItem scratch in raw)
                {
                    if (scratch == null || string.IsNullOrWhiteSpace(scratch.Name)) continue;
                    items.Add(CreateScratchTabItem(scratch));
                    n++;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：枚举活跃临时标签失败：" + ex.Message);
            }
            return n;
        }

        /// <summary>② 未保存存档：<c>&lt;UnsavedDir&gt;\__unsaved_&lt;ts&gt;_&lt;名&gt;.md</c>，按时间戳从旧到新。</summary>
        private int AddUnsavedArchiveNodes(ItemCollection items)
        {
            string dir = UnsavedDir;
            if (string.IsNullOrWhiteSpace(dir)) return 0;

            string[] files;
            try
            {
                if (!Directory.Exists(dir)) return 0;
                files = Directory.GetFiles(dir, TabManager.UnsavedFilePrefix + "*.md");
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：列 __unsaved_* 失败（这一类留空）：" + ex.Message);
                return 0;
            }

            Array.Sort(files, StringComparer.Ordinal);
            int n = 0;
            foreach (string file in files)
            {
                Match m = UnsavedArchivePattern.Match(Path.GetFileName(file));
                if (!m.Success) continue;    // 不合规的不展示，也不删（交给用户 / 恢复流程）
                items.Add(CreateUnsavedArchiveItem(file, m.Groups[2].Value));
                n++;
            }
            return n;
        }

        /// <summary>③ 缓存条目：配置里 temp_cache 的那几条。</summary>
        private int AddCacheNodes(ItemCollection items)
        {
            foreach (var entry in _tempEntries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Name)) continue;
                items.Add(CreateTempEntryItem(entry));
            }
            return _tempEntries.Count;
        }

        // ---------------------------------------------------------------- 小工具

        /// <summary>cardF2：md / markdown / txt 才进 QuickNote 编辑器，其余交给系统默认程序。</summary>
        internal static bool IsEditableText(string nameOrPath)
        {
            string ext = Path.GetExtension(nameOrPath ?? string.Empty);
            return string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(ext, ".markdown", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>cardF2：selftest / 双击共用的打开入口。</summary>
        internal bool OpenNode(FileTreeNode node)
        {
            return Open(node);
        }

        /// <summary>
        /// cardF2：非文本文件走系统默认程序打开（ShellExecute），不进 QuickNote 标签。
        /// </summary>
        private bool OpenWithSystem(FileTreeNode node)
        {
            if (!Path.IsPathRooted(node.Store.Root ?? string.Empty))
            {
                Report("远端文件不支持系统打开：" + node.Name);
                return false;
            }

            string rel = (node.Path ?? string.Empty).Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string full = rel.Length == 0 ? node.Store.Root : Path.Combine(node.Store.Root, rel);
            if (!File.Exists(full))
            {
                Report("文件已不存在：" + full);
                return false;
            }

            try
            {
                var hook = ShellOpenOverride;
                bool ok = hook != null ? hook(full) : StartShell(full);
                if (ok)
                {
                    Log.Info("FileTreePane：系统默认程序打开 " + full);
                    Report("已用系统默认程序打开：" + node.Name);
                }
                return ok;
            }
            catch (Exception ex)
            {
                Log.Warn("FileTreePane：系统打开失败 " + full + "：" + ex.Message);
                Report("系统打开失败：" + ex.Message);
                return false;
            }
        }

        private static bool StartShell(string full)
        {
            var psi = new ProcessStartInfo
            {
                FileName = full,
                UseShellExecute = true
            };
            Process.Start(psi);
            return true;
        }

        private bool Open(FileTreeNode node)
        {
            if (node == null || node.Store == null) return false;
            if (node.IsDirectory) return false;

            // cardF2：非 md/txt → 系统默认程序（各自窗口），绝不进标签页
            if (!IsEditableText(node.Name ?? node.Path))
            {
                return OpenWithSystem(node);
            }

            var handler = OpenRequested;
            if (handler == null)
            {
                Report("未接入打开逻辑：" + node.Name);
                return false;
            }

            handler(node.Store, node.Path, node.Name);
            return true;
        }

        private FileTreeNode SelectedNode()
        {
            if (_activeTree != null)
            {
                var activeItem = _activeTree.SelectedItem as TreeViewItem;
                if (activeItem != null) return activeItem.Tag as FileTreeNode;
            }

            TreeView[] trees = { Tree, TempTree, RemoteTree };
            for (int i = 0; i < trees.Length; i++)
            {
                if (trees[i] == null) continue;
                var item = trees[i].SelectedItem as TreeViewItem;
                if (item != null) return item.Tag as FileTreeNode;
            }
            return null;
        }

        /// <summary>给定节点是目录就用它；是文件就取父目录；没选中则回落到本地根。</summary>
        private FileTreeNode DirectoryNodeOrDefault(FileTreeNode node = null)
        {
            if (node == null) node = SelectedNode();
            if (node == null) return LocalRoot;

            if (node.IsDirectory && node.Store != null) return node;
            if (node.Store == null) return LocalRoot;

            var parentItem = node.Item != null ? node.Item.Parent as TreeViewItem : null;
            var parentNode = parentItem != null ? parentItem.Tag as FileTreeNode : null;
            return parentNode ?? LocalRoot;
        }

        private FileTreeNode NodeAt(object source)
        {
            var item = ItemAt(source);
            return item == null ? null : item.Tag as FileTreeNode;
        }

        private static TreeViewItem ItemAt(object source)
        {
            var dependency = source as DependencyObject;
            while (dependency != null)
            {
                var item = dependency as TreeViewItem;
                if (item != null) return item;
                dependency = VisualTreeHelper.GetParent(dependency);
            }
            return null;
        }

        private static string Combine(string left, string right)
        {
            string a = (left ?? string.Empty).Replace('\\', '/').Trim('/');
            string b = (right ?? string.Empty).Replace('\\', '/').Trim('/');
            if (a.Length == 0) return b;
            if (b.Length == 0) return a;
            return a + "/" + b;
        }

        private static string ParentOf(string path)
        {
            string p = (path ?? string.Empty).Replace('\\', '/').Trim('/');
            int slash = p.LastIndexOf('/');
            return slash < 0 ? string.Empty : p.Substring(0, slash);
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
                t => Log.Error("FileTreePane：异步操作失败：" + t.Exception),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}
