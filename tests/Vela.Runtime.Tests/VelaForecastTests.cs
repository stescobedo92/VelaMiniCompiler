using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The choice between the two versions of a generated loop.</summary>
public sealed class VelaForecastTests
{
    private const int Judged = 128;
    private const int Stretch = 2048;
    private const int Enough = 16;

    // Ends that repeat one of the last four are easy to guess.
    [Theory]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("0123")]
    [InlineData("0011")]
    [InlineData("0000000000000001")]
    public void EndsThatRepeatChooseTheNormalVersion(string pattern)
    {
        var forecast = default(VelaForecast);
        Assert.Equal(Judged, Run(ref forecast, 10_000, index => pattern[index % pattern.Length] - '0'));
        Assert.False(forecast.Starts());
    }

    [Fact]
    public void EndsWithoutAnOrderChooseTheVersionWithoutJumps()
    {
        var random = new Random(20261228);
        var forecast = default(VelaForecast);
        Assert.Equal(100_000, Run(ref forecast, 100_000, _ => random.Next(4)));
        Assert.True(forecast.Starts());
    }

    // The version without jumps has one for each group of elements too, so it guesses the group as badly as the normal one.
    [Fact]
    public void EndsInAnotherGroupAreHardForBothVersions()
    {
        var random = new Random(20261228);
        var forecast = default(VelaForecast);
        Assert.Equal(Judged, Run(ref forecast, 10_000, _ => random.Next(4) << 2));
    }

    [Fact]
    public void TheTwoPlacesOfALoopAddTheirWrongGuesses()
    {
        foreach (var (places, expected) in new[] { (1, Judged), (2, 1000) })
        {
            var forecast = default(VelaForecast);
            Assert.True(forecast.Starts());
            forecast.Begin();
            var iterations = 0;
            do
            {
                while (forecast.GoesOn() && iterations < 1000)
                {
                    // One end of each twenty is different.
                    for (var place = 0; place < places; place++)
                    {
                        forecast.Remember(place, (iterations + (place * 10)) % 20 == 0 ? 1 : 0);
                    }

                    iterations++;
                }
            }
            while (forecast.Stays(Enough));
            Assert.Equal(expected, iterations);
        }
    }

    [Fact]
    public void EachTimeThatTheNormalVersionIsBetterItRunsMoreTimes()
    {
        var forecast = default(VelaForecast);
        Assert.Equal(Judged, Run(ref forecast, 1000, static _ => 0));
        for (var expected = 1; expected <= 4095; expected = (expected * 2) + 1)
        {
            var rest = 0;
            while (Run(ref forecast, 1000, static _ => 0) == 0)
            {
                rest++;
            }

            Assert.Equal(Math.Min(expected, 1023), rest);
        }
    }

    [Fact]
    public void ALoopThatBecomesEasyGoesBackToTheNormalVersion()
    {
        var random = new Random(20261228);
        var forecast = default(VelaForecast);
        var iterations = Run(ref forecast, 100_000, index => index < 5000 ? random.Next(4) : 0);
        Assert.InRange(iterations, 5000, 5000 + Stretch + (2 * Judged));
    }

    // The processor learns a loop that does the same each time, even without an order in it.
    [Theory]
    [InlineData(10, 0, false)]
    [InlineData(100, 0, false)]
    [InlineData(100, 1, false)]
    [InlineData(1000, 0, false)]
    [InlineData(20_000, 0, true)]
    [InlineData(100, 100, true)]
    [InlineData(1000, 1000, true)]
    public void ALoopThatDoesTheSameEachTimeIsEasyUntilItIsTooLong(int length, int changes, bool isHard)
    {
        var random = new Random(20261228);
        var forecast = default(VelaForecast);
        var ends = Enumerable.Range(0, length).Select(_ => random.Next(4)).ToArray();
        var iterations = 0;
        var loops = 4_000_000 / length;
        for (var loop = 0; loop < loops; loop++)
        {
            iterations += Run(ref forecast, length, index => ends[index]);
            for (var change = 0; change < changes; change++)
            {
                ends[random.Next(length)] = random.Next(4);
            }
        }

        Assert.InRange(iterations / (double)(loops * length), isHard ? 0.9 : 0, isHard ? 1 : 0.2);
    }

    [Fact]
    public void ALoopWithFewIterationsPaysForItsStarts()
    {
        var random = new Random(20261228);
        foreach (var (length, isWorthIt) in new[] { (1, false), (40, true) })
        {
            var forecast = default(VelaForecast);
            var starts = 0;
            for (var loop = 0; loop < 2000; loop++)
            {
                if (!forecast.Starts())
                {
                    continue;
                }

                starts++;
                forecast.Begin();
                var iterations = 0;
                do
                {
                    while (forecast.GoesOn() && iterations < length)
                    {
                        if (!forecast.IsSettled)
                        {
                            forecast.Remember(0, random.Next(4) == 0 ? 1 : 0);
                        }

                        iterations++;
                    }
                }
                while (forecast.Stays(Enough));
            }

            Assert.Equal(isWorthIt, starts > 1000);
        }
    }

    [Fact]
    public void TheConditionRemembersWhichOperandEndsIt()
    {
        var one = default(VelaForecast);
        var other = default(VelaForecast);
        for (var end = 0; end <= 4; end++)
        {
            Assert.True(one.Ends(0, end == 0, end == 1, end == 2, end == 3));
            other.Remember(0, end == 4 ? 4 : end);
            Assert.Equal(other, one);
        }

        // The first one that ends it counts.
        Assert.True(one.Ends(1, false, true, true));
        other.Remember(1, 1);
        Assert.Equal(other, one);
    }

    [Fact]
    public void ALoopInsideItselfAlwaysEnds()
    {
        var random = new Random(20261228);
        var forecast = default(VelaForecast);
        var iterations = 0;
        Nest(ref forecast, 6);
        Assert.Equal(8 + 64 + 512 + 4096 + 32768 + 262144, iterations);

        void Nest(ref VelaForecast forecast, int depth)
        {
            if (depth == 0)
            {
                return;
            }

            var index = 0;
            if (forecast.Starts())
            {
                forecast.Begin();
                do
                {
                    for (; forecast.GoesOn() && index < 8; index++)
                    {
                        forecast.Remember(0, random.Next(depth));
                        iterations++;
                        Nest(ref forecast, depth - 1);
                    }
                }
                while (forecast.Stays(Enough));
            }

            for (; index < 8; index++)
            {
                iterations++;
                Nest(ref forecast, depth - 1);
            }
        }
    }

    /// <summary>Returns how many iterations of a loop use the version without jumps.</summary>
    private static int Run(ref VelaForecast forecast, int length, Func<int, int> end)
    {
        if (!forecast.Starts())
        {
            return 0;
        }

        forecast.Begin();
        var iterations = 0;
        do
        {
            while (forecast.GoesOn() && iterations < length)
            {
                if (!forecast.IsSettled)
                {
                    forecast.Remember(0, end(iterations));
                }

                iterations++;
            }
        }
        while (forecast.Stays(Enough));
        return iterations;
    }
}
