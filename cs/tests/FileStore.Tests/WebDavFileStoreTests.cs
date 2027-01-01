using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FileStore.WebDav;
using Xunit;

namespace FileStore.Tests;

/// <summary>远端后端全部用假传输层驱动，不连任何真实服务器。</summary>
public class WebDavFileStoreTests
{
    private const string BaseUrl = "http://127.0.0.1:8080/dav/";
    private const string RootPath = "笔记";

    private const string RootUrl = "http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0/";
    private const string FileUrl = "http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0/a.txt";
    private const string ChineseDirUrl = "http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0/%E4%B8%AD%E6%96%87%E7%9B%AE%E5%BD%95/";
    private const string ChineseFileUrl = "http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0/%E4%B8%AD%E6%96%87%E7%9B%AE%E5%BD%95/%E7%AC%AC%E4%B8%80%E6%9D%A1.txt";

    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    [Fact]
    public async Task ListAsync_RequestUrl_HasPercentEncodedChineseAndPlainSlashes()
    {
        var fake = new FakeWebDavTransport()
            .Setup(WebDavVerb.List, ChineseDirUrl, new WebDavResponse(207, children: Array.Empty<WebDavChild>()));
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        await store.ListAsync("中文目录");

        var request = fake.Single(WebDavVerb.List);
        Assert.Equal(ChineseDirUrl, request.Url);
        Assert.DoesNotContain("中文", request.Url);
        Assert.DoesNotContain("%2F", request.Url, StringComparison.OrdinalIgnoreCase);
        // 主机 http:// 的 2 个斜杠、/dav/ 的 2 个、笔记/中文目录 之间的 2 个，共 6 个。
        Assert.Equal(6, request.Url.Count(c => c == '/'));
    }

    [Fact]
    public async Task WriteTextAsync_PutsUtf8BodyToEncodedUrl()
    {
        var fake = new FakeWebDavTransport().Setup(WebDavVerb.Put, FileUrl, 201);
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        await store.WriteTextAsync("a.txt", "你好，世界");

        var request = fake.Single(WebDavVerb.Put);
        Assert.Equal(FileUrl, request.Url);
        Assert.Equal(Utf8.GetBytes("你好，世界"), request.Body);
        Assert.NotEqual(new byte[] { 0xEF, 0xBB, 0xBF }, request.Body!.Take(3).ToArray());
    }

    [Fact]
    public async Task WriteTextAsync_ChinesePath_UsesEncodedUrl()
    {
        var fake = new FakeWebDavTransport().Setup(WebDavVerb.Put, ChineseFileUrl, 201);
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        await store.WriteTextAsync("中文目录/第一条.txt", "内容");

        Assert.Equal(ChineseFileUrl, fake.Single(WebDavVerb.Put).Url);
    }

    [Fact]
    public async Task ReadTextAsync_DecodesUtf8Body()
    {
        var fake = new FakeWebDavTransport().SetupText(FileUrl, "第一行\n第二行");
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        var text = await store.ReadTextAsync("a.txt");

        Assert.Equal("第一行\n第二行", text);
        Assert.Equal(FileUrl, fake.Single(WebDavVerb.Get).Url);
    }

    [Fact]
    public async Task ReadTextAsync_404_ThrowsFileNotFound()
    {
        var fake = new FakeWebDavTransport(); // 默认响应 404
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        await Assert.ThrowsAsync<FileNotFoundException>(() => store.ReadTextAsync("不存在.txt"));
    }

    [Fact]
    public async Task ReadTextAsync_500_ThrowsWebDavStoreException()
    {
        var fake = new FakeWebDavTransport().Setup(WebDavVerb.Get, FileUrl, 500);
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        var ex = await Assert.ThrowsAsync<WebDavStoreException>(() => store.ReadTextAsync("a.txt"));
        Assert.Equal(500, ex.StatusCode);
    }

    [Fact]
    public async Task AppendTextAsync_SendsOriginalPlusAppended()
    {
        var fake = new FakeWebDavTransport()
            .SetupText(FileUrl, "原文")
            .Setup(WebDavVerb.Put, FileUrl, 201);
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        await store.AppendTextAsync("a.txt", "追加内容");

        // 远端没有原生 append：必须「读 → 拼 → 覆盖写」，请求体是全文。
        var put = fake.Single(WebDavVerb.Put);
        Assert.Equal(Utf8.GetBytes("原文追加内容"), put.Body);
        Assert.Equal(FileUrl, put.Url);
    }

    [Fact]
    public async Task AppendTextAsync_MissingFile_StartsFromEmpty()
    {
        var fake = new FakeWebDavTransport().Setup(WebDavVerb.Put, FileUrl, 201); // GET 走默认 404
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        await store.AppendTextAsync("a.txt", "只有追加段");

        Assert.Equal(Utf8.GetBytes("只有追加段"), fake.Single(WebDavVerb.Put).Body);
    }

