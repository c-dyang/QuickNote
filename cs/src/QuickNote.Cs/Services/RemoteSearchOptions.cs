// ============================================================
// QuickNote.Cs · 远端搜索配置（卡Z）
//
// 只读 quicknote_config.json 里的一个节点：
//
//   "remote_search": {
//     "accelerators": [],            // id 数组；缺省 / 空数组 = 全关
//     "nas_api_base": "",            // DSM 管理入口（如 http://192.168.0.13:5000）；**不是 WebDAV 地址**
//     "per_layer_timeout_ms": 3000,
//     "index_ttl_minutes": 10
//   }
//
// nas_api_base 是 2026-11-29 补的设计修正：群晖加速层原先拿 webdav.url 当 DSM WebAPI 的 base，
// 而 WebDAV 监听器（常用 5005/5006）与 DSM 管理入口（5000/5001）是两套完全独立的服务，
// 请求打到 WebDAV 上必然 401。这里只提供「用户显式填的入口」，不做任何推导 / 自动探测。
//
// 硬约束：
//   · 旧配置没有这个节点必须照常启动（全部走默认值 = 全关）。
//   · 坏 JSON / 坏的字段类型都回落默认值，不抛。
//   · 本类不改写配置（除了设置页主动调用 SaveAccelerators）。
//   · 需要 WebDAV 的地址/账号时顺带读 webdav.*（仅供加速层构造请求，不改既有配置语义）。
// ============================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickNote.Cs.Services
{
    /// <summary>远端搜索的配置快照（每次 <see cref="Load"/> 读一次盘，值不可变）。</summary>
    public sealed class RemoteSearchOptions
    {
        public const int DefaultPerLayerTimeoutMs = 3000;
        public const int DefaultIndexTtlMinutes = 10;
        public const int DefaultMaxIndexEntries = 20000;

        private static readonly Regex NumberPattern =
            new Regex("\"([A-Za-z0-9_]+)\"\\s*:\\s*(-?\\d+)", RegexOptions.Compiled);

        private static readonly Regex StringPattern =
            new Regex("\"([A-Za-z0-9_]+)\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);

        public RemoteSearchOptions()
        {
            Accelerators = new string[0];
            PerLayerTimeoutMs = DefaultPerLayerTimeoutMs;
            IndexTtlMinutes = DefaultIndexTtlMinutes;
            MaxIndexEntries = DefaultMaxIndexEntries;
            NasApiBase = string.Empty;
            WebDavUrl = string.Empty;
            WebDavUser = string.Empty;
            WebDavPassword = string.Empty;
            WebDavRoot = string.Empty;
        }

        /// <summary>启用的加速层 id（空 = 全关，是默认状态）。</summary>
        public string[] Accelerators { get; set; }

        public int PerLayerTimeoutMs { get; set; }

        public int IndexTtlMinutes { get; set; }

        public int MaxIndexEntries { get; set; }

        /// <summary>
        /// DSM 管理入口（<c>nas_api_base</c>），例：<c>http://192.168.0.13:5000</c>。
        /// **这是 DSM 的 Web 入口，不是 WebDAV 地址** —— 两者是两套独立服务（DSM 5000/5001，WebDAV 常 5005/5006）。
        /// 空串 = 未配置 ⇒ 群晖加速层不创建（不推导、不探测、不回落）。
        /// </summary>
        public string NasApiBase { get; set; }

        // ---- 以下是加速层需要的 WebDAV 端点信息（只读，来自既有 webdav.* 节点）----

        public string WebDavUrl { get; set; }
        public string WebDavUser { get; set; }
        public string WebDavPassword { get; set; }
        public string WebDavRoot { get; set; }

        public TimeSpan IndexTtl
        {
            get
            {
                int minutes = IndexTtlMinutes > 0 ? IndexTtlMinutes : DefaultIndexTtlMinutes;
                return TimeSpan.FromMinutes(minutes);
            }
        }

        /// <summary>读默认配置路径；任何异常都回落默认值（全关）。</summary>
        public static RemoteSearchOptions Load()
        {
            string path;
            try { path = QuickNoteConfig.DefaultConfigPath(); }
            catch { return new RemoteSearchOptions(); }
            return Load(path);
        }

        public static RemoteSearchOptions Load(string configPath)
        {
            string json = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
                {
                    json = File.ReadAllText(configPath, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("RemoteSearchOptions：读取配置失败（按全关处理）：" + ex.Message);
                json = null;
            }

            RemoteSearchOptions options = Parse(json);

            try
            {
                string webdav = ExtractObject(json, "webdav");
                options.WebDavUrl = ReadString(webdav, "url") ?? string.Empty;
                options.WebDavUser = ReadString(webdav, "user") ?? string.Empty;
                options.WebDavPassword = ReadString(webdav, "password") ?? string.Empty;
                options.WebDavRoot = ReadString(webdav, "root") ?? string.Empty;
            }
            catch (Exception ex)
            {
                Log.Warn("RemoteSearchOptions：读取 webdav 节点失败：" + ex.Message);
            }

            return options;
        }

        /// <summary>纯解析（selftest 用）：null / 空串 / 没有节点 / 空数组都得到「全关」。</summary>
        public static RemoteSearchOptions Parse(string json)
        {
            var options = new RemoteSearchOptions();
            if (string.IsNullOrWhiteSpace(json)) return options;

            string block = ExtractObject(json, "remote_search");
            if (string.IsNullOrEmpty(block)) return options;

            string[] ids = ReadStringArray(block, "accelerators");
            options.Accelerators = ids ?? new string[0];

            string nasApiBase = ReadString(block, "nas_api_base");
            options.NasApiBase = (nasApiBase ?? string.Empty).Trim();

            foreach (Match m in NumberPattern.Matches(block))
            {
                int value;
                if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) continue;
                switch (m.Groups[1].Value)
                {
                    case "per_layer_timeout_ms":
                        if (value > 0) options.PerLayerTimeoutMs = value;
                        break;
                    case "index_ttl_minutes":
                        if (value > 0) options.IndexTtlMinutes = value;
                        break;
                    case "max_index_entries":
                        if (value > 0) options.MaxIndexEntries = value;
                        break;
                }
            }

            return options;
        }

        // ---------------------------------------------------------------- 写回（只改 remote_search 一个节点）

        /// <summary>
        /// 把勾选结果（连同 <c>nas_api_base</c>）写回配置文件。只替换/插入 <c>remote_search</c> 节点，
        /// 其余文本原样保留。失败只记日志（设置页照常用，不因为写盘失败崩掉）。
        /// </summary>
        public static bool SaveAccelerators(IEnumerable<string> ids, string nasApiBase, string configPath)
        {
            try
            {
                string path = string.IsNullOrWhiteSpace(configPath) ? QuickNoteConfig.DefaultConfigPath() : configPath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    Log.Warn("RemoteSearchOptions：配置文件不存在，跳过写回：" + (path ?? "<null>"));
                    return false;
                }

                var items = new List<string>();
                if (ids != null)
                {
                    foreach (string id in ids)
                    {
                        string v = (id ?? string.Empty).Trim();
                        if (v.Length == 0 || items.Contains(v)) continue;
                        items.Add(v);
                    }
                }

                var sb = new StringBuilder();
                sb.Append("\"remote_search\": {");
                sb.Append("\"accelerators\": [");
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append('"').Append(Escape(items[i])).Append('"');
                }
                sb.Append("], \"per_layer_timeout_ms\": ").Append(DefaultPerLayerTimeoutMs.ToString(CultureInfo.InvariantCulture));
                sb.Append(", \"index_ttl_minutes\": ").Append(DefaultIndexTtlMinutes.ToString(CultureInfo.InvariantCulture));
                // nas_api_base = DSM 管理入口（不是 WebDAV 地址）；空串也照写，清空 = 该层不可用。
                sb.Append(", \"nas_api_base\": \"").Append(Escape((nasApiBase ?? string.Empty).Trim())).Append('"');
                sb.Append(" }");
                string block = sb.ToString();

                string json = File.ReadAllText(path, Encoding.UTF8);
                string existing = ExtractObject(json, "remote_search");
                string output;
                if (!string.IsNullOrEmpty(existing))
                {
                    int at = json.IndexOf(existing, StringComparison.Ordinal);
                    output = json.Substring(0, at) + block + json.Substring(at + existing.Length);
                }
                else
                {
                    int close = json.LastIndexOf('}');
                    if (close < 0) return false;
                    string head = json.Substring(0, close).TrimEnd();
                    string sep = head.EndsWith("{", StringComparison.Ordinal) ? string.Empty : ", ";
                    output = head + sep + block + Environment.NewLine + json.Substring(close);
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string tmp = path + ".tmp";
                File.WriteAllText(tmp, output, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                Log.Info("RemoteSearchOptions：已写回 remote_search（启用 " + items.Count + " 个加速层）");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("RemoteSearchOptions：写回失败：" + ex.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- 极简 JSON 取值（只读自己需要的键）

        /// <summary>取出 <paramref name="key"/> 对应的对象文本（含外层花括号）；没有返回空串。</summary>
        internal static string ExtractObject(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return string.Empty;

            int at = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            while (at >= 0)
            {
                int colon = json.IndexOf(':', at + key.Length + 2);
                if (colon < 0) return string.Empty;
                int open = colon + 1;
                while (open < json.Length && char.IsWhiteSpace(json[open])) open++;
                if (open >= json.Length || json[open] != '{') { at = json.IndexOf("\"" + key + "\"", at + 1, StringComparison.Ordinal); continue; }

                int depth = 0;
                bool inString = false, escape = false;
                for (int i = open; i < json.Length; i++)
                {
                    char c = json[i];
                    if (inString)
                    {
                        if (escape) escape = false;
                        else if (c == '\\') escape = true;
                        else if (c == '"') inString = false;
                        continue;
                    }
                    if (c == '"') { inString = true; continue; }
                    if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0) return json.Substring(open, i - open + 1);
                    }
                }
                return string.Empty;
            }
            return string.Empty;
        }

        internal static string ReadString(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return null;
            foreach (Match m in StringPattern.Matches(json))
            {
                if (string.Equals(m.Groups[1].Value, key, StringComparison.Ordinal))
                {
                    return Unescape(m.Groups[2].Value);
                }
            }
            return null;
        }

        internal static string[] ReadStringArray(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return null;

            int at = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (at < 0) return null;
            int open = json.IndexOf('[', at);
            if (open < 0) return null;
            int close = json.IndexOf(']', open);
            if (close < 0) return null;

            string body = json.Substring(open + 1, close - open - 1);
            var list = new List<string>();
            foreach (Match m in Regex.Matches(body, "\"((?:[^\"\\\\]|\\\\.)*)\""))
            {
                string v = Unescape(m.Groups[1].Value).Trim();
                if (v.Length > 0 && !list.Contains(v)) list.Add(v);
            }
            return list.ToArray();
        }

        private static string Unescape(string value)
        {
            if (string.IsNullOrEmpty(value) || value.IndexOf('\\') < 0) return value ?? string.Empty;
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c != '\\' || i + 1 >= value.Length) { sb.Append(c); continue; }
                char n = value[++i];
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    default: sb.Append('\\').Append(n); break;
                }
            }
            return sb.ToString();
        }

        private static string Escape(string value)
        {
            return (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
