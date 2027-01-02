using System.Globalization;
using System.Text.RegularExpressions;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Loops that choose what several elements keep at the same time, such as the least of two numbers.</summary>
public sealed class ChoiceLoopTests
{
    private const string Vectors = "VelaChoices.LastBlock";

    private static readonly int FirstSeed = Setting("VELA_RANDOM_SEED", 1);
    private static readonly int SeedCount = Setting("VELA_RANDOM_COUNT", 6);

    private static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>Gives a program the real numbers that only other code can give it.</summary>
    private static string WithSpecialNumbers(string generated) => generated
        .Replace(RandomChoices.Missing + "d", "double.NaN", StringComparison.Ordinal).Replace(RandomChoices.Endless + "d", "double.PositiveInfinity", StringComparison.Ordinal)
        .Replace(RandomChoices.Missing + "f", "float.NaN", StringComparison.Ordinal).Replace(RandomChoices.Endless + "f", "float.NegativeInfinity", StringComparison.Ordinal);

    [Fact]
    public void RandomProgramsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(FirstSeed, FirstSeed + SeedCount, options, seed =>
        {
            var source = RandomChoices.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false, WithSpecialNumbers);

            // Many loops do their last iterations without the tests of their indexes, after the blocks.
            var (actual, fastLoops) = WatchedElements.Run(source, WithSpecialNumbers);
            if (expected != actual)
            {
                var (left, right) = (expected.Split('\n'), actual.Split('\n'));
                var line = Enumerable.Range(0, Math.Min(left.Length, right.Length)).First(index => left[index] != right[index]);
                var place = Array.FindLastIndex(left, line, static text => text.StartsWith("function ", StringComparison.Ordinal));
                var file = Path.Combine(Path.GetTempPath(), $"vela-choices-{seed.ToString(CultureInfo.InvariantCulture)}.vela");
                File.WriteAllText(file, source);
                Assert.Fail($"Seed {seed}, {left[place].Trim()}, line {line - place}, program {file}\nchecked:   {left[line]}\noptimized: {right[line]}");
            }

            Assert.InRange(fastLoops, 100, int.MaxValue);
            Assert.InRange(GeneratedProgram.Generate(source, optimize: true).Split(Vectors).Length, 20, int.MaxValue);
            Assert.Contains("NaN", expected, StringComparison.Ordinal);
            Assert.Contains("overflow", expected, StringComparison.Ordinal);
        });
    }

    /// <summary>Returns the number of iterations that all the loops of a program need to use the blocks.</summary>
    private static int LeastIterations(string generated) => Regex.Matches(generated, @"VelaChoices\.HasBlocks<\w+>\(.*, (\d+)\)")
        .Max(static match => int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture));

    /// <summary>
    /// Runs a program with the blocks and without them. Its loops have to do at least two blocks, or the comparison would prove
    /// nothing.
    /// </summary>
    private static string RunBothWays(string source, int iterations, Func<string, string>? change = null)
    {
        Assert.InRange(LeastIterations(GeneratedProgram.Generate(source, optimize: true)), 1, iterations - 8);
        return GeneratedProgram.RunBothWays(source, change);
    }

    private const string Marks = """
        include vela.core.math as math;

        fn mark<T>(name: Text, values: Array<T>, format: Fn<(T), Text>) -> Void {
            var line = name;
            for value in values { line = $"{line} {format(value)}"; }
            print(line);
        }

        """;

    /// <summary>Writes a program that runs a loop with several lengths, and with a special number in each place.</summary>
    private static string EveryPlace(string type, string body, string special, string k, string header = "for i in 0..b.length", string lengths = "0..41") => $$"""
        {{Marks}}
        fn loop(a: Array<{{type}}>, b: Array<{{type}}>, k: {{type}}) -> Void { {{header}} { {{body}} } }
        fn main() -> Void {
            for length in {{lengths}} {
                for place in 0..length + 1 {
                    let a = Array<{{type}}>(length);
                    let b = Array<{{type}}>(length);
                    for i in 0..length { a[i] = {{type}}((i * 37) % 11); b[i] = {{type}}((i * 23) % 13); }
                    if place < length { a[place] = {{special}}; }
                    try { loop(a, b, {{k}}); } catch VelaRuntimeException error { print(error.message); }
                    mark("a", a, fn(x: {{type}}) -> Text { return $"{x}"; });
                    mark("b", b, fn(x: {{type}}) -> Text { return $"{x}"; });
                }
            }
        }
        """;

    [Theory]
    [InlineData("Int", "let c = a[i] + k; if c > b[i] { b[i] = c; }", "2147483645", "3", "Int addition")]
    [InlineData("Int", "let c = a[i] - k; if c < b[i] { b[i] = c; }", "-2147483646", "3", "Int subtraction")]
    [InlineData("Int", "b[i] = math.max(b[i], -a[i]);", "-2147483648", "3", "Int negation")]
    [InlineData("Int", "b[i] = math.min(b[i] + k, math.abs(a[i]));", "-2147483648", "3", "Int negation")]
    [InlineData("Int", "if a[i] > b[i] { b[i] = a[i] + k; } else { b[i] -= k; }", "2147483645", "3", "Int addition")]
    [InlineData("Long", "let c = a[i] + k; if b[i] < c { b[i] = c; }", "9223372036854775805L", "3L", "Long addition")]
    [InlineData("Long", "let c = k - a[i]; if b[i] >= c { b[i] = c; }", "-9223372036854775806L", "3L", "Long subtraction")]
    [InlineData("Long", "b[i] = a[i] + k;", "9223372036854775805L", "3L", "Long addition")]
    [InlineData("Double", "let c = a[i] + k; if c > b[i] { b[i] = c; }", "1.7e308", "1.7e308", "Double addition")]
    [InlineData("Double", "let c = a[i] * k; if c < b[i] { b[i] = c; }", RandomChoices.Missing, "3.0", "Double multiplication")]
    [InlineData("Double", "let c = k / a[i]; if c < b[i] { b[i] = c; }", "0.0", "3.0", "Double division")]
    [InlineData("Double", "let c = math.sqrt(a[i] * a[i] + 9.0); if c + b[i] > 2.0 { b[i] = math.sqrt(a[i]); }", "-4.0", "3.0", "Invalid arithmetic operation")]
    [InlineData("Float", "if a[i] < b[i] + k { b[i] = k / a[i]; }", "0.0f", "3.0f", "Float division")]
    [InlineData("Float", "let c = a[i] + k; if c >= b[i] { b[i] = c; }", "3.4e38f", "3.4e38f", "Float addition")]
    public void AFailureComesInTheSameIterationAndLeavesTheSameElements(string type, string body, string special, string k, string operation)
    {
        var header = new[] { "for i in 0..b.length", "for i in b.length - 1..=0 step -1" };
        Assert.All(header, text =>
        {
            var source = EveryPlace(type, body, special, k, text);
            var output = RunBothWays(source, 40, WithSpecialNumbers);

            // Each place of each length fails.
            Assert.InRange(output.Split(operation).Length - 1, 40 * 41 / 2, int.MaxValue);
        });
    }

    [Theory]
    [InlineData("Int", "if c < b[i] { b[i] = c; }")]
    [InlineData("Int", "if c > b[i] { b[i] = c; } else { b[i] = b[i] - k; }")]
    [InlineData("Long", "if c < b[i] { b[i] = c; }")]
    [InlineData("Double", "if b[i] > c { b[i] = c; }")]
    [InlineData("Float", "if c <= b[i] { b[i] = c; }")]
    public void AnIterationReadsWhatTheOnesBeforeHaveWritten(string type, string body)
    {
        var source = $$"""
            {{Marks}}
            fn up(a: Array<{{type}}>, b: Array<{{type}}>, k: {{type}}, from: Int, to: Int, moved: Int) -> Void {
                for i in from..to { let c = a[i + moved] + k; {{body}} }
            }
            fn down(a: Array<{{type}}>, b: Array<{{type}}>, k: {{type}}, from: Int, to: Int, moved: Int) -> Void {
                var i = to - 1;
                while i >= from { let c = a[i + moved] + k; {{body}} i -= 1; }
            }
            fn numbers(length: Int) -> Array<{{type}}> {
                let a = Array<{{type}}>(length);
                for i in 0..length { a[i] = {{type}}((i * 7919) % 1009); }
                return a;
            }
            fn main() -> Void {
                for length in 0..34 {
                    for moved in -8..9 {
                        let a = numbers(length + 16);
                        up(a, a, {{type}}(5), 8, length + 8, moved);
                        mark("up", a, fn(x: {{type}}) -> Text { return $"{x}"; });
                        let b = numbers(length + 16);
                        down(b, b, {{type}}(5), 8, length + 8, moved);
                        mark("down", b, fn(x: {{type}}) -> Text { return $"{x}"; });
                    }
                }

                // A distance of a block, or of several ones.
                for moved in [-64, -33, -32, -31, -24, -17, -16, -15, -12, -10, -9, 9, 16, 33] {
                    let a = numbers(300);
                    up(a, a, {{type}}(5), 70, 230, moved);
                    mark("up", a, fn(x: {{type}}) -> Text { return $"{x}"; });
                    let b = numbers(300);
                    down(b, b, {{type}}(5), 70, 230, moved);
                    mark("down", b, fn(x: {{type}}) -> Text { return $"{x}"; });
                }
            }
            """;
        Assert.Equal(5, GeneratedProgram.Generate(source, optimize: true).Split(Vectors).Length);
        _ = RunBothWays(source, 33);
    }

    [Theory]
    [InlineData("a[i] = b[i] + k; if c[i] > 9 { b[i] = c[i]; }")]
    [InlineData("a[i] = b[i]; c[i + 1] = b[i] + k;")]
    [InlineData("a[i + 1] = b[i]; b[i] = k; c[i] = math.max(c[i], b[i]);")]
    [InlineData("if b[i] > 4 { a[i] = k; } if b[i] < 9 { c[i + 1] = b[i]; }")]
    [InlineData("a[i] = k; b[i] = b[i] + c[7];")]
    public void SeveralParametersCanBeTheSameCollection(string body)
    {
        var source = $$"""
            {{Marks}}
            fn loop(a: Array<Int>, b: Array<Int>, c: Array<Int>, k: Int) -> Void { for i in 0..a.length - 1 { {{body}} } }
            fn numbers(seed: Int) -> Array<Int> {
                let a = Array<Int>(90);
                for i in 0..90 { a[i] = (i * seed) % 23; }
                return a;
            }
            fn main() -> Void {
                for same in 0..5 {
                    let a = numbers(7919);
                    let b = if same == 1 || same == 4 { a } else { numbers(104729) };
                    let c = if same == 2 || same == 4 { a } else if same == 3 { b } else { numbers(1299709) };
                    loop(a, b, c, 5);
                    mark("a", a, fn(x: Int) -> Text { return $"{x}"; });
                    mark("b", b, fn(x: Int) -> Text { return $"{x}"; });
                    mark("c", c, fn(x: Int) -> Text { return $"{x}"; });
                }
            }
            """;
        _ = RunBothWays(source, 89);
    }

    [Theory]
    [InlineData("let c = a[i] + k; if c < b[i] { b[i] = c; }", true)]
    [InlineData("if a[i] + k < b[i] { b[i] = a[i] + k; }", true)]
    [InlineData("if b[i] >= a[i] { b[i] = a[i]; }", true)]
    [InlineData("b[i] = math.max(a[i], b[i]);", true)]
    [InlineData("b[i] = if a[i] < k { k } else if a[i] > 100 { 100 } else { a[i] };", true)]
    [InlineData("if a[i] != k && !(b[i] == k || a[i] > 7) { b[i] = a[i]; } else { a[i] = k; }", true)]
    [InlineData("var c = a[i]; if c < 0 { c = -c; } if c > k { c = k; } b[i] = c;", true)]
    [InlineData("let at = i - 1; if a[at] + a[i] < b[i] { b[i] = a[at] + a[i]; }", true)]
    [InlineData("if a[n * k + i] + a[n * 2] < a[i] { a[i] = a[n * k + i] + a[n * 2]; }", true)]
    [InlineData("b[n - i] = math.min(a[n - i], a[n - i - 1]);", true)]
    [InlineData("if a[i] > k { b[i] = 1; }", true)]
    [InlineData("if a[i - 8] + k < a[i] { a[i] = a[i - 8] + k; }", true)]
    [InlineData("a[i] = math.min(a[i], a[i - 1] + k);", false)]
    [InlineData("a[i] = math.min(a[i], a[i - 7] + k);", false)]
    [InlineData("b[i] = a[i];", false)]
    [InlineData("if a[i] < a[b[i]] { a[i] = a[b[i]]; }", false)]
    [InlineData("if a[i] < k { b[i * 2] = a[i]; }", false)]
    [InlineData("if a[i] < k { b[i] = a[n - i]; }", false)]
    [InlineData("if a[i] < k { b[0] = a[i]; }", false)]
    [InlineData("if a[i] < k { total = a[i]; } b[i] = total;", false)]
    [InlineData("if a[i] < k { b[i] = a[i] * k; }", false)]
    [InlineData("if a[i] < k { b[i] = a[i] / 3; }", false)]
    [InlineData("if a[i] < k { b[i] = a[i]; } else { break; }", false)]
    [InlineData("if a[i] < k { b[i] = a[i]; print(i); }", false)]
    [InlineData("if a[i] < i { b[i] = a[i]; }", false)]
    [InlineData("if a[i] < longs[i] { b[i] = a[i]; }", false)]
    public void OnlyALoopThatChoosesNumbersIsRewritten(string body, bool isRewritten)
    {
        var source = $$"""
            include vela.core.math as math;
            fn loop(a: Array<Int>, b: Array<Int>, longs: Array<Long>, k: Int, n: Int) -> Void {
                var total = longs.length;
                for i in 8..n { {{body}} }
                print(total);
            }
            fn main() -> Void {
                let a = Array<Int>(400);
                let b = Array<Int>(400);
                let longs = Array<Long>(400);
                for i in 0..400 { a[i] = (i * 7919) % 101 - 9; b[i] = (i * 104729) % 97; }
                try { loop(a, b, longs, 3, 90); } catch VelaRuntimeException error { print(error.message); }
                for x in a { print(x); }
                for x in b { print(x); }
            }
            """;
        Assert.Equal(isRewritten, GeneratedProgram.Generate(source, optimize: true).Contains(Vectors, StringComparison.Ordinal));
        _ = isRewritten ? RunBothWays(source, 82) : GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("Int", "if a[i] > k { b[i] = k; }", true)]
    [InlineData("Int", "if a[i] > k { let s = a[i] + b[i]; if s < c[i] { c[i] = s; } }", true)]
    [InlineData("Int", "if a[i] > k { let s = a[i] + b[i]; let t = a[i] - b[i]; c[i] = math.max(s + k, t - k); }", false)]
    [InlineData("Int", "if a[i] != k && a[i] + b[i] < c[i] { c[i] = a[i] + b[i]; }", true)]
    [InlineData("Int", "if a[i] > k { c[i] = a[i] + 1; } else { c[i] = b[i] + 1; }", true)]
    [InlineData("Int", "if a[i] > k { a[i] = 1; } else if a[i] == 1 { b[i] = 2; } else if a[i] == 2 { c[i] = 3; } else { b[i] = 4; }", true)]
    [InlineData("Double", "if a[i] > k { a[i] = 1.0; } else if a[i] == 1.0 { b[i] = 2.0; } else if a[i] == 2.0 { c[i] = 3.0; } else { b[i] = 4.0; }", false)]
    [InlineData("Int", "b[i] = if a[i] > k && b[i] > k && c[i] > k { 1 } else { 0 };", true)]
    [InlineData("Int", "if a[i] > k { a[i] = 1; b[i] = k; c[i] = 2; }", true)]
    [InlineData("Int", "if a[i] >= b[i] { a[i] = a[i] - b[i]; }", true)]
    [InlineData("Int", "if a[i] >= b[i] { a[i] = a[i] - b[i]; c[i] = c[i] + b[i]; }", false)]
    [InlineData("Double", "if a[i] > k { b[i] = k; }", true)]
    [InlineData("Double", "if a[i] > k { b[i] = a[i] + k; }", true)]
    [InlineData("Double", "if a[i] > k { b[i] = (a[i] + k) * a[i]; }", false)]
    [InlineData("Double", "if a[i] > k { b[i] = math.sqrt(a[i]); }", false)]
    [InlineData("Double", "if a[i] > c[0] { b[i] = a[i] - c[0]; }", true)]
    [InlineData("Double", "if a[i] > c[0] && a[i] < k { b[i] = a[i] - c[0]; }", false)]
    [InlineData("Double", "b[i] = if a[i] > k { c[i] / a[i] } else { 0.0 };", false)]
    [InlineData("Double", "let s = c[i] / a[i]; if s < b[i] { b[i] = s; }", true)]
    [InlineData("Float", "if a[i] > k { b[i] = a[i] + k; }", true)]
    [InlineData("Float", "if a[i] > k { b[i] = c[i] / a[i]; }", false)]
    public void WorkThatFewIterationsReachIsNotDoneForAllOfThem(string type, string body, bool isRewritten)
    {
        // The blocks compute both sides of a condition, which would be slower when the normal loop skips most of the work.
        var source = $$"""
            {{Marks}}
            fn loop(a: Array<{{type}}>, b: Array<{{type}}>, c: Array<{{type}}>, k: {{type}}) -> Void { for i in 0..a.length { {{body}} } }
            fn main() -> Void {
                for limit in [-1, 3, 6, 50] {
                    let a = Array<{{type}}>(70);
                    let b = Array<{{type}}>(70);
                    let c = Array<{{type}}>(70);
                    for i in 0..70 { a[i] = {{type}}(1 + i * 7919 % 11); b[i] = {{type}}(i * 104729 % 13); c[i] = {{type}}(i * 7907 % 17); }
                    loop(a, b, c, {{type}}(limit));
                    mark("a", a, fn(x: {{type}}) -> Text { return $"{x}"; });
                    mark("b", b, fn(x: {{type}}) -> Text { return $"{x}"; });
                    mark("c", c, fn(x: {{type}}) -> Text { return $"{x}"; });
                }
            }
            """;
        Assert.Equal(isRewritten, GeneratedProgram.Generate(source, optimize: true).Contains(Vectors, StringComparison.Ordinal));
        _ = isRewritten ? RunBothWays(source, 70) : GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("Int", "let s = a[i] + k; if s < b[i] { b[i] = s; }", 12, 12)]
    [InlineData("Double", "let s = a[i] + k; if s < b[i] { b[i] = s; }", 12, 16)]
    [InlineData("Int", "if a[i] > b[i] { a[i] = b[i]; b[i] = k; c[i] = math.min(c[i], d[i]); }", 30, 80)]
    [InlineData("Int", "if a[i] > b[i] { c[i] = a[i]; d[i] = k; }", 24, 40)]
    [InlineData("Int", "if a[i] > b[i] { c[i] = a[i]; } else { d[i] = a[i]; }", 30, 60)]
    [InlineData("Double", "if a[i] > b[i] { c[i] = a[i]; d[i] = k; }", 41, 200)]
    public void ALoopNeedsIterationsThatPayForItsCollections(string type, string body, int from, int to)
    {
        // Each collection takes time before the first block, and some bodies save little in each iteration.
        var source = $$"""
            include vela.core.math as math;
            fn loop(a: Array<{{type}}>, b: Array<{{type}}>, c: Array<{{type}}>, d: Array<{{type}}>, k: {{type}}) -> Void { for i in 0..a.length { {{body}} } }
            fn main() -> Void { let a = Array<{{type}}>(9); loop(a, a, a, a, {{type}}(1)); print(a[0]); }
            """;
        Assert.InRange(LeastIterations(GeneratedProgram.Generate(source, optimize: true)), from, to);
    }

    [Theory]
    [InlineData("if LIMIT > LARGEST { b[i] = b[i] + a[i]; }")]
    [InlineData("b[i] = if 33554433 == 33554432 { a[i] } else { b[i] + a[i] };")]
    [InlineData("if a[i] < 16777217 { b[i] = b[i] + a[i]; }")]
    [InlineData("if LIMIT <= LARGEST || a[i] > 3 { b[i] = b[i] + a[i]; }")]
    public void TwoConstantsAreComparedInTheirOwnType(string body)
    {
        // Both have the same value as a number of type Float.
        var source = $$"""
            {{Marks}}
            const LIMIT: Int = 16777217;
            const LARGEST: Int = 16777216;
            fn loop(a: Array<Float>, b: Array<Float>) -> Void { for i in 0..a.length { {{body}} } }
            fn main() -> Void {
                let a = Array<Float>(70);
                let b = Array<Float>(70);
                for i in 0..70 { a[i] = if i % 3 == 0 { 16777216.0f } else { Float(i % 7) }; }
                loop(a, b);
                mark("b", b, fn(x: Float) -> Text { return $"{x}"; });
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void NamesOfIndexesDoNotMultiplyTheCode()
    {
        // Each index is the sum of the one before with itself, so writing its code in each place would double it each time.
        Assert.InRange(LengthOf(names: 14) - LengthOf(names: 10), 1, 2_000);

        static int LengthOf(int names)
        {
            var sums = string.Concat(Enumerable.Range(1, names).Select(static name => string.Create(CultureInfo.InvariantCulture, $"let j{name} = j{name - 1} + j{name - 1}; ")));
            var source = $"fn loop(a: Array<Int>, b: Array<Int>) -> Void {{ for i in 0..a.length {{ let j0 = i + i; {sums} if a[i] < b[i] {{ b[i] = a[i]; }} }} }} "
                + "fn main() -> Void { let a = Array<Int>(1); loop(a, a); print(a[0]); }";
            return GeneratedProgram.Generate(source, optimize: true).Length;
        }
    }

    [Theory]
    [InlineData("for j in 0..n { let c = extra + d[k * n + j]; if c < d[i * n + j] { d[i * n + j] = c; } }")]
    [InlineData("var j = 0; while j < n { let c = extra + d[k * n + j]; if c < d[i * n + j] { d[i * n + j] = c; } j += 1; }")]
    public void TheIterationsThatTheBlocksLeaveTestTheirIndexesOnce(string loop)
    {
        // A loop with few iterations does not run the blocks, and it must not take longer because it has them.
        var source = $$"""
            fn relax(d: Array<Int>, n: Int, k: Int, i: Int, extra: Int) -> Void { {{loop}} }
            fn main() -> Void {
                for n in [0, 1, 2, 5, 11, 12, 17, 40, 67] {
                    let d = Array<Int>(n * 3);
                    for at in 0..d.length { d[at] = (at * 7919) % 101; }
                    relax(d, n, 0, 2, 5);
                    relax(d, n, 2, 1, -3);
                    try { relax(d, n, 1, 3, 1); } catch VelaRuntimeException error { print(error.message); }
                    try { relax(d, n + 1, 0, 2, 1); } catch VelaRuntimeException error { print(error.message); }
                    for x in d { print(x); }
                }
            }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);
        var relax = generated[generated.IndexOf(" void relax(", StringComparison.Ordinal)..generated.IndexOf(" void main(", StringComparison.Ordinal)];
        Assert.InRange(relax.IndexOf(Vectors, StringComparison.Ordinal), 0, relax.IndexOf("__velaLinear", StringComparison.Ordinal));
        _ = RunBothWays(source, 67);
    }

    [Fact]
    public void TheFolderOfTheSourceDoesNotChangeTheLoops()
    {
        // The code of an operation has its place in the source, and a program is compiled with the complete path of its file.
        const string Source = """
            fn loop(a: Array<Int>, n: Int, y: Int) -> Void {
                for i in 0..n {
                    let here = y * n + i;
                    let up = here - n;
                    let next = (y + 1) * n + i + 1;
                    if a[up] > a[here] { a[here] = a[up] + a[next]; }
                }
            }
            fn main() -> Void {
                let a = Array<Int>(400);
                for i in 0..400 { a[i] = (i * 7919) % 101; }
                for y in 1..5 { loop(a, 50, y); }
                for x in a { print(x); }
            }
            """;
        var folder = "/" + string.Join('/', Enumerable.Repeat("a-folder-with-a-long-name", 12)) + "/";
        var near = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Contains(Vectors, near, StringComparison.Ordinal);
        Assert.Equal(near, GeneratedProgram.Generate(Source, optimize: true, folder + "program.vela").Replace(folder, string.Empty, StringComparison.Ordinal));
        _ = RunBothWays(Source, 50);
    }

    [Theory]
    [InlineData("let few = k + n;", "few", true)]
    [InlineData("let few = Array<Int>(8); few[n % 8] = k;", "few[n % 8]", false)]
    [InlineData("let bits = Array<Bool>(1024); bits[n] = k > 0;", "if bits[n] { 1 } else { 0 }", false)]
    public void AFunctionWithAnArrayInTheStackOrInBitsDoesNotCallTheBlocks(string local, string result, bool isRewritten)
    {
        // Such a function can check the indexes of a loop once, but its loops are the ones that it had before the blocks.
        var source = $$"""
            fn loop(a: Array<Int>, b: Array<Int>, k: Int, n: Int) -> Int {
                {{local}}
                for i in 0..n { if a[i] + k < b[i] { b[i] = a[i] + k; } }
                var i = 0;
                while i < n { if a[i] > b[i] + k { b[i] = a[i] - k; } i += 1; }
                return {{result}};
            }
            fn main() -> Void {
                let a = Array<Int>(90);
                let b = Array<Int>(90);
                for i in 0..90 { a[i] = (i * 7919) % 101 - 9; b[i] = (i * 104729) % 97; }
                print(loop(a, b, 3, 90));
                for x in b { print(x); }
            }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);
        var function = generated[generated.IndexOf(" int loop(", StringComparison.Ordinal)..generated.IndexOf(" void main(", StringComparison.Ordinal)];
        Assert.Equal(isRewritten ? 3 : 1, function.Split("VelaChoices.HasBlocks").Length);
        Assert.Contains("__velaLinear", function, StringComparison.Ordinal);
        _ = isRewritten ? RunBothWays(source, 90) : GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ALoopThatReadsWhatItHasJustWrittenDoesNotCallTheBlocks()
    {
        const string Source = """
            fn known(best: Array<Int>, k: Int) -> Void { for i in 9..best.length { if best[i - 9] + k < best[i] { best[i] = best[i - 9] + k; } } }
            fn coins(best: Array<Int>, coin: Int) -> Void { for i in coin..best.length { if best[i - coin] + 1 < best[i] { best[i] = best[i - coin] + 1; } } }
            fn down(best: Array<Int>, size: Int, k: Int) -> Void { for i in best.length - 1..=size step -1 { if best[i - size] + k > best[i] { best[i] = best[i - size] + k; } } }
            fn next(best: Array<Int>, k: Int) -> Void { for i in 0..best.length - 1 { if best[i + 1] + k < best[i] { best[i] = best[i + 1] + k; } } }
            fn main() -> Void {
                for coin in 1..40 {
                    let best = Array<Int>(150);
                    for i in 1..150 { best[i] = 1000 + (i * 7919) % 101; }
                    known(best, 40); coins(best, coin); down(best, coin, 3); next(best, 500);
                    for x in best { print(x); }
                }
            }
            """;
        var generated = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Contains("VelaChoices.AreFar<int>(-9)", generated, StringComparison.Ordinal);
        Assert.Equal(3, generated.Split("VelaChoices.AreFar").Length - 1);
        Assert.Equal(9, generated.Split(Vectors).Length);
        _ = RunBothWays(Source, 110);
    }

    [Fact]
    public void TheReportNamesTheLoopsAndTheProcessorThatTheyNeed()
    {
        const string Source = """
            include vela.core.math as math;
            fn lower(a: Array<Int>, b: Array<Int>, k: Int) -> Void { for i in 0..a.length { if a[i] + k < b[i] { b[i] = a[i] + k; } } }
            fn sink(a: Array<Int>, b: Array<Int>) -> Void { var i = 0; while i < a.length { if a[i] < b[i] { b[i] = a[i]; } i += 1; } }
            fn next(a: Array<Int>, b: Array<Int>) -> Void { for i in 1..a.length { b[i] = math.min(a[i - 1], a[i]); } }
            fn wide(a: Array<Long>, b: Array<Long>) -> Void { for i in 0..a.length { if a[i] < b[i] { b[i] = a[i]; } } }
            fn main() -> Void { let a = Array<Int>(20); lower(a, a, 1); sink(a, a); next(a, a); let b = Array<Long>(20); wide(b, b); }
            """;
        var messages = new List<string>();
        _ = VelaCompiler.Compile(new SourceText(Source, "test.vela"), new VelaCompileOptions { OptimizationReport = (site, applied, message) => messages.Add($"{site} {applied} {message}") });
        var chosen = messages.FindAll(static message => message.Contains(" True Chose the values", StringComparison.Ordinal)).ConvertAll(static message => (Line: message.Split(':')[1], message));
        Assert.Equal(["2", "3", "4", "5"], chosen.Select(static choice => choice.Line).Order(StringComparer.Ordinal));
        Assert.All(chosen, static choice => Assert.Equal(choice.Line == "5", choice.message.Contains("--cpu x86-64-v3", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnOperationThatAnElementDoesNotReachDoesNotStopItsBlock()
    {
        const string Source = """
            fn loop(a: Array<Int>, b: Array<Int>, k: Int) -> Void { for i in 0..a.length { if a[i] < k { b[i] = a[i] + k; } } }
            fn main() -> Void {
                let a = Array<Int>(90);
                for i in 0..90 { a[i] = if i % 3 == 0 { 2147483647 } else { i }; }
                let b = Array<Int>(90);
                loop(a, b, 80);
                for x in b { print(x); }
            }
            """;
        Assert.Matches(@"Tests \|= VelaChoices\.SumFailures\(.*\) & __velaChoice", GeneratedProgram.Generate(Source, optimize: true));
        Assert.DoesNotContain("overflow", RunBothWays(Source, 90), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("if a[i] != 9 && a[i] + k < b[i] { b[i] = a[i] + k; }", 1)]
    [InlineData("if a[i] > 5 { if a[i] + k < b[i] { b[i] = a[i] + k; } }", 1)]
    [InlineData("if a[i] > 5 { b[i] = a[i] + k; } else { b[i] = a[i] + k; }", 2)]
    [InlineData("if a[i] > 5 && a[i] + k < b[i] { b[i] = 1; } c[i] = a[i] + k;", 2)]
    [InlineData("c[i] = math.min(c[i], a[i]); if a[i] > 5 || a[i] + k < b[i] { b[i] = a[i] + k; }", 2)]
    [InlineData("c[i] = math.min(c[i], a[i]); if a[i] > 5 && a[i] + k < b[i] { b[i] = 1; } else { b[i] = a[i] + k; }", 2)]
    [InlineData("c[i] = a[i] + k; if a[i] > 5 { b[i] = a[i] + k; } else { b[i] = 0; }", 1)]
    [InlineData("let low = math.min(a[i], math.min(b[i], c[i])); if (a[i] < 2147483645 && a[i] + k < b[i]) || c[i] == 0 { b[i] = a[i] + k; } c[i] = low;", 2)]
    [InlineData("c[i] = math.min(c[i], a[i]); if c[i] < 20 { if a[i] != 9 && a[i] + k < b[i] { b[i] = a[i] + k; } }", 1)]
    [InlineData("c[i] = math.min(c[i], a[i]); if c[i] < 20 { if a[i] > 5 { b[i] = a[i] + k; } else { b[i] = a[i] + k; } }", 2)]
    public void AnOperationIsTestedAgainOnlyWhereItWasNot(string body, int tests)
    {
        var source = EveryPlace("Int", body, "2147483645", "3", lengths: "40..58").Replace("b: Array<Int>, k", "b: Array<Int>, c: Array<Int>, k", StringComparison.Ordinal)
            .Replace("loop(a, b, 3)", "loop(a, b, Array<Int>(length), 3)", StringComparison.Ordinal);
        var generated = GeneratedProgram.Generate(source, optimize: true);

        // The body is five times in the code: in the blocks of four vectors and in the ones of one.
        Assert.Equal(5 * tests, generated.Split("VelaChoices.SumFailures").Length - 1);
        _ = RunBothWays(source, 57);
    }

    [Theory]
    [InlineData("while i < end", "i += 1", true)]
    [InlineData("while i <= end", "i += 1", true)]
    [InlineData("while end > i", "i = i + 1", true)]
    [InlineData("while i < a.length", "i += 1", true)]
    [InlineData("while i < end + 1", "i += 1", true)]
    [InlineData("while i < end", "i += 2", false)]
    [InlineData("while i > end", "i += 1", false)]
    [InlineData("while i != end", "i += 1", false)]
    [InlineData("while i < end && i < 1000", "i += 1", false)]
    [InlineData("while i < a[0]", "i += 1", false)]
    public void AWhileThatCountsIsRewritten(string header, string step, bool isRewritten)
    {
        var source = $$"""
            fn loop(a: Array<Int>, b: Array<Int>, k: Int, start: Int, end: Int) -> Int {
                var i = start;
                {{header}} { let c = a[i] + k; if c < b[i] { b[i] = c; } {{step}}; }
                return i;
            }
            fn run(start: Int, end: Int, k: Int) -> Void {
                let a = Array<Int>(100);
                let b = Array<Int>(100);
                for i in 0..100 { a[i] = (i * 7919) % 101; b[i] = (i * 104729) % 97; }
                try { print(loop(a, b, k, start, end)); } catch VelaRuntimeException error { print(error.message); }
                for x in b { print(x); }
            }
            fn main() -> Void {
                run(0, 99, 5); run(3, 40, 5); run(40, 3, 5); run(0, 100, 5); run(0, 500, 5); run(-1, 50, 5); run(0, 99, 2147483600); run(0, 2147483647, 1);
            }
            """;
        Assert.Equal(isRewritten, GeneratedProgram.Generate(source, optimize: true).Contains(Vectors, StringComparison.Ordinal));
        _ = isRewritten ? RunBothWays(source, 99) : GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ACounterThatGoesPastTheEndOfItsTypeFailsAsBefore()
    {
        const string Source = """
            fn up(a: Array<Int>, moved: Int, start: Int, end: Int) -> Void {
                var i = start;
                while i <= end { if a[i - moved] < 5 { a[i - moved] = 5; } i += 1; }
                print(i);
            }
            fn down(a: Array<Int>, moved: Int, start: Int, end: Int) -> Void {
                var i = start;
                while i >= end { if a[i - moved] < 5 { a[i - moved] = 5; } i -= 1; }
                print(i);
            }
            fn range(a: Array<Int>, moved: Int, start: Int, end: Int) -> Void {
                for i in start..=end { if a[i - moved] < 5 { a[i - moved] = 5; } }
                for i in end..=start step -1 { if a[i - moved] < 6 { a[i - moved] = 6; } }
            }
            fn main() -> Void {
                let a = Array<Int>(64);
                try { up(a, 2147483647 - 63, 2147483647 - 63, 2147483647); } catch VelaRuntimeException error { print(error.message); }
                for x in a { print(x); }
                let b = Array<Int>(64);
                try { up(b, 2147483646 - 63, 2147483646 - 63, 2147483646); } catch VelaRuntimeException error { print(error.message); }
                for x in b { print(x); }
                let c = Array<Int>(64);
                try { down(c, -2147483648, -2147483648 + 63, -2147483648); } catch VelaRuntimeException error { print(error.message); }
                for x in c { print(x); }
                let d = Array<Int>(64);
                try { down(d, -2147483647, -2147483647 + 63, -2147483647); } catch VelaRuntimeException error { print(error.message); }
                for x in d { print(x); }
                let e = Array<Int>(64);
                try { range(e, 2147483647 - 63, 2147483647 - 63, 2147483647); } catch VelaRuntimeException error { print(error.message); }
                for x in e { print(x); }
                let f = Array<Int>(64);
                try { range(f, -2147483648, -2147483648, -2147483648 + 63); } catch VelaRuntimeException error { print(error.message); }
                for x in f { print(x); }
            }
            """;
        Assert.Equal(9, GeneratedProgram.Generate(Source, optimize: true).Split(Vectors).Length);
        Assert.Contains("overflow", RunBothWays(Source, 64), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Int", "0")]
    [InlineData("Int", "-3")]
    [InlineData("Long", "0")]
    [InlineData("Long", "-3")]
    [InlineData("Double", "0")]
    [InlineData("Double", "-3")]
    public void AnElementThatAllTheIterationsReadCanChangeInOneOfThem(string type, string diagonal)
    {
        var source = $$"""
            fn paths(d: Array<{{type}}>, n: Int) -> Void {
                for k in 0..n {
                    for i in 0..n {
                        for j in 0..n {
                            if d[i * n + k] + d[k * n + j] < d[i * n + j] { d[i * n + j] = d[i * n + k] + d[k * n + j]; }
                        }
                    }
                }
            }
            fn grow(d: Array<{{type}}>, place: Int) -> Void { for i in 0..d.length { d[i] = d[i] + d[place]; } }
            fn copy(d: Array<{{type}}>, other: Array<{{type}}>, place: Int) -> Void { for i in 0..d.length { if other[i] > d[place] { d[i] = other[i]; } } }
            fn main() -> Void {
                for n in [1, 5, 17, 40, 70] {
                    let d = Array<{{type}}>(n * n);
                    for i in 0..n * n { d[i] = {{type}}(1 + (i * 7919) % 1009); }
                    for i in 0..n { d[i * n + i] = {{type}}(if i % 23 == 7 { {{diagonal}} } else { 0 }); }
                    try { paths(d, n); } catch VelaRuntimeException error { print(error.message); }
                    for x in d { print(x); }
                }
                for place in 0..50 {
                    let d = Array<{{type}}>(50);
                    for i in 0..50 { d[i] = {{type}}(i % 7); }
                    grow(d, place);
                    for x in d { print(x); }
                    let other = Array<{{type}}>(50);
                    for i in 0..50 { other[i] = {{type}}((i * 7919) % 53); }
                    copy(d, other, place);
                    for x in d { print(x); }
                }
            }
            """;
        Assert.Contains("VelaChoices.Changes", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = RunBothWays(source, 50);
    }

    [Fact]
    public void AListNoticesOnlyTheChangesThatTheLoopMakes()
    {
        const string Source = """
            fn lower(list: List<Int>, a: List<Int>, k: Int) -> Void {
                for i in 0..list.count { if a[i] + k < list[i] { list[i] = a[i] + k; } }
            }
            fn fill(list: List<Int>, a: List<Int>, k: Int) -> Void {
                for i in 0..list.count { list[i] = if a[i] < k { a[i] } else { k }; }
            }
            fn mark(list: List<Int>, a: List<Int>, k: Int) -> Void {
                for i in 0..list.count { if a[i] < k { list[i] = k; } }
            }
            fn reading(list: List<Int>, work: Fn<(), Void>) -> Void {
                try { for x in list { work(); } print("no change"); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                let list = List<Int>();
                let a = List<Int>();
                for i in 0..50 { list.append(i); a.append(i); }
                reading(list, fn() -> Void { lower(list, a, 0); });
                reading(list, fn() -> Void { lower(list, a, 1); });
                reading(list, fn() -> Void { mark(list, a, -1); });
                reading(a, fn() -> Void { lower(list, a, -1); });
                reading(list, fn() -> Void { lower(list, a, -2); });
                reading(list, fn() -> Void { mark(list, a, 1); });
                reading(list, fn() -> Void { fill(list, a, 9); });
                reading(list, fn() -> Void { fill(list, a, 9); });
                a[49] = -7;
                reading(list, fn() -> Void { lower(list, a, 0); });
                for x in list { print(x); }
            }
            """;
        Assert.Equal(7, GeneratedProgram.Generate(Source, optimize: true).Split(Vectors).Length);
        Assert.Equal(5, RunBothWays(Source, 50).Split("The list changed while a loop was reading it.").Length - 1);
    }

    [Fact]
    public void AnElementThatTheConditionLeavesOutIsNotWritten()
    {
        // Another task can be using the other elements, so writing their old values again would lose what it writes.
        const string Source = """
            fn mark(a: Array<Int>, b: Array<Int>, k: Int) -> Void { for i in 0..a.length { if a[i] > k { b[i] = k; } } }
            fn lower(a: Array<Int>, b: Array<Int>, k: Int) -> Void { for i in 0..a.length { if a[i] > k && a[i] < b[i] { b[i] = a[i]; } } }
            fn both(a: Array<Int>, b: Array<Int>, k: Int) -> Void { for i in 0..a.length { if a[i] > b[i] { b[i] = k; } } }
            fn main() -> Void {
                let a = Array<Int>(90);
                for i in 0..90 { a[i] = (i * 7919) % 101; }
                let b = Array<Int>(90);
                mark(a, b, 50); for x in b { print(x); }
                lower(a, b, 20); for x in b { print(x); }
                both(a, b, 7); for x in b { print(x); }
            }
            """;
        var generated = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Equal(5, CountOfChosen("mark"));
        Assert.Equal(5, CountOfChosen("lower"));
        Assert.Equal(0, CountOfChosen("both"));
        _ = RunBothWays(Source, 90);

        int CountOfChosen(string function)
        {
            var start = generated.IndexOf($"static void {function}(", StringComparison.Ordinal);
            return generated[start..generated.IndexOf("internal static", start + 1, StringComparison.Ordinal)].Split("VelaChoices.StoreElement(").Length - 1;
        }
    }

    [Theory]
    [InlineData("if a[i] > k { b[i] = a[i]; c[i] = k; d[i] = 2; }", 1, 1, 1)]
    [InlineData("if a[i] > k { b[i] = a[i]; c[i] = a[i]; d[i] = a[i] + 1; }", 1, 1, 2)]
    [InlineData("if a[i] > k { b[i] = a[i]; c[i] = k; } else { d[i] = 2; }", 2, 1, 1)]
    [InlineData("if a[i] > k { b[i] = a[i]; if a[i] < 90 { c[i] = k; d[i] = 1; } }", 2, 1, 1)]
    [InlineData("if a[i] > k { b[i] = a[i]; c[i] = 1; } if a[i] < 20 { b[i] = k; d[i] = 1; }", 3, 1, 1)]
    [InlineData("if a[i] > k { b[i] = a[i]; } if a[i] < 90 { c[i] = b[i]; }", 2, 2, 2)]
    [InlineData("if a[i] > k { b[i] = a[i]; } c[i] = b[i]; if a[i] < 20 { b[i] = 3; }", 0, 2, 0)]
    public void TheElementsThatTheSameIterationsWriteAreFoundOnce(string body, int scans, int reads, int values)
    {
        var source = $$"""
            fn loop(a: Array<Int>, b: Array<Int>, c: Array<Int>, d: Array<Int>, k: Int) -> Void { for i in 0..a.length { {{body}} } }
            fn main() -> Void {
                for k in [-1, 5, 50, 100, 101] {
                    let a = Array<Int>(150);
                    for i in 0..150 { a[i] = if i < 40 { 60 } else { (i * 7919) % 101 }; }
                    let b = Array<Int>(150);
                    let c = Array<Int>(150);
                    let d = Array<Int>(150);
                    loop(a, b, c, d, k);
                    for x in b { print(x); }
                    for x in c { print(x); }
                    for x in d { print(x); }
                }
            }
            """;

        // The body is five times in the code: in the blocks of four vectors and in the ones of one.
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal(5 * scans, generated.Split("VelaChoices.Chosen(").Length - 1);

        // Reading an element that nobody uses is slow in an array that is larger than the cache.
        Assert.Equal(5 * reads, generated.Split("VelaLoops.Load(").Length - 1);

        // A write that chooses no element is very slow in memory that the program has not used yet.
        Assert.Equal(5 * scans, Regex.Count(generated, @"if \(\(\w+ = VelaChoices\.Chosen\(\w+\)\) != 0\)\s+\{\s+if \(VelaChoices\.AreAll<int>\(\w+\)\)"));

        // An element that is written alone is found once for all the arrays, and each vector goes to memory once for all its elements.
        Assert.Equal(5 * scans, generated.Split("VelaChoices.First(").Length - 1);
        Assert.Equal(5 * values, generated.Split("VelaChoices.Element(").Length - 1);
        Assert.Equal(5 * values, Regex.Count(generated, @"var \w+Values\d+ = "));
        Assert.DoesNotMatch(@"for \(; \w+ != 0;[^}]*Values\d+ = ", generated);
        _ = RunBothWays(source, 150);
    }

    [Fact]
    public void AMemberCanHaveTheNameOfAClassThatTheBlocksUse()
    {
        const string Source = """
            class Marks(count: Int) {
                Math: Int = 7;
                System: Int = 3;
                first: Array<Int> = Array<Int>(count);
                second: Array<Int> = Array<Int>(count);
                best: Array<Int> = Array<Int>(count);
                fn choose() -> Void { for i in 0..self.best.length { self.best[i] = if self.first[i] > self.second[i] { self.first[i] } else { self.second[i] + self.System }; } }
            }
            fn main() -> Void {
                let marks = Marks(50);
                for i in 0..50 { marks.first[i] = i * 7919 % 101; marks.second[i] = marks.Math * i % 97; }
                marks.choose();
                for x in marks.best { print(x); }
            }
            """;
        Assert.Contains("global::System.Math.Min(VelaChoices.Distance", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        _ = RunBothWays(Source, 50);
    }

    [Fact]
    public void ANameOfAnInnerBlockIsNotTheOneOfAnotherBlock()
    {
        const string Source = """
            fn loop(a: Array<Int>, b: Array<Int>, k: Int) -> Void {
                for i in 0..a.length { if a[i] > 5 { let c = a[i] + 1; if c > b[i] { b[i] = c; } } else { let d = b[i] + 2; b[i] = d; } }
            }
            fn again(a: Array<Int>, b: Array<Int>, k: Int) -> Void {
                for i in 0..a.length { if a[i] > 5 { let k = a[i] + 1; b[i] = k; } if b[i] > k { b[i] = k; } }
            }
            fn place(a: Array<Int>, b: Array<Int>, k: Int) -> Void {
                for i in 1..a.length { if a[i] > 5 { let k = i - 1; if a[k] > b[i] { b[i] = a[k]; } } if b[i] > k { b[i] = k; } }
            }
            fn main() -> Void {
                let a = Array<Int>(70);
                let b = Array<Int>(70);
                for i in 0..70 { a[i] = i * 7919 % 11; b[i] = i * 104729 % 13; }
                loop(a, b, 3); for x in b { print(x); }
                again(a, b, 9); for x in b { print(x); }
                place(a, b, 4); for x in b { print(x); }
            }
            """;
        _ = RunBothWays(Source, 69);
    }

    [Theory]
    [InlineData("Double", ".0", "if a[i] < b[i] { b[i] = a[i]; }")]
    [InlineData("Double", ".0", "if a[i] >= b[i] { b[i] = a[i]; }")]
    [InlineData("Double", ".0", "if !(a[i] < b[i]) { b[i] = a[i]; }")]
    [InlineData("Double", ".0", "if a[i] != b[i] || a[i] > 3.0 { b[i] = a[i]; }")]
    [InlineData("Double", ".0", "b[i] = math.min(a[i], b[i]);")]
    [InlineData("Double", ".0", "b[i] = math.max(b[i], math.abs(a[i]));")]
    [InlineData("Float", ".0f", "if b[i] > a[i] { b[i] = a[i]; }")]
    [InlineData("Float", ".0f", "b[i] = if a[i] == b[i] { b[i] } else { a[i] };")]
    public void RealNumbersKeepTheirSignAndWhatIsNotANumber(string type, string suffix, string body)
    {
        var (missing, endless) = (RandomChoices.Missing + suffix[2..], RandomChoices.Endless + suffix[2..]);
        var source = $$"""
            {{Marks}}
            fn loop(a: Array<{{type}}>, b: Array<{{type}}>) -> Void { for i in b.length - 1..=0 step -1 { {{body}} } }
            fn main() -> Void {
                let numbers = [0{{suffix}}, -0{{suffix}}, 1{{suffix}}, {{missing}}, {{endless}}, 4{{suffix}}];
                let a = Array<{{type}}>(2 * numbers.count * numbers.count);
                let b = Array<{{type}}>(a.length);
                for i in 0..a.length { a[i] = numbers[i % numbers.count]; b[i] = numbers[i / numbers.count % numbers.count]; }
                try { loop(a, b); } catch VelaRuntimeException error { print(error.message); }
                mark("b", b, fn(x: {{type}}) -> Text { return $"{x}"; });
            }
            """;
        Assert.Contains("NaN", RunBothWays(source, 72, WithSpecialNumbers), StringComparison.Ordinal);
    }

    [Fact]
    public void ALoopIsRewrittenInMethodsAsyncFunctionsAndFunctionValues()
    {
        const string Source = """
            include vela.core.math as math;
            class Grid(size: Int) {
                cells: Array<Int> = Array<Int>(size);
                var limit: Int = 7;
                fn cap(other: Array<Int>) -> Void { for i in 0..self.cells.length { let c = other[i] + self.limit; if c > self.cells[i] { self.cells[i] = c; } } }
                fn sink(other: Array<Int>) -> Void { var i = 0; while i < self.cells.length { self.cells[i] = math.min(self.cells[i], other[i]); i += 1; } }
            }
            async fn lower(a: Array<Int>, b: Array<Int>, k: Int) -> Int {
                for i in 0..a.length { let c = a[i] + k; if c < b[i] { b[i] = c; } }
                var i = b.length - 1;
                while i >= 0 { if a[i] > b[i] { b[i] = a[i]; } else { b[i] -= 1; } i -= 1; }
                return b[3];
            }
            fn best<T>(values: Array<T>, a: Array<Int>, b: Array<Int>) -> Int { for i in 0..a.length { b[i] = math.max(a[i], b[i]); } return values.length; }
            fn show(b: Array<Int>) -> Int { for x in b { print(x); } return b.length; }
            async fn main() -> Void {
                let a = Array<Int>(100);
                let b = Array<Int>(100);
                for i in 0..100 { a[i] = i * 7919 % 101; b[i] = i * 104729 % 97; }
                print(await lower(a, b, 4)); print(show(b));
                let grid = Grid(100);
                grid.cap(a); print(show(grid.cells));
                grid.sink(b); print(show(grid.cells));
                print(best<Int>(a, grid.cells, b)); print(show(b));
                let work = fn(k: Int) -> Int { for i in 0..100 { if a[i] + k > b[i] { b[i] = a[i] + k; } } return show(b); };
                print(work(9));
            }
            """;
        Assert.Equal(13, GeneratedProgram.Generate(Source, optimize: true).Split(Vectors).Length);
        _ = RunBothWays(Source, 100);
    }

    [Fact]
    public void AnIndexOutOfRangeFailsInTheSameIteration()
    {
        const string Source = """
            fn loop(a: Array<Int>, b: List<Int>, from: Int, to: Int, moved: Int) -> Void {
                for i in from..to { let c = a[i + moved]; if c > b[i] { b[i] = c; } }
            }
            fn main() -> Void {
                for moved in [-2147483648, -40, -1, 0, 1, 3, 40, 2147483647] {
                    for from in [-1, 0, 2] {
                        let a = Array<Int>(50);
                        let b = List<Int>();
                        for i in 0..50 { a[i] = i * 7919 % 101; b.append(i); }
                        try { loop(a, b, from, 50, moved); } catch VelaRuntimeException error { print(error.message); }
                        for x in b { print(x); }
                    }
                }
            }
            """;
        Assert.Contains("is outside the valid range", RunBothWays(Source, 48), StringComparison.Ordinal);
    }
}
