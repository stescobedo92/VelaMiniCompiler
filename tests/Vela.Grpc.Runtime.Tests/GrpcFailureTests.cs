using System.Diagnostics;
using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Vela.Grpc.Protobuf;
using Vela.Runtime;
using Xunit;

namespace Vela.Grpc.Runtime.Tests;

/// <summary>Checks that a hostile or broken side only affects its own call.</summary>
public sealed class GrpcFailureTests : IAsyncDisposable
{
    private readonly GrpcServer _server = VelaGrpc.CreateServer("127.0.0.1", 0);
    private readonly ConcurrentQueue<string> _errors = new();
    private GrpcClient? _client;

    public GrpcFailureTests() => _server.OnError((method, message) => _errors.Enqueue($"{method}: {message}"));

    [Fact]
    public async Task ASendThatWaitsReturnsFalseWhenTheServerStops()
    {
        var item = Item.Named(new string('x', 1000));
        for (var round = 0; round < 5; round++)
        {
            await using var server = VelaGrpc.CreateServer("127.0.0.1", 0);
            server.Duplex(Shop.Chat, 0, static async (_, requests, replies, call) =>
            {
                // The answers start, and then nobody reads, so the client has to wait.
                await replies.SendAsync((await requests.NextAsync(call.Cancellation, "")).Value, call.Cancellation, "");
                await Task.Delay(Timeout.Infinite, call.Cancellation.Token);
                return default;
            });
            using var client = GrpcClient.Connect($"http://127.0.0.1:{server.Start()}");
            var streams = Enumerable.Range(0, 40).Select(_ => client.Open(Shop.Chat, 0, null)).ToArray();
            var sending = streams.Select(async stream =>
            {
                while (await stream.SendAsync(item))
                {
                }

                await stream.FinishAsync();
            }).ToArray();
            await Task.Delay(300);
            Assert.All(sending, static task => Assert.False(task.IsCompleted));
            await Task.Run(server.Stop);
            await Task.WhenAll(sending).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True((await End(streams[0])).Code is "CANCELLED" or "UNAVAILABLE" or "INTERNAL");
        }
    }

    [Theory]
    [InlineData("-1", "UNKNOWN")]
    [InlineData("99", "UNKNOWN")]
    [InlineData("5", "NOT_FOUND")]
    public async Task AnyNumberOfAServerIsAnError(string status, string code)
    {
        await using var app = await HostAsync(context =>
        {
            context.Response.ContentType = "application/grpc";
            context.Response.AppendTrailer("grpc-status", status);
            return Task.CompletedTask;
        });
        using var client = GrpcClient.Connect(app.Urls.Single());
        Assert.Equal(code, (await client.CallAsync(Shop.Get, Item.Named(""), 5000, null)).Error.Code);
        Assert.Equal(code, (await End(client.Read(Shop.List, Item.Named(""), 5000, null))).Code);
        Assert.Equal(code, (await End(client.Open(Shop.Chat, 5000, null))).Code);
    }

    [Fact]
    public async Task AHeaderThatIsNotValidFailsOnlyItsCall()
    {
        _server.Unary(Shop.Get, 0, static async (_, item, call) =>
        {
            await Task.Delay(100);
            return Result.Ok<Item, GrpcError>(item with { Name = call.Header("x-user") });
        });
        var client = Client();
        var others = Enumerable.Range(0, 50).Select(_ => client.CallAsync(Shop.Get, Item.Named(""), 5000, Headers("X-User", "ana ~!"))).ToArray();
        foreach (var (name, value) in new[]
        {
            ("x-user", "ana\n"), ("x-user", "a\r\nx-admin: yes"), ("x-user", "niño"), ("x-user", "\0"), ("x-user", "\u007F"), ("x user", "ana"), ("x-ñ", "ana"), ("", "ana"),
            ("x-bin", "ana"), (":path", "/x"), ("grpc-timeout", "1S"), ("Content-Length", "7"), ("te", "gzip"), ("connection", "close"), ("transfer-encoding", "chunked")
        })
        {
            var error = (await client.CallAsync(Shop.Get, Item.Named(""), 5000, Headers(name, value))).Error;
            Assert.True(error.Code == "INVALID_ARGUMENT", $"{name}: {error}");
            Assert.Equal(error, await End(client.Read(Shop.List, Item.Named(""), 5000, Headers(name, value))));
            var chat = client.Open(Shop.Chat, 5000, Headers(name, value));
            Assert.False(await chat.SendAsync(Item.Named("")));
            await chat.FinishAsync();
            Assert.Equal(error, await End(chat));
            chat.Dispose();
            Assert.Equal(error, await End(chat));
        }

        Assert.All(await Task.WhenAll(others), static reply => Assert.Equal("ana ~!", reply.Value.Name));
    }

