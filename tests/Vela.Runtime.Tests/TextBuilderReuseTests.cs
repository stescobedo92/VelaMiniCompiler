using System.Text;

namespace Vela.Runtime.Tests;

/// <summary>Each thread keeps a few empty text builders, of a limited size and without the characters of the last texts.</summary>
public sealed class TextBuilderReuseTests
{
    [Fact]
    public void TheNextTextUsesTheSameTextBuilder() => OnANewThread(static () =>
    {
        var first = VelaTextBuilders.Take();
        Assert.Equal("text", VelaTextBuilders.Finish(first.Append("text")));
        var second = VelaTextBuilders.Take();
        Assert.Same(first, second);
        Assert.Equal(0, second.Length);

        // Nobody else can have it before it is free again.
        Assert.NotSame(second, VelaTextBuilders.Take());
        VelaTextBuilders.Give(second);
        Assert.Same(second, VelaTextBuilders.Take());
    });

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(1_000)]
    [InlineData(4_000)]
    public void AFreeTextBuilderDoesNotHaveTheLastText(int length) => OnANewThread(() =>
    {
        // A text in several blocks does not leave its text builder. The second time there is one block, which already had a text.
        for (var time = 0; time < 3; time++)
        {
            var builder = VelaTextBuilders.Take();
            for (var index = 0; index < length; index++)
            {
                _ = builder.Append('s');
            }

            Assert.Equal(length, VelaTextBuilders.Finish(builder).Length);
            var next = VelaTextBuilders.Take();
            Assert.True(time == 0 || ReferenceEquals(builder, next));
            next.Length = next.Capacity;
            Assert.Equal(new string('\0', next.Capacity), next.ToString());
            VelaTextBuilders.Give(next);
        }
    });

    [Fact]
    public void ALongTextDoesNotKeepItsMemory() => OnANewThread(static () =>
    {
        var long1 = VelaTextBuilders.Take().Append('x', 100_000);
        VelaTextBuilders.Give(long1);
        var next = VelaTextBuilders.Take();
        Assert.NotSame(long1, next);
        Assert.Equal(4_096, next.Capacity);

        // Only one text builder is that large, until there is another long text.
        Assert.Equal(new StringBuilder().Capacity, VelaTextBuilders.Take().Capacity);
        VelaTextBuilders.Give(next);
        Assert.Same(next, VelaTextBuilders.Take());
    });

    [Fact]
    public void TheMemoryOfATextInSeveralBlocksIsOneBlockForTheNextOne() => OnANewThread(static () =>
    {
        var builder = VelaTextBuilders.Take();
        for (var index = 0; index < 500; index++)
        {
            _ = builder.Append(index);
        }

        var capacity = builder.Capacity;
        VelaTextBuilders.Give(builder);
        var next = VelaTextBuilders.Take();
        Assert.NotSame(builder, next);
        Assert.Equal(capacity, next.Capacity);
        VelaTextBuilders.Give(next.Append('a', capacity));
        Assert.Same(next, VelaTextBuilders.Take());
    });

    [Fact]
    public void AThreadKeepsAFewTextBuilders() => OnANewThread(static () =>
    {
        StringBuilder[] builders = [.. Enumerable.Range(0, 6).Select(static _ => VelaTextBuilders.Take())];
        foreach (var builder in builders)
        {
            VelaTextBuilders.Give(builder.Append("text"));
        }

        Assert.Equal(builders[..4].Reverse(), Enumerable.Range(0, 4).Select(static _ => VelaTextBuilders.Take()));
        Assert.DoesNotContain(VelaTextBuilders.Take(), builders);
    });

    [Theory]
    [InlineData(5, 2)]
    [InlineData(5, 40)]
    [InlineData(30, 100)]
    [InlineData(100, 30)]
    [InlineData(3, 2_000)]
    public void ATextInsideAnotherDoesNotNeedMoreMemory(int texts, int length) => OnANewThread(() =>
    {
        var before = Measure(static () => new StringBuilder(), static builder => builder.ToString());
        var now = Measure(VelaTextBuilders.Take, VelaTextBuilders.Finish);
        Assert.True(now <= before, $"{now} {before}");

        long Measure(Func<StringBuilder> create, Func<StringBuilder, string> finish)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var time = 0; time < 100; time++)
            {
                var all = create();
                for (var text = 0; text < texts; text++)
                {
                    var one = create();
                    for (var index = 0; index < length; index++)
                    {
                        _ = one.Append('x');
                    }

                    _ = all.Append(finish(one));
                }

                _ = finish(all);
            }

            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
    });

    private static void OnANewThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
