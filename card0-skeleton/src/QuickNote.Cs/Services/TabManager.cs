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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileStore;
using QuickNote.Cs.Views;

namespace QuickNote.Cs.Services
{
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

        public TabManager()
        {
            DataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            ScratchDebounceMs = 500;
            DraftAutoSave = true;
        }

        /// <summary>
        /// B1/B2 的落盘目录（默认 <c>&lt;exe目录&gt;\data</c>，与 py 的 data_dir() 同口径）。
        /// 必须落在 data 下，**不能**写 local_root / WebDAV —— 否则会污染用户的笔记树。
        /// selftest 会把它指到临时目录。
        /// </summary>
        public string DataDir { get; set; }

        /// <summary>草稿落盘防抖时长（毫秒），默认 500（卡D 自定，规格书未写）。</summary>
        public int ScratchDebounceMs { get; set; }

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
        public TabControl Host { get; set; }

        /// <summary>
        /// true = 不弹任何 MessageBox（selftest / 批处理用）。
        /// 关闭询问会按「否 = 丢弃」处理，错误只进日志与状态栏，保证不会卡住进程。
        /// </summary>
        public bool SuppressPrompts { get; set; }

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
                if (doc.Store != null && !string.IsNullOrEmpty(doc.Path)) continue; // 有磁盘落点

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
        /// **回收后不删文件**：等用户下次真退出时按新状态重写，避免「回收即删」丢内容。
        /// 空文件也不删，只是不建标签（与 py 的差别，py 会 remove，卡D 故意更保守）。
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
            }

            if (restored > 0) Report("已恢复 " + restored + " 个未保存的临时标签");
            return restored;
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

            if (doc.IsScratch) return SaveScratchAs(doc);

            try
            {
                await doc.Store.WriteTextAsync(doc.Path, doc.Editor.Text).ConfigureAwait(true);
                doc.Editor.MarkSaved();
                ApplyHeader(doc);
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
            // 所有关闭入口（Ctrl+W / 双击标签 / 右键「关闭」「关闭其他」）都汇聚到这里，一处挡全。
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
            Log.Info("TabManager：已关闭标签 " + doc.BaseHeader);
            return true;
        }

        /// <summary>关闭除指定标签以外的所有标签。</summary>
        public async Task CloseOthersAsync(TabDocument keep)
        {
            if (keep == null) return;

            foreach (var doc in Documents.ToList())
            {
                if (ReferenceEquals(doc, keep)) continue;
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

        private bool SaveScratchAs(TabDocument doc)
        {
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

                // 同步等待写盘：另存是一次性的用户动作，UI 线程短暂阻塞可接受
                store.WriteTextAsync(name, doc.Editor.Text).GetAwaiter().GetResult();

                doc.Store = store;
                doc.Path = name;
                doc.IsScratch = false;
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
            if (SuppressPrompts) return MessageBoxResult.No;

            var owner = Host != null ? Window.GetWindow(Host) : null;
            return owner == null
                ? MessageBox.Show(message, "QuickNote", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
                : MessageBox.Show(owner, message, "QuickNote", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        }

        private void Warn(string message)
        {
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
