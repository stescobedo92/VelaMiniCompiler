using System.Runtime.CompilerServices;

namespace Vela.Runtime.Tests;

/// <summary>Mutexes that many threads use at the same time.</summary>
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

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_waiting")]
    private static extern ref readonly object Monitor(VelaMutex mutex);

    /// <summary>Runs <paramref name="work"/> in threads of its own, because the ones of the pool can take long to start.</summary>
    private static Task Run(int threads, Action<int> work) => Task.WhenAll(Enumerable.Range(0, threads)
        .Select(thread => Task.Factory.StartNew(() => work(thread), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)))
        .WaitAsync(Limit);
}
