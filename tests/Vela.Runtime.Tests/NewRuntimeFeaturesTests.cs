using Vela.Runtime;
using Vela.Runtime.Interop;
using Xunit;

namespace Vela.Runtime.Tests;

/// <summary>Runtime behavior behind the new language and concurrency features.</summary>
public sealed class NewRuntimeFeaturesTests
{
    [Fact]
    public void AbiBuffersValidateBoundsBeforeCopyAndRefuseForeignFree()
    {
        var invalid = new VelaAbiBuffer(0, 10, 0, 0);
        Assert.Throws<ArgumentException>(() => invalid.ToArray());
        Assert.Throws<ArgumentException>(() => invalid.ToUtf8String());
        var foreign = new VelaAbiBuffer(0, 0, 0, 1);
        Assert.Throws<InvalidOperationException>(() => foreign.Free());
    }

    [Theory]
    [InlineData(1, 3, 8)]
    [InlineData(-8, 2, -2)]
    [InlineData(5, 0, 5)]
    public void ShiftLeftAndRight_Int_UseValidatedCounts(int value, int count, int expected)
    {
        if (value == 1)
        {
            Assert.Equal(expected, VelaNumeric.ShiftLeft(value, count, "test:1:1"));
        }
        else if (value == -8)
        {
            Assert.Equal(expected, VelaNumeric.ShiftRight(value, count, "test:1:1"));
        }
        else
        {
            Assert.Equal(expected, VelaNumeric.ShiftLeft(value, count, "test:1:1"));
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(32)]
    [InlineData(64)]
    public void ShiftLeft_Int_RejectsOutOfRangeCountsInsteadOfMasking(int count)
    {
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ShiftLeft(1, count, "test:2:3"));
    }

    [Fact]
    public void ShiftRight_UInt_IsLogical()
    {
        Assert.Equal(0x3FFF_FFFFu, VelaNumeric.ShiftRight(0xFFFF_FFFFu, 2, "test:1:1"));
    }

    [Fact]
    public void Channel_BoundedTrySendReceiveAndClose()
    {
        var channel = new VelaChannel<int>(2);

        Assert.True(channel.TrySend(20));
        Assert.True(channel.TrySend(22));
        Assert.False(channel.TrySend(99));
        Assert.Equal(2, channel.Count);
        Assert.Equal(20, channel.TryReceive().Value);
        Assert.Equal(22, channel.TryReceive().Value);
        Assert.False(channel.TryReceive().HasValue);

        channel.Close();
        Assert.False(channel.TrySend(1));
    }

    [Fact]
    public async Task Channel_SendReceiveAsyncRoundTrips()
    {
        var channel = new VelaChannel<string>();
        using var cancellation = VelaCancellation.Create();

        await channel.SendAsync("hello", cancellation, "test:1:1");

        Assert.Equal("hello", await channel.ReceiveAsync(cancellation, "test:1:1"));
    }

    [Fact]
    public async Task Channel_ReceiveAsyncHonorsCancellation()
    {
        var channel = new VelaChannel<int>();
        using var cancellation = VelaCancellation.Create();
        cancellation.Cancel();

        await Assert.ThrowsAsync<VelaCancellationException>(() => channel.ReceiveAsync(cancellation, "test:9:9"));
    }

    [Fact]
    public void Mutex_TryLockUnlockAndUnbalancedUnlock()
    {
        using var mutex = VelaMutex.Create();

        Assert.True(mutex.TryLock());
        Assert.False(mutex.TryLock());
        mutex.Unlock("test:1:1");
        Assert.True(mutex.TryLock());
        mutex.Unlock("test:1:1");
        Assert.Throws<VelaConcurrencyException>(() => mutex.Unlock("test:1:1"));
    }

    [Fact]
    public void RwLock_AllowsConcurrentReadersAndExclusiveWriterShape()
    {
        using var rwLock = VelaRwLock.Create();

        rwLock.ReadLock("test:1:1");
        rwLock.ReadUnlock("test:1:1");
        rwLock.WriteLock("test:1:1");
        rwLock.WriteUnlock("test:1:1");
        Assert.Throws<VelaConcurrencyException>(() => rwLock.ReadUnlock("test:1:1"));
    }

