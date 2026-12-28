using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class VelaLoopsTests
{
    [Fact]
    public void TheDistanceOfTwoIndexesSaysTheSameAsTheirWindows()
    {
        var items = new double[12];
        for (var count = 1; count <= items.Length; count++)
        {
            for (var written = 0; written + count <= items.Length; written++)
            {
                for (var read = 0; read + count <= items.Length; read++)
                {
                    Assert.Equal(
                        VelaLoops.AreIndependent(items.AsSpan(written, count), items.AsSpan(read, count)),
                        VelaLoops.AreIndependent(written, read, count));
                }
            }
        }
    }

    // An index that overflowed an Int can be so far. Its window is empty, so the answer does not matter.
    [Theory]
    [InlineData(long.MinValue, long.MaxValue)]
    [InlineData(long.MinValue, 0)]
    [InlineData(0, long.MinValue)]
    public void TheDistanceOfTwoIndexesNeverFails(long written, long read) => _ = VelaLoops.AreIndependent(written, read, int.MaxValue);
}
