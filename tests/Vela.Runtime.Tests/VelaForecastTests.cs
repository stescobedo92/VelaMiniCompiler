using System.Diagnostics;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The choice between the two versions of a generated loop.</summary>
public sealed class VelaForecastTests
{
    private const int Judged = 128;
    private const int Stretch = 8192;
    private const int LongLoop = 65_536;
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
    [InlineData(300, 0, false)]
    [InlineData(300, 1, false)]
    [InlineData(1000, 0, false)]
    [InlineData(5000, 0, false)]
    [InlineData(50_000, 0, true)]
    [InlineData(300, 300, true)]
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
                starts += Run(ref forecast, length, _ => random.Next(4) == 0 ? 1 : 0) > 0 ? 1 : 0;
            }

            Assert.Equal(isWorthIt, starts > 1000);
        }
    }

    // The normal version learns 131072 iterations, and then the versions take turns.
    [Theory]
    [InlineData(100)]
    [InlineData(3000)]
    [InlineData(10_000)]
    [InlineData(60_000)]
    public void TheFasterVersionWinsTheRace(int length)
    {
        // The loop before each turn of the normal version is part of it, but the clock starts after that loop.
        var learning = 1 + (131_072 / length);
        var turn = 1 + (4096 / length);
        var race = 1 + (4 * (1 + turn + turn));

        var forecast = default(VelaForecast);
        var others = Race(ref forecast, length, learning + race + (400_000 / length), normalTime: 200, otherTime: 0);
        Assert.InRange(others.IndexOf(true), learning + 1, learning + race);
        Assert.DoesNotContain(false, others.Skip(learning + race));

        forecast = default;
        others = Race(ref forecast, length, learning + race + (3_000_000 / length), normalTime: 0, otherTime: 200);
        Assert.InRange(others.IndexOf(true), learning + 1, learning + race);
        Assert.InRange(others.Count(static isOther => isOther), 1, turn);
    }

    // Before a turn of the normal version, a copy of it runs that the processor has not learned. It does not count.
    [Theory]
    [InlineData(20, 30, 20)]
    [InlineData(30, 20, 30)]
    [InlineData(20, 30, 60)]
    public void ASmallDifferenceDecidesTheRaceToo(int normalTime, int otherTime, int copyTime)
    {
        var forecast = default(VelaForecast);
        var others = Race(ref forecast, 5000, 200, normalTime, otherTime, copyTime).Count(static isOther => isOther);
        if (otherTime < normalTime)
        {
            Assert.InRange(others, 100, 200);
        }
        else
        {
            Assert.InRange(others, 1, 4);
        }
    }

    [Fact]
    public void TheVersionsRaceAgainBecauseTheDataCanChange()
    {
        var forecast = default(VelaForecast);
        Assert.True(Race(ref forecast, 10_000, 60, normalTime: 200, otherTime: 0)[^1]);
        var others = Race(ref forecast, 10_000, 400, normalTime: 0, otherTime: 20);
        Assert.InRange(others.LastIndexOf(true), 1, 100);
    }

    // The clock says less than the tests about a loop that starts once.
    [Fact]
    public void AVeryLongLoopDoesNotRace()
    {
        var random = new Random(20261228);
        var forecast = default(VelaForecast);
        Assert.Equal(LongLoop, Run(ref forecast, LongLoop, _ => random.Next(4), races: true));
        forecast = default;
        Assert.Equal(Judged, Run(ref forecast, LongLoop, static _ => 0, races: true));
        forecast = default;
        Assert.Equal(0, Run(ref forecast, LongLoop - 1, _ => random.Next(4), races: true));
    }

    [Fact]
    public void ALoopStopsWhenTheOneInsideItEndsTheTurn()
    {
        var forecast = InTurnOfTheOther();
        while (forecast.Starts(1000))
        {
            forecast.Begin(1000);
        }

        while (!forecast.Starts(1000))
        {
        }

        Assert.False(forecast.GoesOn());
        Assert.False(forecast.Stays(Enough));
    }

    // The length is a guess, and a while can have many more iterations.
    [Fact]
    public void ALoopThatIsLongerThanItSeemsLeavesTheRace()
    {
        var forecast = InTurnOfTheOther();
        var iterations = 0;
        do
        {
            while (forecast.GoesOn() && iterations < 10_000_000)
            {
                forecast.Remember(0, 0);
                iterations++;
            }
        }
        while (forecast.Stays(Enough));
        Assert.InRange(iterations, 1000, 2 * LongLoop);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALoopInsideItselfAlwaysEnds(bool races)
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
            var length = races ? 8 : 0;
            if (races ? forecast.Starts(length) : forecast.Starts())
            {
                forecast.Begin(length);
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

            forecast.End();
        }
    }

    /// <summary>Returns the forecast of a loop of 1000 iterations that has just started in a turn of the version without jumps.</summary>
    private static VelaForecast InTurnOfTheOther()
    {
        var forecast = default(VelaForecast);
        while (true)
        {
            if (forecast.Starts(1000))
            {
                forecast.Begin(1000);
                if (forecast.GoesOn())
                {
                    return forecast;
                }

                forecast.End();
            }
        }
    }

    /// <summary>Returns how many iterations of a loop use the version without jumps.</summary>
    private static int Run(ref VelaForecast forecast, int length, Func<int, int> end, bool races = false) => Run(ref forecast, length, end, races, out _);

    private static int Run(ref VelaForecast forecast, int length, Func<int, int> end, bool races, out bool hasStarted)
    {
        hasStarted = races ? forecast.Starts(length) : forecast.Starts();
        if (!hasStarted)
        {
            return 0;
        }

        forecast.Begin(races ? length : 0);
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

    /// <summary>Runs a loop many times. Returns whether each time used the version without jumps.</summary>
    /// <param name="normalTime">The least nanoseconds of an iteration of the normal version.</param>
    /// <param name="otherTime">The least nanoseconds of an iteration of the other one.</param>
    /// <param name="copyTime">The same for the normal code at the end of the other version, if it is not <paramref name="normalTime"/>.</param>
    private static List<bool> Race(ref VelaForecast forecast, int length, int loops, int normalTime, int otherTime, int? copyTime = null)
    {
        var random = new Random(20261228);
        var others = new List<bool>();
        for (var loop = 0; loop < loops; loop++)
        {
            var end = Stopwatch.GetTimestamp();
            var isOther = Run(ref forecast, length, _ => random.Next(4), races: true, out var isCopy) == length;
            end += (isOther ? otherTime : isCopy ? copyTime ?? normalTime : normalTime) * (long)length * Stopwatch.Frequency / 1_000_000_000;
            while (Stopwatch.GetTimestamp() < end)
            {
                Thread.SpinWait(1);
            }

            forecast.End();
            others.Add(isOther);
        }

        return others;
    }
}
