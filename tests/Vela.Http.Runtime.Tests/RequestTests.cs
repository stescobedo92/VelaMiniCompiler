using System.Net;
using System.Text;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>What a handler reads of a request, and what its client receives.</summary>
public sealed class RequestTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(250)]
    [InlineData(3000)]
    public async Task ASimpleRouteIsFoundWhateverItsLength(int length)
    {
        var path = "/" + new string('a', length);
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Get(path, static () => "found");
        using var client = Connect(server.Start());

        Assert.Equal("found", await client.GetStringAsync(path));
        Assert.Equal("found", await client.GetStringAsync(path + "//"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path + "b")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path + "/b")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(path, null)).StatusCode);
    }

    [Fact]
    public async Task TheRootIsARoute()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Get("/", static () => "root");
        using var client = Connect(server.Start());

        Assert.Equal("root", await client.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/other")).StatusCode);
    }

    [Fact]
    public async Task ARequestKeepsItsValuesAfterTheAnswer()
    {
        var requests = new List<VelaHttpRequest>();
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("POST", "/orders/{Id}/{name}", request =>
        {
            requests.Add(request);
            return VelaHttpResults.Response(200, "");
        });
        using var client = Connect(server.Start());

        // The second request uses the memory of the first one in the server.
        foreach (var id in (string[])["1", "2"])
        {
            using var content = new StringContent("body " + id);
            content.Headers.Add("X-Id", ["a" + id, "b" + id]);
            using var response = await client.PostAsync($"/orders/{id}/a%20b?q={id}&Q=x%26y&empty=&n=7", content);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(2, requests.Count);
        for (var index = 0; index < 2; index++)
        {
            var (request, id) = (requests[index], index == 0 ? "1" : "2");
            Assert.Equal(("body " + id, "POST", $"/orders/{id}/a b"), (request.Body, request.Method, request.Path));
            Assert.Equal((id, "a b", ""), (request.Param("id"), request.Param("NAME"), request.Param("other")));
            Assert.Equal((id + ",x&y", "", ""), (request.Query("q"), request.Query("empty"), request.Query("other")));
            Assert.Equal(($"a{id}, b{id}", ""), (request.Header("x-id").Replace(",b", ", b", StringComparison.Ordinal), request.Header("X-Other")));
            Assert.Equal((7, false), (request.QueryInt("n").Value, request.QueryInt("q").HasValue));
            Assert.Equal(("", "", false), (request.Subject, request.Claim("sub"), request.HasRole("admin")));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("ñ€😀")]
    [InlineData("\uD800 alone")]
    public async Task TheLengthOfAnAnswerIsTheOneOfItsBytes(string text)
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Get("/text", () => text);
        server.Route("GET", "/response", _ => VelaHttpResults.Response(200, text));
        using var client = Connect(server.Start());

        foreach (var path in (string[])["/text", "/response"])
        {
            using var response = await client.GetAsync(path);
            var body = await response.Content.ReadAsByteArrayAsync();

            Assert.Equal(Encoding.UTF8.GetBytes(text), body);
            Assert.Equal(body.Length, response.Content.Headers.ContentLength);
            Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        }
    }

    [Fact]
    public async Task ALargeAnswerArrivesComplete()
    {
        var text = string.Concat(Enumerable.Repeat("0123456789ñ", 400_000));
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Get("/large", () => text);
        using var client = Connect(server.Start());

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.GetStringAsync("/large")));

        Assert.All(answers, answer => Assert.True(answer == text));
    }

    [Theory]
    [InlineData("text/html", "text/html; charset=utf-8")]
    [InlineData("text/plain; charset=latin1", "text/plain; charset=utf-8")]
    public async Task TheCharsetOfAnAnswerIsAlwaysUtf8(string type, string expected)
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/page", _ => VelaHttpResults.WithHeader(VelaHttpResults.Response(200, "ñ"), "Content-Type", type));
        using var client = Connect(server.Start());

        using var response = await client.GetAsync("/page");

        Assert.Equal(expected, response.Content.Headers.ContentType?.ToString());
        Assert.Equal("ñ"u8.ToArray(), await response.Content.ReadAsByteArrayAsync());
    }

    private static HttpClient Connect(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
}
