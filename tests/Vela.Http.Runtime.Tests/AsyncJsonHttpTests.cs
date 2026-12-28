using System.Net;
using System.Net.Sockets;
using System.Text;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

public sealed class AsyncJsonHttpTests
{
    private const string Here = "client.vela:6:4";

    [Fact]
    public async Task TypedBodiesAreOwnedAndRetainTextSemanticsAfterAnotherRequest()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        VelaHttpRequest? saved = null;
        server.Route("POST", "/items", request =>
        {
            saved ??= request;
            var text = request.DeserializeJson<string, VelaJsonText>().Value;
            return VelaHttpResults.WithHeader(VelaHttpResults.CreatedJson<string, VelaJsonText>("/items/1", text), "X-Test", "yes");
        });
        var url = $"http://127.0.0.1:{server.Start()}/items";
        using var cancellation = VelaCancellation.Create();
        const string Value = "año <script>😀";
        var json = VelaJson.Serialize<string, VelaJsonText>(Value);
        var response = await VelaHttpClient.SendAsync("POST", url, "\uFEFF" + json, "", 10000, 0, cancellation);
        await VelaHttpClient.PostAsync(url, "\"another\"", "application/json", 10000, cancellation);

        Assert.Equal(201, response.StatusCode);
        Assert.Contains("Location: /items/1", response.Headers, StringComparison.Ordinal);
        Assert.Contains("X-Test: yes", response.Headers, StringComparison.Ordinal);
        Assert.Contains($"Content-Length: {Encoding.UTF8.GetByteCount(json)}", response.Headers, StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetBytes(json), response.Payload.Utf8Bytes);
        Assert.Equal(Value, response.DeserializeJson<string, VelaJsonText>().Value);
        Assert.Equal(json, response.Body);
        Assert.Equal(json, saved!.Body);
        Assert.Equal(Value, saved.DeserializeJson<string, VelaJsonText>().Value);
    }

    [Fact]
    public void AnEncodedResponseIsAValueAndWithBodyCannotLeaveStaleBytes()
    {
        var encoded = VelaHttpResults.ResponseJson<int, VelaJsonInt>(200, 12);
        var plain = VelaHttpResults.Response(200, "12");
        Assert.Equal(plain, encoded);
        Assert.Equal(plain.GetHashCode(), encoded.GetHashCode());
        var changed = encoded with { Body = "33" };
        Assert.Equal(33, changed.DeserializeJson<int, VelaJsonInt>().Value);
        Assert.Null(changed.Payload.Utf8Bytes);
        Assert.Equal(12, encoded.DeserializeJson<int, VelaJsonInt>().Value);
        Assert.NotNull(VelaHttpResults.WithHeader(encoded, "X-Test", "ok").Payload.Utf8Bytes);
        Assert.Equal(Here, Assert.Throws<VelaFormatException>(() =>
            VelaHttpResults.ResponseJson<double, VelaJsonDouble>(100, double.NaN, Here, "outer")).SourceLocation);
        Assert.Equal(Here, Assert.Throws<VelaNetworkException>(() =>
            VelaHttpResults.CreatedJson<int, VelaJsonInt>("//other", 5, "inner", Here)).SourceLocation);
    }

    [Fact]
    public async Task BoundedReadsCountActualBytesAndPreserveInvalidUtf8Replacement()
    {
        using var exact = new MemoryStream([34, 255, 34]);
        var payload = await HttpBody.ReadAsync(exact, long.MaxValue, 3, request: true, keepUtf8: true, default);
        Assert.Equal("\uFFFD", payload!.Value.Deserialize<string, VelaJsonText>().Value);
        using var over = new MemoryStream(new byte[8193]);
        Assert.Null(await HttpBody.ReadAsync(over, 1, 8192, request: false, keepUtf8: true, default));
        using var full = new MemoryStream(new byte[8192]);
        Assert.Equal(8192, (await HttpBody.ReadAsync(full, 1, 8192, request: true, keepUtf8: true, default))!.Value.Utf8Bytes!.Length);
    }

    [Fact]
    public async Task AsyncReadersCompleteSplitCodePointsAndObserveLimitsAndStatus()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/text", static _ => VelaHttpResults.Response(200, "😀é"));
        server.Route("POST", "/text", static _ => VelaHttpResults.Response(422, "no"));
        var url = $"http://127.0.0.1:{server.Start()}/text";
        using var cancellation = VelaCancellation.Create();
        using var stream = await VelaHttpClient.OpenStreamAsync(url, "", 10000, 0, cancellation);
        await Assert.ThrowsAsync<VelaNetworkException>(() => stream.ReadTextAsync(0, cancellation));
        await Assert.ThrowsAsync<VelaNetworkException>(() => stream.ReadTextAsync(16 * 1024 * 1024 + 1, cancellation));
        Assert.Equal("😀", await stream.ReadTextAsync(1, cancellation));
        Assert.Equal("é", await stream.ReadTextAsync(1, cancellation));
        Assert.Empty(await stream.ReadTextAsync(1, cancellation));
        Assert.Equal(422, (await VelaHttpClient.SendAsync("POST", url, "", "", 10000, 0, cancellation)).StatusCode);
        await Assert.ThrowsAsync<VelaNetworkException>(() => VelaHttpClient.PostAsync(url, "{}", "application/json", 10000, cancellation));
        await Assert.ThrowsAsync<VelaNetworkException>(() => VelaHttpClient.SendAsync("GET", url, null, "", 10000, 51, cancellation));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallerCancellationInterruptsAStalledBodyAndIsNotATimeout(bool streaming)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        using var cancellation = VelaCancellation.Create();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = ReadAsync();
        using var peer = await listener.AcceptTcpClientAsync(guard.Token);
        var wire = peer.GetStream();
        _ = await wire.ReadAsync(new byte[1024], guard.Token);
        await wire.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 20\r\n\r\n"u8.ToArray(), guard.Token);
        if (streaming)
        {
            await reading.Task.WaitAsync(guard.Token);
        }

        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        var error = await Assert.ThrowsAsync<VelaCancellationException>(() => pending.WaitAsync(guard.Token));
        Assert.Equal(Here, error.SourceLocation);

        async Task<string> ReadAsync()
        {
            if (!streaming)
            {
                return await VelaHttpClient.GetAsync(url, 30000, cancellation, Here);
            }

            using var reader = await VelaHttpClient.OpenStreamAsync(url, "", 30000, 0, cancellation, Here);
            var read = reader.ReadTextAsync(16, cancellation, Here);
            await Assert.ThrowsAsync<VelaNetworkException>(() => reader.ReadTextAsync(16, cancellation));
            reading.SetResult();
            return await read;
        }
    }

    [Fact]
    public async Task DeadlinesAndCallerCancellationHaveDistinctLocatedFailures()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        using var cancellation = VelaCancellation.Create();
        var timeout = await Assert.ThrowsAsync<VelaNetworkException>(() => VelaHttpClient.GetAsync(url, 100, cancellation, Here));
        Assert.Equal(Here, timeout.SourceLocation);
        Assert.Contains("100 ms", timeout.Message, StringComparison.Ordinal);
        cancellation.Cancel();
        Assert.Equal(Here, (await Assert.ThrowsAsync<VelaCancellationException>(() =>
            VelaHttpClient.OpenStreamAsync(url, "", 10000, 0, cancellation, Here))).SourceLocation);
    }
}
