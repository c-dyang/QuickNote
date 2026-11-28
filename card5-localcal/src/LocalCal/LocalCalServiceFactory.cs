using FileStore;

namespace LocalCal
{
    /// <summary>
    /// <see cref="LocalCalService"/> 的创建入口。「日历放哪」只在这里决定：
    /// 本地目录 = 本机日历库；WebDAV 根 = 跨设备。上层拿到的永远是同一个 <see cref="ICalendarService"/>。
    /// </summary>
    public static class LocalCalServiceFactory
    {
        /// <summary>用调用方给的存储创建（本地/WebDAV/内存都行，取决于 store）。</summary>
        public static LocalCalService Create(IFileStore store)
        {
            return new LocalCalService(store);
        }

        /// <summary>本机日历库：<paramref name="rootPath"/> 下每个子目录是一个日历。</summary>
        public static LocalCalService CreateLocal(string rootPath)
        {
            return new LocalCalService(new FileStoreFactory().CreateLocal(rootPath));
        }

        /// <summary>跨设备：事件照样是 ics 文件，只是落在 WebDAV 根下。</summary>
        public static LocalCalService CreateWebDav(string baseUrl, string user, string password, string rootPath)
        {
            return new LocalCalService(new FileStoreFactory().CreateWebDav(baseUrl, user, password, rootPath));
        }
    }
}
