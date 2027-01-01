using System;
using System.IO;

namespace FileStore.Tests;

/// <summary>测试用临时根目录，Dispose 时递归删掉。</summary>
internal sealed class TempRoot : IDisposable
{
    public TempRoot()
    {
        Dir = Path.Combine(Path.GetTempPath(), "filestore-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
    }

    public string Dir { get; }

    public string Combine(params string[] parts)
    {
        var all = new string[parts.Length + 1];
        all[0] = Dir;
        Array.Copy(parts, 0, all, 1, parts.Length);
        return Path.Combine(all);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Dir))
            {
                Directory.Delete(Dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // 测试清理失败不应让测试变红。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