    [Fact]
    public async Task TaskGroup_JoinsEverySpawnedItem()
    {
        using var parent = VelaCancellation.Create();
        using var group = VelaTaskGroup.Create(parent);
        var completed = 0;

        for (var index = 0; index < 8; index++)
        {
            group.Spawn(() => Interlocked.Increment(ref completed), "test:1:1");
        }

        await group.JoinAsync(parent, "test:1:1");
        Assert.Equal(8, Volatile.Read(ref completed));
    }

    [Fact]
    public async Task TaskGroup_FirstFailureCancelsSiblingsAndSurfacesFromJoin()
    {
        using var parent = VelaCancellation.Create();
        using var group = VelaTaskGroup.Create(parent);
        group.Spawn(() => throw new InvalidOperationException("boom"), "test:1:1");
        group.Spawn(() => Thread.Sleep(10), "test:1:1");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => group.JoinAsync(parent, "test:1:1"));

        Assert.Equal("boom", exception.Message);
        Assert.True(group.Cancellation.IsCancellationRequested);
    }

    [Fact]
    public void HashMap_EnumeratesEntriesAsTuples()
    {
        var map = new VelaHashMap<string, int>();
        map.Set("Ada", 42);
        map.Set("Grace", 36);

        var entries = map.OrderBy(static entry => entry.Key, StringComparer.Ordinal).ToArray();

        Assert.Equal([("Ada", 42), ("Grace", 36)], entries);
    }

    [Fact]
    public void SortedMap_EnumeratesInAscendingKeyOrder()
    {
        var map = new VelaSortedMap<string, int>();
        map.Set("Grace", 36);
        map.Set("Ada", 42);

        Assert.Equal([("Ada", 42), ("Grace", 36)], map.ToArray());
    }

    [Fact]
    public void PriorityQueue_EnumeratesSortedSnapshotWithoutDraining()
    {
        var queue = new VelaPriorityQueue<int>();
        queue.Push(5);
        queue.Push(1);
        queue.Push(3);

        Assert.Equal([1, 3, 5], queue.ToArray());
        Assert.Equal(3, queue.Count);
        Assert.Equal(1, queue.Pop().Value);
    }

    [Fact]
    public void BitSet_EnumeratesSetIndexesInOrder()
    {
        var bits = new BitSet(200);
        bits.Set(130);
        bits.Set(3);
        bits.Set(64);
        bits.Set(199);

        Assert.Equal([3, 64, 130, 199], bits.ToArray());
    }

    [Fact]
    public void AbiCodec_RoundTripsArraysAndOptions()
    {
        using var ints = Disposable(VelaAbiCodec.EncodeArray(new VelaArray<int>([3, -1, 42])));
        Assert.Equal([3, -1, 42], VelaAbiCodec.DecodeArray<int>(ints.Value).ToArray());

        using var texts = Disposable(VelaAbiCodec.EncodeArray(new VelaArray<string>(["héllo", string.Empty])));
        Assert.Equal(["héllo", string.Empty], VelaAbiCodec.DecodeArray<string>(texts.Value).ToArray());

        using var some = Disposable(VelaAbiCodec.EncodeOption(Option.Some(1.25m)));
        Assert.Equal(1.25m, VelaAbiCodec.DecodeOption<decimal>(some.Value).Value);

        using var none = Disposable(VelaAbiCodec.EncodeOption(Option.None<double>()));
        Assert.False(VelaAbiCodec.DecodeOption<double>(none.Value).HasValue);
    }

    [Fact]
    public void AbiCodec_RejectsTruncatedPayloads()
    {
        using var truncated = Disposable(VelaAbiBuffer.FromBytes([2, 0, 0, 0, 1]));

        Assert.Throws<VelaFormatException>(() => VelaAbiCodec.DecodeArray<int>(truncated.Value));
    }

    [Fact]
    public void Coverage_RecordsEachLocationOnce()
    {
        const string Location = "coverage-probe.vela:123:4";
        VelaCoverage.Hit(Location);
        VelaCoverage.Hit(Location);

        Assert.Single(VelaCoverage.Snapshot(), static hit => hit == Location);
    }

    private static DisposableBuffer Disposable(VelaAbiBuffer buffer) => new(buffer);

    private sealed class DisposableBuffer(VelaAbiBuffer buffer) : IDisposable
    {
        public VelaAbiBuffer Value => buffer;

        public void Dispose() => buffer.Free();
    }
}
