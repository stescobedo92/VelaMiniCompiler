using System.Net;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

public sealed class HttpPerformanceTests
{
    [Fact]
    public async Task PublicResponsesNegotiateCompressionAndSkipPrivateRequests()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        var calls = 0;
        server.CachedGet("/public", 60, () => new string('x', 4096) + Interlocked.Increment(ref calls));
        var url = $"http://127.0.0.1:{server.Start()}/public";
        using var client = new HttpClient();
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip");
        using var encoded = await client.GetAsync(url);
        Assert.Contains("gzip", encoded.Content.Headers.ContentEncoding);
        Assert.True(encoded.Content.Headers.ContentLength < 4096);
        client.DefaultRequestHeaders.AcceptEncoding.Clear();
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip;q=0");
        Assert.EndsWith("1", await client.GetStringAsync(url), StringComparison.Ordinal);
        Assert.EndsWith("2", await client.GetStringAsync(url + "?a=1"), StringComparison.Ordinal);
        client.DefaultRequestHeaders.Add("Cookie", "session=private");
        Assert.EndsWith("3", await client.GetStringAsync(url), StringComparison.Ordinal);
        client.DefaultRequestHeaders.Clear();
        Assert.EndsWith("1", await client.GetStringAsync(url), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConcurrentRequestsHaveABoundedAdmissionLimit()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        Assert.Throws<VelaNetworkException>(() => server.SetConcurrency(0));
        server.SetConcurrency(1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.RouteAsync("GET", "/wait", async _ =>
        {
            entered.TrySetResult();
            await leave.Task;
            return VelaHttpResults.Response(200, "ok");
        });
        var url = $"http://127.0.0.1:{server.Start()}/wait";
        using var client = new HttpClient();
        var first = client.GetStringAsync(url);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var refused = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        }
        finally
        {
            leave.TrySetResult();
        }

        Assert.Equal("ok", await first);
        Assert.Equal("ok", await client.GetStringAsync(url));
    }
}
