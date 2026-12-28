namespace Vela.Runtime.Tests;

public sealed class VelaProfilerTests
{
    [Fact]
    public void ThePathsPastTheLimitShareALine()
    {
        var stacks = new VelaProfiler.StackTimes(2);
        foreach (var path in new[] { "a", "a;b", "a;c", "a", "a;d" })
        {
            stacks.Add(path, 10);
        }

        Assert.Equal([("[other]", 20L), ("a", 20L), ("a;b", 10L)],
            stacks.Items.Select(static item => (item.Key, item.Value)).OrderBy(static item => item.Key, StringComparer.Ordinal));
    }
}
