using FileStore.Local;
using FileStore.WebDav;

namespace FileStore;

/// <summary>按后端类型创建 <see cref="IFileStore"/>。</summary>
public sealed class FileStoreFactory : IFileStoreFactory
{
    public IFileStore CreateLocal(string rootPath) => new LocalFileStore(rootPath);

    public IFileStore CreateWebDav(string baseUrl, string user, string password, string rootPath)
        => new WebDavFileStore(new WebDavClientTransport(baseUrl, user, password), baseUrl, rootPath);
}