    [Fact]
    public async Task DeleteAsync_404_ReturnsFalse()
    {
        var fake = new FakeWebDavTransport();
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        Assert.False(await store.DeleteAsync("不存在.txt"));
    }

    [Fact]
    public async Task DeleteAsync_Success_ReturnsTrue()
    {
        var fake = new FakeWebDavTransport().Setup(WebDavVerb.Delete, FileUrl, 204);
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        Assert.True(await store.DeleteAsync("a.txt"));
        Assert.Equal(FileUrl, fake.Single(WebDavVerb.Delete).Url);
    }

    [Fact]
    public async Task RenameAsync_SendsMoveWithEncodedDestination()
    {
        var destination = "http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0/%E6%96%B0%E5%90%8D%E5%AD%97.txt";
        var fake = new FakeWebDavTransport().Setup(WebDavVerb.Move, FileUrl, 201);
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        Assert.True(await store.RenameAsync("a.txt", "新名字.txt"));

        var move = fake.Single(WebDavVerb.Move);
        Assert.Equal(FileUrl, move.Url);
        Assert.Equal(destination, move.DestinationUrl);
        Assert.DoesNotContain("%2F", move.DestinationUrl!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RenameAsync_404_ReturnsFalse()
    {
        var fake = new FakeWebDavTransport();
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        Assert.False(await store.RenameAsync("不存在.txt", "目标.txt"));
    }

    [Fact]
    public async Task MkDirAsync_MapsStatusCodes()
    {
        var created = new FakeWebDavTransport().Setup(WebDavVerb.MkCol, ChineseDirUrl, 201);
        Assert.True(await new WebDavFileStore(created, BaseUrl, RootPath).MkDirAsync("中文目录"));
        Assert.Equal(ChineseDirUrl, created.Single(WebDavVerb.MkCol).Url);

        var exists = new FakeWebDavTransport().Setup(WebDavVerb.MkCol, ChineseDirUrl, 405);
        Assert.True(await new WebDavFileStore(exists, BaseUrl, RootPath).MkDirAsync("中文目录"));

        var noParent = new FakeWebDavTransport().Setup(WebDavVerb.MkCol, ChineseDirUrl, 409);
        Assert.False(await new WebDavFileStore(noParent, BaseUrl, RootPath).MkDirAsync("中文目录"));
    }

    [Fact]
    public async Task ListAsync_MapsChildrenToEntries_AndSkipsSelf()
    {
        var modified = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var children = new[]
        {
            new WebDavChild("笔记", true, 0, modified),       // 列出根时，目录自身的 PROPFIND 回显，应被过滤
            new WebDavChild("b.txt", false, 12, modified),
            new WebDavChild("子目录", true, 0, modified),
        };

        var fake = new FakeWebDavTransport().Setup(WebDavVerb.List, RootUrl, new WebDavResponse(207, children: children));
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        var entries = await store.ListAsync(string.Empty);

        Assert.Equal(2, entries.Count);
        Assert.Equal("子目录", entries[0].Name);          // 目录排前面
        Assert.True(entries[0].IsDirectory);
        Assert.Equal("子目录", entries[0].Path);
        Assert.Equal("b.txt", entries[1].Name);
        Assert.Equal("b.txt", entries[1].Path);
        Assert.Equal(12, entries[1].Size);
        Assert.Equal(modified, entries[1].Modified);
    }

    [Fact]
    public async Task ListAsync_404_ThrowsDirectoryNotFound()
    {
        var store = new WebDavFileStore(new FakeWebDavTransport(), BaseUrl, RootPath);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => store.ListAsync("不存在"));
    }

    [Fact]
    public async Task ListAsync_RootPath_RequestsBaseUrlWithRootAndSlash()
    {
        var fake = new FakeWebDavTransport().Setup(WebDavVerb.List, RootUrl, new WebDavResponse(207, children: Array.Empty<WebDavChild>()));
        var store = new WebDavFileStore(fake, BaseUrl, RootPath);

        Assert.Empty(await store.ListAsync(string.Empty));
        Assert.Equal(RootUrl, fake.Single(WebDavVerb.List).Url);
        Assert.Equal("http://127.0.0.1:8080/dav/笔记", store.Root);
    }

    [Fact]
    public async Task PathTraversal_IsRejected()
    {
        var store = new WebDavFileStore(new FakeWebDavTransport(), BaseUrl, RootPath);

        await Assert.ThrowsAsync<ArgumentException>(() => store.ReadTextAsync("../../etc/passwd"));
    }
}
