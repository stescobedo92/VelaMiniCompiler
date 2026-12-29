using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>What protects a server and its clients applies to every way of answering or sending a request.</summary>
public sealed class SecurityTests
{
    private const string Here = "app.vela:4:9";

    [Theory]
    [InlineData("GET", "/simple")]
    [InlineData("GET", "/simple/")]
    [InlineData("POST", "/simple")]
    [InlineData("PUT", "/simple")]
    [InlineData("DELETE", "/simple")]
    [InlineData("GET", "/headers")]
    [InlineData("GET", "/typed/7")]
    [InlineData("POST", "/graphql")]
    [InlineData("GET", "/swagger")]
    [InlineData("GET", "/swagger/index.html")]
    [InlineData("GET", "/swagger/v1/swagger.json")]
    [InlineData("GET", "/unknown")]
    public async Task AFilterRunsBeforeEveryAnswer(string method, string path)
    {
        var calls = 0;
        await using var server = CreateServer(() => calls++);
        server.Middleware(static _ => Option.Some(VelaHttpResults.Response(401, "{\"error\":\"filter\"}")));
        using var client = Connect(server.Start());

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("{\"error\":\"filter\"}", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task AFilterCanRefuseAWebSocket()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.WebSocket("/socket", static text => text);
        server.Middleware(static request => request.Path == "/socket" && request.Header("X-Key") != "right"
            ? Option.Some(VelaHttpResults.Response(401, "")) : default);
        var port = server.Start();

        using (var refused = new ClientWebSocket())
        {
            refused.Options.CollectHttpResponseDetails = true;
            await Assert.ThrowsAsync<WebSocketException>(() => refused.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/SOCKET/"), CancellationToken.None));
            Assert.Equal(HttpStatusCode.Unauthorized, refused.HttpStatusCode);
        }

        using var accepted = new ClientWebSocket();
        accepted.Options.SetRequestHeader("X-Key", "right");
        await accepted.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/socket"), CancellationToken.None);
        Assert.Equal(WebSocketState.Open, accepted.State);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "https://client.example", false)]
    [InlineData("https://client.example", "https://client.example", true)]
    [InlineData("https://client.example", "https://other.example", false)]
    public async Task APageOfAnotherOriginCannotOpenAWebSocket(string? allowed, string? origin, bool opens)
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.WebSocket("/socket", static text => text);
        if (allowed is not null)
        {
            server.AllowOrigin(allowed);
        }

        using var socket = new ClientWebSocket();
        if (origin is not null)
        {
            socket.Options.SetRequestHeader("Origin", origin);
        }

        var connection = socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Start()}/socket"), CancellationToken.None);
        if (opens)
        {
            await connection;
            Assert.Equal(WebSocketState.Open, socket.State);
        }
        else
        {
            await Assert.ThrowsAsync<WebSocketException>(() => connection);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodyOverTheLimitDoesNotReachTheHandler(bool chunked)
    {
        var calls = 0;
        await using var server = CreateServer(() => calls++);
        server.SetMaxBodyBytes(256);
        using var client = Connect(server.Start());
        using var request = new HttpRequestMessage(HttpMethod.Post, "/simple") { Content = new StringContent(new string('a', 257)) };
        request.Headers.TransferEncodingChunked = chunked;

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("{\"error\":\"payload_too_large\"}", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("/simple")]
    [InlineData("/simple/")]
    [InlineData("/simple//")]
    public async Task AFilterSeesThePathOfTheRouteAndTheBody(string path)
    {
        await using var server = CreateServer(static () => { });
        var seen = new List<string>();
        server.Middleware(request =>
        {
            seen.Add($"{request.Method} {request.Path} {request.Body} [{request.Param("path")}] {request.Header("X-Key")} {request.Query("page")}");
            return default;
        });
        using var client = Connect(server.Start());
        using var message = new HttpRequestMessage(HttpMethod.Post, path + "?page=2") { Content = new StringContent("text") };
        message.Headers.Add("X-Key", "k");

        using var response = await client.SendAsync(message);

        Assert.Equal("simple text", await response.Content.ReadAsStringAsync());
        Assert.Equal(["POST /simple text [] k 2"], seen);
    }

    [Fact]
    public async Task HealthAnswersWithoutTheFilters()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Health(static () => true);
        server.Middleware(static _ => Option.Some(VelaHttpResults.Response(401, "")));
        using var client = Connect(server.Start());

        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Theory]
    [InlineData("/broken", "GET /broken")]
    [InlineData("/broken/7", "GET /broken/{id}")]
    [InlineData("/later/7", "GET /later/{id}")]
    [InlineData("/filtered%0Aerror:%20forged", "GET (no route)")]
    public async Task TheServerSaysWhyARequestFailed(string path, string route)
    {
        using var errors = new StringWriter();
        await using var server = new HttpServer("127.0.0.1", 0) { Errors = TextWriter.Synchronized(errors) };
        server.Get("/broken", Fail);
        server.Route("GET", "/broken/{id}", static _ => VelaHttpResults.Response(200, Fail()));
        server.RouteAsync("GET", "/later/{id}", static async _ =>
        {
            await Task.Yield();
            return VelaHttpResults.Response(200, Fail());
        });
        server.Middleware(static request => request.Path.StartsWith("/filtered", StringComparison.Ordinal) ? Option.Some(VelaHttpResults.Response(200, Fail())) : default);
        using var client = Connect(server.Start());

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("{\"error\":\"internal_error\"}", await response.Content.ReadAsStringAsync());
        Assert.Equal($"error: {route}: The disk is full, says /secret. (app.vela:4:9){Environment.NewLine}", errors.ToString());

        static string Fail() => throw new VelaIoException("The disk is full,\nsays /secret.", Here);
    }

    [Fact]
    public async Task AnIncompleteRequestIsNotAFailureOfTheProgram()
    {
        using var errors = new StringWriter();
        await using var server = new HttpServer("127.0.0.1", 0) { Errors = TextWriter.Synchronized(errors) };
        server.Post("/simple", static body => body);
        var port = server.Start();
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        await using var stream = client.GetStream();

        await stream.WriteAsync("POST /simple HTTP/1.1\r\nHost: a\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\nzz\r\n"u8.ToArray());
        using var reader = new StreamReader(stream, Encoding.ASCII);

        Assert.StartsWith("HTTP/1.1 400", await reader.ReadToEndAsync(), StringComparison.Ordinal);
        Assert.Equal("", errors.ToString());
    }

    [Fact]
    public async Task ARedirectToAnotherServerOnlyKeepsHeadersThatCannotBeSecret()
    {
        await using var target = HttpServer.Create("127.0.0.1", 0);
        target.Get("/end", static (_, headers) => headers);
        var end = $"http://127.0.0.1:{target.Start()}/end";
        await using var origin = HttpServer.Create("127.0.0.1", 0);
        origin.Get("/end", static (_, headers) => headers);
        origin.Route("GET", "/away", _ => VelaHttpResults.WithHeader(VelaHttpResults.Response(307, ""), "Location", end));
        origin.Route("GET", "/here", static _ => VelaHttpResults.WithHeader(VelaHttpResults.Response(307, ""), "Location", "/end"));
        var address = $"http://127.0.0.1:{origin.Start()}";
        const string Headers = "Authorization: a\nX-Shopify-Access-Token: b\nPRIVATE-TOKEN: c\nX-Amz-Security-Token: d\nX-Anything: e\nCookie: f\nAccept-Language: es\nUser-Agent: vela";

        var away = VelaHttpClient.Send("GET", address + "/away", null, Headers).Body;
        var here = VelaHttpClient.Send("GET", address + "/here", null, Headers).Body;

        Assert.All(["Authorization", "Token", "X-Anything", "Cookie"], name => Assert.DoesNotContain(name, away, StringComparison.OrdinalIgnoreCase));
        Assert.All(["Accept-Language: es", "User-Agent: vela"], line => Assert.Contains(line, away, StringComparison.Ordinal));
        Assert.All(Headers.Split('\n'), line => Assert.Contains(line, here, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AValueCannotAddAHeaderToARequest()
    {
        var headers = VelaHttpClient.AddHeader(VelaHttpClient.AddHeader("", "X-User", "ana"), "Accept", "text/html, */*");
        Assert.Equal("X-User: ana\nAccept: text/html, */*\n", headers);
        Assert.Equal("X-Old: 1\nX-New: 2\n", VelaHttpClient.AddHeader("X-Old: 1", "X-New", "2"));

        foreach (var (name, value) in new[] { ("X-User", "ana\nAuthorization: Bearer x"), ("X-User", "ana\rX: 1"), ("X-User\nX", "1"), ("X User", "1"), ("", "1"), ("X-User", "é") })
        {
            var failure = Assert.Throws<VelaNetworkException>(() => VelaHttpClient.AddHeader("", name, value, Here));
            Assert.Contains(Here, failure.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Bearer", failure.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AWrongHeaderIsNotRepeatedInTheFailure()
    {
        var failure = Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("GET", "http://127.0.0.1:1/", null, "X-A: 1\nsecret-token", sourceLocation: Here));
        Assert.DoesNotContain("secret-token", failure.Message, StringComparison.Ordinal);
        Assert.Contains("line 2", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
#pragma warning disable CA5397, SYSLIB0039 // The test needs the old versions to see that the server refuses them.
    [InlineData(SslProtocols.Tls, false)]
    [InlineData(SslProtocols.Tls11, false)]
#pragma warning restore CA5397, SYSLIB0039
    [InlineData(SslProtocols.Tls12, true)]
    public async Task TheServerNeedsTls12(SslProtocols version, bool isAccepted)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var key = RSA.Create(2048);
            using var certificate = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var path = Path.Combine(folder.FullName, "server.pfx");
            await File.WriteAllBytesAsync(path, certificate.Export(X509ContentType.Pkcs12, "secret"));
            await using var server = HttpServer.Create("127.0.0.1", 0);
            server.UseTls(path, "secret");
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", server.Start());
#pragma warning disable CA5359 // The certificate is the one of this test.
            await using var stream = new SslStream(client.GetStream(), false, static (_, _, _, _) => true);
#pragma warning restore CA5359

            var failure = await Record.ExceptionAsync(() => stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost", EnabledSslProtocols = version }));

            Assert.Equal(isAccepted, failure is null);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("GET", "/simple", 200)]
    [InlineData("GET", "/typed/7", 200)]
    [InlineData("POST", "/graphql", 200)]
    [InlineData("GET", "/swagger", 200)]
    [InlineData("GET", "/unknown", 404)]
    [InlineData("GET", "/fails", 500)]
    public async Task EveryAnswerForbidsToGuessItsTypeAndHidesTheServer(string method, string path, int status)
    {
        await using var server = CreateServer(static () => { }, new StringWriter());
        server.Get("/fails", static _ => throw new VelaIoException("The disk is full.", Here));
        using var client = Connect(server.Start());
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Content = method == "POST" ? new StringContent("{\"query\":\"{ a }\"}", Encoding.UTF8, "application/json") : null;

        using var response = await client.SendAsync(request);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.False(response.Headers.Contains("Server"));
    }

    private static HttpServer CreateServer(Action called, TextWriter? errors = null)
    {
        var server = new HttpServer("127.0.0.1", 0) { Errors = errors };
        server.UseSwagger("Test", "1", "");
        var schema = new VelaGraphqlSchema();
        schema.Query("a", () => Answer("1"));
        server.MountGraphql("/graphql", schema);
        server.Get("/simple", _ => Answer("simple"));
        server.Post("/simple", body => Answer("simple " + body));
        server.Put("/simple", _ => Answer("simple"));
        server.Delete("/simple", _ => Answer("simple"));
        server.Get("/headers", (_, _) => Answer("headers"));
        server.Route("GET", "/typed/{id}", _ => VelaHttpResults.Response(200, Answer("typed")));
        return server;

        string Answer(string text)
        {
            called();
            return text;
        }
    }

    private static HttpClient Connect(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
}
