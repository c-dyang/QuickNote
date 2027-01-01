using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>卡AB：一次导出的选项（全部来自设置页，服务本身不读配置文件）。</summary>
    public sealed class ConfigBackupOptions
    {
        /// <summary>相对 WebDAV 根的备份目录；空 = 只写本地。</summary>
        public string RemotePath { get; set; }
        /// <summary>是否把 webdav/caldav 口令一起装进包里（true 必须给主口令 ⇒ 整包加密）。</summary>
        public bool IncludeSecrets { get; set; }
        /// <summary>本地 backups 目录保留份数（1~50）。</summary>
        public int KeepLocalCopies { get; set; }

        public ConfigBackupOptions()
        {
            RemotePath = string.Empty;
            IncludeSecrets = false;
            KeepLocalCopies = 5;
        }
    }

    /// <summary>卡AB：导出结果（远端失败只体现在 <see cref="RemoteNote"/>，不影响 <see cref="Ok"/>）。</summary>
    public sealed class ConfigBackupExportResult
    {
        public bool Ok;
        public string Error;
        public string FileName;
        public string LocalPath;
        public string RemoteNote;
        public int Rotated;
        public DateTimeOffset ExportedAt;
        public bool Encrypted;
        public List<string> IgnoredKeys = new List<string>();
    }

    /// <summary>卡AB：读包校验结果。只有 <see cref="Ok"/> 为 true 时 <see cref="PayloadJson"/> 才可信。</summary>
    public sealed class ConfigBackupInspectResult
    {
        public bool Ok;
        public string Error;
        public bool Encrypted;
        public string ExportedAt;
        public string AppVersion;
        public bool IncludesSecrets;
        public string PayloadJson;
        public string FilePath;
    }

    /// <summary>卡AB：还原结果。<see cref="BackupPath"/> 是覆盖前生成的 .bak 文件。</summary>
    public sealed class ConfigBackupRestoreResult
    {
        public bool Ok;
        public string Error;
        public string BackupPath;
        public string ExportedAt;
        public string AppVersion;
        public bool IncludesSecrets;
    }

    /// <summary>
    /// 卡AB：配置备份 / 还原的**纯逻辑**（不依赖任何窗口，selftest 直接调）。
    ///
    /// 口径（用户 2026-11-29 定案，别再翻）：
    ///   · 备份包是一个快照文件，**不是**笔记内容加密；笔记仍以远端为唯一真身。
    ///   · 默认不含凭据：payload 用**白名单**逐键拷贝，只认识下面 <see cref="PayloadKeys"/> 里的键；
    ///     不认识的键一律不拷（并登记到 <see cref="ConfigBackupExportResult.IgnoredKeys"/>）。
    ///   · 含凭据 ⇒ 整包加密（net48 没有 AesGcm）：PBKDF2-SHA256(100k) 派生 64B →
    ///     前 32B 当 AES-256-CBC 的 key、后 32B 当 HMAC-SHA256 的 key；encrypt-then-MAC。
    ///   · 校验顺序固定：magic → 版本 → HMAC → 解密 → JSON 解析。任一步失败都**不碰现有配置**。
    ///
    /// 加密落盘形态（二选一里选了「base64 塞进 encrypted 字段」，好处是明文/密文都是 UTF-8 文本，
    /// 同一个 IFileStore.WriteTextAsync 就能写本地和远端，不需要为二进制单开一条 PUT 通道）：
    ///
    ///   明文包：{"format":"QNB1","version":1,"exported_at":"…","app_version":"…",
    ///            "includes_secrets":false,"payload":{…}}
    ///   加密包：{"format":"QNB1","version":1,"encrypted":"&lt;base64(blob)&gt;"}
    ///   其中 blob = "QNB1"(4) + version(1) + kdf(1) + salt(32) + iv(16) + ciphertext(N) + hmac(32)
    ///
    /// HMAC 覆盖 blob 里 hmac 之前的全部字节（含 magic/version/kdf/salt/iv），所以改头也会被发现。
    /// </summary>
    public static class ConfigBackupService
    {
        public const string Magic = "QNB1";
        public const int FormatVersion = 1;
        public const int KdfPbkdf2Sha256_100k = 1;
        private const int Pbkdf2Iterations = 100000;
        private const int SaltSize = 32;
        private const int IvSize = 16;
        private const int MacSize = 32;
        private const int KeySize = 32;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>白名单：payload 只允许出现这些顶层键（其余一律忽略）。</summary>
        public static readonly string[] PayloadKeys =
        {
            "local_root", "webdav", "caldav", "append_targets", "append_target",
            "template", "hotkey", "wake_hotkey", "preview_hotkey", "float_hotkey",
            "panel_hotkey", "tree_hotkey", "search_hotkey", "toast_append", "autostart",
            "preview_w", "preview_h", "register_md", "word_wrap", "md_autocomplete",
            "draft_calc", "tree_position", "tree_width", "float_alpha", "temp_ttl_days", "font_size",
            "software_render", "previewer_embed", "auto_software_render", "theme",
            "journal_dir", "journal_source", "journal_naming", "journal_body", "journal_backend",
            "calendar_backend", "calendar_id", "calendar_location", "calendar_dir",
            "calendar_link_base", "preview_engine", "preview_theme", "tab_color_by_kind",
            "window_x", "window_y", "window_w", "window_h",
            "backup", "temp_cache"
        };

        private static readonly string[] WebDavSafeKeys = { "url", "user", "root", "public_url" };
        private static readonly string[] CalDavSafeKeys = { "url", "user", "default", "sync" };

        // ---------------------------------------------------------------- 路径与文件名

        /// <summary>默认本地目录：%LOCALAPPDATA%\QuickNote\backups。</summary>
        public static string DefaultBackupDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuickNote", "backups");
        }

        /// <summary>quicknote-config-&lt;yyyyMMdd-HHmmss&gt;.qnbak</summary>
        public static string NewFileName(DateTimeOffset now)
        {
            return "quicknote-config-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".qnbak";
        }

        // ---------------------------------------------------------------- 导出

        /// <summary>
        /// 导出：本地必写；<paramref name="options"/>.RemotePath 非空时再 PUT 一份到 WebDAV。
        /// 远端失败只记 WARN（<see cref="ConfigBackupExportResult.RemoteNote"/>），**不影响本地成功**。
        /// </summary>
        public static async Task<ConfigBackupExportResult> ExportAsync(
            QuickNoteConfig config,
            ConfigBackupOptions options,
            string masterPassword,
            string backupDir = null,
            DateTimeOffset? nowOverride = null)
        {
            var result = new ConfigBackupExportResult();
            if (config == null)
            {
                result.Error = "没有可备份的配置";
                return result;
            }

            options = options ?? new ConfigBackupOptions();
            bool includeSecrets = options.IncludeSecrets;
            if (includeSecrets && string.IsNullOrEmpty(masterPassword))
            {
                result.Error = "勾选「包含凭据」后必须先设置主口令（整包加密），本次未导出";
                Log.Warn("备份：拒绝导出 —— include_secrets=true 但没有主口令");
                return result;
            }

            DateTimeOffset now = nowOverride ?? DateTimeOffset.Now;
            result.ExportedAt = now;
            result.Encrypted = includeSecrets;
            result.FileName = NewFileName(now);

            string payload = BuildPayload(config, includeSecrets);
            string document = BuildPlainDocument(payload, now, includeSecrets);
            string fileText = includeSecrets ? BuildEncryptedDocument(document, masterPassword) : document;

            try
            {
                string dir = string.IsNullOrWhiteSpace(backupDir) ? DefaultBackupDir() : backupDir;
                Directory.CreateDirectory(dir);
                result.LocalPath = Path.Combine(dir, result.FileName);
                // 同秒重复导出：直接覆盖同名文件（备份内容等价，文件名就是时间戳）
                File.WriteAllText(result.LocalPath, fileText, Utf8NoBom);
                Log.Info("备份：已导出 " + result.LocalPath + "（加密=" + includeSecrets + "）");
            }
            catch (Exception ex)
            {
                result.Error = "本地写入失败：" + ex.Message;
                Log.Error("备份：本地写入失败 " + ex);
                return result;
            }

            // 轮转只针对本地目录里本服务产出的 quicknote-config-*.qnbak
            try
            {
                result.Rotated = RotateLocalCopies(Path.GetDirectoryName(result.LocalPath), options.KeepLocalCopies);
                if (result.Rotated > 0)
                {
                    Log.Info("备份：按 keep_local_copies=" + options.KeepLocalCopies
                             + " 删除最旧 " + result.Rotated + " 份");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("备份：本地轮转失败（不影响本次导出）：" + ex.Message);
            }

            // IgnoredKeys：给 VERIFY 用的「源配置里存在、但白名单不认识」的键名
            try
            {
                result.IgnoredKeys = ClassifyIgnoredKeys(File.ReadAllText(config.ConfigPath ?? string.Empty), includeSecrets);
            }
            catch
            {
                result.IgnoredKeys = new List<string>();
            }

            // 远端：只在 remote_path 配了、且配置里有可用 WebDAV 时尝试；失败只 WARN
            string remote = QuickNoteConfig.NormalizeBackupRemotePath(options.RemotePath);
            if (remote.Length > 0)
            {
                if (config.RemoteStore == null)
                {
                    result.RemoteNote = "skip: 未配置 WebDAV（url/root 不齐），本次只写本地";
                    Log.Warn("备份：remote_path=" + remote + " 但 WebDAV 未配置，跳过远端上传");
                }
                else
                {
                    try
                    {
                        // 目录已存在时 MKCOL 会 405，按“已存在”处理，不当作失败
                        try { await config.RemoteStore.MkDirAsync(remote).ConfigureAwait(false); }
                        catch (Exception ex) { Log.Info("备份：远端目录 MKCOL 返回异常（按已存在处理）：" + ex.Message); }

                        string remotePath = remote + "/" + result.FileName;
                        await config.RemoteStore.WriteTextAsync(remotePath, fileText).ConfigureAwait(false);
                        result.RemoteNote = "ok: " + remotePath;
                        Log.Info("备份：已上传远端 " + remotePath);
                    }
                    catch (Exception ex)
                    {
                        result.RemoteNote = "warn: " + ex.Message;
                        Log.Warn("备份：远端上传失败（本地已成功，不影响导出）：" + ex.Message);
                    }
                }
            }

            result.Ok = true;
            return result;
        }

        /// <summary>按份数轮转：只删 quicknote-config-*.qnbak，最旧的先删。返回删除数。</summary>
        public static int RotateLocalCopies(string dir, int keep)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return 0;
            int keepCount = Math.Max(1, Math.Min(50, keep));
            var files = new List<string>(Directory.GetFiles(dir, "quicknote-config-*.qnbak"));
            if (files.Count <= keepCount) return 0;

            files.Sort(delegate(string a, string b)
            {
                return string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a)); // 文件名里带时间戳 ⇒ 倒序 = 新→旧
            });

            int removed = 0;
            for (int i = keepCount; i < files.Count; i++)
            {
                try
                {
                    File.Delete(files[i]);
                    removed++;
                }
                catch (Exception ex)
                {
                    Log.Warn("备份：删除旧备份失败 " + files[i] + "：" + ex.Message);
                }
            }
            return removed;
        }

        // ---------------------------------------------------------------- 校验 / 还原

        /// <summary>读包并完整校验（含 HMAC）。任何一步失败都返回 Ok=false + 一句原因。</summary>
        public static ConfigBackupInspectResult Inspect(string path, string masterPassword)
        {
            var result = new ConfigBackupInspectResult { FilePath = path };
            string text;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    result.Error = "备份文件不存在：" + path;
                    return result;
                }
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                result.Error = "读取失败：" + ex.Message;
                return result;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                result.Error = "备份文件是空的";
                return result;
            }

            string outerFormat = ReadString(text, "format");
            if (!string.Equals(outerFormat, Magic, StringComparison.Ordinal))
            {
                result.Error = "不是 QNB1 备份（format=" + (outerFormat ?? "<缺>") + "）";
                return result;
            }
            int outerVersion = ReadInt(text, "version", -1);
            if (outerVersion != FormatVersion)
            {
                result.Error = "备份版本不支持（version=" + outerVersion + "，支持 " + FormatVersion + "）";
                return result;
            }

            string encrypted = ReadString(text, "encrypted");
            string document = text;
            if (!string.IsNullOrEmpty(encrypted))
            {
                result.Encrypted = true;
                if (string.IsNullOrEmpty(masterPassword))
                {
                    result.Error = "该备份已加密，请先输入主口令";
                    return result;
                }

                string decrypted;
                string why;
                if (!TryDecrypt(encrypted, masterPassword, out decrypted, out why))
                {
                    result.Error = why;
                    return result;
                }
                document = decrypted;
            }

            string format = ReadString(document, "format");
            if (!string.Equals(format, Magic, StringComparison.Ordinal))
            {
                result.Error = "解密后 format 不是 QNB1";
                return result;
            }
            int version = ReadInt(document, "version", -1);
            if (version != FormatVersion)
            {
                result.Error = "解密后版本不支持（version=" + version + "）";
                return result;
            }

            string payload = ExtractBlock(document, "payload", '{', '}');
            if (string.IsNullOrEmpty(payload))
            {
                result.Error = "备份里没有 payload 对象";
                return result;
            }

            bool includesSecrets = ReadBool(document, "includes_secrets", false);

            // 防御：标记为「不含凭据」的包绝不能带任何 *pass* 键（写成黑名单的漏网之鱼在这里被抓住）
            if (!includesSecrets)
            {
                string leak = FindSensitiveKey(payload);
                if (leak != null)
                {
                    result.Error = "备份标记为不含凭据，但 payload 里出现了敏感键：" + leak;
                    return result;
                }
            }

            result.Ok = true;
            result.ExportedAt = (ReadString(document, "exported_at") ?? string.Empty).Trim();
            result.AppVersion = (ReadString(document, "app_version") ?? string.Empty).Trim();
            result.IncludesSecrets = includesSecrets;
            result.PayloadJson = payload;
            return result;
        }

        /// <summary>
        /// 还原：校验 → 备份当前配置为 quicknote_config.json.bak-&lt;时间戳&gt; → 覆盖写。
        /// 校验（含 HMAC）不通过时**一个字节都不写**，连 .bak 都不生成。
        /// </summary>
        public static ConfigBackupRestoreResult Restore(
            string backupPath,
            string masterPassword,
            string configPath,
            DateTimeOffset? nowOverride = null)
        {
            var result = new ConfigBackupRestoreResult();
            if (string.IsNullOrWhiteSpace(configPath))
            {
                result.Error = "没有目标配置文件路径";
                return result;
            }

            ConfigBackupInspectResult doc = Inspect(backupPath, masterPassword);
            if (!doc.Ok)
            {
                result.Error = doc.Error;
                return result;
            }

            string target = Path.GetFullPath(configPath);
            string dir = Path.GetDirectoryName(target);
            try
            {
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string existing = File.Exists(target) ? File.ReadAllText(target, Encoding.UTF8) : string.Empty;
                DateTimeOffset now = nowOverride ?? DateTimeOffset.Now;
                string bak = target + ".bak-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                int dup = 2;
                while (File.Exists(bak))
                {
                    bak = target + ".bak-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + dup;
                    dup++;
                }

                File.WriteAllText(bak, existing, Utf8NoBom);
                File.WriteAllText(target, doc.PayloadJson, Utf8NoBom);

                result.Ok = true;
                result.BackupPath = bak;
                result.ExportedAt = doc.ExportedAt;
                result.AppVersion = doc.AppVersion;
                result.IncludesSecrets = doc.IncludesSecrets;
                Log.Info("备份：已还原 " + target + "（原配置留档 " + bak + "）");
                return result;
            }
            catch (Exception ex)
            {
                result.Error = "还原失败：" + ex.Message;
                Log.Error("备份：还原失败 " + ex);
                return result;
            }
        }

        // ---------------------------------------------------------------- 文档构造

        /// <summary>
        /// 白名单式 payload：只从 config 里**已知的非敏感属性**取值（不是“先全量再删”）。
        /// includeSecrets=true 时额外带上 webdav.password / caldav.password 两个键。
        /// </summary>
        public static string BuildPayload(QuickNoteConfig cfg, bool includeSecrets)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            Line(sb, 2, "local_root", JsonString(cfg.LocalRootRaw), true);

            sb.Append("    \"webdav\": {\n");
            Line(sb, 3, "url", JsonString(cfg.WebDavUrl), true);
            Line(sb, 3, "user", JsonString(cfg.WebDavUser), true);
            if (includeSecrets) Line(sb, 3, "password", JsonString(cfg.WebDavPassword), true);
            Line(sb, 3, "root", JsonString(cfg.WebDavRoot), true);
            Line(sb, 3, "public_url", JsonString(cfg.WebDavPublicUrl), false);
            sb.Append("    },\n");

            sb.Append("    \"caldav\": {\n");
            Line(sb, 3, "url", JsonString(cfg.CalDavUrl), true);
            Line(sb, 3, "user", JsonString(cfg.CalDavUser), true);
            if (includeSecrets) Line(sb, 3, "password", JsonString(cfg.CalDavPassword), true);
            Line(sb, 3, "default", JsonString(cfg.CalDavDefaultId), true);
            sb.Append("      \"sync\": [");
            if (cfg.CalDavSyncIds != null)
            {
                for (int i = 0; i < cfg.CalDavSyncIds.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(JsonString(cfg.CalDavSyncIds[i]));
                }
            }
            sb.Append("]\n");
            sb.Append("    },\n");

            sb.Append("    \"append_targets\": ");
            if (cfg.AppendTargets == null || cfg.AppendTargets.Count == 0)
            {
                sb.Append("[],\n");
            }
            else
            {
                sb.Append("[\n");
                for (int i = 0; i < cfg.AppendTargets.Count; i++)
                {
                    AppendTarget t = cfg.AppendTargets[i];
                    sb.Append("      { \"name\": ").Append(JsonString(t == null ? string.Empty : t.Name))
                      .Append(", \"type\": ").Append(JsonString(t == null ? "local" : t.Type))
                      .Append(", \"path\": ").Append(JsonString(t == null ? string.Empty : t.Path))
                      .Append(" }")
                      .Append(i == cfg.AppendTargets.Count - 1 ? "\n" : ",\n");
                }
                sb.Append("    ],\n");
            }

            sb.Append("    \"append_target\": { \"type\": ")
              .Append(JsonString(cfg.AppendTarget == null ? string.Empty : cfg.AppendTarget.Type))
              .Append(", \"path\": ")
              .Append(JsonString(cfg.AppendTarget == null ? string.Empty : cfg.AppendTarget.Path))
              .Append(" },\n");

            Line(sb, 2, "template", JsonString(cfg.Template), true);
            Line(sb, 2, "hotkey", JsonString(cfg.Hotkey), true);
            Line(sb, 2, "wake_hotkey", JsonString(cfg.WakeHotkey), true);
            Line(sb, 2, "preview_hotkey", JsonString(cfg.PreviewHotkey), true);
            Line(sb, 2, "float_hotkey", JsonString(cfg.FloatHotkey), true);
            Line(sb, 2, "panel_hotkey", JsonString(cfg.PanelHotkey), true);
            Line(sb, 2, "tree_hotkey", JsonString(cfg.TreeHotkey), true);
            Line(sb, 2, "search_hotkey", JsonString(cfg.SearchHotkey), true);

            Line(sb, 2, "toast_append", BoolText(cfg.ToastAppend), true);
            Line(sb, 2, "autostart", BoolText(cfg.Autostart), true);
            Line(sb, 2, "preview_w", IntText(cfg.PreviewW), true);
            Line(sb, 2, "preview_h", IntText(cfg.PreviewH), true);
            Line(sb, 2, "register_md", BoolText(cfg.RegisterMd), true);
            Line(sb, 2, "word_wrap", BoolText(cfg.WordWrap), true);
            Line(sb, 2, "md_autocomplete", BoolText(cfg.MdAutocomplete), true);
            Line(sb, 2, "draft_calc", BoolText(cfg.DraftCalc), true);
            Line(sb, 2, "tree_position", JsonString(string.IsNullOrEmpty(cfg.TreePosition) ? "left" : cfg.TreePosition), true);
            Line(sb, 2, "tree_width", IntText(cfg.TreeWidth), true);
            Line(sb, 2, "float_alpha", cfg.FloatAlpha.ToString("0.##", CultureInfo.InvariantCulture), true);
            Line(sb, 2, "temp_ttl_days", IntText(cfg.TempTtlDays), true);
            Line(sb, 2, "font_size", cfg.FontSize.ToString("0.##", CultureInfo.InvariantCulture), true);

            Line(sb, 2, "software_render", BoolText(cfg.SoftwareRender), true);
            Line(sb, 2, "previewer_embed", BoolText(cfg.PreviewerEmbed), true);
            Line(sb, 2, "auto_software_render", BoolText(cfg.AutoSoftwareRender), true);
            Line(sb, 2, "theme", JsonString(QuickNoteConfig.NormalizeTheme(cfg.Theme)), true);

            Line(sb, 2, "journal_dir", JsonString(QuickNoteConfig.NormalizeJournalDir(cfg.JournalDir)), true);
            Line(sb, 2, "journal_source", JsonString(QuickNoteConfig.NormalizeJournalSource(cfg.JournalSource)), true);
            Line(sb, 2, "journal_naming", JsonString(QuickNoteConfig.NormalizeJournalNaming(cfg.JournalNaming)), true);
            Line(sb, 2, "journal_body", JsonString(QuickNoteConfig.NormalizeJournalBody(cfg.JournalBody)), true);
            Line(sb, 2, "journal_backend", JsonString(QuickNoteConfig.NormalizeJournalBackend(cfg.JournalBackend)), true);
            Line(sb, 2, "calendar_backend", JsonString(QuickNoteConfig.NormalizeCalendarBackend(cfg.CalendarBackend)), true);
            Line(sb, 2, "calendar_id", JsonString((cfg.CalendarId ?? string.Empty).Trim()), true);
            Line(sb, 2, "calendar_location", JsonString(QuickNoteConfig.NormalizeCalendarLocation(cfg.CalendarLocation)), true);
            Line(sb, 2, "calendar_dir", JsonString(QuickNoteConfig.NormalizeCalendarDir(cfg.CalendarDir)), true);
            Line(sb, 2, "calendar_link_base", JsonString((cfg.CalendarLinkBase ?? string.Empty).Trim().TrimEnd('/')), true);

            Line(sb, 2, "preview_engine", JsonString(QuickNoteConfig.NormalizePreviewEngine(cfg.PreviewEngine)), true);
            Line(sb, 2, "preview_theme", JsonString(QuickNoteConfig.NormalizePreviewTheme(cfg.PreviewTheme)), true);
            Line(sb, 2, "tab_color_by_kind", BoolText(cfg.TabColorByKind), true);

            // 窗口几何：四个键齐全才写（缺一个就别把用户窗口挪到 0,0）
            if (cfg.HasWindowGeometry)
            {
                Line(sb, 2, "window_x", IntText(cfg.WindowX), true);
                Line(sb, 2, "window_y", IntText(cfg.WindowY), true);
                Line(sb, 2, "window_w", IntText(cfg.WindowWidth), true);
                Line(sb, 2, "window_h", IntText(cfg.WindowHeight), true);
            }

            sb.Append("    \"backup\": {\n");
            Line(sb, 3, "remote_path", JsonString(QuickNoteConfig.NormalizeBackupRemotePath(cfg.BackupRemotePath)), true);
            Line(sb, 3, "last_export", JsonString(cfg.BackupLastExport ?? string.Empty), true);
            Line(sb, 3, "include_secrets", BoolText(cfg.BackupIncludeSecrets), true);
            Line(sb, 3, "keep_local_copies", IntText(Math.Max(1, Math.Min(50, cfg.BackupKeepLocalCopies))), false);
            sb.Append("    },\n");

            string raw = string.IsNullOrWhiteSpace(cfg.TempCacheRaw) ? "{}" : cfg.TempCacheRaw.Trim();
            if (!raw.StartsWith("{", StringComparison.Ordinal)) raw = "{}";
            sb.Append("    \"temp_cache\": ").Append(raw).Append("\n");

            sb.Append("  }");
            return sb.ToString();
        }

        /// <summary>明文包（payload 已缩进到 2 空格，整份仍是合法 JSON）。</summary>
        private static string BuildPlainDocument(string payload, DateTimeOffset exportedAt, bool includesSecrets)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            Line(sb, 1, "format", JsonString(Magic), true);
            Line(sb, 1, "version", FormatVersion.ToString(CultureInfo.InvariantCulture), true);
            Line(sb, 1, "exported_at", JsonString(exportedAt.ToString("o", CultureInfo.InvariantCulture)), true);
            Line(sb, 1, "app_version", JsonString(AppVersion.Informational), true);
            Line(sb, 1, "includes_secrets", BoolText(includesSecrets), true);
            sb.Append("  \"payload\": ").Append(payload).Append("\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        private static string BuildEncryptedDocument(string document, string masterPassword)
        {
            string blob = EncryptToBase64(Encoding.UTF8.GetBytes(document), masterPassword);
            var sb = new StringBuilder();
            sb.Append("{\n");
            Line(sb, 1, "format", JsonString(Magic), true);
            Line(sb, 1, "version", FormatVersion.ToString(CultureInfo.InvariantCulture), true);
            Line(sb, 1, "encrypted", JsonString(blob), false);
            sb.Append("}\n");
            return sb.ToString();
        }

        // ---------------------------------------------------------------- 密码学

        /// <summary>明文 JSON（UTF-8）→ 加密 blob → base64。格式见类注释。</summary>
        public static string EncryptToBase64(byte[] plainUtf8, string password)
        {
            if (plainUtf8 == null) throw new ArgumentNullException("plainUtf8");
            if (string.IsNullOrEmpty(password)) throw new ArgumentException("主口令不能为空", "password");

            byte[] salt = RandomBytes(SaltSize);
            byte[] iv = RandomBytes(IvSize);
            byte[] keyMaterial = DeriveKeyMaterial(password, salt);
            byte[] encKey = Slice(keyMaterial, 0, KeySize);
            byte[] macKey = Slice(keyMaterial, KeySize, KeySize);

            byte[] cipher;
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (ICryptoTransform enc = aes.CreateEncryptor())
                {
                    cipher = enc.TransformFinalBlock(plainUtf8, 0, plainUtf8.Length);
                }
            }

            byte[] head = Concat(
                Encoding.ASCII.GetBytes(Magic),
                new[] { (byte)FormatVersion, (byte)KdfPbkdf2Sha256_100k },
                salt, iv, cipher);

            byte[] mac;
            using (var hmac = new HMACSHA256(macKey)) { mac = hmac.ComputeHash(head); }

            return Convert.ToBase64String(Concat(head, mac));
        }

        /// <summary>
        /// base64 blob → 明文 UTF-8。顺序：magic → 版本 → kdf → HMAC → 解密。
        /// MAC 用定长时间比较；任何一步失败返回 false + 原因，调用方据此拒绝覆盖配置。
        /// </summary>
        public static bool TryDecrypt(string base64, string password, out string plainText, out string error)
        {
            plainText = null;
            error = null;

            byte[] blob;
            try { blob = Convert.FromBase64String(base64); }
            catch (FormatException) { error = "加密数据不是合法 base64"; return false; }

            int headLen = 4 + 1 + 1;
            if (blob.Length < headLen + SaltSize + IvSize + MacSize)
            {
                error = "加密数据长度不足（" + blob.Length + " 字节）";
                return false;
            }

            string magic = Encoding.ASCII.GetString(blob, 0, 4);
            if (!string.Equals(magic, Magic, StringComparison.Ordinal))
            {
                error = "magic 不符（" + magic + "）";
                return false;
            }

            int version = blob[4];
            if (version != FormatVersion)
            {
                error = "加密包版本不支持（" + version + "）";
                return false;
            }

            int kdf = blob[5];
            if (kdf != KdfPbkdf2Sha256_100k)
            {
                error = "KDF 不支持（" + kdf + "）";
                return false;
            }

            int macOffset = blob.Length - MacSize;
            byte[] head = Slice(blob, 0, macOffset);
            byte[] mac = Slice(blob, macOffset, MacSize);
            byte[] salt = Slice(blob, headLen, SaltSize);
            byte[] iv = Slice(blob, headLen + SaltSize, IvSize);
            byte[] cipher = Slice(blob, headLen + SaltSize + IvSize, macOffset - (headLen + SaltSize + IvSize));

            byte[] keyMaterial = DeriveKeyMaterial(password ?? string.Empty, salt);
            byte[] encKey = Slice(keyMaterial, 0, KeySize);
            byte[] macKey = Slice(keyMaterial, KeySize, KeySize);

            byte[] expected;
            using (var hmac = new HMACSHA256(macKey)) { expected = hmac.ComputeHash(head); }

            if (!FixedTimeEquals(expected, mac))
            {
                error = "HMAC 校验失败（口令错误或备份包被篡改）";
                return false;
            }

            try
            {
                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.BlockSize = 128;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey;
                    aes.IV = iv;
                    using (ICryptoTransform dec = aes.CreateDecryptor())
                    {
                        byte[] plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
                        plainText = Encoding.UTF8.GetString(plain);
                    }
                }
            }
            catch (Exception ex)
            {
                error = "解密失败：" + ex.Message;
                return false;
            }

            return true;
        }

        private static byte[] DeriveKeyMaterial(string password, byte[] salt)
        {
            // 一次派生 64B，前 32B 当 enc key、后 32B 当 mac key（两把 key 互不相同）
            using (var kdf = new Rfc2898DeriveBytes(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256))
            {
                return kdf.GetBytes(KeySize * 2);
            }
        }

        private static byte[] RandomBytes(int count)
        {
            byte[] bytes = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) { rng.GetBytes(bytes); }
            return bytes;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static byte[] Slice(byte[] source, int offset, int count)
        {
            byte[] result = new byte[count];
            Buffer.BlockCopy(source, offset, result, 0, count);
            return result;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            int total = 0;
            for (int i = 0; i < parts.Length; i++) total += parts[i] == null ? 0 : parts[i].Length;
            byte[] result = new byte[total];
            int pos = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == null) continue;
                Buffer.BlockCopy(parts[i], 0, result, pos, parts[i].Length);
                pos += parts[i].Length;
            }
            return result;
        }

        // ---------------------------------------------------------------- 白名单审计

        /// <summary>
        /// 源配置里存在、但白名单不认识（因而不会进备份包）的键名，例如 <c>webdav.password</c>。
        /// 只做审计展示，不参与导出 —— 导出本身是按白名单“只取已知键”。
        /// </summary>
        public static List<string> ClassifyIgnoredKeys(string sourceJson, bool includeSecrets)
        {
            var ignored = new List<string>();
            if (string.IsNullOrEmpty(sourceJson)) return ignored;

            foreach (string key in KeysAtDepth(sourceJson, 1))
            {
                if (Array.IndexOf(PayloadKeys, key) < 0) ignored.Add(key);
            }

            string webdav = ExtractBlock(sourceJson, "webdav", '{', '}');
            if (!string.IsNullOrEmpty(webdav))
            {
                foreach (string key in KeysAtDepth(webdav, 1))
                {
                    if (Array.IndexOf(WebDavSafeKeys, key) < 0 && !(includeSecrets && key == "password"))
                    {
                        ignored.Add("webdav." + key);
                    }
                }
            }

            string caldav = ExtractBlock(sourceJson, "caldav", '{', '}');
            if (!string.IsNullOrEmpty(caldav))
            {
                foreach (string key in KeysAtDepth(caldav, 1))
                {
                    if (Array.IndexOf(CalDavSafeKeys, key) < 0 && !(includeSecrets && key == "password"))
                    {
                        ignored.Add("caldav." + key);
                    }
                }
            }

            return ignored;
        }

        /// <summary>payload 里是否出现了任何名字含 pass 的键；返回第一个命中的键名。</summary>
        public static string FindSensitiveKey(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            MatchCollection matches = Regex.Matches(json, "\"((?:[^\"\\\\]|\\\\.)*)\"\\s*:");
            foreach (Match m in matches)
            {
                string key = Unescape(m.Groups[1].Value);
                if (key.IndexOf("pass", StringComparison.OrdinalIgnoreCase) >= 0) return key;
            }
            return null;
        }

        private static List<string> KeysAtDepth(string json, int targetDepth)
        {
            var keys = new List<string>();
            if (string.IsNullOrEmpty(json)) return keys;

            int depth = 0;
            bool inString = false;
            bool escape = false;

            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];

                if (inString)
                {
                    if (escape) { escape = false; continue; }
                    if (c == '\\') { escape = true; continue; }
                    if (c == '"') inString = false;
                    continue;
                }

                if (c == '"')
                {
                    int start = i + 1;
                    int j = start;
                    bool esc = false;
                    for (; j < json.Length; j++)
                    {
                        char d = json[j];
                        if (esc) { esc = false; continue; }
                        if (d == '\\') { esc = true; continue; }
                        if (d == '"') break;
                    }
                    if (j >= json.Length) break;

                    string raw = json.Substring(start, j - start);
                    int k = j + 1;
                    while (k < json.Length && char.IsWhiteSpace(json[k])) k++;
                    if (depth == targetDepth && k < json.Length && json[k] == ':')
                    {
                        keys.Add(Unescape(raw));
                    }

                    i = j;   // 跳过字符串内容
                    continue;
                }

                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
            }

            return keys;
        }

        // ---------------------------------------------------------------- 最小 JSON 读取 / 写出

        private static void Line(StringBuilder sb, int indent, string key, string jsonValue, bool comma)
        {
            sb.Append(' ', indent * 2)
              .Append('"').Append(key).Append("\": ").Append(jsonValue)
              .Append(comma ? ",\n" : "\n");
        }

        private static string IntText(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string BoolText(bool value)
        {
            return value ? "true" : "false";
        }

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
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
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
                            if (int.TryParse(value.Substring(i + 1, 4), NumberStyles.HexNumber,
                                    CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                                break;
                            }
                        }
                        sb.Append("\\u");
                        break;
                    default: sb.Append(n); break;
                }
            }
            return sb.ToString();
        }

        private static string ReadString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return null;
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            return m.Success ? Unescape(m.Groups[1].Value) : null;
        }

        private static bool ReadBool(string json, string key, bool fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success ? string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) : fallback;
        }

        private static int ReadInt(string json, string key, int fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)");
            int value;
            return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value : fallback;
        }

        /// <summary>取 key 对应的对象/数组字面量（含括号），跳过字符串里的括号。</summary>
        private static string ExtractBlock(string json, string key, char open, char close)
        {
            if (string.IsNullOrEmpty(json)) return null;

            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*" + Regex.Escape(open.ToString()));
            if (!m.Success) return null;

            int start = m.Index + m.Length - 1;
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
    }
}
