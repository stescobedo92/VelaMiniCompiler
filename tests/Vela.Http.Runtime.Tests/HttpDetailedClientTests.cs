using System.Net;
using System.Net.Sockets;
using System.Text;
using Vela.Http;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>Detailed responses, redirects, headers, and streaming of the completed HTTP client.</summary>
public sealed class HttpDetailedClientTests
{
    [Fact]
    public void Send_ReturnsStatusBodyHeadersAndFinalUrl()
    {
        var server = VelaHttp.CreateServer("127.0.0.1", 0);
        VelaHttp.Get(server, "/health", static () => "{\"ok\":true}");
        VelaHttp.Post(server, "/echo", static body => body);
        var port = VelaHttp.Start(server);
        try
        {
            var get = VelaHttpClient.Send("GET", $"http://127.0.0.1:{port}/health", null, "X-Test: yes", timeoutMs: 10000, maxRedirects: 5);
            Assert.Equal(200, get.StatusCode);
            Assert.Contains("ok", get.Body, StringComparison.Ordinal);
            Assert.Contains("Content-Type:", get.Headers, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("/health", get.FinalUrl, StringComparison.Ordinal);

            var post = VelaHttpClient.Send("POST", $"http://127.0.0.1:{port}/echo", "payload", "Content-Type: text/plain", timeoutMs: 10000, maxRedirects: 5);
            Assert.Equal(200, post.StatusCode);
            Assert.Equal("payload", post.Body);

            var missing = VelaHttpClient.Send("GET", $"http://127.0.0.1:{port}/missing", null, string.Empty, timeoutMs: 10000, maxRedirects: 5);
            Assert.Equal(404, missing.StatusCode);
        }
        finally
        {
            VelaHttp.Stop(server);
        }
    }

    [Fact]
    public void OpenStream_ReadsBodyInChunks()
    {
        var server = VelaHttp.CreateServer("127.0.0.1", 0);
        VelaHttp.Get(server, "/text", static () => "abcdefghij");
        var port = VelaHttp.Start(server);
        try
        {
            using var stream = VelaHttpClient.OpenStream($"http://127.0.0.1:{port}/text", string.Empty, timeoutMs: 10000);
            Assert.Equal(200, stream.StatusCode);
            var builder = new StringBuilder();
            string chunk;
            var guard = 0;
            while ((chunk = stream.ReadText(3)).Length > 0 && guard++ < 20)
            {
                builder.Append(chunk);
            }

            Assert.Equal("abcdefghij", builder.ToString());
            Assert.Equal(string.Empty, stream.ReadText(3));
        }
        finally
        {
            VelaHttp.Stop(server);
        }
    }

    [Fact]
    public async Task Send_FollowsRedirectsUpToTheLimitAndStopsAtZero()
    {
        using var redirector = new RawRedirectServer();
        var followed = await Task.Run(() => VelaHttpClient.Send("GET", $"http://127.0.0.1:{redirector.Port}/start", null, string.Empty, timeoutMs: 10000, maxRedirects: 5));
        Assert.Equal(200, followed.StatusCode);
        Assert.Equal("landed", followed.Body);
        Assert.EndsWith("/target", followed.FinalUrl, StringComparison.Ordinal);

        using var stopper = new RawRedirectServer();
        var stopped = await Task.Run(() => VelaHttpClient.Send("GET", $"http://127.0.0.1:{stopper.Port}/start", null, string.Empty, timeoutMs: 10000, maxRedirects: 0));
        Assert.Equal(302, stopped.StatusCode);
        Assert.Contains("Location: /target", stopped.Headers, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Send_RejectsUnsupportedMethodsAndMalformedHeaders()
    {
        Assert.Throws<ArgumentException>(() => VelaHttpClient.Send("TRACE", "http://127.0.0.1/", null, string.Empty));
        Assert.Throws<ArgumentException>(() => VelaHttpClient.Send("GET", "http://127.0.0.1/", null, "not-a-header"));
        Assert.Throws<ArgumentOutOfRangeException>(() => VelaHttpClient.Send("GET", "http://127.0.0.1/", null, string.Empty, timeoutMs: 1000, maxRedirects: 99));
    }

    /// <summary>Minimal raw HTTP server: the first connection redirects, the second serves the target.</summary>
    private sealed class RawRedirectServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Task _serve;

        public RawRedirectServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serve = ServeAsync();
        }

        public int Port { get; }

        private async Task ServeAsync()
        {
            try
            {
                await RespondOnceAsync("HTTP/1.1 302 Found\r\nLocation: /target\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await RespondOnceAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 6\r\nConnection: close\r\n\r\nlanded");
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The test finished or the listener was disposed.
            }
        }

        private async Task RespondOnceAsync(string response)
        {
            using var client = await _listener.AcceptTcpClientAsync(_shutdown.Token);
            await using var stream = client.GetStream();
            var buffer = new byte[4096];
            var request = new StringBuilder();
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer.AsMemory(), _shutdown.Token);
                if (read == 0)
                {
                    return;
                }

                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), _shutdown.Token);
        }

        public void Dispose()
        {
            _shutdown.Cancel();
            _listener.Dispose();
            try
            {
                _serve.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // The accept loop observes cancellation as a fault on some platforms.
            }

            _shutdown.Dispose();
        }
    }
}
