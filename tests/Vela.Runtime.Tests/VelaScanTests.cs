using System.Numerics;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The scans of the generated loops, compared with a loop that tests one element at a time.</summary>
public sealed class VelaScanTests
{
    // Around one group of each type of element and around several.
    private static readonly int[] Sizes = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 33, 50];

    private readonly Random _random = new(20261228);
    private VelaForecast _forecast;

    [Fact]
    public void AScanOfIntsStopsWhereTheLoopDoes() => Check([int.MinValue, -1, 0, 1, 7, int.MaxValue]);

    [Fact]
    public void AScanOfUIntsStopsWhereTheLoopDoes() => Check([0U, 1U, 7U, 1U << 31, uint.MaxValue]);

    [Fact]
    public void AScanOfLongsStopsWhereTheLoopDoes() => Check([long.MinValue, -1L << 32, -1, 0, 1, 1L << 32, long.MaxValue]);

    [Fact]
    public void AScanOfFlagsStopsWhereTheLoopDoes()
    {
        foreach (var size in Sizes)
        {
            var flags = new bool[size];
            for (var round = 0; round < 20; round++)
            {
                Array.Fill(flags, round % 2 == 0);
                if (size > 0)
                {
                    flags[_random.Next(size)] ^= true;
                }

                Compare<byte, VelaScan.Equal>(VelaScan.Flags(flags), 0, static (element, value) => element == value);
                Compare<byte, VelaScan.Different>(VelaScan.Flags(flags), 0, static (element, value) => element != value);
            }
        }
    }

    [Fact]
    public void TheLargestIndexHasNoOneAfterIt()
    {
        Assert.Equal(1, VelaScan.After(0));
        Assert.Equal(int.MinValue + 1, VelaScan.After(int.MinValue));
        Assert.Equal(int.MaxValue, VelaScan.After(int.MaxValue - 1));
        Assert.Equal(int.MaxValue, VelaScan.After(int.MaxValue));
    }

    private void Check<T>(T[] values)
        where T : unmanaged, IComparisonOperators<T, T, bool>
    {
        foreach (var size in Sizes)
        {
            for (var round = 0; round < 12; round++)
            {
                // Mostly one value, so that the scans are long.
                var common = values[_random.Next(values.Length)];
                var items = Enumerable.Range(0, size).Select(_ => _random.Next(10) == 0 ? values[_random.Next(values.Length)] : common).ToArray();
                foreach (var value in values)
                {
                    Compare<T, VelaScan.Less>(items, value, static (element, value) => element < value);
                    Compare<T, VelaScan.LessOrEqual>(items, value, static (element, value) => element <= value);
                    Compare<T, VelaScan.Greater>(items, value, static (element, value) => element > value);
                    Compare<T, VelaScan.GreaterOrEqual>(items, value, static (element, value) => element >= value);
                    Compare<T, VelaScan.Equal>(items, value, static (element, value) => element == value);
                    Compare<T, VelaScan.Different>(items, value, static (element, value) => element != value);
                }
            }
        }
    }

    /// <summary>
    /// Checks that a scan never goes past the place where the loop stops, and that it reaches that place unless there are
    /// fewer elements than a group before the limit.
    /// </summary>
    private void Compare<T, TTest>(ReadOnlySpan<T> items, T value, Func<T, T, bool> passes)
        where T : unmanaged
        where TTest : IVelaScanTest
    {
        var group = Math.Max(System.Runtime.Intrinsics.Vector128<T>.Count, 4);
        int[] edges = [int.MinValue, -1, 0, items.Length - 1, items.Length, items.Length + 1, int.MaxValue, _random.Next(items.Length + 1), _random.Next(items.Length + 1)];
        foreach (var start in edges)
        {
            foreach (var bound in edges)
            {
                var end = start;
                while (end >= 0 && end < items.Length && end < bound && passes(items[end], value))
                {
                    end++;
                }

                var actual = VelaScan.Up<T, TTest>(items, start, bound, value, ref _forecast, 0);
                Assert.InRange(actual, start, end);
                if (System.Runtime.Intrinsics.X86.Sse2.IsSupported)
                {
                    Assert.True(actual == end || (start < 0 && actual == start) || Math.Min(items.Length, bound) - actual < group);
                }

                end = start;
                while (end >= 0 && end < items.Length && end >= bound && passes(items[end], value))
                {
                    end--;
                }

                actual = VelaScan.Down<T, TTest>(items, start, bound, value, ref _forecast, 1);
                Assert.InRange(actual, end, start);
                if (System.Runtime.Intrinsics.X86.Sse2.IsSupported)
                {
                    Assert.True(actual == end || (start >= items.Length && actual == start) || (long)actual - Math.Max(0, bound) < group - 1);
                }
            }
        }
    }
}
