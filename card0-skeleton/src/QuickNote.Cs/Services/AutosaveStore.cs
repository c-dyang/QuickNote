using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 卡AC：一条实时快照的元数据（对应 <c>data\autosave\index.json</c> 里的一条）。
    ///
    /// 字段口径（规格书 §2）：
    ///   · <see cref="TabHash"/>       —— 标签身份（后端根 + 相对路径的稳定哈希，也是快照文件名）
    ///   · <see cref="StoreKind"/>     —— <c>local</c> / <c>dav</c>（不是本机可写路径一律 dav）
    ///   · <see cref="Dirty"/>         —— true = 内容还没写回真身，异常退出后要恢复
    ///   · <see cref="OrigMtimeTicks"/>—— 打快照时原文件的 UTC mtime（远端拿不到就 0，只作参考）
    /// </summary>
    public sealed class AutosaveEntry
    {
        public string TabHash { get; set; }
        public string StoreKind { get; set; }
        public string Path { get; set; }
        public string BaseName { get; set; }
        public long OrigMtimeTicks { get; set; }
        public DateTime SnapshotAt { get; set; }
        public bool Dirty { get; set; }
        public int Caret { get; set; }

        public AutosaveEntry Clone()
        {
            return new AutosaveEntry
            {
                TabHash = TabHash,
                StoreKind = StoreKind,
                Path = Path,
                BaseName = BaseName,
                OrigMtimeTicks = OrigMtimeTicks,
                SnapshotAt = SnapshotAt,
                Dirty = Dirty,
                Caret = Caret
            };
        }
    }

    /// <summary>
    /// 卡AC：正式文件的**本地**实时快照仓（Office AutoRecover 式）。
    ///
    /// 三条硬约束（规格书 §3，不要改）：
    ///   · 快照**只写本地** <c>&lt;data&gt;\autosave</c>，绝不下发到 local_root / WebDAV；
    ///   · 不占远端多版本历史 —— 远端只在用户显式 Ctrl+S 时被写一次；
    ///   · 不做原子写 / 并发控制，靠 NAS 自己的多版本兜底。
    ///
    /// 目录结构：
    ///   <c>&lt;data&gt;\autosave\&lt;tabHash&gt;.md</c>   每个正式文件标签一份快照
    ///   <c>&lt;data&gt;\autosave\index.json</c>      元数据
    ///   <c>&lt;data&gt;\session.lock</c>           启动写、正常退出删（判「上次是否非正常退出」）
    /// </summary>
    public sealed class AutosaveStore
    {
        /// <summary>快照子目录名（挂在 <c>DataDir</c> 下，与 <c>__scratch.md</c> / <c>__unsaved_*</c> 同级）。</summary>
        public const string FolderName = "autosave";

        public const string IndexFileName = "index.json";

        /// <summary>会话锁文件名：启动写、正常退出删；仍在 ⇒ 上次是非正常退出。</summary>
        public const string LockFileName = "session.lock";

        /// <summary>单文件快照上限（4 MB）：超过就不缓存，只记一条日志，避免 <c>data\</c> 被大文件喂胖。</summary>
        public const long MaxFileBytes = 4L * 1024 * 1024;

        /// <summary>整个 autosave 目录的总量上限（超了按最旧删）。</summary>
        public const long MaxTotalBytes = 32L * 1024 * 1024;

        /// <summary>index.json 里的时间格式（与 temp_cache 的 saved 同口径，肉眼可读）。</summary>
        public const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

        private readonly object _gate = new object();
        private List<AutosaveEntry> _entries;

        public AutosaveStore(string dataDir)
        {
            DataDir = string.IsNullOrWhiteSpace(dataDir)
                ? System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data")
                : dataDir;
        }

        /// <summary><c>&lt;exe&gt;\data</c>（与 TabManager.DataDir 同一份）。</summary>
        public string DataDir { get; private set; }

        /// <summary>快照目录 <c>&lt;data&gt;\autosave</c>。</summary>
        public string Dir
        {
            get { return System.IO.Path.Combine(DataDir, FolderName); }
        }

        public string IndexPath
        {
            get { return System.IO.Path.Combine(Dir, IndexFileName); }
        }

        public string LockPath
        {
            get { return System.IO.Path.Combine(DataDir, LockFileName); }
        }

        /// <summary>某个标签的快照文件全路径。</summary>
        public string SnapshotPath(string tabHash)
        {
            string name = string.IsNullOrEmpty(tabHash) ? "unknown" : tabHash;
            return System.IO.Path.Combine(Dir, name + ".md");
        }

        public bool HasSessionLock
        {
            get
            {
                try { return File.Exists(LockPath); }
                catch (Exception) { return false; }
            }
        }

        /// <summary>当前索引的副本（不会把内部表暴露出去）。</summary>
        public List<AutosaveEntry> Entries
        {
            get
            {
                lock (_gate)
                {
                    EnsureLoaded();
                    return _entries.Select(e => e.Clone()).ToList();
                }
            }
        }

        public AutosaveEntry Find(string tabHash)
        {
            if (string.IsNullOrEmpty(tabHash)) return null;
            lock (_gate)
            {
                EnsureLoaded();
                AutosaveEntry hit = _entries.FirstOrDefault(e => string.Equals(e.TabHash, tabHash, StringComparison.Ordinal));
                return hit == null ? null : hit.Clone();
            }
        }

        /// <summary>仍标记为 dirty 的条目（按 snapshotAt 从旧到新）—— 异常退出后的恢复清单。</summary>
        public List<AutosaveEntry> LoadDirty()
        {
            lock (_gate)
            {
                EnsureLoaded();
                return _entries.Where(e => e.Dirty)
                               .OrderBy(e => e.SnapshotAt)
                               .Select(e => e.Clone())
                               .ToList();
            }
        }

        /// <summary>
        /// 写一份快照（UTF-8 无 BOM、<c>\n</c> 换行由调用方保证）+ 更新索引。
        /// 超过 <see cref="MaxFileBytes"/> ⇒ **不缓存**（并把已有旧快照删掉），返回 false。
        /// </summary>
        public bool WriteSnapshot(AutosaveEntry entry, string text)
        {
            if (entry == null || string.IsNullOrEmpty(entry.TabHash)) return false;

            string normalized = NormalizeNewlines(text);
            long bytes = Encoding.UTF8.GetByteCount(normalized);
            if (bytes > MaxFileBytes)
            {
                Log.Warn("自动快照：文件过大未缓存（" + bytes.ToString(CultureInfo.InvariantCulture)
                         + " 字节 > " + MaxFileBytes.ToString(CultureInfo.InvariantCulture) + "）："
                         + (entry.Path ?? entry.BaseName ?? "?"));
                Remove(entry.TabHash);
                return false;
            }

            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(SnapshotPath(entry.TabHash), normalized, new UTF8Encoding(false));

                lock (_gate)
                {
                    EnsureLoaded();
                    AutosaveEntry copy = entry.Clone();
                    copy.SnapshotAt = entry.SnapshotAt == DateTime.MinValue ? DateTime.Now : entry.SnapshotAt;
                    int at = _entries.FindIndex(e => string.Equals(e.TabHash, copy.TabHash, StringComparison.Ordinal));
                    if (at >= 0) _entries[at] = copy;
                    else _entries.Add(copy);
                }
                Persist();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("自动快照：写快照失败（" + (entry.Path ?? "?") + "）：" + ex.Message);
                return false;
            }
        }

        /// <summary>删掉某标签的快照与索引条目（保存成功后调用）。</summary>
        public bool Remove(string tabHash)
        {
            if (string.IsNullOrEmpty(tabHash)) return false;

            bool had;
            lock (_gate)
            {
                EnsureLoaded();
                had = _entries.RemoveAll(e => string.Equals(e.TabHash, tabHash, StringComparison.Ordinal)) > 0;
            }

            bool deleted = DeleteFileQuiet(SnapshotPath(tabHash));
            if (had) Persist();
            return had || deleted;
        }

        /// <summary>
        /// TTL + 限额清理：超 <paramref name="ttlDays"/> 的条目按最旧删，总量超 <see cref="MaxTotalBytes"/>
        /// 继续按最旧删；索引里没有的孤儿 <c>.md</c> 一并清掉。返回删除条数。
        /// </summary>
        public int Prune(int ttlDays, DateTime now)
        {
            int removed = 0;

            lock (_gate)
            {
                EnsureLoaded();

                if (ttlDays > 0)
                {
                    for (int i = _entries.Count - 1; i >= 0; i--)
                    {
                        AutosaveEntry e = _entries[i];
                        if (e.SnapshotAt == DateTime.MinValue) continue;
                        if (e.SnapshotAt.AddDays(ttlDays) >= now) continue;

                        DeleteFileQuiet(SnapshotPath(e.TabHash));
                        _entries.RemoveAt(i);
                        removed++;
                        Log.Info("自动快照：TTL=" + ttlDays + " 天清理 " + (e.BaseName ?? e.Path ?? e.TabHash));
                    }
                }

                long total = 0;
                var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (AutosaveEntry e in _entries)
                {
                    long len = FileSize(SnapshotPath(e.TabHash));
                    sizes[e.TabHash] = len;
                    total += len;
                }

                if (total > MaxTotalBytes)
                {
                    foreach (AutosaveEntry e in _entries.OrderBy(x => x.SnapshotAt).ToList())
                    {
                        if (total <= MaxTotalBytes) break;
                        DeleteFileQuiet(SnapshotPath(e.TabHash));
                        total -= sizes.ContainsKey(e.TabHash) ? sizes[e.TabHash] : 0;
                        _entries.RemoveAll(x => string.Equals(x.TabHash, e.TabHash, StringComparison.Ordinal));
                        removed++;
                        Log.Info("自动快照：超总量上限，按最旧删除 " + (e.BaseName ?? e.Path ?? e.TabHash));
                    }
                }
            }

            // 孤儿文件：索引里没登记的 .md（写了一半崩掉 / 索引被删）不该无限期占地方
            try
            {
                if (Directory.Exists(Dir))
                {
                    var known = new HashSet<string>(Entries.Select(e => e.TabHash), StringComparer.OrdinalIgnoreCase);
                    foreach (string file in Directory.GetFiles(Dir, "*.md"))
                    {
                        string name = System.IO.Path.GetFileNameWithoutExtension(file);
                        if (known.Contains(name)) continue;
                        if (DeleteFileQuiet(file)) removed++;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("自动快照：清理孤儿快照失败：" + ex.Message);
            }

            if (removed > 0) Persist();
            return removed;
        }

        // ---------------------------------------------------------------- session.lock

        /// <summary>启动时打锁：内容只是给自己看的（pid + 时间），判据是「文件在不在」。</summary>
        public bool BeginSession()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                string body = "pid=" + System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)
                              + "\ntime=" + DateTime.Now.ToString(TimeFormat, CultureInfo.InvariantCulture) + "\n";
                File.WriteAllText(LockPath, body, new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("自动快照：写 session.lock 失败（崩溃恢复会退化）：" + ex.Message);
                return false;
            }
        }

        /// <summary>正常退出时删锁 —— 下次启动看不到锁 = 上次是正常退出，不恢复任何快照。</summary>
        public bool EndSession()
        {
            return DeleteFileQuiet(LockPath);
        }

        // ---------------------------------------------------------------- 身份 / 元数据

        /// <summary>标签身份：后端根 + 相对路径的 FNV-1a 64 位哈希（16 位 hex，可做文件名）。</summary>
        public static string HashOf(IFileStore store, string path)
        {
            string key = (store == null ? "<none>" : (store.Root ?? string.Empty).TrimEnd('/', '\\'))
                         + "|" + (path ?? string.Empty).Replace('\\', '/').TrimStart('/');

            unchecked
            {
                const ulong offset = 14695981039346656037UL;
                const ulong prime = 1099511628211UL;
                ulong hash = offset;
                foreach (char ch in key)
                {
                    hash ^= ch;
                    hash *= prime;
                }
                return hash.ToString("x16", CultureInfo.InvariantCulture);
            }
        }

        /// <summary><c>local</c> = 本机绝对路径根；其它（WebDAV / 未配置）一律 <c>dav</c>。</summary>
        public static string KindOf(IFileStore store)
        {
            if (store == null) return "dav";
            return System.IO.Path.IsPathRooted(store.Root ?? string.Empty) ? "local" : "dav";
        }

        /// <summary>原文件 mtime（UTC ticks）；远端 / 读不到一律 0 —— 只有参考价值，不做判据。</summary>
        public static long OriginalMtimeTicks(IFileStore store, string path)
        {
            try
            {
                if (store == null || !System.IO.Path.IsPathRooted(store.Root ?? string.Empty)) return 0;
                string full = System.IO.Path.Combine(store.Root, (path ?? string.Empty).Replace('/', '\\'));
                return File.Exists(full) ? File.GetLastWriteTimeUtc(full).Ticks : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>与 TabManager / 草稿同一口径：CRLF / CR 统一成 LF。</summary>
        public static string NormalizeNewlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        // ---------------------------------------------------------------- 索引读写

        private void EnsureLoaded()
        {
            if (_entries != null) return;

            _entries = new List<AutosaveEntry>();
            try
            {
                if (!File.Exists(IndexPath)) return;
                string text = File.ReadAllText(IndexPath, Encoding.UTF8);
                if (text.Trim().Length == 0) return;

                object root = new MiniJson(text).Parse();
                var map = root as Dictionary<string, object>;
                if (map == null) return;

                object rawEntries;
                if (!map.TryGetValue("entries", out rawEntries)) return;
                var list = rawEntries as List<object>;
                if (list == null) return;

                foreach (object item in list)
                {
                    var obj = item as Dictionary<string, object>;
                    if (obj == null) continue;

                    var entry = new AutosaveEntry
                    {
                        TabHash = Str(obj, "tabHash"),
                        StoreKind = Str(obj, "storeKind"),
                        Path = Str(obj, "path"),
                        BaseName = Str(obj, "baseName"),
                        OrigMtimeTicks = (long)Num(obj, "origMtimeTicks"),
                        SnapshotAt = ParseTime(Str(obj, "snapshotAt")),
                        Dirty = Bool(obj, "dirty"),
                        Caret = (int)Num(obj, "caret")
                    };
                    if (string.IsNullOrEmpty(entry.TabHash)) continue;
                    _entries.Add(entry);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("自动快照：读 index.json 失败（按空索引处理）：" + ex.Message);
                _entries = new List<AutosaveEntry>();
            }
        }

        private bool Persist()
        {
            try
            {
                Directory.CreateDirectory(Dir);

                List<AutosaveEntry> snapshot;
                lock (_gate)
                {
                    EnsureLoaded();
                    snapshot = _entries.OrderBy(e => e.SnapshotAt).Select(e => e.Clone()).ToList();
                }

                var sb = new StringBuilder(512);
                sb.Append("{\n  \"version\": 1,\n  \"entries\": [");
                for (int i = 0; i < snapshot.Count; i++)
                {
                    AutosaveEntry e = snapshot[i];
                    sb.Append(i == 0 ? "\n" : ",\n");
                    sb.Append("    {\n");
                    sb.Append("      \"tabHash\": ").Append(JsonString(e.TabHash)).Append(",\n");
                    sb.Append("      \"storeKind\": ").Append(JsonString(e.StoreKind)).Append(",\n");
                    sb.Append("      \"path\": ").Append(JsonString(e.Path)).Append(",\n");
                    sb.Append("      \"baseName\": ").Append(JsonString(e.BaseName)).Append(",\n");
                    sb.Append("      \"origMtimeTicks\": ").Append(e.OrigMtimeTicks.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                    sb.Append("      \"snapshotAt\": ").Append(JsonString(e.SnapshotAt == DateTime.MinValue
                        ? string.Empty
                        : e.SnapshotAt.ToString(TimeFormat, CultureInfo.InvariantCulture))).Append(",\n");
                    sb.Append("      \"dirty\": ").Append(e.Dirty ? "true" : "false").Append(",\n");
                    sb.Append("      \"caret\": ").Append(e.Caret.ToString(CultureInfo.InvariantCulture)).Append("\n");
                    sb.Append("    }");
                }
                sb.Append(snapshot.Count == 0 ? "]\n}\n" : "\n  ]\n}\n");

                string tmp = IndexPath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(IndexPath))
                {
                    try { File.Replace(tmp, IndexPath, null); }
                    catch (Exception) { File.Copy(tmp, IndexPath, true); File.Delete(tmp); }
                }
                else
                {
                    File.Move(tmp, IndexPath);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("自动快照：写 index.json 失败：" + ex.Message);
                return false;
            }
        }

        private static string Str(Dictionary<string, object> obj, string key)
        {
            object v;
            return obj.TryGetValue(key, out v) ? (v as string ?? string.Empty) : string.Empty;
        }

        private static double Num(Dictionary<string, object> obj, string key)
        {
            object v;
            if (!obj.TryGetValue(key, out v) || v == null) return 0;
            if (v is double) return (double)v;
            double d;
            return double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any,
                CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        private static bool Bool(Dictionary<string, object> obj, string key)
        {
            object v;
            if (!obj.TryGetValue(key, out v)) return false;
            return v is bool && (bool)v;
        }

        private static DateTime ParseTime(string text)
        {
            DateTime at;
            return DateTime.TryParseExact(text ?? string.Empty, TimeFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out at) ? at : DateTime.MinValue;
        }

        internal static string JsonString(string value)
        {
            var sb = new StringBuilder((value ?? string.Empty).Length + 8);
            sb.Append('"');
            foreach (char ch in value ?? string.Empty)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static bool DeleteFileQuiet(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                File.Delete(path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("自动快照：删文件失败 " + path + "：" + ex.Message);
                return false;
            }
        }

        private static long FileSize(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? info.Length : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>极简 JSON 读取器（net48 无 System.Text.Json；本表结构固定，够用即可）。</summary>
        private sealed class MiniJson
        {
            private readonly string _text;
            private int _pos;

            public MiniJson(string text)
            {
                _text = text ?? string.Empty;
            }

            public object Parse()
            {
                _pos = 0;
                Skip();
                object value = ReadValue();
                return value;
            }

            private object ReadValue()
            {
                Skip();
                if (_pos >= _text.Length) return null;

                char ch = _text[_pos];
                if (ch == '{') return ReadObject();
                if (ch == '[') return ReadArray();
                if (ch == '"') return ReadString();
                if (ch == 't') { _pos += 4; return true; }
                if (ch == 'f') { _pos += 5; return false; }
                if (ch == 'n') { _pos += 4; return null; }
                return ReadNumber();
            }

            private Dictionary<string, object> ReadObject()
            {
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++;   // {
                Skip();
                if (_pos < _text.Length && _text[_pos] == '}') { _pos++; return map; }

                while (_pos < _text.Length)
                {
                    Skip();
                    if (_pos >= _text.Length || _text[_pos] != '"') break;
                    string key = ReadString();
                    Skip();
                    if (_pos < _text.Length && _text[_pos] == ':') _pos++;
                    map[key] = ReadValue();
                    Skip();
                    if (_pos < _text.Length && _text[_pos] == ',') { _pos++; continue; }
                    if (_pos < _text.Length && _text[_pos] == '}') { _pos++; break; }
                    break;
                }
                return map;
            }

            private List<object> ReadArray()
            {
                var list = new List<object>();
                _pos++;   // [
                Skip();
                if (_pos < _text.Length && _text[_pos] == ']') { _pos++; return list; }

                while (_pos < _text.Length)
                {
                    list.Add(ReadValue());
                    Skip();
                    if (_pos < _text.Length && _text[_pos] == ',') { _pos++; continue; }
                    if (_pos < _text.Length && _text[_pos] == ']') { _pos++; break; }
                    break;
                }
                return list;
            }

            private string ReadString()
            {
                var sb = new StringBuilder();
                _pos++;   // "
                while (_pos < _text.Length)
                {
                    char ch = _text[_pos++];
                    if (ch == '"') break;
                    if (ch != '\\') { sb.Append(ch); continue; }
                    if (_pos >= _text.Length) break;

                    char esc = _text[_pos++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 <= _text.Length)
                            {
                                int code;
                                if (int.TryParse(_text.Substring(_pos, 4), NumberStyles.HexNumber,
                                        CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                }
                                _pos += 4;
                            }
                            break;
                        default: sb.Append(esc); break;
                    }
                }
                return sb.ToString();
            }

            private double ReadNumber()
            {
                int start = _pos;
                while (_pos < _text.Length)
                {
                    char ch = _text[_pos];
                    if (char.IsDigit(ch) || ch == '-' || ch == '+' || ch == '.' || ch == 'e' || ch == 'E') _pos++;
                    else break;
                }
                double value;
                return double.TryParse(_text.Substring(start, _pos - start), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out value) ? value : 0;
            }

            private void Skip()
            {
                while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
            }
        }
    }
}
