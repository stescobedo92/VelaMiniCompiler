using System.Net;
using System.Net.Sockets;
using System.Text;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>Each expected failure of the HTTP module is a failure that a Vela program can catch, with its line.</summary>
public sealed class HttpFailureTests
{
    private const string Here = "app.vela:4:9";

    [Fact]
    public async Task ABusyPortIsANetworkFailure()
    {
        await using var first = HttpServer.Create("127.0.0.1", 0);
        var port = first.Start();
        await using var second = HttpServer.Create("127.0.0.1", port);

        Check(Assert.Throws<VelaNetworkException>(() => second.At(Here).Start()), "address already in use");
        await first.DisposeAsync();
        Assert.Equal(port, second.Start());
    }

    [Theory]
    [InlineData("not-an-address", "")]
    [InlineData("127.0.0.1", "missing.pfx")]
    [InlineData("127.0.0.1", "broken.pfx")]
    public async Task AServerThatCannotStartIsANetworkFailure(string host, string certificate)
    {
        await using var server = HttpServer.Create(host, 0);
        var folder = Directory.CreateTempSubdirectory();
        if (certificate.Length > 0)
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "broken.pfx"), "text");
            server.UseTls(Path.Combine(folder.FullName, certificate), "secret");
        }

        Check(Assert.Throws<VelaNetworkException>(() => server.At(Here).Start()));
        folder.Delete(recursive: true);
    }

    [Fact]
    public async Task AMistakeInTheConfigurationIsANetworkFailure()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/taken", static _ => VelaHttpResults.Response(200, "{}"));
        Action<HttpServer>[] mistakes =
        [
            static s => s.Route("GET", "/taken", static _ => VelaHttpResults.Response(200, "{}")),
            static s => s.Route("TRACE", "/a", static _ => VelaHttpResults.Response(200, "{}")),
            static s => s.Route("GET", "a", static _ => VelaHttpResults.Response(200, "{}")),
            static s => s.Route("GET", "/{a", static _ => VelaHttpResults.Response(200, "{}")),
            static s => s.Route("GET", "/{a?}", static _ => VelaHttpResults.Response(200, "{}")),
            static s => s.Get("/taken", static () => ""),
            static s => s.Get("", static () => ""),
            static s => s.UseJwt("", "app", new string('k', 40)),
            static s => s.UseJwt("app", "app", "short"),
            static s => s.UseJwtKeys("app", "app", static () => "no-secret"),
            static s => s.AllowOrigin("https://example.org/"),
            static s => s.LimitRequests(0, 1),
            static s => s.UseTls("", ""),
            static s => s.WebSocket("chat", static text => text),
            static s => s.UseSwagger("", "v1", ""),
            static s => s.DescribeRoute("", "/taken", "", "", "", "", "", false),
            static s => s.DescribeQueryInt("GET", "/taken", "page", 1, 2, 1),
            static s => s.MountGraphql("", new VelaGraphqlSchema())
        ];
        foreach (var mistake in mistakes)
        {
            Check(Assert.Throws<VelaNetworkException>(() => mistake(server.At(Here))));
        }

        server.Start();
        Check(Assert.Throws<VelaNetworkException>(() => server.At(Here).UseLogging()), "before starting it");
    }

    [Fact]
    public void ARouteThatNeedsAUserNeedsKeys()
    {
        var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/admin", static _ => VelaHttpResults.Response(200, "{}"), VelaRouteAccess.For("admin"));
        Check(Assert.Throws<VelaNetworkException>(() => server.At(Here).Start()));
        Check(Assert.Throws<VelaNetworkException>(() => server.IssueToken("ana", [], 5, sourceLocation: Here)));
        server.UseJwt("app", "app", new string('k', 40));
        Check(Assert.Throws<VelaNetworkException>(() => server.IssueToken("ana", [], 0, sourceLocation: Here)));
        Check(Assert.Throws<VelaNetworkException>(() => server.IssueToken("", [], 5, sourceLocation: Here)));
    }

    [Fact]
    public void AGraphqlSchemaWithAMistakeIsANetworkFailure()
    {
        var schema = VelaGraphql.CreateSchema();
        Check(Assert.Throws<VelaNetworkException>(() => schema.At(Here).Limit(0, 1, 1)));
        Check(Assert.Throws<VelaNetworkException>(() => schema.At(Here).Query("", static () => "1")));
        Check(Assert.Throws<VelaNetworkException>(() => schema.At(Here).Sdl()), "at least one query");
        var server = HttpServer.Create("127.0.0.1", 0);
        server.MountGraphql("/graphql", VelaGraphql.CreateSchema());
        Check(Assert.Throws<VelaNetworkException>(() => server.At(Here).Start()), "at least one query");
    }

    [Theory]
    [InlineData("http://127.0.0.1:18190/")]
    [InlineData("http://name.invalid/")]
    [InlineData("ftp://127.0.0.1/")]
    [InlineData("not an address")]
    [InlineData("")]
    public void ARequestThatCannotBeSentIsANetworkFailure(string url)
    {
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Get(url, 20_000, Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Post(url, "{}", "application/json", 20_000, Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("GET", url, null, "", 20_000, 0, Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.OpenStream(url, "", 20_000, 0, Here)));
    }

    [Fact]
    public void AMistakeInARequestIsANetworkFailure()
    {
        const string url = "http://127.0.0.1:18190/";
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("FETCH", url, null, "", 100, 0, Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("GET", url, null, "no colon", 100, 0, Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("GET", url, null, "", 0, 0, Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("GET", url, null, "", 100, 99, Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttp.ClientGet("127.0.0.1", 18190, "/", Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttp.ClientPost("127.0.0.1", 18190, "/", "", Here)));
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttp.ClientGet("127.0.0.1", 99_999, "/", Here)));
    }

    [Fact]
    public async Task ATimeoutTellsHowLongItWaited()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/";
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Get(url, 150, Here)), "150 ms");
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.OpenStream(url, "", 150, 0, Here)), "150 ms");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task AnAnswerWithAnErrorAndAClosedStreamAreNetworkFailures()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("POST", "/", static _ => VelaHttpResults.Response(409, "{}"));
        server.Route("GET", "/", static _ => VelaHttpResults.Response(200, "{}"));
        var port = server.Start();
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Post($"http://127.0.0.1:{port}/", "{}", sourceLocation: Here)), "409");
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttp.ClientGet("127.0.0.1", port, "/missing", Here)), "404");

        var stream = VelaHttpClient.OpenStream($"http://127.0.0.1:{port}/", "");
        Check(Assert.Throws<VelaNetworkException>(() => stream.ReadText(0, Here)));
        Assert.Equal("{}", stream.ReadText(10, Here));
        stream.Dispose();
        Check(Assert.Throws<VelaNetworkException>(() => stream.ReadText(10, Here)), "closed");
    }

    [Fact]
    public async Task ABrokenAnswerIsANetworkFailure()
    {
        using var broken = new TcpListener(IPAddress.Loopback, 0);
        broken.Start();
        var answer = AnswerAsync();
        Check(Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Get($"http://127.0.0.1:{((IPEndPoint)broken.LocalEndpoint).Port}/", 20_000, Here)));
        await answer;

        async Task AnswerAsync()
        {
            using var client = await broken.AcceptTcpClientAsync();
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nshort"));
        }
    }

    [Theory]
    [InlineData(199, "")]
    [InlineData(600, "")]
    [InlineData(201, "//example.org")]
    [InlineData(201, "/bad\r\nX-Test: value")]
    public void AnInvalidResponseIsANetworkFailure(int status, string path) =>
        Check(Assert.Throws<VelaNetworkException>(() => path.Length == 0
            ? VelaHttpResults.Response(status, "{}", Here) : VelaHttpResults.Created(path, "{}", Here)));

    [Fact]
    public async Task AClientThatLeavesIsNotAnErrorOfTheHandler()
    {
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.RouteAsync("GET", "/slow", async request =>
        {
            started.SetResult();
            try
            {
                await VelaConcurrency.SleepAsync(60_000, request.Cancellation, Here);
                return VelaHttpResults.Response(200, "{}");
            }
            catch (VelaCancellationException)
            {
                ended.SetResult(true);
                throw;
            }
        });
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        using var leave = new CancellationTokenSource();
        var answer = client.GetAsync("/slow", leave.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await leave.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        Assert.True(await ended.Task.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    private static void Check(VelaNetworkException failure, string text = "")
    {
        Assert.Equal(Here, failure.SourceLocation);
        Assert.EndsWith($"({Here})", failure.Message, StringComparison.Ordinal);
        Assert.Contains(text, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter '", failure.Message, StringComparison.Ordinal);
    }
}
