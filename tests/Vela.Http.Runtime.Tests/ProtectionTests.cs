using System.Net;
using System.Security.Cryptography;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>Limits for each client, servers behind a proxy, and the headers that protect a browser.</summary>
public sealed class ProtectionTests
{
    [Fact]
    public async Task ARefusedClientLearnsWhenToTryAgain()
    {
        await using var server = Create();
        server.LimitRequests(1, 60);
        using var client = Start(server);
        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a"));

        using var refused = await client.GetAsync("/a");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal("{\"error\":\"too_many_requests\"}", await refused.Content.ReadAsStringAsync());
        Assert.Equal("nosniff", Assert.Single(refused.Headers.GetValues("X-Content-Type-Options")));
    }

    [Theory]
    [InlineData("/login")]
    [InlineData("/LOGIN")]
    [InlineData("/login/")]
    [InlineData("/%6Cogin")]
    [InlineData("/login?user=ana")]
    [InlineData("/login/again")]
    public async Task APathCanHaveAStricterLimit(string second)
    {
        await using var server = Create();
        server.LimitRequests(4, 60);
        server.LimitRequests(1, 60, "/login");
        using var client = Start(server);

        Assert.Equal(HttpStatusCode.OK, await Get(client, "/login"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, second));
        Assert.Equal(HttpStatusCode.OK, await Get(client, "/logins"));
        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a"));
    }

    [Fact]
    public async Task ALaterLimitReplacesTheOneOfTheSamePath()
    {
        await using var server = Create();
        server.LimitRequests(1, 60, "/a");
        server.LimitRequests(2, 60, "/A");
        using var client = Start(server);

        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a"));
        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, "/a"));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("/")]
    [InlineData("/login/")]
    [InlineData("/users/{id}")]
    [InlineData("/login?a=1")]
    [InlineData("")]
    public async Task ALimitNeedsAPathWithoutVariables(string path)
    {
        await using var server = Create();
        Assert.Throws<VelaNetworkException>(() => server.LimitRequests(1, 60, path));
    }

    [Fact]
    public async Task EachClientOfATrustedProxyHasItsOwnLimit()
    {
        await using var server = Create();
        server.LimitRequests(1, 60);
        server.TrustProxy("127.0.0.1");
        using var client = Start(server);

        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a", "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a", "203.0.113.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, "/a", "203.0.113.1"));

        // The proxy adds the last address. A client can write the others.
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, "/a", "198.51.100.9, 203.0.113.2"));

        // One home or company receives a complete /64 network.
        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a", "2001:db8:1:1::1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, "/a", "2001:db8:1:1:ffff::2"));
        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a", "2001:db8:1:2::1"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("10.0.0.0/8")]
    public async Task AClientCannotChooseItsAddress(string? proxy)
    {
        await using var server = Create();
        server.LimitRequests(1, 60);
        if (proxy is not null)
        {
            server.TrustProxy(proxy);
        }

        using var client = Start(server);

        Assert.Equal(HttpStatusCode.OK, await Get(client, "/a", "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, "/a", "203.0.113.2"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("proxy.example")]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    public async Task AProxyIsAnAddressOrANetwork(string proxy)
    {
        await using var server = Create();
        Assert.Throws<VelaNetworkException>(() => server.TrustProxy(proxy));
    }

    [Fact]
    public async Task TheSystemThatChecksTheServerNeedsNoToken()
    {
        await using var server = Create();
        server.UseJwt("issuer", "audience", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        server.Health(() => true);
        using var client = Start(server);

        Assert.Equal(HttpStatusCode.NoContent, await Get(client, "/health/live"));
        Assert.Equal(HttpStatusCode.NoContent, await Get(client, "/health/ready"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(client, "/a"));
    }

    [Theory]
    [InlineData("/a", "default-src 'none'; frame-ancestors 'none'")]
    [InlineData("/missing", "default-src 'none'; frame-ancestors 'none'")]
    [InlineData("/fails", "default-src 'none'; frame-ancestors 'none'")]
    [InlineData("/page", "default-src 'self'")]
    public async Task ProtectionHeadersGoInEveryAnswerThatDoesNotChooseThem(string path, string policy)
    {
        await using var server = Create();
        server.UseSecurityHeaders();
        server.TrustProxy("127.0.0.1");
        server.Route("GET", "/fails", static _ => throw new InvalidOperationException());
        server.Route("GET", "/page", static _ => VelaHttpResults.WithHeader(VelaHttpResults.Response(200, "<p>"), "Content-Security-Policy", "default-src 'self'"));
        using var client = Start(server);

        using var plain = await client.GetAsync(path);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-For", "203.0.113.1");
        using var encrypted = await client.SendAsync(request);

        Assert.Equal(policy, Assert.Single(plain.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("no-referrer", Assert.Single(plain.Headers.GetValues("Referrer-Policy")));
        Assert.False(plain.Headers.Contains("Strict-Transport-Security"));
        Assert.Equal("max-age=31536000", Assert.Single(encrypted.Headers.GetValues("Strict-Transport-Security")));
    }

    private static HttpServer Create()
    {
        var server = HttpServer.Create("127.0.0.1", 0);
        foreach (var path in (string[])["/a", "/login", "/logins", "/login/again"])
        {
            server.Route("GET", path, static _ => VelaHttpResults.Response(200, "{}"));
        }

        return server;
    }

    private static async Task<HttpStatusCode> Get(HttpClient client, string path, string? forwarded = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (forwarded is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwarded);
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private static HttpClient Start(HttpServer server) =>
        new() { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}"), Timeout = TimeSpan.FromSeconds(10) };
}
