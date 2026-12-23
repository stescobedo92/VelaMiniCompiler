using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

public sealed class PipelineTests
{
    [Fact]
    public async Task RoleRequiresAuthenticationBeforeOpeningAListener()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/admin", _ => VelaHttpResults.Response(200, "{}"), VelaRouteAccess.For("admin"));
        Assert.Throws<VelaNetworkException>(() => server.Start());
    }

    [Fact]
    public async Task BearerValidationAndRoleRunBeforeTheHandler()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        server.UseJwt("issuer", "resource", secret);
        server.RouteAsync("GET", "/restricted", async request =>
        {
            await Task.Yield();
            return VelaHttpResults.Response(200, request.Subject);
        }, VelaRouteAccess.For("admin"));
        using var client = Start(server);
        using var anonymous = await client.GetAsync("/restricted");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        async Task<HttpStatusCode> Call(string role, string audience, int minutes)
        {
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity([new Claim("sub", "tester"), new Claim("role", role)]),
                Issuer = "issuer", Audience = audience, Expires = DateTime.UtcNow.AddMinutes(minutes),
                NotBefore = DateTime.UtcNow.AddHours(-1),
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256)
            });
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.GetAsync("/restricted");
            if (response.IsSuccessStatusCode)
            {
                Assert.Equal("tester", await response.Content.ReadAsStringAsync());
            }

            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await Call("admin", "different", 5));
        Assert.Equal(HttpStatusCode.Unauthorized, await Call("admin", "resource", -5));
        Assert.Equal(HttpStatusCode.Forbidden, await Call("reader", "resource", 5));
        Assert.Equal(HttpStatusCode.OK, await Call("admin", "resource", 5));
    }

    [Fact]
    public async Task PreflightAndRateLimitsApplyToReadiness()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.AllowOrigin("https://client.example");
        server.LimitRequests(2, 60);
        server.Health(() => false);
        using var client = Start(server);
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/health/live");
        preflight.Headers.Add("Origin", "https://client.example");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        using var allowed = await client.SendAsync(preflight);
        Assert.Equal("https://client.example", Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));
        client.DefaultRequestHeaders.Add("Origin", "https://other.example");
        using var live = await client.GetAsync("/health/live");
        Assert.False(live.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal(HttpStatusCode.NoContent, live.StatusCode);
        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        using var limited = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task WebSocketReassemblesFragmentedUtf8AndLimitsMessageSize()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.SetMaxBodyBytes(256);
        server.WebSocket("/ws", text => "ack:" + text);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Start()}/ws"), cts.Token);
        var message = Encoding.UTF8.GetBytes("café");
        await socket.SendAsync(message.AsMemory(0, 4), WebSocketMessageType.Text, false, cts.Token);
        await socket.SendAsync(message.AsMemory(4), WebSocketMessageType.Text, true, cts.Token);
        var buffer = new byte[512];
        var response = await socket.ReceiveAsync(buffer.AsMemory(), cts.Token);
        Assert.Equal("ack:café", Encoding.UTF8.GetString(buffer, 0, response.Count));
        await socket.SendAsync(new byte[257].AsMemory(), WebSocketMessageType.Text, true, cts.Token);
        var closed = await socket.ReceiveAsync(buffer.AsMemory(), cts.Token);
        Assert.Equal(WebSocketMessageType.Close, closed.MessageType);
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, socket.CloseStatus);
    }

    [Fact]
    public async Task TlsOnlyListenerUsesTheConfiguredCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var path = Path.GetTempFileName();
        var password = Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(path, certificate.Export(X509ContentType.Pfx, password));
            await using var server = HttpServer.Create("127.0.0.1", 0);
            server.UseTls(path, password);
            server.Health(() => true);
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, peer, _, _) => certificate.Equals(peer)
            };
            using var client = new HttpClient(handler);
            using var result = await client.GetAsync(new Uri($"https://127.0.0.1:{server.Start()}/health/live"));
            Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static HttpClient Start(HttpServer server) =>
        new() { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}"), Timeout = TimeSpan.FromSeconds(10) };
}
