using System;
using System.IO;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// cardF3：本地保存点解析（解耦 local_root）。
    ///
    /// 语义：
    ///   · 日记 / 日历本地后端 = 绝对目录配置点（不设 = 不启用）；不依赖 local_root；
    ///   · 旧配置兼容：journal_dir / calendar_dir 写成相对子目录时，仅当配置里显式写了
    ///     local_root（LocalRootRaw 非空）才按旧口径（local_root/子目录）解析，避免旧配置行为突变；
    ///   · local_root 为空不再阻塞任何本地保存/启动。
    /// </summary>
    internal static class LocalSavePaths
    {
        /// <summary>是否是本地绝对保存路径（盘符或 UNC；正斜杠 / 反斜杠都认）。</summary>
        public static bool IsAbsoluteLocalPath(string path)
        {
            string p = (path ?? string.Empty).Trim();
            if (p.Length == 0) return false;
            if (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'))
            {
                return true;
            }
            return p.StartsWith("\\\\", StringComparison.Ordinal);
        }

        /// <summary>旧配置里是否显式写过 local_root（只有这时才走相对子目录兼容路径）。</summary>
        public static bool HasLegacyLocalRoot(QuickNoteConfig cfg)
        {
            return cfg != null
                   && !string.IsNullOrWhiteSpace(cfg.LocalRootRaw)
                   && cfg.LocalStore != null;
        }

        /// <summary>
        /// 解析日记落点。
        ///   · journal_backend=webdav ⇒ 远端 store + 相对目录（远程根语义不变）；
        ///   · journal_backend=local + 绝对 journal_dir ⇒ 以该绝对目录为根的本地 store，相对目录空串；
        ///   · 相对 journal_dir：仅旧配置（显式 local_root）按 local_root/子目录 解析；否则视为未启用。
        /// 返回 false = 未启用（不建目录、不写文件）。
        /// </summary>
        public static bool TryResolveJournal(QuickNoteConfig cfg, out IFileStore store,
                                             out string relativeDir, out string backend)
        {
            store = null;
            relativeDir = string.Empty;
            backend = MdJournalSource.BackendLocal;
            if (cfg == null) return false;

            string dir = MdJournalSource.NormalizeDir(cfg.JournalDir);
            if (dir.Length == 0) return false;

            backend = (cfg.JournalBackend ?? string.Empty).Trim().ToLowerInvariant();
            bool dav = backend == MdJournalSource.BackendWebDav;
            if (!dav) backend = MdJournalSource.BackendLocal;

            try
            {
                if (dav)
                {
                    store = cfg.RemoteStore;
                    relativeDir = dir;
                    return store != null;
                }

                if (IsAbsoluteLocalPath(dir))
                {
                    store = new FileStoreFactory().CreateLocal(dir);
                    relativeDir = string.Empty;
                    return true;
                }

                if (!HasLegacyLocalRoot(cfg)) return false;
                store = cfg.LocalStore;
                relativeDir = dir;
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("日记：解析保存目录失败（" + dir + "）：" + ex.Message);
                store = null;
                return false;
            }
        }

        /// <summary>日记相对目录口径（绝对保存点 ⇒ 空串 = store 根；其它同 NormalizeDir）。</summary>
        public static string JournalRelativeDir(QuickNoteConfig cfg)
        {
            if (cfg == null) return string.Empty;
            string dir = MdJournalSource.NormalizeDir(cfg.JournalDir);
            if (dir.Length > 0 && IsAbsoluteLocalPath(dir)) return string.Empty;
            return dir;
        }

        /// <summary>
        /// 解析「本机日历层」本地保存点（store 已定根到日历目录；写日历 id 子目录时直接用）。
        ///   · calendar_dir 绝对路径 ⇒ 独立 store（不依赖 local_root）；
        ///   · 相对路径：仅旧配置（显式 local_root）按 local_root/calendar_dir 兼容；否则未启用。
        /// </summary>
        public static bool TryResolveCalendarLocal(QuickNoteConfig cfg, out IFileStore store,
                                                   out string directoryText)
        {
            store = null;
            directoryText = string.Empty;
            if (cfg == null) return false;

            string dir = QuickNoteConfig.NormalizeCalendarDir(cfg.CalendarDir);
            if (dir.Length == 0) return false;

            try
            {
                if (IsAbsoluteLocalPath(dir))
                {
                    store = new FileStoreFactory().CreateLocal(dir);
                    directoryText = dir;
                    return true;
                }

                if (!HasLegacyLocalRoot(cfg)) return false;
                string full = Path.Combine(cfg.LocalRoot, dir.Replace('/', Path.DirectorySeparatorChar));
                store = new FileStoreFactory().CreateLocal(full);
                directoryText = full;
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("日历：解析本地保存目录失败（" + dir + "）：" + ex.Message);
                store = null;
                return false;
            }
        }
    }
}
