using System.Net;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

public sealed class ResponseHeaderTests
{
    private const string Here = "app.vela:4:9";

    [Fact]
    public async Task AResponseSendsItsHeaders()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/page", static _ => Add(VelaHttpResults.Response(200, "<p>ñ</p>"),
            ("Content-Type", "text/html"), ("Cache-Control", "no-store"), ("cache-control", "max-age=60"),
            ("Set-Cookie", "a=1; HttpOnly"), ("Set-Cookie", "b=2; HttpOnly"), ("X-Empty", "")));
        server.Route("GET", "/moved", static _ => VelaHttpResults.WithHeader(VelaHttpResults.Response(302, ""), "Location", "https://example.org/a"));
        server.Route("GET", "/none", static _ => VelaHttpResults.WithHeader(VelaHttpResults.Response(204, ""), "ETag", "\"1\""));
        server.Route("POST", "/item", static _ => VelaHttpResults.WithHeader(VelaHttpResults.Created("/item/1", "{}"), "ETag", "\"1\""));
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var client = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };

        using var page = await client.GetAsync("/page");
        Assert.Equal("text/html; charset=utf-8", page.Content.Headers.ContentType?.ToString());
        Assert.Equal("max-age=60", page.Headers.CacheControl?.ToString());
        Assert.Equal(["a=1; HttpOnly", "b=2; HttpOnly"], page.Headers.GetValues("Set-Cookie"));
        Assert.Equal("<p>ñ</p>", await page.Content.ReadAsStringAsync());

        using var moved = await client.GetAsync("/moved");
        Assert.Equal((HttpStatusCode.Found, "https://example.org/a"), (moved.StatusCode, moved.Headers.Location?.OriginalString));
        using var none = await client.GetAsync("/none");
        Assert.Equal((HttpStatusCode.NoContent, "\"1\""), (none.StatusCode, none.Headers.ETag?.Tag));
        using var item = await client.PostAsync("/item", null);
        Assert.Equal(("/item/1", "\"1\""), (item.Headers.Location?.OriginalString, item.Headers.ETag?.Tag));
    }

    [Fact]
    public async Task AFilterCanAnswerWithHeaders()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/", static _ => VelaHttpResults.Response(200, "{}"));
        server.Middleware(static _ => Option.Some(VelaHttpResults.WithHeader(VelaHttpResults.Response(503, "{}"), "Retry-After", "30")));
        using var client = new HttpClient();
        using var answer = await client.GetAsync($"http://127.0.0.1:{server.Start()}/");
        Assert.Equal("30", answer.Headers.RetryAfter?.ToString());
    }

    [Fact]
    public async Task AnAnswerFromAnotherServerDoesNotSendItsHeaders()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        var received = new VelaHttpDetailedResponse(200, "{}", "Set-Cookie: secret=1\nX-A: 1\n", "https://example.org/");
        var added = VelaHttpResults.WithHeader(received, "X-A", "2");
        Assert.Equal("Set-Cookie: secret=1\nX-A: 2\n", added.Headers);
        Assert.Equal("Set-Cookie: secret=1\nX-A: 1\n", received.Headers);
        server.Route("GET", "/", _ => added);
        using var client = new HttpClient();
        using var answer = await client.GetAsync($"http://127.0.0.1:{server.Start()}/");
        Assert.False(answer.Headers.Contains("Set-Cookie"));
        Assert.Equal(["2"], answer.Headers.GetValues("X-A"));
    }

    [Theory]
    [InlineData("X-Test", "a\r\nSet-Cookie: a=1")]
    [InlineData("X-Test", "a\nb")]
    [InlineData("X-Test", "a\rb")]
    [InlineData("X-Test", "a\0b")]
    [InlineData("X-Test", "a\u007fb")]
    [InlineData("X-Test", "ñ")]
    [InlineData("X-Test\r\nSet-Cookie: a=1", "a")]
    [InlineData("X Test", "a")]
    [InlineData("X-Test:", "a")]
    [InlineData("", "a")]
    [InlineData("Content-Type", "text")]
    [InlineData("Content-Length", "1")]
    [InlineData("transfer-encoding", "chunked")]
    [InlineData("Connection", "close")]
    public void AHeaderThatCouldChangeTheMessageIsRejected(string name, string value)
    {
        var failure = Assert.Throws<VelaNetworkException>(() => VelaHttpResults.WithHeader(VelaHttpResults.Response(200, "{}"), name, value, Here));
        Assert.Equal(Here, failure.SourceLocation);
        // The text can go to a log, so it does not repeat what somebody sent.
        Assert.DoesNotContain('\n', failure.Message);
    }

    private static VelaHttpDetailedResponse Add(VelaHttpDetailedResponse response, params (string Name, string Value)[] headers) =>
        headers.Aggregate(response, static (current, header) => VelaHttpResults.WithHeader(current, header.Name, header.Value));
}
