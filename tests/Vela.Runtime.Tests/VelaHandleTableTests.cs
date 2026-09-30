using Vela.Runtime.Interop;

namespace Vela.Runtime.Tests;

public sealed class VelaHandleTableTests
{
    [Fact]
    public void ReleasedHandleCannotResolveAfterSlotReuse()
    {
        using var table = new VelaHandleTable(ownerId: 7);
        var first = table.Create("first", VelaTypeContract.Text);
        Assert.True(table.Release(first).IsSuccess);
        var second = table.Create("second", VelaTypeContract.Text);
        Assert.NotEqual(first.Generation, second.Generation);
        Assert.Equal(VelaAbiStatus.StaleHandle, table.Resolve<string>(first, VelaTypeContract.Text).Status);
    }

    [Fact]
    public void ManyHandlesResolveAndRecycleIndependently()
    {
        using var table = new VelaHandleTable(ownerId: 7);
        var handles = new VelaHandle[10_000];
        for (var index = 0; index < handles.Length; index++)
        {
            handles[index] = table.Create(index.ToString(System.Globalization.CultureInfo.InvariantCulture), VelaTypeContract.Text);
        }

        Assert.Equal("9999", table.Resolve<string>(handles[^1], VelaTypeContract.Text).Value);
        Assert.True(table.Release(handles[42]).IsSuccess);
        var reused = table.Create("reused", VelaTypeContract.Text);

        Assert.Equal(handles[42].Slot, reused.Slot);
        Assert.Equal(VelaAbiStatus.StaleHandle, table.Resolve<string>(handles[42], VelaTypeContract.Text).Status);
        Assert.Equal("reused", table.Resolve<string>(reused, VelaTypeContract.Text).Value);
    }

    [Fact]
    public void ThrowingDisposeLeavesTableConsistent()
    {
        using var table = new VelaHandleTable(ownerId: 7);
        var handle = table.Create(new ThrowingResource(), VelaTypeContract.Object);

        Assert.Throws<InvalidOperationException>(() => table.Release(handle));
        Assert.Equal(VelaAbiStatus.StaleHandle, table.Resolve<ThrowingResource>(handle, VelaTypeContract.Object).Status);
        Assert.Equal(VelaAbiStatus.StaleHandle, table.Release(handle).Status);
    }

    [Fact]
    public void DisposeReleasesEveryValueEvenWhenOneThrows()
    {
        var table = new VelaHandleTable(ownerId: 7);
        var first = new CountingResource();
        var last = new CountingResource();
        _ = table.Create(first, VelaTypeContract.Object);
        _ = table.Create(new ThrowingResource(), VelaTypeContract.Object);
        _ = table.Create(last, VelaTypeContract.Object);

        Assert.Throws<InvalidOperationException>(table.Dispose);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, last.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => table.Create("late", VelaTypeContract.Text));
        table.Dispose();
    }

    private sealed class ThrowingResource : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("cleanup failed");
    }

    private sealed class CountingResource : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose() => DisposeCount++;
    }
}
