using Xunit;

namespace Vela.Backend.Tests;

public sealed class CodeWriterTests
{
    [Fact]
    public void WritingTheEndAgainDoesNotCopyTheRest()
    {
        const int times = 20_000;
        var line = new string('x', 100);
        var writer = new CodeWriter();
        var expected = new CodeWriter();
        for (var number = 0; number < 10; number++)
        {
            // The writer does not use the memory of the first lines again.
            writer.WriteLine(line);
            expected.WriteLine(line);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var time = 0; time < times; time++)
        {
            var start = writer.Length;
            for (var number = 0; number < 5; number++)
            {
                writer.WriteLine(line);
            }

            writer.Truncate(start);
            writer.WriteLine(line);
        }

        // The text has 4 MB. With a copy of it for each block, this would take hundreds.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40 * 1024 * 1024);
        for (var time = 0; time < times; time++)
        {
            expected.WriteLine(line);
        }

        Assert.Equal(expected.ToString(), writer.ToString());
    }
}
