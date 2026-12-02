using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FileStore.WebDav;
using Xunit;

namespace FileStore.Tests;

/// <summary>
/// 2026-11-30 回归测试：LIST 超时后传输层必须重建底层 client。
///
/// 背景（PC 端实测）：今天给 <see cref="WebDavClientTransport"/> 加的超时保护在超时分支里
/// 调 <c>timeoutCancel.Cancel()</c>，会把 WebDAVClient 内部 HttpClient 打到「已取消」状态，
/// 之后所有请求（GET/PUT/MKCOL/再 LIST）都直接抛 <c>TaskCanceledException</c>，
/// 持续数分钟 —— 表现就是「今日日记：打开失败」。
///
/// 本测试用「accept 但不回话」的假 TCP 服务器制造超时：
///   · 第一次：等满超时上限 → 504
///   · 第二次：修复后仍会「重新发请求并等满超时」→ 504；
///             未修复时会被上次取消污染 → 立即抛 TaskCanceledException（耗时 &lt; 100ms）。
/// </summary>
public class WebDavClientTransportTimeoutTests
{
    [Fact]
    public async Task List_AfterTimeout_RebuildsClient_SecondCallStillTimesOut()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // 假服务器：accept 连接，但既不读也不写也不关 —— 模拟「不回话的目录」
        var acceptor = Task.Run(() =>
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { return; }
                // 保留连接，5 分钟后兜底关闭（测试结束前不影响）
                _ = Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ =>
                {
                    try { client.Close(); } catch { }
                });
            }
        });

        try
        {
            var baseUrl = "http://127.0.0.1:" + port + "/";
            var timeout = TimeSpan.FromMilliseconds(800);
            using var transport = new WebDavClientTransport(baseUrl, "user", "pass", timeout);

            var sw1 = Stopwatch.StartNew();
            WebDavResponse first = await transport.SendAsync(
                new WebDavRequest(WebDavVerb.List, baseUrl + "dav/notes/"));
            sw1.Stop();

            Assert.Equal(504, first.StatusCode);
            Assert.True(sw1.ElapsedMilliseconds >= 500,
                "第一次应等满超时上限，实测 " + sw1.ElapsedMilliseconds + "ms");

            var sw2 = Stopwatch.StartNew();
            WebDavResponse second = null;
            Exception secondEx = null;
            try
            {
                second = await transport.SendAsync(new WebDavRequest(WebDavVerb.List, baseUrl + "dav/notes/"));
            }
            catch (Exception ex)
            {
                secondEx = ex;
            }
            sw2.Stop();

            Assert.Null(secondEx); // 未修复时这里是 TaskCanceledException
            Assert.NotNull(second);
            Assert.Equal(504, second.StatusCode);
            Assert.True(sw2.ElapsedMilliseconds >= 500,
                "第二次应重新发请求并等满超时，实测 " + sw2.ElapsedMilliseconds
                + "ms（< 500ms 说明 client 被上一次取消污染了）");
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }
}
