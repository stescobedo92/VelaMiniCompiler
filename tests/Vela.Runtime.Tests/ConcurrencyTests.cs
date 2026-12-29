using System.Runtime.CompilerServices;

namespace Vela.Runtime.Tests;

/// <summary>Mutexes and channels that many threads use at the same time.</summary>
public sealed class ConcurrencyTests
{
    private const string Line = "test:1";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData(2, 100_000, 0)]
    [InlineData(4, 50_000, 0)]
    [InlineData(4, 10_000, 200)]
    [InlineData(16, 2_000, 1_000)]
    public async Task OnlyOneThreadHasTheMutex(int threads, int rounds, int work)
    {
        var mutex = VelaMutex.Create();
        var inside = 0;
        var total = 0;
        await Run(threads, thread =>
        {
            for (var round = 0; round < rounds; round++)
            {
                // Some threads try, and the others wait.
                if (thread % 4 != 3 || !mutex.TryLock())
                {
                    mutex.Lock();
                }

                Assert.Equal(1, Interlocked.Increment(ref inside));
                total++;
                Thread.SpinWait(round % 8 == 0 ? work : 0);
                Interlocked.Decrement(ref inside);
                mutex.Unlock(Line);
            }
        });

        Assert.Equal(threads * rounds, total);
        Assert.True(mutex.TryLock());
        mutex.Unlock(Line);
        Assert.Throws<VelaConcurrencyException>(() => mutex.Unlock(Line));
    }

    [Fact]
    public async Task EveryThreadThatWaitsGetsTheMutex()
    {
        for (var round = 0; round < 50; round++)
        {
            // Enough time for some of them to stop, and for others to be about to do it.
            var mutex = VelaMutex.Create();
            var entered = 0;
            mutex.Lock();
            var waiting = Run(8, _ =>
            {
                mutex.Lock();
                entered++;
                mutex.Unlock(Line);
            });
            Thread.Sleep(round % 5);
            Assert.False(mutex.TryLock());
            Assert.Equal(0, entered);
            mutex.Unlock(Line);
            await waiting;
            Assert.Equal(8, entered);
        }
    }

    [Fact]
    public async Task AnotherThreadCanReleaseTheMutex()
    {
        var mutex = VelaMutex.Create();
        var isInside = false;
        using var taken = new SemaphoreSlim(0);
        var releasing = Run(1, _ =>
        {
            for (var turn = 0; turn < 4_000; turn++)
            {
                Assert.True(taken.Wait(Limit));
                Assert.True(isInside);
                isInside = false;
                mutex.Unlock(Line);
            }
        });
        await Run(4, _ =>
        {
            for (var turn = 0; turn < 1_000; turn++)
            {
                mutex.Lock();
                Assert.False(isInside);
                isInside = true;
                taken.Release();
            }
        });

        await releasing;
        Assert.True(mutex.TryLock());
    }

    [Fact]
    public async Task AThreadThatWaitsIsNotPassedOverForEver()
    {
        for (var round = 0; round < 20; round++)
        {
            var hasEntered = false;
            var (mutex, waiting) = LoseATurn(mutex =>
            {
                hasEntered = true;
                mutex.Unlock(Line);
            });

            // This thread tries again at once, and it can only succeed after the other one.
            mutex.Unlock(Line);
            Assert.True(!mutex.TryLock() || hasEntered, "The mutex passed over the thread that waits again.");
            await waiting;
        }
    }

    [Fact]
    public async Task ReleasingAFreeMutexFailsAlsoAfterAWait()
    {
        var (mutex, waiting) = LoseATurn(static mutex => mutex.Unlock(Line));
        mutex.Unlock(Line);
        await waiting;

        var failure = Assert.Throws<VelaConcurrencyException>(() => mutex.Unlock(Line));
        Assert.Equal($"Mutex unlocked more times than it was locked. ({Line})", failure.Message);
        Assert.Equal(Line, failure.SourceLocation);
        Assert.True(mutex.TryLock());
        Assert.False(mutex.TryLock());
    }

    [Fact]
    public async Task ReleasingTwiceFailsWhileTheNextOwnerWakesUp()
    {
        for (var round = 0; round < 20; round++)
        {
            var failures = 0;
            var (mutex, waiting) = LoseATurn(Release);

            // Usually the second one fails. If the other thread was quick, it releases its lock and that thread fails.
            Release(mutex);
            Release(mutex);
            await waiting;
            Assert.Equal(1, failures);
            Assert.True(mutex.TryLock());

            void Release(VelaMutex mutex)
            {
                try
                {
                    mutex.Unlock(Line);
                }
                catch (VelaConcurrencyException)
                {
                    Interlocked.Increment(ref failures);
                }
            }
        }
    }

    [Fact]
    public async Task ReleasingTwiceFailsWhenTheOtherReleaseComesFirst()
    {
        var (mutex, waiting) = LoseATurn(static mutex => mutex.Unlock(Line));
        lock (Monitor(mutex))
        {
            // Both releases found the mutex taken. The first one frees it, and now it is time to give it again.
            NextGift(mutex) = long.MaxValue;
            mutex.Unlock(Line);
            NextGift(mutex) = 0;
            Assert.Throws<VelaConcurrencyException>(() => Wake(mutex, Line));
        }

        await waiting;
        Assert.True(mutex.TryLock());
        Assert.False(mutex.TryLock());
    }

    /// <summary>To check the other case, run it with DOTNET_PROCESSOR_COUNT=1.</summary>
    [Fact]
    public void AWaitSpinsOnlyWithSeveralProcessors() => Assert.Equal(Environment.ProcessorCount > 1, Spins(null) > 1);

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 4, 4)]
    [InlineData(2, 4, 1)]
    [InlineData(64, 1, 4)]
    [InlineData(64, 4, 4)]
    [InlineData(0, 4, 4)]
    public async Task EveryValueArrivesOnceAndInOrder(int capacity, int senders, int receivers)
    {
        const int Count = 5_000;
        var channel = new VelaChannel<(int Sender, int Value)>(capacity);
        using var cancellation = VelaCancellation.Create();
        var receiving = Enumerable.Range(0, receivers).Select(receiver => Task.Run(async () =>
        {
            var received = new List<(int Sender, int Value)>();
            while (true)
            {
                // The three ways to receive share the channel.
                var next = received.Count % 3 == receiver % 3 ? channel.TryReceive() : default;
                next = next.HasValue ? next : await channel.NextAsync(cancellation, Line);
                if (!next.TryGetValue(out var value))
                {
                    return received;
                }

                received.Add(value);
            }
        })).ToArray();
        var sending = Enumerable.Range(0, senders).Select(sender => Task.Run(async () =>
        {
            for (var value = 0; value < Count; value++)
            {
                if (value % 5 != 0 || !channel.TrySend((sender, value)))
                {
                    await channel.SendAsync((sender, value), cancellation, Line);
                }
            }
        }));

        await Task.WhenAll(sending).WaitAsync(Limit);
        channel.Close();
        var lists = await Task.WhenAll(receiving).WaitAsync(Limit);

        Assert.Equal(
            Enumerable.Range(0, senders).SelectMany(static sender => Enumerable.Range(0, Count).Select(value => (sender, value))),
            lists.SelectMany(static list => list).Order());
        foreach (var fromOne in lists.SelectMany(static list => list.GroupBy(static entry => entry.Sender)))
        {
            Assert.Equal(fromOne.Order(), fromOne);
        }
    }

    [Fact]
    public async Task ThoseWhoWaitToSendKeepTheirTurn()
    {
        var channel = new VelaChannel<int>(1);
        using var cancellation = VelaCancellation.Create();
        await channel.SendAsync(1, cancellation, Line);
        var second = channel.SendAsync(2, cancellation, Line);
        var third = channel.SendAsync(3, cancellation, Line);
        Assert.False(second.IsCompleted);

        Assert.Equal(1, channel.TryReceive().Value);
        await second.WaitAsync(Limit);
        Assert.False(channel.TrySend(4));
        var fourth = channel.SendAsync(4, cancellation, Line);
        Assert.False(third.IsCompleted);

        Assert.Equal(2, await channel.ReceiveAsync(cancellation, Line));
        Assert.Equal(3, (await channel.NextAsync(cancellation, Line)).Value);
        Assert.Equal(4, await channel.ReceiveAsync(cancellation, Line));
        await Task.WhenAll(third, fourth).WaitAsync(Limit);
    }

    [Fact]
    public async Task ThoseWhoWaitToReceiveKeepTheirTurn()
    {
        var channel = new VelaChannel<int>(4);
        using var cancellation = VelaCancellation.Create();
        var first = channel.ReceiveAsync(cancellation, Line);
        var second = channel.ReceiveAsync(cancellation, Line);
        await channel.SendAsync(1, cancellation, Line);
        await channel.SendAsync(2, cancellation, Line);

        Assert.False(channel.TryReceive().HasValue);
        Assert.Equal(1, await first.WaitAsync(Limit));
        Assert.Equal(2, await second.WaitAsync(Limit));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    public async Task ACancelledOperationDoesNotTouchTheChannel(int capacity)
    {
        var channel = new VelaChannel<int>(capacity);
        using var cancellation = VelaCancellation.Create();
        using var cancelled = VelaCancellation.Create();
        cancelled.Cancel();

        // There is room, and then a value: only the cancellation stops them.
        await Assert.ThrowsAsync<VelaCancellationException>(() => channel.SendAsync(1, cancelled, Line));
        Assert.Equal(0, channel.Count);
        await channel.SendAsync(2, cancellation, Line);
        await Assert.ThrowsAsync<VelaCancellationException>(() => channel.ReceiveAsync(cancelled, Line));
        var failure = await Assert.ThrowsAsync<VelaCancellationException>(() => channel.NextAsync(cancelled, Line));
        Assert.Equal(Line, failure.SourceLocation);
        Assert.Equal(1, channel.Count);
        Assert.Equal(2, await channel.ReceiveAsync(cancellation, Line));
    }

    [Fact]
    public async Task ACancelledWaitLeavesNothingBehind()
    {
        var channel = new VelaChannel<int>(1);
        using var cancellation = VelaCancellation.Create();
        using var stop = VelaCancellation.Create();
        var receiving = channel.ReceiveAsync(stop, Line);
        var reading = channel.NextAsync(stop, Line);
        stop.Cancel();
        await Assert.ThrowsAsync<VelaCancellationException>(() => receiving.WaitAsync(Limit));
        await Assert.ThrowsAsync<VelaCancellationException>(() => reading.WaitAsync(Limit));

        using var stopSending = VelaCancellation.Create();
        await channel.SendAsync(1, cancellation, Line);
        var sending = channel.SendAsync(2, stopSending, Line);
        var last = channel.SendAsync(3, cancellation, Line);
        stopSending.Cancel();
        await Assert.ThrowsAsync<VelaCancellationException>(() => sending.WaitAsync(Limit));

        Assert.Equal(1, await channel.ReceiveAsync(cancellation, Line));
        await last.WaitAsync(Limit);
        Assert.Equal(3, await channel.ReceiveAsync(cancellation, Line));
        Assert.False(channel.TryReceive().HasValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task AClosedChannelGivesTheValuesThatItHas(int capacity)
    {
        var channel = new VelaChannel<int>(capacity);
        using var cancellation = VelaCancellation.Create();
        for (var value = 1; value <= 3; value++)
        {
            await channel.SendAsync(value, cancellation, Line);
        }

        var waiting = capacity == 0 ? null : channel.SendAsync(4, cancellation, Line);
        channel.Close();
        var failure = await Assert.ThrowsAsync<VelaConcurrencyException>(() => waiting ?? channel.SendAsync(4, cancellation, Line));
        Assert.Equal($"Cannot send on a closed channel. ({Line})", failure.Message);
        Assert.False(channel.TrySend(5));

        Assert.Equal(1, await channel.ReceiveAsync(cancellation, Line));
        Assert.Equal(2, (await channel.NextAsync(cancellation, Line)).Value);
        Assert.Equal(3, channel.TryReceive().Value);
        Assert.False((await channel.NextAsync(cancellation, Line)).HasValue);
        failure = await Assert.ThrowsAsync<VelaConcurrencyException>(() => channel.ReceiveAsync(cancellation, Line));
        Assert.Equal($"Cannot receive from a closed and drained channel. ({Line})", failure.Message);
    }

    [Fact]
    public async Task ClosingAnEmptyChannelEndsEveryWait()
    {
        var channel = new VelaChannel<int>(1);
        using var cancellation = VelaCancellation.Create();
        var next = Enumerable.Range(0, 4).Select(_ => channel.NextAsync(cancellation, Line)).ToArray();
        var receiving = channel.ReceiveAsync(cancellation, Line);
        channel.Close();

        Assert.All(await Task.WhenAll(next).WaitAsync(Limit), static value => Assert.False(value.HasValue));
        await Assert.ThrowsAsync<VelaConcurrencyException>(() => receiving.WaitAsync(Limit));
    }

    [Fact]
    public async Task AFailureArrivesAfterTheValues()
    {
        var channel = new VelaChannel<int>();
        using var cancellation = VelaCancellation.Create();
        await channel.SendAsync(1, cancellation, Line);
        channel.Fail(new IOException("The connection ended."));

        Assert.Equal(1, (await channel.NextAsync(cancellation, Line)).Value);
        await Assert.ThrowsAsync<VelaConcurrencyException>(() => channel.NextAsync(cancellation, Line));
        await Assert.ThrowsAsync<VelaConcurrencyException>(() => channel.SendAsync(2, cancellation, Line));
    }

    /// <summary>
    /// Returns a mutex that the caller has, and a thread that waits for it and has woken up once too late to take it.
    /// That thread runs <paramref name="release"/> when it gets the mutex.
    /// </summary>
    private static (VelaMutex Mutex, Task Waiting) LoseATurn(Action<VelaMutex> release)
    {
        var mutex = VelaMutex.Create();
        mutex.Lock();
        var waiting = Run(1, _ =>
        {
            mutex.Lock();
            release(mutex);
        });

        // The thread cannot wake up until this one leaves the monitor, so it always finds the mutex taken again.
        const int Awaited = 2;
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref State(mutex)) == Awaited, Limit));
        lock (Monitor(mutex))
        {
            mutex.Unlock(Line);
            Assert.True(mutex.TryLock());
        }

        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref Late(mutex)) == 1, Limit));
        return (mutex, waiting);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_state")]
    private static extern ref int State(VelaMutex mutex);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_late")]
    private static extern ref int Late(VelaMutex mutex);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_nextGift")]
    private static extern ref long NextGift(VelaMutex mutex);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "Spins")]
    private static extern ref readonly int Spins(VelaMutex? mutex);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Wake")]
    private static extern void Wake(VelaMutex mutex, string sourceLocation);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_waiting")]
    private static extern ref readonly object Monitor(VelaMutex mutex);

    /// <summary>Runs <paramref name="work"/> in threads of its own, because the ones of the pool can take long to start.</summary>
    private static Task Run(int threads, Action<int> work) => Task.WhenAll(Enumerable.Range(0, threads)
        .Select(thread => Task.Factory.StartNew(() => work(thread), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)))
        .WaitAsync(Limit);
}
