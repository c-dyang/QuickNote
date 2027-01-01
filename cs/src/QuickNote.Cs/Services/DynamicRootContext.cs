using System;
using System.IO;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// cardF2：动态根上下文 —— 「当前文档所在文件夹」= 后端 + 目录路径（相对后端根）。
    /// 只要文档没有用户路径（草稿 / 临时标签 / 未配置后端），一律 <see cref="None"/>，
    /// 绝不回落到 data 目录。
    /// </summary>
    public sealed class DynamicRootContext
    {
        public static readonly DynamicRootContext None = new DynamicRootContext(null, string.Empty);

        private DynamicRootContext(IFileStore store, string folderPath)
        {
            Store = store;
            FolderPath = NormalizeFolder(folderPath);
        }

        /// <summary>后端；无根时 null。本地与 WebDAV 身份靠它区分，不混用。</summary>
        public IFileStore Store { get; private set; }

        /// <summary>相对后端 Root 的目录路径（正斜杠，根为空串）。</summary>
        public string FolderPath { get; private set; }

        public bool HasRoot { get { return Store != null; } }

        public bool IsLocal
        {
            get { return Store != null && Path.IsPathRooted(Store.Root ?? string.Empty); }
        }

        public bool IsRemote
        {
            get { return Store != null && !IsLocal; }
        }

        /// <summary>本地根目录的绝对路径；无根 / 非本地后端返回 null。</summary>
        public string LocalDirectory
        {
            get
            {
                if (!HasRoot || !IsLocal) return null;
                try
                {
                    string root = Store.Root;
                    if (string.IsNullOrEmpty(FolderPath))
                    {
                        return Path.GetFullPath(root);
                    }
                    string rel = FolderPath.Replace('/', Path.DirectorySeparatorChar);
                    return Path.GetFullPath(Path.Combine(root, rel));
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>展示用的完整位置（本地绝对路径 / 远端 URL 目录）。</summary>
        public string Location
        {
            get
            {
                if (!HasRoot) return string.Empty;
                if (IsLocal) return LocalDirectory ?? string.Empty;
                string root = (Store.Root ?? string.Empty).TrimEnd('/');
                return FolderPath.Length == 0 ? root : root + "/" + FolderPath;
            }
        }

        /// <summary>根显示名（目录名；目录为空时取后端根的最后一段）。</summary>
        public string DisplayName
        {
            get
            {
                if (!HasRoot) return string.Empty;
                string last = FolderPath.Length == 0 ? string.Empty : FolderPath.Substring(FolderPath.LastIndexOf('/') + 1);
                if (last.Length > 0) return last;

                string root = (Store.Root ?? string.Empty).TrimEnd('/', '\\');
                int slash = root.LastIndexOfAny(new[] { '/', '\\' });
                string leaf = slash >= 0 ? root.Substring(slash + 1) : root;
                return leaf.Length == 0 ? root : leaf;
            }
        }

        /// <summary>后端 + 目录的稳定标识（判断根是否变化用）。</summary>
        public string Identity
        {
            get { return HasRoot ? (Store.Root ?? string.Empty) + "|" + FolderPath : "<none>"; }
        }

        public static DynamicRootContext For(IFileStore store, string folderPath)
        {
            if (store == null) return None;
            return new DynamicRootContext(store, folderPath);
        }

        public static DynamicRootContext ForDocument(TabDocument doc)
        {
            if (doc == null || doc.Store == null) return None;
            // 草稿 / 临时标签 / 临时缓存标签都没有用户路径（或路径在 data 里）→ 无根
            if (doc.IsDraft || doc.IsScratch || doc.IsTempEntry) return None;
            if (string.IsNullOrWhiteSpace(doc.Path)) return None;

            string rel = doc.Path.Replace('\\', '/').TrimStart('/');
            int slash = rel.LastIndexOf('/');
            string folder = slash < 0 ? string.Empty : rel.Substring(0, slash);
            return new DynamicRootContext(doc.Store, folder);
        }

        private static string NormalizeFolder(string path)
        {
            string p = (path ?? string.Empty).Replace('\\', '/').Trim('/');
            return p;
        }
    }
}
