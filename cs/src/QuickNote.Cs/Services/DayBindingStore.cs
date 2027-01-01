using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 一天的文档绑定（<c>data\bindings.json</c> 里 <c>days.&lt;date&gt;[]</c> 的元素）。
    ///
    /// 契约（卡P-bindings，字段名照抄，不许改名）：
    ///   · <c>local</c> —— <c>path</c> 相对 <c>local_root</c>，主窗新标签打开；
    ///   · <c>dav</c>   —— <c>path</c> 相对 WebDAV 根、<c>url</c> 是当前配置拼出的绝对链接，两者**双写**；
    ///   · <c>url</c>   —— 外部绝对链接，系统浏览器打开，只读、不做存在性校验。
    /// </summary>
    internal sealed class DayDoc
    {
        internal const string KindLocal = "local";
        internal const string KindDav = "dav";
        internal const string KindUrl = "url";

        public string Kind { get; set; }
        public string Path { get; set; }
        public string Url { get; set; }
        public string Label { get; set; }

        internal DayDoc Clone()
        {
            return new DayDoc { Kind = Kind, Path = Path, Url = Url, Label = Label };
        }

        /// <summary>去重键：local/dav 用 <c>kind+path</c>；url 用 <c>url</c>（契约，不是建议）。</summary>
        internal string DedupeKey()
        {
            string kind = NormalizeKind(Kind);
            if (kind == KindUrl) return "url:" + (Url ?? string.Empty);
            return kind + ":" + (Path ?? string.Empty);
        }

        internal static string NormalizeKind(string kind)
        {
            string k = (kind ?? string.Empty).Trim().ToLowerInvariant();
            if (k == KindLocal || k == KindDav || k == KindUrl) return k;
            return null;
        }

        /// <summary>label 缺省：local/dav 取文件名，url 取整条链接。</summary>
        internal static string DefaultLabel(string kind, string path, string url)
        {
            if (kind == KindUrl) return string.IsNullOrEmpty(url) ? string.Empty : url;
            if (string.IsNullOrEmpty(path)) return string.Empty;

            int slash = path.LastIndexOfAny(new[] { '/', '\\' });
            return slash >= 0 && slash < path.Length - 1 ? path.Substring(slash + 1) : path;
        }
    }

    /// <summary>
    /// 日历日 ↔ md 的绑定表：<c>&lt;data&gt;\bindings.json</c>（schema v1）。
    ///
    /// 为什么存在文件之外：md 是内容真源，但**不要求 md 内有锚点**，否则「任意已有 md 都能绑」
    /// 不成立；日期只是索引，一天可以绑多个 md。
    ///
    /// 写盘口径：UTF-8 无 BOM、缩进 2、原子替换（<c>.tmp</c> → <c>File.Replace</c>）。
    /// 损坏口径：先另存 <c>bindings.json.bak-yyyyMMddHHmmss</c>，再以空表重建，<see cref="Log.Warn"/> 只报一次。
    /// 读盘口径：**永不建文件**（未配置场景要求 bindings.json 的 mtime 不变）。
    /// </summary>
    internal sealed class DayBindingStore
    {
        internal const int SchemaVersion = 1;
        internal const string FileName = "bindings.json";

        /// <summary>
        /// 卡Q：外网入口常量（手机走外网；内网地址在手机上打不开）。
        /// 只在 <c>calendar_link_base</c> / <c>webdav.public_url</c> / <c>webdav.url</c> 都拿不到时才用它。
        /// </summary>
        internal const string ExternalLinkOrigin = "https://cdn.sirenyp.cn:5055";

        /// <summary>
        /// 卡Q：**唯一的**「写进日历事件的绝对链接」构造点 —— 日历 DESCRIPTION、bindings.json 的
        /// <c>dav.url</c>、以及后端读时重建，三处都必须经过这里（不许各拼一遍）。
        ///
        /// 规则：<c>base</c> 里已经有 scheme，<c>relativePath</c> 非空；拼接后原样返回。
        /// 任一条件不满足 ⇒ 返回 <c>null</c>（**绝不**退化成相对路径 / 无 scheme 的地址）。
        ///
        /// 2026-11-30（卡 20261130-fix-qn low4）：<c>relativePath</c> 含 <c>..</c> 段一律返回 <c>null</c>。
        /// 以前只做 Trim/斜杠归一，<c>../../x.md</c> 会拼出跑出 dav 根的链接（Uri 归一化后指到根外）。
        /// 取舍：**拒绝**而不是规范化（<c>a/../b</c> 化简成 <c>b</c>）—— 调用方的语义就是
        /// 「null ⇒ 不写链接」，拒绝比猜用户意图更安全，也避免读侧再解释一次。
        /// </summary>
        internal static string MakeEventUrl(string linkBase, string relativePath)
        {
            string b = (linkBase ?? string.Empty).Trim().TrimEnd('/');
            string p = (relativePath ?? string.Empty).Trim().TrimStart('/').Replace('\\', '/');
            if (b.Length == 0 || p.Length == 0) return null;
            if (b.IndexOf("://", StringComparison.Ordinal) < 0) return null;

            if (HasParentSegment(p)) return null;

            return b + "/" + p;
        }

        /// <summary>路径里是否含 <c>..</c> 段（按 <c>/</c> 切，只看整段；<c>a..b</c> 不算）。</summary>
        private static bool HasParentSegment(string path)
        {
            if (path.IndexOf("..", StringComparison.Ordinal) < 0) return false;

            string[] segments = path.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (string.Equals(segments[i], "..", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// 卡Q：把「入口地址 + dav 根」拼成绝对链接前缀。
        /// 入口里已经带了根（例 <c>https://host/Webdavmini/Notes</c>）就不重复拼 —— 用户两种写法都能用。
        /// </summary>
        internal static string ComposeLinkBase(string origin, string davRoot)
        {
            string o = (origin ?? string.Empty).Trim().TrimEnd('/');
            string r = (davRoot ?? string.Empty).Trim().Trim('/');
            if (o.Length == 0) return null;
            if (r.Length == 0) return o;
            if (o.EndsWith("/" + r, StringComparison.OrdinalIgnoreCase)) return o;
            return o + "/" + r;
        }

        /// <summary>
        /// 是否是可直拼的绝对 http(s) 地址：有 scheme、有 host、无空白。
        /// 只判「能不能直接拼」，**不判内外网**（内外网只影响设置页提示，不影响拼接）。
        /// </summary>
        internal static bool IsAbsoluteHttpUrl(string value)
        {
            string v = (value ?? string.Empty).Trim();
            if (v.Length == 0) return false;
            if (v.IndexOf(' ') >= 0 || v.IndexOf('\t') >= 0) return false;
            Uri uri;
            if (!Uri.TryCreate(v, UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            return !string.IsNullOrEmpty(uri.Host);
        }

        /// <summary>
        /// 内网/本机地址判定——**只用于设置页提示**，不改变拼接结果。
        /// 覆盖 localhost / *.local / ::1 / 127/8 / 10/8 / 192.168/16 / 172.16–31/12。
        /// </summary>
        internal static bool IsPrivateHost(string value)
        {
            Uri uri;
            if (!Uri.TryCreate((value ?? string.Empty).Trim(), UriKind.Absolute, out uri)) return false;
            string h = (uri.Host ?? string.Empty).ToLowerInvariant();
            if (h.Length == 0) return false;
            if (h == "localhost" || h == "::1") return true;
            if (h.EndsWith(".local", StringComparison.Ordinal)) return true;
            if (h.StartsWith("127.", StringComparison.Ordinal)) return true;
            if (h.StartsWith("10.", StringComparison.Ordinal)) return true;
            if (h.StartsWith("192.168.", StringComparison.Ordinal)) return true;
            if (h.StartsWith("172.", StringComparison.Ordinal))
            {
                string[] parts = h.Split('.');
                int second;
                if (parts.Length >= 2 && int.TryParse(parts[1], out second) && second >= 16 && second <= 31) return true;
            }
            return false;
        }

        /// <summary>所有实例共用一个锁：同一个 app 里写这张表的只有面板后端，量极小。</summary>
        private static readonly object Gate = new object();

        /// <summary>损坏告警只报一次（进程级），避免每次 bootstrap 刷日志。</summary>
        private static bool _corruptWarned;

        private readonly string _file;
        private bool _skipWrites;

        internal DayBindingStore(string dataDir)
        {
            string dir = string.IsNullOrWhiteSpace(dataDir) ? "." : dataDir;
            _file = Path.Combine(dir, FileName);
        }

        internal string FilePath { get { return _file; } }

        // ============================================================
        // 读
        // ============================================================

        /// <summary>某一天的 docs（返回副本，调用方随便改）。</summary>
        internal List<DayDoc> Get(string date)
        {
            var copy = new List<DayDoc>();
            Table table = Load();
            List<DayDoc> list;
            if (table != null && !string.IsNullOrEmpty(date) && table.Days.TryGetValue(date, out list) && list != null)
            {
                for (int i = 0; i < list.Count; i++) copy.Add(list[i].Clone());
            }
            return copy;
        }

        /// <summary>[from, to]（含端点）里所有有 docs 的日期。只返回非空日期。</summary>
        internal Dictionary<string, List<DayDoc>> ReadRange(DateTime from, DateTime to)
        {
            var result = new Dictionary<string, List<DayDoc>>(StringComparer.Ordinal);
            Table table = Load();
            if (table == null) return result;

            string lo = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string hi = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var dates = new List<string>(table.Days.Keys);
            dates.Sort(StringComparer.Ordinal);
            for (int i = 0; i < dates.Count; i++)
            {
                string date = dates[i];
                if (string.CompareOrdinal(date, lo) < 0) continue;
                if (string.CompareOrdinal(date, hi) > 0) continue;

                List<DayDoc> list = table.Days[date];
                if (list == null || list.Count == 0) continue;

                var copy = new List<DayDoc>(list.Count);
                for (int j = 0; j < list.Count; j++) copy.Add(list[j].Clone());
                result[date] = copy;
            }
            return result;
        }

        // ============================================================
        // 写
        // ============================================================

        /// <summary>绑定一条；同一条（按去重键）已存在 ⇒ 幂等不追加。返回该天 docs 条数。</summary>
        internal int Bind(string date, DayDoc doc)
        {
            if (doc == null) throw new ArgumentNullException("doc");

            string day = NormalizeDate(date);
            string kind = DayDoc.NormalizeKind(doc.Kind);
            if (day == null) throw new ArgumentException("date 必须是 yyyy-MM-dd：" + (date ?? "<null>"));
            if (kind == null) throw new ArgumentException("kind 非法：" + (doc.Kind ?? "<null>"));

            var normalized = new DayDoc
            {
                Kind = kind,
                Path = TrimOrNull(doc.Path),
                Url = TrimOrNull(doc.Url),
                Label = TrimOrNull(doc.Label)
            };
            if (normalized.Label == null)
            {
                normalized.Label = DayDoc.DefaultLabel(kind, normalized.Path, normalized.Url);
            }

            lock (Gate)
            {
                Table table = Load();
                List<DayDoc> list;
                if (!table.Days.TryGetValue(day, out list))
                {
                    list = new List<DayDoc>();
                    table.Days[day] = list;
                }

                string key = normalized.DedupeKey();
                bool found = false;
                for (int i = 0; i < list.Count; i++)
                {
                    if (!string.Equals(list[i].DedupeKey(), key, StringComparison.Ordinal)) continue;

                    // 幂等：只补齐空字段（label / url），不追加第二条，也不改 path
                    if (string.IsNullOrEmpty(list[i].Label) && !string.IsNullOrEmpty(normalized.Label))
                    {
                        list[i].Label = normalized.Label;
                    }
                    if (string.IsNullOrEmpty(list[i].Url) && !string.IsNullOrEmpty(normalized.Url))
                    {
                        list[i].Url = normalized.Url;
                    }
                    if (string.IsNullOrEmpty(list[i].Path) && !string.IsNullOrEmpty(normalized.Path))
                    {
                        list[i].Path = normalized.Path;
                    }
                    found = true;
                    break;
                }
                if (!found) list.Add(normalized);

                Save(table);
                return list.Count;
            }
        }

        /// <summary>解绑：按 path（local/dav）或 url（url）删；返回删掉的条数（没命中 = 0，不报错）。</summary>
        internal int Unbind(string date, string path, string url)
        {
            string day = NormalizeDate(date);
            if (day == null) return 0;

            string p = TrimOrNull(path);
            string u = TrimOrNull(url);
            if (p == null && u == null) return 0;

            lock (Gate)
            {
                Table table = Load();
                List<DayDoc> list;
                if (!table.Days.TryGetValue(day, out list) || list == null) return 0;

                int removed = 0;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    DayDoc doc = list[i];
                    bool hit = (p != null && string.Equals(doc.Path, p, StringComparison.Ordinal))
                               || (u != null && string.Equals(doc.Url, u, StringComparison.Ordinal));
                    if (!hit) continue;

                    list.RemoveAt(i);
                    removed++;
                }

                if (removed > 0)
                {
                    if (list.Count == 0) table.Days.Remove(day);
                    Save(table);
                }
                return removed;
            }
        }

        // ============================================================
        // 读写底层
        // ============================================================

        private sealed class Table
        {
            internal Table()
            {
                Days = new Dictionary<string, List<DayDoc>>(StringComparer.Ordinal);
                EventLinks = new Dictionary<string, EventLink>(StringComparer.Ordinal);
            }

            internal Dictionary<string, List<DayDoc>> Days { get; private set; }
            internal Dictionary<string, EventLink> EventLinks { get; private set; }
        }

        /// <summary><c>eventLinks</c> 本节卡不消费，但**必须原样带回去**（不能因为不认就把用户数据抹了）。</summary>
        private sealed class EventLink
        {
            public string Date { get; set; }
            public string Path { get; set; }
        }

        /// <summary>读盘（每次现读：文件很小，且写点只有本类）。损坏 ⇒ 备份 + 空表重建。</summary>
        private Table Load()
        {
            lock (Gate)
            {
                string text = null;
                try
                {
                    if (File.Exists(_file)) text = File.ReadAllText(_file, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    Log.Warn("绑定表：读取失败，按空表处理 —— " + _file + "：" + ex.Message);
                    return new Table();
                }

                if (text == null || text.Trim().Length == 0) return new Table();

                try
                {
                    return Parse(text);
                }
                catch (Exception ex)
                {
                    RecoverCorrupt(ex);
                    return new Table();
                }
            }
        }

        /// <summary>损坏恢复：先备份、再以空表重建主文件（保证「主文件可解析」）。</summary>
        private void RecoverCorrupt(Exception reason)
        {
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            string bak = _file + ".bak-" + stamp;

            bool backedUp = false;
            try
            {
                int n = 1;
                while (File.Exists(bak))
                {
                    bak = _file + ".bak-" + stamp + "-" + n.ToString(CultureInfo.InvariantCulture);
                    n++;
                }
                File.Move(_file, bak);
                backedUp = true;
            }
            catch (Exception moveEx)
            {
                try
                {
                    File.Copy(_file, bak, false);
                    File.Delete(_file);
                    backedUp = true;
                }
                catch (Exception copyEx)
                {
                    _skipWrites = true;   // 连备份都做不出来 ⇒ 绝不覆盖原件
                    Log.Error("绑定表：损坏且无法备份（保持原文件不动）" + _file + "："
                              + moveEx.Message + " / " + copyEx.Message);
                }
            }

            if (!_corruptWarned)
            {
                _corruptWarned = true;
                Log.Warn("绑定表：内容损坏（" + reason.Message + "），已备份为 " + (backedUp ? bak : "<失败>")
                         + "，按空表重建：" + _file);
            }

            if (backedUp)
            {
                try { WriteFile(ToJson(new Table())); }
                catch (Exception ex) { Log.Warn("绑定表：空表重建写入失败：" + ex.Message); }
            }
        }

        private void Save(Table table)
        {
            if (_skipWrites)
            {
                Log.Warn("绑定表：此前备份失败，跳过写入以免覆盖原始损坏文件：" + _file);
                return;
            }

            try
            {
                WriteFile(ToJson(table));
            }
            catch (Exception ex)
            {
                Log.Error("绑定表：写入失败 " + _file + "：" + ex);
            }
        }

        /// <summary>原子替换：先写 <c>.tmp</c>，再 <c>File.Replace</c>（不支持时回落 Copy+Delete）。</summary>
        private void WriteFile(string json)
        {
            string dir = Path.GetDirectoryName(_file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tmp = _file + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));

            if (File.Exists(_file))
            {
                try
                {
                    File.Replace(tmp, _file, null);
                }
                catch (Exception)
                {
                    File.Copy(tmp, _file, true);
                    File.Delete(tmp);
                }
            }
            else
            {
                File.Move(tmp, _file);
            }
        }

        // ============================================================
        // JSON（手写：net48 没有 System.Text.Json，且本表结构固定）
        // ============================================================

        private static string ToJson(Table table)
        {
            var sb = new StringBuilder(1024);
            sb.Append("{\n  \"version\": ").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture));

            sb.Append(",\n  \"days\": ");
            var dates = new List<string>(table.Days.Keys);
            dates.Sort(StringComparer.Ordinal);
            dates.RemoveAll(delegate (string d)
            {
                List<DayDoc> l;
                return !table.Days.TryGetValue(d, out l) || l == null || l.Count == 0;
            });

            if (dates.Count == 0)
            {
                sb.Append("{}");
            }
            else
            {
                sb.Append("{\n");
                for (int i = 0; i < dates.Count; i++)
                {
                    List<DayDoc> docs = table.Days[dates[i]];
                    sb.Append("    ").Append(PanelApiBridge.JsonString(dates[i])).Append(": [\n");
                    for (int j = 0; j < docs.Count; j++)
                    {
                        AppendDoc(sb, docs[j], j == docs.Count - 1);
                    }
                    sb.Append("    ]");
                    sb.Append(i == dates.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("  }");
            }

            sb.Append(",\n  \"eventLinks\": ");
            var uids = new List<string>(table.EventLinks.Keys);
            uids.Sort(StringComparer.Ordinal);
            if (uids.Count == 0)
            {
                sb.Append("{}");
            }
            else
            {
                sb.Append("{\n");
                for (int i = 0; i < uids.Count; i++)
                {
                    EventLink link = table.EventLinks[uids[i]];
                    sb.Append("    ").Append(PanelApiBridge.JsonString(uids[i])).Append(": {\n");
                    sb.Append("      \"date\": ").Append(PanelApiBridge.JsonString(link.Date ?? string.Empty)).Append(",\n");
                    sb.Append("      \"path\": ").Append(PanelApiBridge.JsonString(link.Path ?? string.Empty)).Append("\n");
                    sb.Append("    }");
                    sb.Append(i == uids.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("  }");
            }

            sb.Append("\n}\n");
            return sb.ToString();
        }

        private static void AppendDoc(StringBuilder sb, DayDoc doc, bool isLast)
        {
            sb.Append("      {\n");
            sb.Append("        \"kind\": ").Append(PanelApiBridge.JsonString(doc.Kind ?? string.Empty)).Append(",\n");

            bool hasPath = !string.IsNullOrEmpty(doc.Path);
            bool hasUrl = !string.IsNullOrEmpty(doc.Url);

            if (hasPath)
            {
                // label 恒在，所以 path 后面一定是逗号
                sb.Append("        \"path\": ").Append(PanelApiBridge.JsonString(doc.Path)).Append(",\n");
            }
            if (hasUrl)
            {
                sb.Append("        \"url\": ").Append(PanelApiBridge.JsonString(doc.Url)).Append(",\n");
            }
            sb.Append("        \"label\": ").Append(PanelApiBridge.JsonString(doc.Label ?? string.Empty)).Append("\n");
            sb.Append("      }");
            sb.Append(isLast ? "\n" : ",\n");
        }

        private static Table Parse(string text)
        {
            object root = new JsonReader(text).Parse();
            var map = root as Dictionary<string, object>;
            if (map == null) throw new FormatException("根节点不是对象");

            object versionObj;
            if (!map.TryGetValue("version", out versionObj)) throw new FormatException("缺少 version");
            int version;
            if (!TryInt(versionObj, out version)) throw new FormatException("version 不是整数");
            if (version != SchemaVersion) throw new FormatException("version=" + version + "（只认 " + SchemaVersion + "）");

            var table = new Table();

            object daysObj;
            if (map.TryGetValue("days", out daysObj) && daysObj != null)
            {
                var days = daysObj as Dictionary<string, object>;
                if (days == null) throw new FormatException("days 不是对象");

                foreach (KeyValuePair<string, object> kv in days)
                {
                    string date = NormalizeDate(kv.Key);
                    if (date == null) continue;

                    var arr = kv.Value as List<object>;
                    if (arr == null) throw new FormatException("days." + kv.Key + " 不是数组");

                    var list = new List<DayDoc>();
                    for (int i = 0; i < arr.Count; i++)
                    {
                        DayDoc doc = ReadDoc(arr[i] as Dictionary<string, object>);
                        if (doc != null) list.Add(doc);
                    }
                    if (list.Count > 0) table.Days[date] = list;
                }
            }

            object linksObj;
            if (map.TryGetValue("eventLinks", out linksObj) && linksObj != null)
            {
                var links = linksObj as Dictionary<string, object>;
                if (links == null) throw new FormatException("eventLinks 不是对象");

                foreach (KeyValuePair<string, object> kv in links)
                {
                    var obj = kv.Value as Dictionary<string, object>;
                    if (obj == null) continue;

                    table.EventLinks[kv.Key] = new EventLink
                    {
                        Date = AsString(obj, "date"),
                        Path = AsString(obj, "path")
                    };
                }
            }

            return table;
        }

        private static DayDoc ReadDoc(Dictionary<string, object> obj)
        {
            if (obj == null) return null;

            string kind = DayDoc.NormalizeKind(AsString(obj, "kind"));
            if (kind == null) return null;

            string path = TrimOrNull(AsString(obj, "path"));
            string url = TrimOrNull(AsString(obj, "url"));
            if (kind == DayDoc.KindUrl && url == null) return null;
            if (kind != DayDoc.KindUrl && path == null) return null;

            string label = TrimOrNull(AsString(obj, "label"));
            if (label == null) label = DayDoc.DefaultLabel(kind, path, url);

            return new DayDoc { Kind = kind, Path = path, Url = url, Label = label };
        }

        private static string AsString(Dictionary<string, object> obj, string key)
        {
            object value;
            if (!obj.TryGetValue(key, out value) || value == null) return null;
            return value as string;
        }

        private static bool TryInt(object value, out int result)
        {
            result = 0;
            if (value is double)
            {
                double d = (double)value;
                if (d < int.MinValue || d > int.MaxValue) return false;
                result = (int)d;
                return true;
            }
            return false;
        }

        private static string TrimOrNull(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string trimmed = value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        /// <summary>只收 <c>yyyy-MM-dd</c>；其它一律 null（不猜、不补零）。</summary>
        private static string NormalizeDate(string date)
        {
            DateTime parsed;
            if (!MdJournalSource.TryParseDate(date, out parsed)) return null;
            return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 极简 JSON 读器（只为读这张表）：对象 → Dictionary&lt;string,object&gt;、数组 → List&lt;object&gt;、
        /// 字符串/数字/布尔/null 原样。结构不合法就抛，交给 <see cref="RecoverCorrupt"/> 走备份重建。
        /// </summary>
        private sealed class JsonReader
        {
            private const int MaxDepth = 32;

            private readonly string _text;
            private int _pos;

            internal JsonReader(string text) { _text = text ?? string.Empty; }

            internal object Parse()
            {
                SkipWhite();
                object value = ParseValue(0);
                SkipWhite();
                if (_pos < _text.Length) throw new FormatException("末尾有多余字符 @" + _pos);
                return value;
            }

            private object ParseValue(int depth)
            {
                if (depth > MaxDepth) throw new FormatException("嵌套过深");

                SkipWhite();
                if (_pos >= _text.Length) throw new FormatException("意外结尾");

                char c = _text[_pos];
                switch (c)
                {
                    case '{': return ParseObject(depth);
                    case '[': return ParseArray(depth);
                    case '"': return ParseString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default: return ParseNumber();
                }
            }

            private Dictionary<string, object> ParseObject(int depth)
            {
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++;   // {
                SkipWhite();
                if (_pos < _text.Length && _text[_pos] == '}')
                {
                    _pos++;
                    return result;
                }

                while (true)
                {
                    SkipWhite();
                    if (_pos >= _text.Length || _text[_pos] != '"') throw new FormatException("对象键不是字符串 @" + _pos);

                    string key = ParseString();
                    SkipWhite();
                    if (_pos >= _text.Length || _text[_pos] != ':') throw new FormatException("缺少冒号 @" + _pos);
                    _pos++;

                    result[key] = ParseValue(depth + 1);

                    SkipWhite();
                    if (_pos >= _text.Length) throw new FormatException("对象未闭合");
                    if (_text[_pos] == ',') { _pos++; continue; }
                    if (_text[_pos] == '}') { _pos++; return result; }
                    throw new FormatException("对象里出现非法字符 @" + _pos);
                }
            }

            private List<object> ParseArray(int depth)
            {
                var result = new List<object>();
                _pos++;   // [
                SkipWhite();
                if (_pos < _text.Length && _text[_pos] == ']')
                {
                    _pos++;
                    return result;
                }

                while (true)
                {
                    result.Add(ParseValue(depth + 1));

                    SkipWhite();
                    if (_pos >= _text.Length) throw new FormatException("数组未闭合");
                    if (_text[_pos] == ',') { _pos++; continue; }
                    if (_text[_pos] == ']') { _pos++; return result; }
                    throw new FormatException("数组里出现非法字符 @" + _pos);
                }
            }

            private string ParseString()
            {
                _pos++;   // "
                var sb = new StringBuilder();
                while (true)
                {
                    if (_pos >= _text.Length) throw new FormatException("字符串未闭合");

                    char c = _text[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }

                    if (_pos >= _text.Length) throw new FormatException("转义未闭合");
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
                            {
                                if (_pos + 4 > _text.Length) throw new FormatException("\\u 不完整");
                                int code;
                                if (!int.TryParse(_text.Substring(_pos, 4), NumberStyles.HexNumber,
                                                  CultureInfo.InvariantCulture, out code))
                                {
                                    throw new FormatException("\\u 不是十六进制");
                                }
                                sb.Append((char)code);
                                _pos += 4;
                                break;
                            }
                        default: throw new FormatException("非法转义 \\" + esc);
                    }
                }
            }

            private double ParseNumber()
            {
                int start = _pos;
                if (_pos < _text.Length && (_text[_pos] == '-' || _text[_pos] == '+')) _pos++;

                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if ((c >= '0' && c <= '9') || c == '.' || c == 'e' || c == 'E' || c == '-' || c == '+')
                    {
                        _pos++;
                        continue;
                    }
                    break;
                }

                string raw = _text.Substring(start, _pos - start);
                double value;
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                {
                    throw new FormatException("数字非法：" + raw);
                }
                return value;
            }

            private void Expect(string literal)
            {
                if (_pos + literal.Length > _text.Length
                    || string.CompareOrdinal(_text, _pos, literal, 0, literal.Length) != 0)
                {
                    throw new FormatException("期望 " + literal + " @" + _pos);
                }
                _pos += literal.Length;
            }

            private void SkipWhite()
            {
                while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
            }
        }
    }
}
