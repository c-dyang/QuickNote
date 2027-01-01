namespace FileStore;

public record FileEntry(
    string Name,
    string Path,          // 相对根的全路径，正斜杠，无前导 /
    bool IsDirectory,
    long Size,
    DateTimeOffset Modified);

public interface IFileStore
{
    string Root { get; }
    Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default);
    Task<string> ReadTextAsync(string path, CancellationToken ct = default);
    Task WriteTextAsync(string path, string content, CancellationToken ct = default);
    Task AppendTextAsync(string path, string content, CancellationToken ct = default);
    Task<bool> DeleteAsync(string path, CancellationToken ct = default);
    Task<bool> RenameAsync(string from, string to, CancellationToken ct = default);
    Task<bool> MkDirAsync(string path, CancellationToken ct = default);
}

public interface IFileStoreFactory
{
    IFileStore CreateLocal(string rootPath);
    IFileStore CreateWebDav(string baseUrl, string user, string password, string rootPath);
}
