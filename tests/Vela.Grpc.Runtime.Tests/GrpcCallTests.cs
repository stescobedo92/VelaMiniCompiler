using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Grpc.Net.Client;
using Vela.Runtime;
using Xunit;
using Reference = Vela.Grpc.Runtime.Tests.Reference;

namespace Vela.Grpc.Runtime.Tests;

/// <summary>Calls a Vela server with the client that <c>protoc</c> generates, and with the Vela client.</summary>
public sealed class GrpcCallTests : IAsyncDisposable
{
    private readonly GrpcServer _server = VelaGrpc.CreateServer("127.0.0.1", 0);
    private readonly ConcurrentQueue<string> _errors = new();
    private GrpcChannel? _channel;
    private GrpcClient? _client;

    public GrpcCallTests() => _server.OnError((method, message) => _errors.Enqueue($"{method}: {message}"));

    [Fact]
    public async Task EveryKindOfMethodAnswersAGeneratedClient()
    {
        MapEcho();
        var orders = Orders();
        Assert.Equal("coffee!", (await orders.GetAsync(new Reference.Item { Name = "coffee" })).Name);

        using var list = orders.List(new Reference.Item { Id = 100 });
        Assert.Equal(Enumerable.Range(0, 100), await list.ResponseStream.ReadAllAsync().Select(item => item.Id).ToListAsync());

        using var add = orders.Add();
        for (var index = 1; index <= 100; index++)
        {
            await add.RequestStream.WriteAsync(new Reference.Item { Id = index });
        }

        await add.RequestStream.CompleteAsync();
        Assert.Equal(5050, (await add).Id);

        using var chat = orders.Chat();
        for (var index = 0; index < 50; index++)
        {
            await chat.RequestStream.WriteAsync(new Reference.Item { Name = $"{index}" });
            Assert.True(await chat.ResponseStream.MoveNext());
            Assert.Equal($"{index}!", chat.ResponseStream.Current.Name);
        }

        await chat.RequestStream.CompleteAsync();
        Assert.False(await chat.ResponseStream.MoveNext());
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task EveryKindOfMethodAnswersAVelaClient()
    {
        MapEcho();
        var client = Client();
        Assert.Equal("tea!", (await client.CallAsync(Shop.Get, Item.Named("tea"), 5000, null)).Value.Name);

        var list = client.Read(Shop.List, Item.Named("", 3), 0, null);
        Assert.Equal([0, 1, 2], (await ReadAsync(list)).Select(item => item.Id));
        Assert.False(await list.SendAsync(Item.Named("")));
        Assert.True((await list.NextAsync()).Value.IsNone);

        var add = client.Open(Shop.Add, 5000, null);
        await Task.WhenAll(Enumerable.Range(1, 100).Select(id => add.SendAsync(Item.Named("", id))));
        await add.FinishAsync();
        Assert.Equal(5050, Assert.Single(await ReadAsync(add)).Id);

        var chat = client.Open(Shop.Chat, 5000, null);
        Assert.True(await chat.SendAsync(Item.Named("a")));
        Assert.Equal("a!", (await chat.NextAsync()).Value.Value.Name);
        await chat.FinishAsync();
        Assert.Empty(await ReadAsync(chat));
    }

    [Fact]
    public async Task ErrorsKeepTheirCodeAndExceptionsAreHidden()
    {
        _server.Unary(Shop.Get, 0, static (_, item, _) => item.Id == 0
            ? throw new InvalidOperationException("C:\\secret\\orders.db is locked")
            : new(Result.Fail<Item, GrpcError>(GrpcError.Create("NOT_FOUND", $"No item {item.Id}."))));
        _server.ServerStream(Shop.List, 0, static async (_, item, replies, call) =>
        {
            await replies.SendAsync(item, call.Cancellation, "");
            return Option.Some(GrpcError.Create("DATA_LOSS", "The list is damaged."));
        });
        var client = Client();
        Assert.Equal(new GrpcError("NOT_FOUND", "No item 8."), (await client.CallAsync(Shop.Get, Item.Named("", 8), 5000, null)).Error);
        Assert.Equal(new GrpcError("INTERNAL", "The call could not be completed."), (await client.CallAsync(Shop.Get, Item.Named(""), 5000, null)).Error);
        Assert.Equal("shop.Orders/Get: C:\\secret\\orders.db is locked", Assert.Single(_errors));

        var list = client.Read(Shop.List, Item.Named("first"), 5000, null);
        Assert.Equal("first", (await list.NextAsync()).Value.Value.Name);
        Assert.Equal("DATA_LOSS", (await list.NextAsync()).Error.Code);
        Assert.Equal("DATA_LOSS", (await list.NextAsync()).Error.Code);
        Assert.Equal("UNIMPLEMENTED", (await client.CallAsync(new GrpcEndpoint<Item, Item>("shop.Orders/Other", GrpcKind.Unary, Shop.Item, Shop.Item), Item.Named(""), 5000, null)).Error.Code);
    }

    [Fact]
    public async Task ChecksRunBeforeEveryMethodExceptHealth()
    {
        MapEcho();
        _server.Map("old.Service/Call", static body => body);
        _server.Before(static call => call.Header("Authorization") == "Bearer key" ? default : Option.Some(GrpcError.Create("UNAUTHENTICATED", call.Method)));
        _server.BeforeAsync(static async call =>
        {
            await Task.Yield();
            call.Trailer("X-Checked", "yes");
            return call.Header("x-user") == "blocked" ? Option.Some(GrpcError.Create("PERMISSION_DENIED", "Blocked.")) : default;
        });
        _server.Health();
        var orders = Orders();
        var item = new Reference.Item();
        var headers = new Metadata { { "authorization", "Bearer key" } };
        Assert.Equal("shop.Orders/Get", (await Assert.ThrowsAsync<RpcException>(async () => await orders.GetAsync(item))).Status.Detail);
        Assert.Equal(StatusCode.Unauthenticated, (await Assert.ThrowsAsync<RpcException>(async () => await orders.List(item).ResponseStream.MoveNext())).StatusCode);
        Assert.Equal(StatusCode.Unauthenticated, (await Assert.ThrowsAsync<RpcException>(async () => await orders.Add())).StatusCode);
        Assert.Equal(StatusCode.Unauthenticated, (await Assert.ThrowsAsync<RpcException>(async () => await orders.Chat().ResponseStream.MoveNext())).StatusCode);
        Assert.Equal(StatusCode.Unauthenticated, Assert.IsType<RpcException>(Assert.Throws<VelaNetworkException>(() => VelaGrpc.ClientCall("127.0.0.1", _server.Start(), "old.Service/Call", "x")).InnerException).StatusCode);

        using var call = orders.GetAsync(item, headers);
        await call;
        Assert.Equal("yes", call.GetTrailers().GetValue("x-checked"));
        headers.Add("x-user", "blocked");
        Assert.Equal(StatusCode.PermissionDenied, (await Assert.ThrowsAsync<RpcException>(async () => await orders.GetAsync(item, headers))).StatusCode);

        var check = new GrpcEndpoint<GrpcHealthRequest, GrpcHealthResponse>("grpc.health.v1.Health/Check", GrpcKind.Unary, GrpcHealth.Request, GrpcHealth.Response);
        Assert.Equal(1, (await Client().CallAsync(check, new GrpcHealthRequest(""), 5000, null)).Value.Status);
        _server.SetHealth("shop.Orders", false);
        Assert.Equal(2, (await Client().CallAsync(check, new GrpcHealthRequest("shop.Orders"), 5000, null)).Value.Status);
        Assert.Equal("NOT_FOUND", (await Client().CallAsync(check, new GrpcHealthRequest("other"), 5000, null)).Error.Code);
    }

    [Fact]
    public async Task ADeadlineEndsTheHandler()
    {
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Unary(Shop.Get, ended, static async (ended, item, call) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, call.Cancellation.Token);
            }
            finally
            {
                ended.SetResult(call.Cancellation.IsCancellationRequested);
            }

            return Result.Ok<Item, GrpcError>(item);
        });
        Assert.Equal("DEADLINE_EXCEEDED", (await Client().CallAsync(Shop.Get, Item.Named(""), 100, null)).Error.Code);
        Assert.True(await ended.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task AClientThatLeavesEndsTheStream()
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.ServerStream(Shop.List, ended, static async (ended, item, replies, call) =>
        {
            try
            {
                while (true)
                {
                    await replies.SendAsync(item, call.Cancellation, "");
                }
            }
            finally
            {
                ended.SetResult();
            }
        });
        var list = Client().Read(Shop.List, Item.Named("x"), 0, null);
        Assert.True((await list.NextAsync()).Value.HasValue);
        list.Dispose();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("CANCELLED", (await list.NextAsync()).Error.Code);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task ASlowClientHoldsTheHandler()
    {
        var sent = 0;
        _server.ServerStream(Shop.List, 0, async (_, _, replies, call) =>
        {
            var large = Item.Named(new string('x', 100_000));
            for (var index = 0; index < 1000; index++)
            {
                await replies.SendAsync(large, call.Cancellation, "");
                Interlocked.Increment(ref sent);
            }

            return default;
        });
        var list = Client().Read(Shop.List, Item.Named(""), 0, null);
        Assert.True((await list.NextAsync()).Value.HasValue);
        await Task.Delay(500);
        Assert.InRange(Volatile.Read(ref sent), 1, 200);
        Assert.Equal(999, (await ReadAsync(list)).Count);
    }

    [Fact]
    public async Task AHandlerCanAnswerWithoutReadingEveryRequest()
    {
        _server.ClientStream(Shop.Add, 0, static async (_, requests, call) =>
            Result.Ok<Item, GrpcError>((await requests.NextAsync(call.Cancellation, "")).Value));
        var add = Client().Open(Shop.Add, 5000, null);
        for (var index = 1; index <= 200 && await add.SendAsync(Item.Named("", index)); index++)
        {
        }

        Assert.Equal(1, (await add.NextAsync()).Value.Value.Id);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task AnotherSpellingOfThePathDoesNotAvoidACheck()
    {
        MapEcho();
        _server.Before(static call => call.Method == "shop.Orders/Get" ? Option.Some(GrpcError.Create("PERMISSION_DENIED", "No.")) : default);
        foreach (var name in new[] { "shop.Orders/Get", "shop.Orders/GET", "SHOP.orders/get", "shop.Orders/Get/" })
        {
            var endpoint = new GrpcEndpoint<Item, Item>(name, GrpcKind.Unary, Shop.Item, Shop.Item);
            var error = (await Client().CallAsync(endpoint, Item.Named(""), 5000, null)).Error;
            Assert.True(error.Code is "PERMISSION_DENIED" or "UNIMPLEMENTED", $"{name} was answered: {error}");
        }
    }

    [Fact]
    public void AMappedMethodIsCheckedByItsOwnName()
    {
        _server.Map("old.Service/Delete", static body => body);
        _server.Map("old.Service/Get", static body => body);
        _server.Before(static call => call.Method == "old.Service/Delete" ? Option.Some(GrpcError.Create("PERMISSION_DENIED", "No.")) : default);
        var port = _server.Start();
        Assert.Equal("x", VelaGrpc.ClientCall("127.0.0.1", port, "old.Service/Get", "x"));
        Assert.Equal(StatusCode.PermissionDenied, Assert.IsType<RpcException>(Assert.Throws<VelaNetworkException>(() => VelaGrpc.ClientCall("127.0.0.1", port, "old.Service/Delete", "x")).InnerException).StatusCode);
    }

    [Fact]
    public async Task TheErrorOfAnotherServiceIsHidden()
    {
        static Item Fail() => throw new RpcException(new Status(StatusCode.Unavailable, "No connection to 10.0.0.7:5432"));
        _server.Unary(Shop.Get, 0, static (_, _, _) => new(Result.Ok<Item, GrpcError>(Fail())));
        _server.Map("old.Service/Call", static _ => Fail().Name);
        Assert.Equal(new GrpcError("INTERNAL", "The call could not be completed."), (await Client().CallAsync(Shop.Get, Item.Named(""), 5000, null)).Error);
        var error = Assert.IsType<RpcException>(Assert.Throws<VelaNetworkException>(() => VelaGrpc.ClientCall("127.0.0.1", _server.Start(), "old.Service/Call", "x")).InnerException);
        Assert.Equal(new Status(StatusCode.Internal, "The call could not be completed."), new Status(error.StatusCode, error.Status.Detail));
        Assert.All(_errors, static message => Assert.Contains("10.0.0.7", message, StringComparison.Ordinal));
        Assert.Equal(2, _errors.Count);
    }

    [Fact]
    public async Task AnInvalidMessageEndsTheCallAsInvalidArgument()
    {
        MapEcho();
        _server.Start();
        var raw = Marshallers.Create(static (byte[] bytes) => bytes, static bytes => bytes);
        using var channel = GrpcChannel.ForAddress($"http://127.0.0.1:{_server.Start()}");
        var invoker = channel.CreateCallInvoker();
        byte[] invalid = [0x3A, 9];
        var get = new Method<byte[], byte[]>(MethodType.Unary, "shop.Orders", "Get", raw, raw);
        Assert.Equal(StatusCode.InvalidArgument, (await Assert.ThrowsAsync<RpcException>(async () => await invoker.AsyncUnaryCall(get, null, default, invalid))).StatusCode);
        var add = new Method<byte[], byte[]>(MethodType.ClientStreaming, "shop.Orders", "Add", raw, raw);
        using var call = invoker.AsyncClientStreamingCall(add, null, default);
        await call.RequestStream.WriteAsync([0x08, 1]);
        await call.RequestStream.WriteAsync(invalid);
        Assert.Equal(StatusCode.InvalidArgument, (await Assert.ThrowsAsync<RpcException>(async () => await call)).StatusCode);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task LargeMessagesAreRejected()
    {
        MapEcho();
        _server.SetMaxMessageBytes(2000);
        var large = Item.Named(new string('x', 3000));
        Assert.Equal("RESOURCE_EXHAUSTED", (await Client().CallAsync(Shop.Get, large, 5000, null)).Error.Code);
        Assert.Equal("small!", (await Client().CallAsync(Shop.Get, Item.Named("small"), 5000, null)).Value.Name);
    }

    [Fact]
    public async Task StoppingEndsTheStreamsAndFinishesTheCalls()
    {
        var started = new SemaphoreSlim(0);
        _server.Unary(Shop.Get, started, static async (started, item, _) =>
        {
            started.Release();
            await Task.Delay(300);
            return Result.Ok<Item, GrpcError>(item);
        });
        _server.Duplex(Shop.Chat, started, static async (started, requests, _, call) =>
        {
            started.Release();
            await requests.NextAsync(call.Cancellation, "");
            return default;
        });
        var client = Client();
        var get = client.CallAsync(Shop.Get, Item.Named("kept"), 0, null);
        var chat = client.Open(Shop.Chat, 0, null);
        Assert.True(await started.WaitAsync(5000) && await started.WaitAsync(5000));
        var watch = Stopwatch.StartNew();
        await Task.Run(_server.Stop);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 3000);
        Assert.Equal("kept", (await get).Value.Name);
        Assert.Equal("UNAVAILABLE", (await chat.NextAsync()).Error.Code);
    }

    [Fact]
    public async Task ManyCallsAtTheSameTime()
    {
        MapEcho();
        var client = Client();
        var replies = await Task.WhenAll(Enumerable.Range(0, 2000).Select(index => client.CallAsync(Shop.Get, Item.Named($"{index}"), 20000, null)));
        Assert.Equal(Enumerable.Range(0, 2000).Select(index => $"{index}!"), replies.Select(reply => reply.Value.Name));
    }

    [Fact]
    public async Task TlsNeedsACertificateOfTheChosenAuthority()
    {
        using var certificate = Certificate();
        using var other = Certificate();
        var path = Path.Combine(Path.GetTempPath(), $"vela-grpc-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllBytesAsync(path + ".pfx", certificate.Export(X509ContentType.Pfx, "password"));
            await File.WriteAllBytesAsync(path + ".cer", certificate.Export(X509ContentType.Cert));
            await File.WriteAllBytesAsync(path + ".other.cer", other.Export(X509ContentType.Cert));
            MapEcho();
            _server.UseTls(path + ".pfx", "password");
            var port = _server.Start();

            Assert.Equal("tea!", (await GetAsync(GrpcClient.ConnectTls($"https://127.0.0.1:{port}", path + ".cer"))).Value.Name);
            foreach (var (refused, reason) in new[]
            {
                (GrpcClient.ConnectTls($"https://127.0.0.1:{port}", path + ".other.cer"), "certificate"),
                (GrpcClient.ConnectTls($"https://localhost:{port}", path + ".cer"), "RemoteCertificateNameMismatch"),
                (GrpcClient.Connect($"https://127.0.0.1:{port}"), "certificate"),
                (GrpcClient.Connect($"http://127.0.0.1:{port}"), "HTTP/2")
            })
            {
                var reply = await GetAsync(refused);
                Assert.False(reply.IsSuccess);
                Assert.Contains(reason, reply.Error.Message, StringComparison.Ordinal);
            }

            Assert.Throws<VelaNetworkException>(() => GrpcClient.ConnectTls($"http://127.0.0.1:{port}", path + ".cer"));
        }
        finally
        {
            File.Delete(path + ".pfx");
            File.Delete(path + ".cer");
            File.Delete(path + ".other.cer");
        }

        static async Task<Result<Item, GrpcError>> GetAsync(GrpcClient client)
        {
            using (client)
            {
                return await client.CallAsync(Shop.Get, Item.Named("tea"), 10000, null);
            }
        }

        static X509Certificate2 Certificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=vela", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        }
    }

    [Fact]
    public async Task AServerThatDoesNotExistIsUnavailable()
    {
        using var client = GrpcClient.Connect("http://127.0.0.1:1");
        Assert.Equal("UNAVAILABLE", (await client.CallAsync(Shop.Get, Item.Named(""), 10000, null)).Error.Code);
        Assert.Throws<VelaNetworkException>(() => GrpcClient.ConnectTls("http://127.0.0.1:1", "ca.pem"));
    }

    [Fact]
    public void MistakesInTheConfiguration()
    {
        MapEcho();
        Assert.Contains("already has a handler", Assert.Throws<VelaNetworkException>(MapEcho).Message, StringComparison.Ordinal);
        Assert.Throws<VelaNetworkException>(() => _server.SetHealth("", true));
        Assert.Throws<VelaNetworkException>(() => GrpcError.Create("OK", ""));
        Assert.Throws<VelaNetworkException>(() => _server.Proto("other"));
        _server.Start();
        Assert.Throws<VelaNetworkException>(() => _server.Before(static _ => default));
        Assert.Equal("""
            syntax = "proto3";

            package shop;

            service Orders {
              rpc Get(Item) returns (Item);
              rpc List(Item) returns (stream Item);
              rpc Add(stream Item) returns (Item);
              rpc Chat(stream Item) returns (stream Item);
            }

            message Item {
              int32 id = 1;
            }

            """.ReplaceLineEndings("\n"), _server.Proto("shop"));
    }

    public async ValueTask DisposeAsync()
    {
        _channel?.Dispose();
        _client?.Dispose();
        await _server.DisposeAsync();
    }

    private void MapEcho()
    {
        _server.Unary(Shop.Get, "!", static (suffix, item, _) => new(Result.Ok<Item, GrpcError>(item with { Name = item.Name + suffix })));
        _server.ServerStream(Shop.List, 0, static async (_, item, replies, call) =>
        {
            for (var index = 0; index < item.Id; index++)
            {
                await replies.SendAsync(item with { Id = index }, call.Cancellation, "");
            }

            return default;
        });
        _server.ClientStream(Shop.Add, 0, static async (_, requests, call) =>
        {
            var total = 0;
            while ((await requests.NextAsync(call.Cancellation, "")).TryGetValue(out var item))
            {
                total += item.Id;
            }

            return Result.Ok<Item, GrpcError>(Item.Named("", total));
        });
        _server.Duplex(Shop.Chat, "!", static async (suffix, requests, replies, call) =>
        {
            while ((await requests.NextAsync(call.Cancellation, "")).TryGetValue(out var item))
            {
                await replies.SendAsync(item with { Name = item.Name + suffix }, call.Cancellation, "");
            }

            return default;
        });
    }

    private Reference.Orders.OrdersClient Orders() => new(_channel ??= GrpcChannel.ForAddress($"http://127.0.0.1:{_server.Start()}"));

    private GrpcClient Client() => _client ??= GrpcClient.Connect($"http://127.0.0.1:{_server.Start()}");

    private static async Task<List<Item>> ReadAsync(GrpcStreamCall<Item, Item> stream)
    {
        var items = new List<Item>();
        while ((await stream.NextAsync()).Value.TryGetValue(out var item))
        {
            items.Add(item);
        }

        return items;
    }

    [Fact]
    public async Task AFailureOfTheNetworkNamesTheLineOfTheProgram()
    {
        const string here = "app.vela:4:9";
        var port = _server.Start();
        await using var second = GrpcServer.Create("127.0.0.1", port);
        await using var secure = GrpcServer.Create("127.0.0.1", 0);
        secure.UseTls("missing.pfx", "");
        await using var unknown = GrpcServer.Create("not-an-address", 0);
        foreach (var operation in new Action[]
        {
            () => second.At(here).Start(), () => secure.At(here).Start(), () => unknown.At(here).Start(),
            () => second.At(here).SetMaxMessageBytes(1), () => second.At(here).UseTls("", ""), () => GrpcServer.Create("", 0, here),
            () => GrpcClient.Connect("not an address", here), () => GrpcClient.ConnectTls("https://127.0.0.1:1", "missing.pem", here),
            () => VelaGrpc.ClientCall("127.0.0.1", 1, "a.B/C", "", here), () => VelaGrpc.ClientCall("127.0.0.1", port, "a.B/C", "", here)
        })
        {
            Assert.Equal(here, Assert.Throws<VelaNetworkException>(operation).SourceLocation);
        }
    }
}
