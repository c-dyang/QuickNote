using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileStore;
using QuickNote.Cs.Services;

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
    ///   临时 —— 列出配置 temp_cache 里已存在的条目（TTL 清理属域 1，不在本卡）
    ///
    /// 懒加载：节点首次展开才 ListAsync；右键 9 项的动作全部走 IFileStore，不自己写文件 IO。
    /// </summary>
    public partial class FileTreePane : UserControl
    {
        private readonly List<TempCacheItem> _tempEntries = new List<TempCacheItem>();

        public FileTreePane()
        {
            InitializeComponent();
            TreeContextMenu.Opened += OnContextMenuOpened;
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

        /// <summary>卡L D6-14：多命中时打开文件搜索弹窗并预填关键词。</summary>
        public Action<string> TempEntrySearchPopupRequested { get; set; }

        /// <summary>
        /// 卡L D6-14：Everything 查询入口（selftest 注入假结果；null = 走真实 <see cref="EverythingSdk"/>）。
        /// </summary>
        public Func<string, Task<EverythingSearchResult>> TempEntrySearch { get; set; }

        /// <summary>状态栏出口。</summary>
        public Action<string> StatusSink { get; set; }

        /// <summary>true = 不弹确认框（selftest）。</summary>
        public bool SuppressPrompts { get; set; }

        public FileTreeNode LocalRoot { get; private set; }
        public FileTreeNode RemoteRoot { get; private set; }
        public FileTreeNode TempRoot { get; private set; }

        /// <summary>宿主通过这个属性拿 TreeView。</summary>
        public TreeView TreeControl
        {
            get { return Tree; }
        }

        // ---------------------------------------------------------------- 组装三根

        /// <summary>
        /// 重建三个根。local 为 null 表示未配置；remote 为 null 同理；temp 为 temp_cache 条目。
        /// 反复调用是安全的（selftest 会用它指向临时目录）。
        /// </summary>
        public void Configure(IFileStore local, IFileStore remote, IEnumerable<TempCacheItem> temp)
        {
            _tempEntries.Clear();
            if (temp != null) _tempEntries.AddRange(temp);

            Tree.Items.Clear();
            LocalRoot = null;
            RemoteRoot = null;
            TempRoot = null;

            LocalRoot = BuildRoot("本地", local, local != null ? local.Root : "本地根未配置");
            RemoteRoot = BuildRoot("远端", remote, remote != null ? remote.Root : "远端未配置");
            TempRoot = BuildTempRoot();

            Tree.Items.Add(LocalRoot.Item);
            Tree.Items.Add(RemoteRoot.Item);
            Tree.Items.Add(TempRoot.Item);

            Log.Info("FileTreePane：三根已重建（本地=" + (local != null) + " 远端=" + (remote != null)
                     + " 临时条目=" + _tempEntries.Count + "）");
        }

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
                ToolTip = "temp_cache 里已存在的条目（TTL 清理属域 1）"
            };
            node.Item = item;
            node.Loaded = true;

            if (_tempEntries.Count == 0)
            {
                item.Items.Add(new TreeViewItem
                {
                    Header = "（暂无缓存）",
                    IsEnabled = false
                });
            }
            else
            {
                foreach (var entry in _tempEntries)
                {
                    item.Items.Add(CreateTempEntryItem(entry));
                }
            }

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
                ? entry.Name
                : entry.Name + "（" + entry.Saved + "）";

            var item = new TreeViewItem { Header = header, Tag = node, ToolTip = entry.Name };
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
            if (LocalRoot == null || LocalRoot.Store == null) return 0;
            await LoadChildrenAsync(LocalRoot, true).ConfigureAwait(true);
            return LocalRoot.ChildCount;
        }

        private async Task LoadChildrenAsync(FileTreeNode node, bool force)
        {
            if (node == null || node.Store == null || node.Item == null) return;
            if (!force && node.Loaded) return;
            if (node.Loading) return;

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

            foreach (var entry in entries)
            {
                var child = new FileTreeNode
                {
                    Store = node.Store,
                    Path = entry.Path,
                    Name = entry.Name,
                    IsDirectory = entry.IsDirectory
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

            var popup = TempEntrySearchPopupRequested;
            if (popup != null)
            {
                try { popup(keyword); }
                catch (Exception ex) { Log.Warn("FileTreePane：打开搜索弹窗失败：" + ex.Message); }
            }
            else
            {
                Report("找到 " + result.Hits.Count + " 个「" + keyword + "」，请用文件搜索");
            }

            Log.Info("FileTreePane：临时条目「" + keyword + "」多命中 " + result.Hits.Count + " 条");
            return result.Hits.Count;
        }

        private bool IsRemoteNode(FileTreeNode node)
        {
            return node != null && node.Store != null && RemoteRoot != null
                   && ReferenceEquals(node.Store, RemoteRoot.Store);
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

        private void RebuildTempRoot()
        {
            var tempRoot = TempRoot;
            if (tempRoot == null || tempRoot.Item == null) return;

            tempRoot.Item.Items.Clear();
            if (_tempEntries.Count == 0)
            {
                tempRoot.Item.Items.Add(new TreeViewItem { Header = "（暂无缓存）", IsEnabled = false });
                return;
            }

            foreach (var entry in _tempEntries)
            {
                tempRoot.Item.Items.Add(CreateTempEntryItem(entry));
            }
        }

        // ---------------------------------------------------------------- 小工具

        private void Open(FileTreeNode node)
        {
            if (node == null || node.Store == null) return;

            var handler = OpenRequested;
            if (handler == null)
            {
                Report("未接入打开逻辑：" + node.Name);
                return;
            }

            handler(node.Store, node.Path, node.Name);
        }

        private FileTreeNode SelectedNode()
        {
            var item = Tree.SelectedItem as TreeViewItem;
            return item == null ? null : item.Tag as FileTreeNode;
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
