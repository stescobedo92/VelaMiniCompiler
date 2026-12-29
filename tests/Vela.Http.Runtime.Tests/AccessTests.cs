using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>Checks who can call a route, and how the keys of the tokens change while a server runs.</summary>
[Collection(nameof(AccessTests))]
public sealed class AccessTests
{
    private static string Secret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static HttpClient Start(HttpServer server) => new() { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };

    private static async Task<(HttpStatusCode Status, string Body)> Get(HttpClient client, string path, string token = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = token.Length > 0 ? new AuthenticationHeaderValue("Bearer", token) : null;
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static VelaVector<string> Roles(params string[] roles) => new(roles);

    [Fact]
    public async Task APolicyDecidesWithTheUserAndTheResource()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.UseJwt("issuer", "api", Secret());
        var calls = 0;
        VelaHttpDetailedResponse Read(VelaHttpRequest request)
        {
            calls++;
            return VelaHttpResults.Response(200, request.Claim("company") + "|" + request.Claim("missing"));
        }

        var owner = VelaRouteAccess.Policy(static request => request.Param("owner") == request.Subject || request.HasRole("admin"));
        var company = VelaRouteAccess.PolicyAsync(static async request =>
        {
            await Task.Yield();
            return request.Claim("company") == "vela";
        });
        server.Route("GET", "/files/{owner}", Read, VelaRouteAccess.For(null, owner, company));
        server.Route("GET", "/audit/{owner}", Read, VelaRouteAccess.For("auditor", owner));
        server.Route("GET", "/broken", Read, VelaRouteAccess.For(null, VelaRouteAccess.Policy(static _ => throw new InvalidOperationException("secret"))));
        server.Route("GET", "/login", static request => VelaHttpResults.Response(200, "for " + request.Subject), VelaRouteAccess.Anonymous);
        using var client = Start(server);

        string Token(string subject, string claim, params string[] roles)
        {
            var claims = new VelaHashMap<string, string>();
            claims.Set("company", claim);
            return server.IssueToken(subject, Roles(roles), 5, claims);
        }

        Assert.Equal((HttpStatusCode.OK, "for "), await Get(client, "/login"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, "/files/ada")).Status);
        Assert.Equal((HttpStatusCode.Forbidden, """{"error":"forbidden"}"""), await Get(client, "/files/ada", Token("bob", "vela")));
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, "/files/ada", Token("ada", "other"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, "/audit/ada", Token("ada", "vela"))).Status);
        Assert.Equal((HttpStatusCode.InternalServerError, """{"error":"internal_error"}"""), await Get(client, "/broken", Token("ada", "vela")));
        Assert.Equal(0, calls);
        Assert.Equal((HttpStatusCode.OK, "vela|"), await Get(client, "/files/ada", Token("ada", "vela")));
        Assert.Equal((HttpStatusCode.OK, "vela|"), await Get(client, "/files/ada", Token("root", "vela", "reader", "admin")));
        Assert.Equal((HttpStatusCode.OK, "vela|"), await Get(client, "/audit/ada", Token("ada", "vela", "auditor")));
    }

    [Fact]
    public async Task APolicyNeedsAuthentication()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/x", static _ => VelaHttpResults.Response(200, "{}"), VelaRouteAccess.For(null, VelaRouteAccess.Policy(static _ => true)));
        Assert.Throws<VelaNetworkException>(() => server.Start());
        Assert.Throws<VelaNetworkException>(() => server.IssueToken("ada", Roles(), 5));
    }

    [Fact]
    public async Task KeysAreReplacedWithoutARestart()
    {
        var (first, second) = ("k1:" + Secret(), "k2:" + Secret());
        var (keys, reads, clock) = (first, 0, new Clock());
        await using var server = HttpServer.Create("127.0.0.1", 0, clock);
        await using var other = HttpServer.Create("127.0.0.1", 0);
        server.UseJwtKeys("issuer", "api", () =>
        {
            reads++;
            return keys;
        });
        other.UseJwtKeys("issuer", "api", () => second + "\n" + first);
        server.Route("GET", "/x", static request => VelaHttpResults.Response(200, request.Subject));
        using var client = Start(server);
        var old = server.IssueToken("ada", Roles(), 60);
        var next = other.IssueToken("bob", Roles(), 60);
        Assert.Equal((HttpStatusCode.OK, "ada"), await Get(client, "/x", old));

        // The server does not know the key yet. A stranger cannot make it read the keys more than once in ten seconds.
        clock.Advance(JwtKeys.Pause);
        for (var call = 0; call < 5; call++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, "/x", next)).Status);
        }

        Assert.Equal(2, reads);

        // Another server signs with the new key. This one reads the keys as soon as a token names it.
        keys = second + "\n\n" + first + "\n";
        clock.Advance(JwtKeys.Pause);
        Assert.Equal((HttpStatusCode.OK, "bob"), await Get(client, "/x", next));
        Assert.Equal((HttpStatusCode.OK, "ada"), await Get(client, "/x", old));
        Assert.Equal(3, reads);

        // A removed key stops working after a minute, and new tokens use the first key that is left.
        keys = second;
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", old)).Status);
        clock.Advance(JwtKeys.Refresh);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, "/x", old)).Status);
        Assert.Equal((HttpStatusCode.OK, "eve"), await Get(client, "/x", server.IssueToken("eve", Roles(), 5)));
    }

    [Fact]
    public async Task KeysThatCannotBeReadLeaveThePreviousOnes()
    {
        var (secret, clock) = (Secret(), new Clock());
        Func<string> read = () => "k1:" + secret;
        using var errors = new StringWriter();

        // The console belongs to every test, and those of other classes can warn about their own keys at the same time.
        await using var server = new HttpServer("127.0.0.1", 0) { Clock = clock, Errors = TextWriter.Synchronized(errors) };
        server.UseJwtKeys("issuer", "api", () => read());
        server.Route("GET", "/x", static request => VelaHttpResults.Response(200, request.Subject));
        using var client = Start(server);
        var token = server.IssueToken("ada", Roles(), 60);
        foreach (var broken in new Func<string>[] { () => throw new IOException("private path"), () => $"k1:{secret}\nk2:short-private" })
        {
            read = broken;
            clock.Advance(JwtKeys.Refresh);
            Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", token)).Status);
        }

        var line = Assert.Single(errors.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries), static line => line.Contains("JWT", StringComparison.Ordinal));
        Assert.Contains("IOException", line, StringComparison.Ordinal);
        Assert.DoesNotContain("private", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AServerWithoutALogWarnsInTheConsole()
    {
        var (secret, clock) = (Secret(), new Clock());
        var keys = "k1:" + secret;
        await using var server = HttpServer.Create("127.0.0.1", 0, clock);
        server.UseJwtKeys("issuer", "api", () => keys);
        server.Route("GET", "/x", static request => VelaHttpResults.Response(200, request.Subject));
        using var client = Start(server);
        var token = server.IssueToken("ada", Roles(), 60);

        // It stays open, because the server of another test can still be writing to it.
        var errors = new StringWriter();
        var original = Console.Error;
        Console.SetError(TextWriter.Synchronized(errors));
        try
        {
            // No other test has a mistake in line 9, so its warnings do not count here.
            keys += new string('\n', 8) + "k9:short";
            clock.Advance(JwtKeys.Refresh);
            Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", token)).Status);
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.Contains("Line 9 of the JWT keys", errors.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARemovedKeyStopsWorkingAlsoWhenTheKeysHaveAnError()
    {
        var (first, second, clock) = ("k1:" + Secret(), "k10:" + Secret(), new Clock());
        Func<string> read = () => first + "\n" + second;
        await using var server = HttpServer.Create("127.0.0.1", 0, clock);
        server.UseJwtKeys("issuer", "api", () => read());
        server.Route("GET", "/x", static request => VelaHttpResults.Response(200, request.Subject));
        using var client = Start(server);
        var token = server.IssueToken("ada", Roles(), 600);
        async Task<HttpStatusCode> After(TimeSpan time, Func<string> next)
        {
            read = next;
            clock.Advance(time);
            return (await Get(client, "/x", token)).Status;
        }

        // Somebody removes the first key and breaks another line.
        Assert.Equal(HttpStatusCode.Unauthorized, await After(JwtKeys.Refresh, () => second + "\nk3:short"));
        Assert.Equal(HttpStatusCode.OK, await After(JwtKeys.Pause, () => first));

        // Somebody keeps the name of the key and changes its secret.
        Assert.Equal(HttpStatusCode.Unauthorized, await After(JwtKeys.Refresh, () => "k1:" + Secret() + "\nk3:short"));
        Assert.Equal(HttpStatusCode.OK, await After(JwtKeys.Pause, () => first));
        Assert.Equal(HttpStatusCode.Unauthorized, await After(JwtKeys.Refresh, () => ""));
        Assert.Throws<VelaNetworkException>(() => server.IssueToken("ada", Roles(), 5));

        // The previous keys work for an hour when nobody can say which ones are valid.
        Assert.Equal(HttpStatusCode.OK, await After(JwtKeys.Pause, () => first));
        Assert.Equal(HttpStatusCode.OK, await After(JwtKeys.Grace - JwtKeys.Refresh, () => throw new IOException()));
        Assert.Equal(HttpStatusCode.Unauthorized, await After(JwtKeys.Refresh, () => throw new IOException()));
        Assert.Equal(HttpStatusCode.OK, await After(JwtKeys.Pause, () => first));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789012345678901234567890123456789")]
    [InlineData("k1:short")]
    [InlineData(":0123456789012345678901234567890123456789")]
    [InlineData("a b:0123456789012345678901234567890123456789")]
    [InlineData("k1:0123456789012345678901234567890123456789\nk1:9876543210987654321098765432109876543210")]
    public async Task InvalidKeysStopTheProgramWithoutShowingThem(string keys)
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        var error = Assert.Throws<VelaNetworkException>(() => server.UseJwtKeys("issuer", "api", () => keys));
        Assert.DoesNotContain("0123", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("short", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATokenCannotReplaceWhatTheServerWrites()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.UseJwt("issuer", "api", Secret());
        foreach (var name in new[] { "sub", "role", "exp", "iss" })
        {
            var claims = new VelaHashMap<string, string>();
            claims.Set(name, "x");
            Assert.Throws<VelaNetworkException>(() => server.IssueToken("ada", Roles(), 5, claims));
        }

        Assert.Throws<VelaNetworkException>(() => server.IssueToken("ada", Roles(), 0));
        Assert.Throws<VelaNetworkException>(() => server.IssueToken("ada", Roles(), 60 * 24 * 31));
    }

    [Theory]
    [InlineData("/text")]
    [InlineData("/route")]
    public async Task BodiesKeepTheirTextAndTheirLimit(string path)
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.SetMaxBodyBytes(20_000);
        server.Post("/text", static body => body);
        server.Route("POST", "/route", static request => VelaHttpResults.Response(200, request.Body));
        using var client = Start(server);
        foreach (var isChunked in new[] { false, true })
        {
            // Kestrel counts the marks of the chunks too, so only a body with a length can use all of the limit.
            foreach (var text in new[] { "", "ñ🎉", new string('a', 4096), new string('é', isChunked ? 9_980 : 10_000) })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(text) };
                request.Headers.TransferEncodingChunked = isChunked;
                using var response = await client.SendAsync(request);
                Assert.Equal((HttpStatusCode.OK, text), (response.StatusCode, await response.Content.ReadAsStringAsync()));
            }
        }

        foreach (var isChunked in new[] { false, true })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(new string('a', 20_001)) };
            request.Headers.TransferEncodingChunked = isChunked;
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private long _now = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Volatile.Read(ref _now);

        public void Advance(TimeSpan time) => Interlocked.Add(ref _now, time.Ticks);
    }
}
