using Xunit;

namespace Vela.Runtime.Tests;

public sealed class DataReleaseTests
{
    [Fact]
    public void VectorDotProductMatchesWidenedScalarReference()
    {
        var random = new Random(406);
        foreach (var length in new[] { 0, 1, 15, 16, 31, 32, 63, 64, 255, 1_024, 70_001 })
        {
            var left = new byte[length];
            var right = new byte[length];
            random.NextBytes(left);
            random.NextBytes(right);
            var expected = left.Zip(right, (a, b) => (long)a * b).Sum();
            Assert.Equal(expected, VelaData.Dot(left, right, "test:1:1"));
            Array.Fill(left, byte.MaxValue);
            Assert.Equal(length * 65025L, VelaData.Dot(left, left, "test:1:1"));
        }

        Assert.Throws<VelaIoException>(() => VelaData.Dot(new byte[2], new byte[3], "test:1:1"));
    }

    [Fact]
    public async Task CancelledStreamsPreservePositionAndRespectLimits()
    {
        using var stream = new MemoryStream(new byte[] { 37, 42 });
        using var none = VelaCancellation.Create();
        using var cancellation = VelaCancellation.Create();
        cancellation.Cancel();
        await Assert.ThrowsAsync<VelaCancellationException>(() => VelaData.ReadAsync(stream, 2, cancellation, "test:1:1"));
        await Assert.ThrowsAsync<VelaCancellationException>(() => VelaData.WriteAsync(stream, new byte[1], cancellation, "test:1:1"));
        Assert.Equal(0L, stream.Position);
        await Assert.ThrowsAsync<VelaIoException>(() => VelaData.ReadAsync(stream, 16_777_217, none, "test:1:1"));
        var data = await VelaData.ReadAsync(stream, 100, none, "test:1:1");
        Assert.Equal("252A", Convert.ToHexString(data.Span));
    }
}
