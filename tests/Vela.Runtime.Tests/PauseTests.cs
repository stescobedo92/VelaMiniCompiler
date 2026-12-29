using System.Diagnostics;

namespace Vela.Runtime.Tests;

public sealed class PauseTests
{
    [Fact]
    public void AShortPauseIsShort()
    {
        using var pause = new VelaPause();
        Assert.True(pause.IsPrecise);
        var best = Enumerable.Range(0, 50).Min(_ => Measure(pause, 0.5));

        // Thread.Sleep takes a millisecond at least. On Windows it takes up to 16, and this pause can take a little over one.
        Assert.InRange(best.TotalMilliseconds, 0.2, OperatingSystem.IsWindows() ? 2 : 0.95);
    }

    [Fact]
    public void ALongPauseIsLong()
    {
        using var pause = new VelaPause();
        Assert.InRange(Measure(pause, 60).TotalMilliseconds, 55, 10_000);
    }

    private static TimeSpan Measure(VelaPause pause, double milliseconds)
    {
        var start = Stopwatch.GetTimestamp();
        pause.Wait(milliseconds);
        return Stopwatch.GetElapsedTime(start);
    }
}
