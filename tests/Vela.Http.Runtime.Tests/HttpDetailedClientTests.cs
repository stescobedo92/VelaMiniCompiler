using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Vela.Http;
using Vela.Runtime;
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
    public void APartialUtf8CharacterDoesNotEndASynchronousStream()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        using var body = new MemoryStream([.. "😀éA"u8, 0xE2, 0x82]);
        using var reader = new VelaHttpResponseReader(response, body, 200, "", "");
        Assert.Equal("😀", reader.ReadText(1));
        Assert.Equal("é", reader.ReadText(1));
        Assert.Equal("A", reader.ReadText(1));
        Assert.Equal("\uFFFD", reader.ReadText(1));
        Assert.Empty(reader.ReadText(1));
        Assert.Empty(reader.ReadText(1));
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
    public async Task Send_StripsSensitiveHeadersOnCrossOriginRedirect()
    {
        using var target = new RawCaptureServer("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
        using var redirector = new RawCaptureServer($"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{target.Port}/landing\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var response = await Task.Run(() => VelaHttpClient.Send(
            "GET", $"http://127.0.0.1:{redirector.Port}/start", null, "Authorization: Bearer s3cret\nX-Test: remove-me\nAccept-Language: es", timeoutMs: 10000, maxRedirects: 3));
        Assert.Equal(200, response.StatusCode);
        var targetRequest = await target.Captured.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.DoesNotContain("Authorization", targetRequest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("s3cret", targetRequest, StringComparison.Ordinal);
        Assert.DoesNotContain("remove-me", targetRequest, StringComparison.Ordinal);
        Assert.Contains("Accept-Language: es", targetRequest, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Send_KeepsSensitiveHeadersOnSameOriginRedirect()
    {
        using var redirector = new RawRedirectServer();
        var followed = await Task.Run(() => VelaHttpClient.Send(
            "GET", $"http://127.0.0.1:{redirector.Port}/start", null, "Authorization: Bearer s3cret", timeoutMs: 10000, maxRedirects: 3));
        Assert.Equal(200, followed.StatusCode);
        Assert.Contains(redirector.Requests, request => request.Contains("Bearer s3cret", StringComparison.Ordinal));
        Assert.Equal(2, redirector.Requests.Count(request => request.Contains("Bearer s3cret", StringComparison.Ordinal)));
    }

    [Fact]
    public void Send_RejectsUnsupportedMethodsAndMalformedHeaders()
    {
        Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("TRACE", "http://127.0.0.1/", null, string.Empty));
        Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("GET", "http://127.0.0.1/", null, "not-a-header"));
        Assert.Throws<VelaNetworkException>(() => VelaHttpClient.Send("GET", "http://127.0.0.1/", null, string.Empty, timeoutMs: 1000, maxRedirects: 99));
    }

    /// <summary>Minimal raw HTTP server: the first connection redirects, the second serves the target.</summary>
    [Fact]
    public async Task ACookieOfAnAnswerDoesNotGoInAnotherRequest()
    {
        const string Answer = "HTTP/1.1 200 OK\r\nSet-Cookie: session=ana; Path=/\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok";
        Action<int>[] requests =
        [
            static port => VelaHttpClient.Send("GET", $"http://127.0.0.1:{port}/", null, string.Empty, timeoutMs: 10000, maxRedirects: 5),
            static port => VelaHttp.ClientGet("127.0.0.1", port, "/"),
            static port => VelaHttp.ClientPost("127.0.0.1", port, "/", "{}")
        ];
        foreach (var request in requests)
        {
            using var first = new RawCaptureServer(Answer);
            using var second = new RawCaptureServer(Answer);
            request(first.Port);
            request(second.Port);

            // A server uses the same client for all of its users.
            Assert.DoesNotContain("session=ana", await second.Captured.WaitAsync(TimeSpan.FromSeconds(10)), StringComparison.Ordinal);
        }
    }

    private sealed class RawRedirectServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly ConcurrentQueue<string> _requests = new();
        private readonly Task _serve;

        public IReadOnlyCollection<string> Requests => _requests;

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

            _requests.Enqueue(request.ToString());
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

    /// <summary>Accepts one connection, captures the request head, and replies with a fixed response.</summary>
    private sealed class RawCaptureServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly TaskCompletionSource<string> _captured = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _serve;

        public RawCaptureServer(string response)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serve = ServeAsync(response);
        }

        public int Port { get; }

        public Task<string> Captured => _captured.Task;

        private async Task ServeAsync(string response)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_shutdown.Token);
                await using var stream = client.GetStream();
                var buffer = new byte[8192];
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

                _captured.TrySetResult(request.ToString());
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), _shutdown.Token);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                _captured.TrySetCanceled();
            }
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
            }

            _shutdown.Dispose();
        }
    }
}
