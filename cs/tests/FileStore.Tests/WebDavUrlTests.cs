using System;
using FileStore.WebDav;
using Xunit;

namespace FileStore.Tests;

public class WebDavUrlTests
{
    private const string BaseUrl = "http://127.0.0.1:8080/dav/";

    [Fact]
    public void Build_EncodesChinese_ButKeepsSlashSeparators()
    {
        var url = WebDavUrl.Build(BaseUrl, "笔记", "中文目录/第一条.txt");

        Assert.Equal(
            "http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0/%E4%B8%AD%E6%96%87%E7%9B%AE%E5%BD%95/%E7%AC%AC%E4%B8%80%E6%9D%A1.txt",
            url);

        // 中文一定已百分号编码，且分隔符一个都没被编码成 %2F。
        Assert.DoesNotContain("中文", url);
        Assert.Contains("%E4%B8%AD%E6%96%87", url);
        Assert.DoesNotContain("%2F", url, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("%2f", url);
    }

    [Fact]
    public void Build_EscapesSpacesAndSpecialCharacters()
    {
        var url = WebDavUrl.Build(BaseUrl, string.Empty, "我的 笔记#1.txt");

        Assert.Equal("http://127.0.0.1:8080/dav/%E6%88%91%E7%9A%84%20%E7%AC%94%E8%AE%B0%231.txt", url);
        Assert.DoesNotContain(" ", url);
        Assert.DoesNotContain("%2F", url, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_RootCollection_IsBaseUrlWithTrailingSlash()
    {
        Assert.Equal("http://127.0.0.1:8080/dav/", WebDavUrl.Build(BaseUrl, string.Empty, string.Empty, isCollection: true));
        Assert.Equal("http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0/", WebDavUrl.Build(BaseUrl, "笔记", string.Empty, isCollection: true));
        Assert.Equal("http://127.0.0.1:8080/dav/%E7%AC%94%E8%AE%B0", WebDavUrl.Build(BaseUrl, "笔记", string.Empty));
    }

    [Fact]
    public void Build_RejectsEscapingTheRoot()
    {
        Assert.Throws<ArgumentException>(() => WebDavUrl.Build(BaseUrl, "笔记", "../../etc/passwd"));
    }
}
