using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Loops that move an index over elements, which compare several elements at once.</summary>
public sealed class ScanTests
{
    [Fact]
    public void RandomScansGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 5, options, seed =>
        {
            var source = RandomScans.Create(seed, hasConditions: false);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            Assert.Contains("VelaScan.", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("while a[i] < x { i += 1; }", "Up<int, VelaScan.Less>(__velaItems0, i, int.MaxValue, x")]
    [InlineData("while x > a[i] { i = i + 1; }", "Up<int, VelaScan.Less>(__velaItems0, i, int.MaxValue, x")]
    [InlineData("while a[i] <= 4 { i -= 1; }", "Down<int, VelaScan.LessOrEqual>(__velaItems0, i, 0, 4")]
    [InlineData("while i < a.length && a[i] != x { i += 1; }", "Up<int, VelaScan.Different>(__velaItems0, i, __velaItems0.Length, x")]
    [InlineData("while a[i] == x && i <= n { i += 1; }", "Up<int, VelaScan.Equal>(__velaItems0, i, VelaScan.After(n), x")]
    [InlineData("while i >= 0 && a[i] >= x { i -= 1; }", "Down<int, VelaScan.GreaterOrEqual>(__velaItems0, i, 0, x")]
    [InlineData("while 0 < i && a[i] > x { i -= 1; }", "Down<int, VelaScan.Greater>(__velaItems0, i, VelaScan.After(0), x")]
    [InlineData("while i <= x && a[i] >= 0 { i += 1; }", "Up<int, VelaScan.GreaterOrEqual>(__velaItems0, i, VelaScan.After(x), 0")]
    [InlineData("while i >= x && a[i] >= 0 { i -= 1; }", "Down<int, VelaScan.GreaterOrEqual>(__velaItems0, i, x, 0")]
    [InlineData("while !flags[i] { i += 1; }", "Up<byte, VelaScan.Equal>(VelaScan.Flags(__velaItems0), i, int.MaxValue, 0")]
    [InlineData("while flags[i] { i += 1; }", "Up<byte, VelaScan.Different>(VelaScan.Flags(__velaItems0), i, int.MaxValue, 0")]
    [InlineData("while list[i] < x { i += 1; }", "Up<int, VelaScan.Less>(list.Items, i, int.MaxValue, x")]

    // The condition has something else, or the value has another type.
    [InlineData("while a[i] < a[0] { i += 1; }", null)]
    [InlineData("while a[i] < i { i += 1; }", null)]
    [InlineData("while a[i] < x + n { i += 1; }", null)]
    [InlineData("while a[i] < 2.5 { i += 1; }", null)]
    [InlineData("while d[i] < 2.5 { i += 1; }", null)]
    [InlineData("while a[i + 1] < x { i += 1; }", null)]
    [InlineData("while a[i] < x || flags[i] { i += 1; }", null)]
    [InlineData("while a[i] < x && a[i] != n { i += 1; }", null)]
    [InlineData("while (a[i] & 1) == 0 { i += 1; }", null)]
    [InlineData("while i > 0 && a[i] < x { i += 1; }", null)]
    [InlineData("while i < n { i += 1; }", null)]

    // The body does something else.
    [InlineData("while a[i] < x { i += 2; }", null)]
    [InlineData("while a[i] < x { i += n + 2; }", null)]
    [InlineData("while a[i] < x { a[i] += 1; }", null)]
    [InlineData("while a[i] < x { i += 1; total += 1; }", null)]
    public void OnlyLoopsThatMoveAnIndexCompareSeveralElements(string loop, string? expected)
    {
        var source = $$"""
            fn run(numbers: Array<Int>, flags: Array<Bool>, d: Array<Double>, list: List<Int>, from: Int, n: Int, x: Int) -> Text {
                var a = numbers;
                var i = from;
                var total = 0;
                var r = 0;
                while r < 300 {
                    {{loop}}
                    if x == 100 { a = Array<Int>(1); }
                    i += r;
                    total += a[r];
                    r = if r == 2 { 300 } else { r + 1 };
                }
                return $"{i} {total}";
            }

            fn main() -> Void {
                for size in 0..12 {
                    for x in -1..6 {
                        for from in -1..=size {
                            let a = Array<Int>(size);
                            let flags = Array<Bool>(size);
                            let d = Array<Double>(size);
                            let list = List<Int>();
                            for k in 0..size {
                                a[k] = k * 5 % 7;
                                flags[k] = k % 9 == 8;
                                d[k] = Double(a[k]);
                                list.append(a[k]);
                            }
                            try {
                                print(run(a, flags, d, list, from, size - 1, x));
                            } catch VelaRuntimeException error {
                                print(error.message);
                            }
                            var numbers = "";
                            for k in a { numbers += $"{k} "; }
                            print(numbers);
                        }
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        if (expected is null)
        {
            Assert.DoesNotContain("VelaScan.", generated, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"i = VelaScan.{expected}, ref __velaForecast0, 0);", generated, StringComparison.Ordinal);
        }
    }

    // The processor learns the order of a few elements, so the loop has to look long when it starts.
    [Theory]
    [InlineData("while i < n", "(long)n - (long)i")]
    [InlineData("while a.length > i && total >= 0", "(long)__velaItems0.Length - (long)i")]
    [InlineData("while total >= 0 && i + 1 <= a.length", "(long)total - (long)0")]
    [InlineData("while i + 1 <= a.length", "(long)__velaItems0.Length - ((long)i + (long)1)")]
    [InlineData("while !seen && 2147483647 >= i && i < n", "(long)2147483647 - (long)i")]
    [InlineData("for r in 0..n", "(long)__velaRangeEnd0 - __velaRangeStart0")]
    [InlineData("while !seen", null)]
    [InlineData("while a[i] < 100", null)]
    public void AShortLoopKeepsItsScans(string loop, string? length)
    {
        var source = $$"""
            fn run(a: Array<Int>, n: Int) -> Int {
                var i = 0;
                var total = 0;
                var seen = false;
                {{loop}} {
                    while i < n && a[i] < 7 { i += 1; }
                    i += 1;
                    total += 1;
                    if i >= n { seen = true; i = i + 0; }
                }
                return total;
            }

            fn main() -> Void {
                for size in [1, 255, 256, 257, 2000] {
                    let a = Array<Int>(size);
                    for k in 0..size { a[k] = k * 5 % 11; }
                    try { print(run(a, size)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        if (length is null)
        {
            Assert.DoesNotContain("VelaScan.", generated, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"if ({length} >= 256 && __velaForecast0.Starts())", generated, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AScanOutsideALoopComparesOneElementAtATime()
    {
        const string source = """
            fn find(a: Array<Int>, x: Int) -> Int {
                var i = 0;
                while i < a.length && a[i] != x { i += 1; }
                return i;
            }

            fn main() -> Void {
                let a = Array<Int>(40);
                for k in 0..40 { a[k] = k * 7 % 41; }
                for x in 0..42 { print(find(a, x)); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.DoesNotContain("VelaForecast", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void TheScansOfAPartitionShareTheForecastAndTheirChecks()
    {
        const string source = """
            fn sort(a: Array<Int>, low: Int, high: Int) -> Void {
                var i = low;
                var j = high;
                let pivot = a[(low + high) / 2];
                while i <= j {
                    while a[i] < pivot { i += 1; }
                    while a[j] > pivot { j -= 1; }
                    if i <= j {
                        let t = a[i];
                        a[i] = a[j];
                        a[j] = t;
                        i += 1;
                        j -= 1;
                    }
                }
                if low < j { sort(a, low, j); }
                if i < high { sort(a, i, high); }
            }

            fn main() -> Void {
                for size in [1, 2, 3, 10, 100, 1000] {
                    let a = Array<Int>(size);
                    var k = 1;
                    for i in 0..size { k = k * 32749 % 65521; a[i] = k % (size + 2); }
                    sort(a, 0, size - 1);
                    for x in a { print(x); }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("i = VelaScan.Up<int, VelaScan.Less>(__velaItems0, i, int.MaxValue, pivot, ref __velaForecast0, 0);", generated, StringComparison.Ordinal);
        Assert.Contains("j = VelaScan.Down<int, VelaScan.Greater>(__velaItems0, j, 0, pivot, ref __velaForecast0, 1);", generated, StringComparison.Ordinal);

        // Both scans and the exchange have read the elements, so moving the indexes cannot overflow.
        Assert.DoesNotContain("Increase(i, 1", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Decrease(j, 1", generated, StringComparison.Ordinal);
    }
}