    [Fact]
    public async Task ATrailerThatIsNotValidIsReported()
    {
        _server.Unary(Shop.Get, 0, static (_, item, call) =>
        {
            call.Trailer("x-place", item.Name);
            return new(Result.Ok<Item, GrpcError>(item));
        });
        Assert.True((await Client().CallAsync(Shop.Get, Item.Named("Lima"), 5000, null)).IsSuccess);
        Assert.Equal("INTERNAL", (await Client().CallAsync(Shop.Get, Item.Named("niño"), 5000, null)).Error.Code);
        Assert.Contains("'x-place' has a character that is not printable ASCII", Assert.Single(_errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHandlerCanCloseItsRequests()
    {
        _server.ClientStream(Shop.Add, 0, static async (_, requests, call) =>
        {
            var first = (await requests.NextAsync(call.Cancellation, "")).Value;
            await requests.SendAsync(Item.Named("", 100), call.Cancellation, "");
            requests.Close();
            var total = first.Id;
            while ((await requests.NextAsync(call.Cancellation, "")).TryGetValue(out var item))
            {
                total += item.Id;
            }

            return Result.Ok<Item, GrpcError>(Item.Named("", total));
        });
        var upload = Client().Open(Shop.Add, 5000, null);
        Assert.True(await upload.SendAsync(Item.Named("", 7)));
        Assert.Equal(107, (await upload.NextAsync()).Value.Value.Id);
        Assert.False((await upload.NextAsync()).Value.HasValue);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task ATimeLimitThatHasPassedEndsTheCall()
    {
        _server.Unary(Shop.Get, 0, static async (_, item, call) =>
        {
            await Task.Delay(Timeout.Infinite, call.Cancellation.Token);
            return Result.Ok<Item, GrpcError>(item);
        });
        foreach (var limit in new[] { -1, int.MinValue, 50 })
        {
            Assert.Equal("DEADLINE_EXCEEDED", (await Client().CallAsync(Shop.Get, Item.Named(""), limit, null).WaitAsync(TimeSpan.FromSeconds(5))).Error.Code);
        }

        Assert.Equal("DEADLINE_EXCEEDED", (await End(Client().Open(Shop.Chat, -1, null))).Code);
        Assert.Equal("DEADLINE_EXCEEDED", (await End(Client().Read(Shop.List, Item.Named(""), -1, null))).Code);
    }

    [Fact]
    public async Task AReplyWithTooManyLevelsIsReportedAndTheServerContinues()
    {
        var deep = Item.Named("");
        for (var level = 0; level < 20_000; level++)
        {
            deep = Item.Named("") with { Parent = Option.Some(deep) };
        }

        _server.Unary(Shop.Get, deep, static (deep, item, _) => new(Result.Ok<Item, GrpcError>(item.Id == 0 ? deep : item)));
        _server.ServerStream(Shop.List, deep, static async (deep, _, replies, call) =>
        {
            await replies.SendAsync(deep, call.Cancellation, "");
            return default;
        });
        _server.Duplex(Shop.Chat, 0, static async (_, requests, _, call) =>
        {
            await requests.NextAsync(call.Cancellation, "");
            return default;
        });
        var client = Client();
        var expected = new GrpcError("INTERNAL", "The message is nested more than 100 levels.");
        Assert.Equal(expected, (await client.CallAsync(Shop.Get, Item.Named(""), 5000, null)).Error);
        Assert.Equal(expected, await End(client.Read(Shop.List, Item.Named(""), 5000, null)));
        Assert.Equal(["shop.Orders/Get: The message is nested more than 100 levels.", "shop.Orders/List: The message is nested more than 100 levels."], _errors);

        // The client cannot send it either.
        Assert.Equal(expected, (await client.CallAsync(Shop.Get, deep, 5000, null)).Error);
        var chat = client.Open(Shop.Chat, 5000, null);
        Assert.False(await chat.SendAsync(deep));
        Assert.Equal(expected, await End(chat));
        Assert.Equal(7, (await client.CallAsync(Shop.Get, Item.Named("", 7), 5000, null)).Value.Id);
    }

    [Fact]
    public async Task AReplyThatIsNotValidIsNotTheFaultOfTheCaller()
    {
        var damaged = GrpcCodec.Create<Damaged, Item>("Item", Shop.ItemDefinition);
        _server.Unary(new GrpcEndpoint<Item, Item>("shop.Orders/Get", GrpcKind.Unary, Shop.Item, damaged), 0, static (_, item, _) => new(Result.Ok<Item, GrpcError>(item)));
        _server.ServerStream(new GrpcEndpoint<Item, Item>("shop.Orders/List", GrpcKind.ServerStream, Shop.Item, damaged), 0, static async (_, item, replies, call) =>
        {
            await replies.SendAsync(item, call.Cancellation, "");
            return default;
        });
        var expected = new GrpcError("INTERNAL", "The reply is not valid. The field 7 is not valid UTF-8.");
        Assert.Equal(expected, (await Client().CallAsync(Shop.Get, Item.Named(""), 5000, null)).Error);
        Assert.Equal(expected, await End(Client().Read(Shop.List, Item.Named(""), 5000, null)));
    }

    [Fact]
    public async Task AClosedClientAnswersCancelled()
    {
        var client = GrpcClient.Connect($"http://127.0.0.1:{_server.Start()}");
        client.Dispose();
        Assert.Equal("CANCELLED", (await client.CallAsync(Shop.Get, Item.Named(""), 5000, null)).Error.Code);
        Assert.Equal("CANCELLED", (await End(client.Read(Shop.List, Item.Named(""), 5000, null))).Code);
        var chat = client.Open(Shop.Chat, 5000, null);
        Assert.False(await chat.SendAsync(Item.Named("")));
        Assert.Equal("CANCELLED", (await End(chat)).Code);
    }

    [Fact]
    public async Task AStreamDoesNotHoldManyLargeMessages()
    {
        var waiting = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = 0;
        _server.Duplex(Shop.Chat, 0, async (_, requests, replies, call) =>
        {
            var large = Item.Named(new string('x', 1_000_000));
            var sending = Task.Run(async () =>
            {
                while (true)
                {
                    await replies.SendAsync(large, call.Cancellation, "");
                    Interlocked.Increment(ref sent);
                }
            });

            // The first request can take seconds to arrive on a busy computer.
            for (var limit = Stopwatch.StartNew(); requests.Count == 0 && limit.Elapsed < TimeSpan.FromSeconds(20);)
            {
                await Task.Delay(10);
            }

            await Task.Delay(1000);
            waiting.SetResult(requests.Count);
            await sending;
            return default;
        });
        var chat = Client().Open(Shop.Chat, 0, null);
        var large = Item.Named(new string('x', 1_000_000));
        var sending = Task.Run(async () =>
        {
            while (await chat.SendAsync(large))
            {
            }
        });

        // One request waits for the handler. One reply is on its way, and another one waits.
        Assert.Equal(1, await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.InRange(Volatile.Read(ref sent), 1, 3);
        chat.Dispose();
        await sending.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void AServerLooksForClientsThatDisappeared()
    {
        _server.Start();
        var app = (WebApplication)typeof(GrpcServer).GetField("_app", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_server)!;
        var limits = app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits.Http2;
        Assert.Equal((TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(20)), (limits.KeepAlivePingDelay, limits.KeepAlivePingTimeout));
        Assert.Throws<VelaNetworkException>(() => _server.Map("old.Service/Call", static body => body));
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _server.DisposeAsync();
    }

    private GrpcClient Client() => _client ??= GrpcClient.Connect($"http://127.0.0.1:{_server.Start()}");

    private static VelaHashMap<string, string> Headers(string name, string value)
    {
        var headers = new VelaHashMap<string, string>();
        headers.Set(name, value);
        return headers;
    }

    /// <summary>Reads a stream to its end and returns its error.</summary>
    private static async Task<GrpcError> End(GrpcStreamCall<Item, Item> stream)
    {
        while (true)
        {
            var next = await stream.NextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (!next.IsSuccess)
            {
                return next.Error;
            }

            Assert.True(next.Value.HasValue, "The call ended without an error.");
        }
    }

    private static async Task<WebApplication> HostAsync(RequestDelegate answer)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(static options => options.Listen(System.Net.IPAddress.Loopback, 0, static listen => listen.Protocols = HttpProtocols.Http2));
        var app = builder.Build();
        app.Run(answer);
        await app.StartAsync();
        return app;
    }

    private readonly struct Damaged : IProtoMessage<Item>
    {
        public static void Write(ref ProtoWriter writer, Item value) => writer.Always<ProtoBytes, ReadOnlyMemory<byte>>(7, new byte[] { 0xFF });

        public static Item Read(ref ProtoReader reader) => ItemFields.Read(ref reader);
    }
}
