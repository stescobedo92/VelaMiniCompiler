using System.Diagnostics;

namespace Vela.Runtime.Tests;

public sealed class PauseTests
{
    [Fact]
    public void AShortPauseIsShort()
    {
        using var pause = new VelaPause(0.5);
        Assert.True(pause.IsPrecise);
        var best = Enumerable.Range(0, 50).Min(_ => Measure(pause));

        // Thread.Sleep takes a millisecond at least. On Windows it takes up to 16, and this pause can take a little over one.
        Assert.InRange(best.TotalMilliseconds, 0.2, OperatingSystem.IsWindows() ? 2 : 0.95);
    }

    [Fact]
    public void ALongPauseIsLong()
    {
        using var pause = new VelaPause(60);
        Assert.InRange(Measure(pause).TotalMilliseconds, 55, 10_000);
    }

    private static TimeSpan Measure(VelaPause pause)
    {
        var start = Stopwatch.GetTimestamp();
        pause.Wait();
        return Stopwatch.GetElapsedTime(start);
    }
}
