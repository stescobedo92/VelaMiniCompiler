using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class KeptElementsTests
{
    private const string Kept = "__velaKept";

    [Fact]
    public void RandomLoopsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 5, options, seed =>
        {
            var source = RandomLoops.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            Assert.Contains(Kept, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void TheDistanceBetweenTwoListsKeepsTheElementsOfBothRows()
    {
        const string source = """
            fn distance(a: Array<Int>, b: Array<Int>, n: Int) -> Int {
                var previous = Array<Int>(n + 1);
                var current = Array<Int>(n + 1);
                for j in 0..=n { previous[j] = j; }
                for i in 1..=n {
                    current[0] = i;
                    for j in 1..=n {
                        var cost = previous[j - 1];
                        if a[i - 1] != b[j - 1] { cost += 1; }
                        if previous[j] + 1 < cost { cost = previous[j] + 1; }
                        if current[j - 1] + 1 < cost { cost = current[j - 1] + 1; }
                        current[j] = cost;
                    }
                    let next = previous;
                    previous = current;
                    current = next;
                }
                return previous[n];
            }

            fn main() -> Void {
                let a = Array<Int>(200);
                let b = Array<Int>(200);
                for i in 0..200 { a[i] = i * 7 % 11; b[i] = i * 5 % 13; }
                for n in 0..200 { print(distance(a, b, n)); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);

        // Both rows, their new elements and the one of the first list. There is one loop that also checks the other indexes
        // before it starts, and another one that checks them in each iteration.
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal(2 * 5, Count(generated, "int " + Kept));
        Assert.Equal(6, Count(generated, "VelaNumeric.Smaller("));
    }

    [Theory]
    [InlineData("a[i] += a[i - 1];", true)]
    [InlineData("a[i] = a[i - 1] + 1;", true)]
    [InlineData("let unused = 1; a[i] = a[i - 1] + 1;", true)]
    [InlineData("b[i] = a[i - 1] + a[i] + a[i + 1];", true)]
    [InlineData("let x = a[i]; if x > 3 { b[i] = a[i - 1]; } else { b[i] = 0 - a[i - 1]; }", true)]
    [InlineData("let x = a[i]; if x > 3 && a[i - 1] > 2 { total += 1; }", true)]
    [InlineData("a[i] = a[i - 1]; if a[i] > 5 { break; }", true)]
    [InlineData("a[1 + i] = a[i] + 1;", true)]
    [InlineData("let x = if a[i] > 2 { a[i - 1] } else { b[i] }; total += x;", true)]
    [InlineData("a[i + 1] = i; if i % 2 == 0 { a[i] = 100; } total += a[i];", true)]
    [InlineData("b[a[i] & 3] += a[i - 1];", true)]

    // The next iteration does not read what this one has, or nobody knows which element changes.
    [InlineData("b[i] = a[i];", false)]
    [InlineData("a[i] = a[i + 1];", false)]
    [InlineData("a[i] = a[i - 1] + 1; a[total & 3] = 7;", false)]
    [InlineData("if total > 3 { total += a[i]; } b[i] = a[i - 1];", false)]
    [InlineData("let x = if b[i] > 2 { a[i] } else { 1 }; b[i] = a[i - 1] + x;", false)]
    [InlineData("a[i] = a[i - 1] + 1; if i == 3 { continue; } total += 1;", false)]
    [InlineData("a[i] = a[i - 1] + 1; print(i);", false)]
    [InlineData("a[i] = a[i - 1] + 1; for k in 0..2 { total += k; }", false)]
    [InlineData("a[i] = a[i - 1] + 1; a = b;", false)]
    [InlineData("a[i] = a[i - 5] + 1;", false)]
    public void OnlyLoopsWhoseIterationsShareElementsKeepThem(string body, bool isKept)
    {
        var source = $$"""
            fn run(first: Array<Int>, second: Array<Int>, from: Int, to: Int) -> Void {
                var a = first;
                var b = second;
                var total = 1;
                try {
                    for i in from..to { {{body}} }
                } catch VelaRuntimeException error {
                    print(error.message);
                }
                print($"{total} {a[0]} {b[0]}");
                a = first;
                b = second;
                for x in first { print(x); }
                for x in second { print(x); }
            }

            fn numbers(count: Int, step: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = i * step % 7; }
                return result;
            }

            fn main() -> Void {
                for from in 0..4 {
                    for to in 5..10 {
                        run(numbers(9, 3), numbers(9, 5), from, to);
                        run(numbers(9, 3), numbers(6, 5), from, to);
                        let same = numbers(9, 4);
                        run(same, same, from, to);
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isKept, GeneratedProgram.Generate(source, optimize: true).Contains(Kept, StringComparison.Ordinal));
    }

    [Theory]

    // The value that the call leaves out is another call.
    [InlineData("for i in 1..n { s = s * 10 + a[i] - a[i - 1] + near(i, a); }")]
    [InlineData("for i in 1..n { s = s * 10 + a[i] - a[i - 1] + around(i, a); }")]
    [InlineData("for i in 1..n { let d = a[i] - a[i - 1]; s = s * 10 + d; s += near(i, a); }")]
    [InlineData("for i in 1..n { s = s * 10 + a[i] - a[i - 1] + later(i, a); }")]
    [InlineData("for i in 1..n { s = s * 10 + a[i] - a[i - 1] + ask(i, plain); }")]

    // The call looks like the one of a function that only computes a number, but it is to a variable.
    [InlineData("for i in 1..n { s = s * 10 + a[i] - a[i - 1] + plain(i); }")]
    [InlineData("for i in 1..n { s = s * 10 + a[i] - a[i - 1] + Long(i); }")]
    [InlineData("for i in 1..n { s = s * 10 + a[i] - a[i - 1] + call(i, plain); }")]
    [InlineData("for i in 1..n { let next = plain; s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("var next = plain; for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("for i in 1..n { let next: Fn<(Int), Int> = plain; s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("for i in 1..n { let next = pick(plain); s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("for i in 1..n { let next = same<Fn<(Int), Int>>(plain); s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("let Pair { next } = Pair(plain); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("s = [plain].map(fn(next: Fn<(Int), Int>) -> Int { var s = 0; for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); } return s; })[0];")]
    [InlineData("if s == 0 { let next = plain; for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); } } let next = 3; s += next - 3;")]
    [InlineData("if s > 0 { let next = 3; s = next; } let next = plain; for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("let all = HashMap<Int, Fn<(Int), Int>>(); all[0] = plain; for (k, next) in all { s = k; for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); } }")]
    [InlineData("for next in [plain] { for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); } }")]
    [InlineData("let (next, k) = (plain, 0); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i) + k; }")]
    [InlineData("match some<Fn<(Int), Int>>(plain) { case Some(next) { for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); } } case None { } }")]
    [InlineData("s = [1].map(fn(k: Int) -> Int { var s = 0; let next = plain; for i in k..n { s = s * 10 + a[i] - a[i - 1] + next(i); } return s; })[0];")]

    // The function comes from a call to a variable, or to the function of the language and not to the one of the program.
    [InlineData("let next = choose(0); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("let other = choose; let next = other(0); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("s = [choose].map(fn(other: Fn<(Int), Fn<(Int), Int>>) -> Int { var s = 0; let next = other(0); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); } return s; })[0];")]
    [InlineData("if s == 0 { let other = 3; s = other - 3; } let other = choose; let next = other(0); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("let next = unbox<Fn<(Int), Int>>(plain); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("let next = same<Fn<(Int), Int>>(plain); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    [InlineData("let all = [choose]; let next = all[0](0); for i in 1..n { s = s * 10 + a[i] - a[i - 1] + next(i); }")]
    public void AnElementThatACallChangesIsReadAgain(string body)
    {
        var source = $$"""
            fn put(a: Array<Int>, i: Int) -> Int { a[i] = 7; return 0; }
            fn near(i: Int, a: Array<Int>, value: Int = put(a, i)) -> Int { return value; }
            fn around(i: Int, a: Array<Int>) -> Int { return near(i, a); }
            fn later(i: Int, a: Array<Int>, by: Int = 0, value: Int = put(a, i)) -> Int { return value + by; }
            fn ask(i: Int, plain: Fn<(Int), Int>, by: Int = plain(i)) -> Int { return by; }
            fn plain(i: Int) -> Int { return i + 1; }
            fn next(i: Int) -> Int { return i + 1; }
            fn choose(i: Int) -> Int { return i; }
            fn other(i: Int) -> Int { return i; }
            fn unbox(i: Int) -> Int { return i; }
            fn call(i: Int, plain: Fn<(Int), Int>) -> Int { return plain(i); }
            fn pick(plain: Fn<(Int), Int>) -> Fn<(Int), Int> { return plain; }
            fn same<T>(value: T) -> T { return value; }
            record Pair { next: Fn<(Int), Int>; }

            fn work(a: Array<Int>, plain: Fn<(Int), Int>, Long: Fn<(Int), Int>, choose: Fn<(Int), Fn<(Int), Int>>, n: Int) -> Int {
                var s = 0;
                {{body}}
                return s;
            }

            fn main() -> Void {
                let a = Array<Int>(8);
                for i in 0..8 { a[i] = i + 10; }
                let change = fn(i: Int) -> Int { return put(a, i); };
                print(work(a, change, change, fn(i: Int) -> Fn<(Int), Int> { return change; }, 8));
            }
            """;
        Assert.Equal("1567900\n", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n"));
    }

    [Theory]

    // The code of a method and the one around the functions also have variables that hide a function.
    [InlineData("class Worker(plain: Fn<(Int), Int>) { fn work(a: Array<Int>) -> Int { var s = 0; {{loop}} return s; } } print(Worker(change).work(a));")]
    [InlineData("class Worker() { fn work(a: Array<Int>, plain: Fn<(Int), Int>) -> Int { var s = 0; {{loop}} return s; } } print(Worker().work(a, change));")]
    [InlineData("class Worker() { fn work(a: Array<Int>, change: Fn<(Int), Int>) -> Int { var s = 0; let plain = change; {{loop}} return s; } } print(Worker().work(a, change));")]
    [InlineData("var s = 0; let plain = change; {{loop}} print(s);")]
    public void AMethodAndAScriptKnowTheirVariables(string code)
    {
        const string Loop = "for i in 1..8 { s = s * 10 + a[i] - a[i - 1] + plain(i); }";
        var source = $$"""
            fn put(a: Array<Int>, i: Int) -> Int { a[i] = 7; return 0; }
            fn plain(i: Int) -> Int { return i + 1; }
            fn next(i: Int) -> Int { return i + 1; }
            let a = Array<Int>(8);
            for i in 0..8 { a[i] = i + 10; }
            let change = fn(i: Int) -> Int { return put(a, i); };
            {{code.Replace("{{loop}}", Loop, StringComparison.Ordinal)}}
            """;
        Assert.Equal("1567900\n", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n"));
        Assert.DoesNotContain(Kept, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);

        // A call to a function that no variable hides keeps the elements there too.
        var hidesNothing = source.Replace("+ plain(i)", "+ next(i)", StringComparison.Ordinal);
        Assert.Contains(Kept, GeneratedProgram.Generate(hidesNothing, optimize: true), StringComparison.Ordinal);
    }

    [Theory]

    // A variable that has no function does not hide one.
    [InlineData("s = s * 3 % 1000 + a[i] - a[i - 1] + next(a[i]);")]
    [InlineData("let next = a[i] - a[i - 1]; s = s * 3 % 1000 + next + next(a[i]);")]
    [InlineData("let next = next(a[i]); s = s * 3 % 1000 + a[i] - a[i - 1] + next + next(i);")]
    [InlineData("let next: Int = a[i]; s = s * 3 % 1000 + a[i] - a[i - 1] + next + next(i);")]
    [InlineData("s = s * 3 % 1000 + a[i] - a[i - 1] + call_next(a[i]);")]
    [InlineData("s = s * 3 % 1000 + a[i] - a[i - 1] + after(a[i]);")]

    // The value that the call leaves out calls nothing.
    [InlineData("s = s * 3 % 1000 + a[i] - a[i - 1] + before(a[i]);")]
    [InlineData("s = s * 3 % 1000 + a[i] - a[i - 1] + far(a[i]);")]
    [InlineData("s = s * 3 % 1000 + a[i] - a[i - 1] + twice(a[i]);")]
    public void AShortFunctionKeepsTheElements(string body)
    {
        var generated = GeneratedProgram.Generate($$"""
            fn next(i: Int) -> Int { return i + 1; }
            fn after(i: Int, by: Int = 1) -> Int { return i + by; }
            const STEP = 4;
            fn before(i: Int, by: Int = -1) -> Int { return i + by; }
            fn far(i: Int, by: Int = STEP * 2) -> Int { return i + by; }
            fn twice(i: Int, by: Int = i) -> Int { return i + by; }
            fn call_next(i: Int) -> Int { return next(i); }

            fn work(a: Array<Int>, after: Int, n: Int) -> Int {
                const call_next = 3;
                var s = after + call_next;
                for before in 0..n { s += before; }
                for i in 1..n { {{body}} }
                return s;
            }

            fn main() -> Void { print(work(Array<Int>(8), 1, 8)); }
            """, optimize: true);
        Assert.Contains(Kept, generated, StringComparison.Ordinal);
    }

    [Fact]
    public void TheValuesThatACallLeavesOutCountInTheSizeOfAShortFunction()
    {
        var value = string.Join(" + ", Enumerable.Repeat("x * 2", 20));
        Assert.InRange(Size("near(x)"), 1, 2 * Size($"near(x, {value})"));

        // Each function calls the one before it five times, so the code of the last one would have fifty times the value.
        int Size(string call) => GeneratedProgram.Generate($$"""
            fn near(x: Int, y: Int = {{value}}) -> Int { return x + y; }
            fn first(x: Int) -> Int { return {{call}} + {{call}}; }
            fn second(x: Int) -> Int { return first(x) + first(x) + first(x) + first(x) + first(x); }
            fn third(x: Int) -> Int { return second(x) + second(x) + second(x) + second(x) + second(x); }

            fn work(a: Array<Int>, n: Int) -> Int {
                var s = 0;
                for i in 1..n { s = s % 9 + third(i) + a[i] - a[i - 1]; }
                return s;
            }

            fn main() -> Void { print(work(Array<Int>(4), 4)); }
            """, optimize: true).Length;
    }

    [Fact]
    public void AChoiceHasNoJumpWhenEachIterationHasItsOwnValue()
    {
        const string source = """
            include vela.core.math as math;

            fn main() -> Void {
                let limits = [0, 1, -1, 7, 2147483647, -2147483647, -2147483647 - 1];
                var least = 5;
                for x in limits {
                    for y in limits {
                        var low = y;
                        if x < low { low = x; }
                        var high = y;
                        if high <= x { high = x; }
                        let both = math.min(x, y);
                        let most = math.max(x, y);
                        least = math.min(least, x);
                        if y < least { least = y; }
                        print($"{low} {high} {both} {most} {least}");
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal(2, Count(generated, "VelaNumeric.Smaller("));
        Assert.Equal(2, Count(generated, "VelaNumeric.Larger("));

        // The smallest number of the whole loop seldom changes, so the processor guesses its jump.
        Assert.Contains("VelaMath.Min(least", generated, StringComparison.Ordinal);
        Assert.Contains("least = y;", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AChoiceReportsItsFailureInTheCondition()
    {
        const string source = """
            fn main() -> Void {
                for x in [1, 2147483647] {
                    try {
                        var low = 10;
                        if x + 1 < low {
                            low = x + 1;
                        }
                        print(low);
                    } catch VelaRuntimeException error {
                        print(error.message);
                    }
                }
            }
            """;
        Assert.Contains("(program.vela:5:18)", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
        Assert.Contains("VelaNumeric.Smaller(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;
}
