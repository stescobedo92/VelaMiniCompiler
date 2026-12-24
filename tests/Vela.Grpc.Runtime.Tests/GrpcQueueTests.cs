using System.Diagnostics;
using System.Threading.Channels;
using Grpc.Core;
using Vela.Runtime;
using Xunit;

namespace Vela.Grpc.Runtime.Tests;

/// <summary>Checks how much a stream holds for a handler or a client that does not read.</summary>
public sealed class GrpcQueueTests
{
    [Theory]
    [InlineData(100, 16)]
    [InlineData(20_000, 14)]
    [InlineData(200_000, 2)]
    [InlineData(100_000_000, 1)]
    public async Task ManySmallRequestsWaitButOnlyOneLargeOne(int size, int expected)
    {
        var inbox = new GrpcInbox<string>(16);
        var written = 0;
        var writing = Task.Run(async () =>
        {
            for (; written < 100; written++)
            {
                await inbox.WriteAsync($"{written}", size, default);
            }

            inbox.Complete();
        });
        Assert.Equal(expected, await CountWhenFull(inbox.Reader, expected));
        Assert.Equal(Enumerable.Range(0, 100).Select(index => $"{index}"), await inbox.Reader.ReadAllAsync().ToListAsync());
        await writing.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(100, 16)]
    [InlineData(10_000, 6)]
    [InlineData(1_000_000, 1)]
    public async Task ManySmallRepliesWaitButOnlyOneLargeOne(int size, int expected)
    {
        var outbox = new GrpcOutbox<string>(16);
        var writing = Task.Run(async () =>
        {
            for (var index = 0; index < 100; index++)
            {
                await outbox.Writer.WriteAsync($"{index}");
            }

            outbox.Writer.Complete();
        });

        // The size of the first reply decides how many of the next ones can wait.
        Assert.Equal("0", await outbox.Reader.ReadAsync());
        outbox.Taken();
        Assert.Equal(1, await CountWhenFull(outbox.Reader, 1));
        outbox.Sent(size);
        Assert.Equal(expected, await CountWhenFull(outbox.Reader, expected));
        for (var index = 1; index < 100; index++)
        {
            Assert.Equal($"{index}", await outbox.Reader.ReadAsync());
            outbox.Taken();
            outbox.Sent(size);
        }

        Assert.False(await outbox.Reader.WaitToReadAsync());
        await writing.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task NothingIsLostWithManyReadersAndWriters()
    {
        for (var round = 0; round < 40; round++)
        {
            var sizes = new Random(round);
            var inbox = new GrpcInbox<object>(16);
            var received = 0;
            var readers = Enumerable.Range(0, 4).Select(index => Task.Run(async () =>
            {
                while (await inbox.Reader.WaitToReadAsync())
                {
                    while (inbox.Reader.TryRead(out _))
                    {
                        Interlocked.Increment(ref received);
                    }
                }
            })).ToArray();
            for (var index = 0; index < 5000; index++)
            {
                await inbox.WriteAsync(inbox, sizes.Next(3) == 0 ? sizes.Next(1_000_000) : 100, default).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            }

            inbox.Complete();
            await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(5000, received);

            var outbox = new GrpcOutbox<object>(16);
            var sending = Task.WhenAll(Enumerable.Range(0, 4).Select(index => Task.Run(async () =>
            {
                for (var count = 0; count < 1000; count++)
                {
                    await outbox.Writer.WriteAsync(outbox);
                }
            })));
            for (var index = 0; index < 4000; index++)
            {
                await outbox.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                outbox.Taken();
                outbox.Sent(sizes.Next(10) == 0 ? sizes.Next(1_000_000) : 100);
            }

            await sending.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task ClosingEndsTheWaits()
    {
        var outbox = new GrpcOutbox<string>(16);
        var replies = new VelaChannel<string>(outbox);
        Assert.True(replies.TrySend("one"));
        Assert.False(replies.TrySend("two"));
        var waiting = outbox.Writer.WriteAsync("two").AsTask();
        using var source = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await outbox.Writer.WriteAsync("three", source.Token));
        replies.Close();
        await Assert.ThrowsAsync<ChannelClosedException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("one", replies.TryReceive().Value);
        Assert.False(await replies.WaitToReceiveAsync(default));
    }

    [Fact]
    public async Task AClientThatDisappearsCancelsTheHandlerInsteadOfFailingIt()
    {
        // The error of the connection can arrive before ASP.NET Core cancels the call.
        using var source = new CancellationTokenSource();
        using var call = new GrpcCall(new Call(), "shop.Orders/Add", source.Token);
        var stream = new Broken();
        await using var requests = new GrpcRequests<Item>(stream, call, 16);
        Assert.Equal(7, (await requests.Channel.NextAsync(call.Cancellation, "")).Value.Id);
        stream.Leaves.SetResult();
        await Assert.ThrowsAsync<VelaCancellationException>(() => requests.Channel.NextAsync(call.Cancellation, ""));
        Assert.True(call.Token.IsCancellationRequested);
    }

    /// <summary>Waits until a queue has the messages that it accepts, and then a little more, in which it must not take another one.</summary>
    private static async Task<int> CountWhenFull<T>(ChannelReader<T> queue, int expected)
    {
        // The task that writes can take seconds to start on a busy computer.
        for (var limit = Stopwatch.StartNew(); queue.Count < expected && limit.Elapsed < TimeSpan.FromSeconds(30);)
        {
            await Task.Delay(10);
        }

        await Task.Delay(100);
        return queue.Count;
    }

    private sealed class Broken : IAsyncStreamReader<GrpcMessage<Item>>
    {
        private bool _hasRead;

        public TaskCompletionSource Leaves { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public GrpcMessage<Item> Current { get; } = GrpcMessage<Item>.Hold(Item.Named("", 7), 100);

        public async Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (!_hasRead)
            {
                return _hasRead = true;
            }

            await Leaves.Task;
            throw new IOException("The client reset the request stream.");
        }
    }
}
