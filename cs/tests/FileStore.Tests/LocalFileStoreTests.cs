using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FileStore.Local;
using Xunit;

namespace FileStore.Tests;

public class LocalFileStoreTests
{
    [Fact]
    public async Task FullCycle_CreateWriteReadRenameDelete()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        Assert.True(await store.MkDirAsync("笔记"));
        await store.WriteTextAsync("笔记/第一条.txt", "hello");

        Assert.Equal("hello", await store.ReadTextAsync("笔记/第一条.txt"));

        var entries = await store.ListAsync("笔记");
        var entry = Assert.Single(entries);
        Assert.Equal("第一条.txt", entry.Name);
        Assert.Equal("笔记/第一条.txt", entry.Path);
        Assert.False(entry.IsDirectory);
        Assert.Equal(5, entry.Size);

        Assert.True(await store.RenameAsync("笔记/第一条.txt", "笔记/第二条.txt"));
        Assert.False(File.Exists(temp.Combine("笔记", "第一条.txt")));
        Assert.Equal("hello", await store.ReadTextAsync("笔记/第二条.txt"));

        Assert.True(await store.DeleteAsync("笔记/第二条.txt"));
        Assert.Empty(await store.ListAsync("笔记"));

        Assert.True(await store.DeleteAsync("笔记"));
        Assert.Empty(await store.ListAsync(string.Empty));
    }

    [Fact]
    public async Task ReadText_MissingFile_ThrowsFileNotFound()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => store.ReadTextAsync("根本不存在.txt"));
    }

    [Fact]
    public async Task ChineseNames_RoundTripWithoutMojibake()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        Assert.True(await store.MkDirAsync("读书笔记/技术"));
        await store.WriteTextAsync("读书笔记/技术/《重构》摘录.md", "第一章：重构不是重写。");

        Assert.Equal("第一章：重构不是重写。", await store.ReadTextAsync("读书笔记/技术/《重构》摘录.md"));

        var list = await store.ListAsync("读书笔记/技术");
        var entry = Assert.Single(list);
        Assert.Equal("《重构》摘录.md", entry.Name);
        Assert.Equal("读书笔记/技术/《重构》摘录.md", entry.Path);

        // 磁盘上确实落了这个中文目录与文件名（不是靠编码别名糊弄过去的）。
        Assert.True(Directory.Exists(temp.Combine("读书笔记", "技术")));
        Assert.True(File.Exists(temp.Combine("读书笔记", "技术", "《重构》摘录.md")));
    }

    [Fact]
    public async Task WriteText_UsesUtf8WithoutBom()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        await store.WriteTextAsync("a.txt", "中文");

        var bytes = File.ReadAllBytes(temp.Combine("a.txt"));
        Assert.Equal(new UTF8Encoding(false).GetBytes("中文"), bytes);
        Assert.NotEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
    }

    [Fact]
    public async Task AppendText_AppendsToExistingContent()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        await store.WriteTextAsync("a.txt", "第一行\n");
        await store.AppendTextAsync("a.txt", "第二行\n");

        Assert.Equal("第一行\n第二行\n", await store.ReadTextAsync("a.txt"));
    }

    [Fact]
    public async Task AppendText_CreatesFileWhenMissing()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        await store.AppendTextAsync("新建.txt", "内容");

        Assert.Equal("内容", await store.ReadTextAsync("新建.txt"));
    }

    [Fact]
    public async Task Delete_Missing_ReturnsFalse()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        Assert.False(await store.DeleteAsync("没有这个.txt"));
        Assert.False(await store.DeleteAsync(string.Empty));
    }

    [Fact]
    public async Task Rename_Missing_ReturnsFalse()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        Assert.False(await store.RenameAsync("没有这个.txt", "目标.txt"));
    }

    [Fact]
    public async Task Rename_OverwritesExistingTarget()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        await store.WriteTextAsync("源.txt", "source");
        await store.WriteTextAsync("目标.txt", "target");

        Assert.True(await store.RenameAsync("源.txt", "目标.txt"));
        Assert.Equal("source", await store.ReadTextAsync("目标.txt"));
        Assert.False(File.Exists(temp.Combine("源.txt")));
    }

    [Fact]
    public async Task MkDir_Twice_IsIdempotent()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        Assert.True(await store.MkDirAsync("层一/层二"));
        Assert.True(await store.MkDirAsync("层一/层二"));
        Assert.True(Directory.Exists(temp.Combine("层一", "层二")));
    }

    [Fact]
    public async Task List_DirectoriesBeforeFiles_WithRelativePaths()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        await store.MkDirAsync("z目录");
        await store.WriteTextAsync("a文件.txt", "x");

        var entries = await store.ListAsync(string.Empty);

        Assert.Equal(2, entries.Count);
        Assert.Equal("z目录", entries[0].Name);
        Assert.True(entries[0].IsDirectory);
        Assert.Equal(0, entries[0].Size);
        Assert.Equal("a文件.txt", entries[1].Name);
        Assert.False(entries[1].IsDirectory);
        Assert.Equal("a文件.txt", entries[1].Path);
    }

    [Fact]
    public async Task PathTraversal_IsRejected()
    {
        using var temp = new TempRoot();
        IFileStore store = new LocalFileStore(temp.Dir);

        await Assert.ThrowsAsync<ArgumentException>(() => store.ReadTextAsync("../越界.txt"));
    }

    [Fact]
    public void Factory_CreateLocal_ReturnsLocalBackend()
    {
        using var temp = new TempRoot();
        IFileStoreFactory factory = new FileStoreFactory();

        var store = factory.CreateLocal(temp.Dir);

        Assert.IsType<LocalFileStore>(store);
        Assert.Equal(Path.GetFullPath(temp.Dir), store.Root);
    }

    [Fact]
    public void Factory_CreateWebDav_ReturnsWebDavBackend()
    {
        IFileStoreFactory factory = new FileStoreFactory();

        var store = factory.CreateWebDav("http://127.0.0.1:8080/dav/", "user", "pass", "笔记");

        Assert.IsType<WebDav.WebDavFileStore>(store);
        Assert.Equal("http://127.0.0.1:8080/dav/笔记", store.Root);
    }
}
