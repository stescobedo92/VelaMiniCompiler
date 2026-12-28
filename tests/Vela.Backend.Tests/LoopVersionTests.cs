using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Loops that have a second version for data that the processor cannot guess.</summary>
public sealed class LoopVersionTests
{
    private const string Condition = "p[k] && !q[k] && a[k] > x";
    private static readonly string[] _names = ["own", "año"];

    [Theory]
    [InlineData("for k in 0..a.length { if TEST { total += 1; } }", true)]
    [InlineData("for k in 0..=a.length - 1 { if TEST { total += 1; } }", true)]
    [InlineData("var k = 0; while k < a.length { if TEST { total += 1; } k += 1; }", true)]
    [InlineData("for k in 0..a.length { if TEST { continue; } total += k; }", true)]
    [InlineData("for r in 0..3 { for k in 0..a.length { if TEST { total += r; } } }", true)]

    // Each kind of variable comes back from the function of the second version.
    [InlineData("for k in 0..a.length { if TEST { sum += Long(k); seen = !seen; total += 1; } }", true)]
    [InlineData("for k in 0..a.length { if TEST { word = $\"{word}{k}\"; } }", true)]
    [InlineData("for k in 0..a.length { if TEST { c = a; } total += c[k] & 3; }", true)]
    [InlineData("for k in 0..a.length { if TEST { a[k] -= 1; } }", true)]
    [InlineData("for k in 0..a.length { if TEST { list.append(k); } }", true)]

    // The other version would have to leave the function, or keep what the loop has changed when it fails.
    [InlineData("for k in 0..a.length { if TEST { total = k; break; } }", false)]
    [InlineData("for k in 0..a.length { if TEST { return $\"at {k}\"; } }", false)]
    [InlineData("try { for k in 0..a.length { if TEST { total += 1; } } } catch VelaRuntimeException error { print(total); }", false)]
    [InlineData("let add = fn(n: Int) -> Int { return n + 1; }; for k in 0..a.length { if TEST { total = add(total); } }", false)]

    // The value of a pattern is part of a variable that the emitter declares.
    [InlineData("match some<Int>(x) { case Some(n) { for k in 0..a.length { if TEST { total += n; } } } case None { total = 1; } }", false)]

    // The elements of an iteration can be far from the ones of the last one.
    [InlineData("for k in 0..a.length step 3 { if TEST { total += 1; } }", false)]

    // The loop inside is the one that takes the time.
    [InlineData("for k in 0..a.length { if TEST { for r in 0..k { total += r & 1; } } }", false)]

    // Loops with real numbers that the processor guesses well would be slower.
    [InlineData("for k in 0..a.length { if TEST { real += 0.5; } }", false)]
    public void ALoopHasTwoVersionsWhenBothDoTheSame(string loop, bool hasVersions)
    {
        var source = $$"""
            fn run(p: Array<Bool>, q: Array<Bool>, a: Array<Int>, b: Array<Int>, list: List<Int>, x: Int) -> Text {
                var total = 0;
                var sum = 0L;
                var seen = false;
                var word = "";
                var real = 0.0;
                var c = b;
                {{loop.Replace("TEST", Condition, StringComparison.Ordinal)}}
                return $"{total} {sum} {seen} {word} {real} {c.length}";
            }

            fn main() -> Void {
                for size in [0, 1, 15, 16, 17, 127, 128, 129, 1000] {
                    for kind in 0..3 {
                        let p = Array<Bool>(size);
                        let q = Array<Bool>(size);
                        let a = Array<Int>(size);
                        let list = List<Int>();
                        var n = size + kind;
                        for k in 0..size {
                            n = n * 32749 % 65521;
                            p[k] = kind == 0 || n % 3 > 0;
                            q[k] = kind == 1 && n % 5 > 2;
                            a[k] = n % 9;
                        }
                        for x in 0..3 { print(run(p, q, a, Array<Int>(size + x), list, x)); }
                        print(list.count);
                        var numbers = 0;
                        for k in 0..size { numbers = (numbers * 31 + a[k]) % 65521; }
                        print(numbers);
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(hasVersions, GeneratedProgram.Generate(source, optimize: true).Contains("VelaForecast", StringComparison.Ordinal));
    }

    [Fact]
    public void AFailureInTheSecondVersionLeavesTheSameElements()
    {
        const string source = """
            fn run(p: Array<Bool>, q: Array<Bool>, a: Array<Int>) -> Int {
                var total = 0;
                for k in 0..p.length + 1 {
                    a[k] = 2000000000 - k;
                    if p[k] && q[k] && a[k] > 0 { total += a[k]; a[k] = total; }
                }
                return total;
            }

            fn main() -> Void {
                for size in [3, 20, 150] {
                    for first in 0..size {
                        let p = Array<Bool>(size);
                        let q = Array<Bool>(size);
                        let a = Array<Int>(size + 1);
                        p[first] = true;
                        q[first] = true;
                        if first % 2 == 0 { p[size - 1] = true; q[size - 1] = true; }
                        try {
                            print(run(p, q, a));
                        } catch VelaRuntimeException error {
                            print(error.message);
                        }
                        for x in a { print(x); }
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Contains("VelaForecast", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    // A method or an assignment to a field changes a struct in its place, also in a 'let' and in a parameter.
    [Theory]
    [InlineData("", "let tally = Tally(0, 0);", "tally.add(k)", "tally")]
    [InlineData("", "let tally = Tally(0, 0);", "tally.sum += k", "tally")]
    [InlineData("tally: Tally, ", "", "tally.add(k)", "tally")]
    [InlineData("", "let pair = Pair(Tally(0, 0), 1);", "pair.tally.add(k)", "pair.tally")]
    [InlineData("", "let box = Box<Int>(Tally(0, 0), 1);", "box.tally.add(k)", "box.tally")]
    [InlineData("", "let some = Tally(0, 0); var tally = some;", "tally.add(k)", "tally")]
    public void AStructKeepsWhatTheLoopChanges(string parameter, string declaration, string change, string tally)
    {
        foreach (var loop in (string[])["for k in 0..a.length { if p[k] && !q[k] && a[k] > 2 { CHANGE; } }", "var k = 0; var i = 0; while k < 300 { while a[i] < 7 { i += 1; } CHANGE; i += 1; k += 1; }"])
        {
            var source = $$"""
                struct Tally { var hits: Int; var sum: Int; fn add(value: Int) -> Void { self.hits += 1; self.sum += value; } }
                struct Pair { var tally: Tally; var other: Int; }
                struct Box<T> { var tally: Tally; var item: T; }

                fn run({{parameter}}p: Array<Bool>, q: Array<Bool>, a: Array<Int>) -> Text {
                    {{declaration}}
                    {{loop.Replace("CHANGE", change, StringComparison.Ordinal)}}
                    return $"{{{tally}}.hits} {{{tally}}.sum}";
                }

                fn main() -> Void {
                    let n = 3000;
                    let p = Array<Bool>(n);
                    let q = Array<Bool>(n);
                    let a = Array<Int>(n);
                    for k in 0..n { p[k] = k * 7 % 5 > 1; q[k] = k * 11 % 7 > 4; a[k] = k * 7919 % 13; }
                    print(run({{(parameter.Length > 0 ? "Tally(0, 0), " : string.Empty)}}p, q, a));
                }
                """;
            Assert.DoesNotContain(" 0\n", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n"), StringComparison.Ordinal);
            Assert.Contains("VelaForecast", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        }
    }

    // The second version leaves the end of the loop to the normal one, which tests the condition again.
    [Theory]
    [InlineData("k < a.length && source.more()", false)]
    [InlineData("k < a.length && source.asked < 700", true)]
    [InlineData("k < a.length && math.abs(k - 5) < 900", true)]
    public void AConditionWithEffectsRunsOnce(string condition, bool hasVersions)
    {
        foreach (var body in (string[])["if p[k] && !q[k] && a[k] > 2 { total += 1; } source.asked += 1;", "while a[i] < 7 { i += 1; } i += 1; source.asked += 1;"])
        {
            var source = $$"""
                include vela.core.math as math;

                class Source(first: Int) {
                    var asked: Int = first;
                    fn more() -> Bool { self.asked += 1; return self.asked % 500 != 0; }
                }

                fn run(p: Array<Bool>, q: Array<Bool>, a: Array<Int>, source: Source) -> Text {
                    var total = 0;
                    var k = 0;
                    var i = 0;
                    while {{condition}} { {{body}} k += 1; }
                    return $"{total} {k} {i} {source.asked}";
                }

                fn main() -> Void {
                    let n = 3000;
                    let p = Array<Bool>(n);
                    let q = Array<Bool>(n);
                    let a = Array<Int>(n);
                    for k in 0..n { p[k] = k * 7 % 5 > 1; q[k] = k * 11 % 7 > 4; a[k] = k * 7919 % 13; }
                    print(run(p, q, a, Source(1)));
                }
                """;
            _ = GeneratedProgram.RunBothWays(source);
            Assert.Equal(hasVersions, GeneratedProgram.Generate(source, optimize: true).Contains("VelaForecast", StringComparison.Ordinal));
        }
    }

    // A view of a text cannot be in the function of the second version.
    [Theory]
    [InlineData("let word = text.trim(line); for k in 0..text.length(word) { if p[k] && !q[k] && a[k] > 2 { total += text.code_at(word, k); } }")]
    [InlineData("let word = text.slice(line, 2, 9); for k in 0..a.length { if p[k] && !q[k] && a[k] > 2 { total += text.length(word); } }")]
    [InlineData("let parts = text.split(line, \" \"); for k in 0..parts.count { if p[k] && !q[k] && a[k] > 2 { total += text.length(parts[k]); } }")]
    [InlineData("for part in text.split(line, \" \") { for k in 0..text.length(part) { if p[k] && !q[k] && a[k] > 2 { total += text.code_at(part, k); } } }")]
    public void ALoopThatUsesAPartOfATextIsRight(string loop)
    {
        var source = $$"""
            include vela.core.text as text;

            fn run(p: Array<Bool>, q: Array<Bool>, a: Array<Int>, line: Text) -> Int {
                var total = 0;
                {{loop}}
                return total;
            }

            fn main() -> Void {
                let n = 100;
                let p = Array<Bool>(n);
                let q = Array<Bool>(n);
                let a = Array<Int>(n);
                for k in 0..n { p[k] = k * 7 % 5 > 1; q[k] = k * 11 % 7 > 4; a[k] = k * 7919 % 13; }
                print(run(p, q, a, " some words of a line that is not very long "));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }

    // The emitter writes a variable in many ways, and the function of the second version can receive only some of them. In the
    // functions with the other name, everything is inside a loop, which changes the way of some variables. The last number is how
    // many of the eight loops have two versions.
    [Theory]
    [InlineData("let own = Array<Int>(16);", "own[k & 15] += 1; total += own[a[k]];", "{own[3]}", 4)]
    [InlineData("let own = Array<Int>(a.length);", "own[k] += 1; total += own[a[k]];", "{own[3]}", 8)]
    [InlineData("let own = Array<Bool>(20);", "own[k & 15] = true; if own[a[k]] { total += 1; }", "{own[3]}", 8)]
    [InlineData("let own = Array<Bool>(5000);", "own[k & 15] = true; if own[a[k]] { total += 1; }", "{own[3]}", 4)]
    [InlineData("let own = Array<Bool>(a.length + 1);", "own[k + 1] = true; if own[a[k]] { total += 1; }", "{own[3]}", 4)]
    [InlineData("let own = List<List<Int>>(); for r in 0..20 { own.append(List<Int>()); own[r].append(r); }", "own[a[k]].append(k); total += own[a[k]][0];", "{own[3].count}", 8)]
    [InlineData("let own = List<List<Int>>(); for r in 0..20 { own.append(List<Int>()); }", "own[a[k]].append(k); total += own[a[k]].count;", "{own[3].count}", 0)]
    [InlineData("let rows = List<List<Int>>(); for r in 0..20 { rows.append(List<Int>()); } let own = rows[3];", "own.append(k); total += own.count;", "{own.count}", 0)]
    [InlineData("let own = List<Int>();", "own.append(k); total += own.count;", "{own.count}", 8)]
    [InlineData("let own = HashMap<Int, Int>();", "own[a[k]] = k; total += own[a[k]];", "{own.count}", 8)]
    [InlineData("let own = text.trim(line);", "total += text.code_at(own, k & 3);", "{text.length(own)}", 0)]
    [InlineData("let own = $\"{a.length}\";", "total += text.length(own);", "{own}", 8)]
    [InlineData("var own = Pair(1, 2);", "own = own with { left: own.left + 1 }; total += own.left;", "{own.left}", 8)]
    [InlineData("let (own, other) = (a.length, 3);", "total += own + other;", "{own}", 8)]
    [InlineData("const own = 5;", "total += own;", "{own}", 8)]
    [InlineData("let own = fn(x: Int) -> Int { return x * 3; };", "total += own(k);", "{own(2)}", 0)]
    [InlineData("let own = Counter(3);", "own.add(k); total += own.sum;", "{own.sum}", 8)]
    [InlineData("var own = Shape.Circle(4);", "total += match own { case Circle(r) => r, case Point => 1 }; if k == 40 { own = Shape.Point; }", "{total}", 8)]
    public void ALoopCanUseAnyVariable(string declaration, string use, string shown, int versions)
    {
        var functions = string.Empty;
        var calls = string.Empty;
        foreach (var name in _names)
        {
            foreach (var isCounted in new[] { true, false })
            {
                var body = $"if p[k] && !q[k] && a[k] > 2 {{ {use} }} if k % 50 == 7 {{ print($\"{shown}:12:30\"); print($\"#line {shown}\"); }}";
                var scan = $"while i < a.length && a[i] < 9 {{ i += 1; }} {use} i += 1;";
                var id = name + isCounted;
                var (repeat, end) = name == _names[1] ? ("for round in 0..2 {", "}") : (string.Empty, string.Empty);
                functions += $$"""
                    fn flat{{id}}(p: Array<Bool>, q: Array<Bool>, a: Array<Int>, line: Text) -> Int {
                        var total = 0;
                        {{repeat}}
                        {{declaration}}
                        {{(isCounted ? $"for k in 0..a.length {{ {body} }}" : $"var k = 0; while k < a.length {{ {body} k += 1; }}")}}
                        print($"{{shown}}");
                        {{end}}
                        return total;
                    }

                    fn scan{{id}}(p: Array<Bool>, q: Array<Bool>, a: Array<Int>, line: Text) -> Int {
                        var total = 0;
                        {{repeat}}
                        var i = 0;
                        {{declaration}}
                        {{(isCounted ? $"for k in 0..40 {{ {scan} }}" : $"var k = 0; while k < 40 {{ {scan} k += 1; }}")}}
                        print($"{{shown}} {i}");
                        {{end}}
                        return total;
                    }


                    """.Replace("own", name, StringComparison.Ordinal);
                calls += $"print(flat{id}(p, q, a, \" some words \")); print(scan{id}(p, q, a, \" some words \")); ";
            }
        }

        var source = $$"""
            include vela.core.text as text;

            record Pair { left: Int; right: Int; }
            enum Shape { Circle(radius: Int), Point }
            class Counter(first: Int) { var sum: Int = first; fn add(x: Int) -> Void { self.sum += x; } }

            {{functions}}
            fn main() -> Void {
                let n = 400;
                let p = Array<Bool>(n);
                let q = Array<Bool>(n);
                let a = Array<Int>(n);
                for k in 0..n { p[k] = k * 7 % 5 > 1; q[k] = k * 11 % 7 > 4; a[k] = k * 7919 % 13; }
                {{calls}}
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(versions, GeneratedProgram.Generate(source, optimize: true).Split("ref VelaForecast __velaForecast0 = ").Length - 1);
    }

    // The code of the second version uses names of .NET, and one of its own for each function.
    [Theory]
    [InlineData("fn run(p: Array<Bool>, System: Int) -> Int { var total = System; for k in 0..p.length { if p[k] && !p[k] && p[k] { total += 1; } } return total; }", "")]
    [InlineData("fn script(p: Array<Bool>, x: Int) -> Int { var total = x; for k in 0..p.length { if p[k] && !p[k] && p[k] { total += 1; } } return total; }",
        "var total = 1; for k in 0..p.length { if p[k] && !p[k] && p[k] { total += 1; } } print(total);")]
    public void TheNamesOfAProgramAreNotTheOnesOfItsForecasts(string function, string loop)
    {
        var source = $$"""
            {{function}}
            let p = Array<Bool>(1000);
            {{loop}}
            print({{function[3..function.IndexOf('(', StringComparison.Ordinal)]}}(p, 3));
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Contains("VelaForecast", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void ALoopThatCallsItsFunctionHasBothVersionsInIt()
    {
        const string source = """
            fn place(row: Int, n: Int, columns: Array<Bool>, left: Array<Bool>, right: Array<Bool>) -> Int {
                if row == n { return 1; }
                var total = 0;
                for c in 0..n {
                    if !columns[c] && !left[row + c] && !right[row - c + n] {
                        columns[c] = true;
                        left[row + c] = true;
                        right[row - c + n] = true;
                        total += place(row + 1, n, columns, left, right);
                        columns[c] = false;
                        left[row + c] = false;
                        right[row - c + n] = false;
                    }
                }
                return total;
            }

            fn main() -> Void {
                for n in [1, 2, 3, 4, 5, 6, 7, 10] { print(place(0, n, Array<Bool>(n), Array<Bool>(2 * n), Array<Bool>(2 * n + 1))); }
            }
            """;
        Assert.Equal(string.Join(Environment.NewLine, [1, 0, 0, 2, 10, 4, 40, 724, string.Empty]), GeneratedProgram.RunBothWays(source));
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("if ((long)__velaRangeEnd0 - __velaRangeStart0 >= 4 && __velaForecast0.Starts((long)__velaRangeEnd0 - __velaRangeStart0))", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("__velaLoop0", generated, StringComparison.Ordinal);
    }

    // A function inside a method of a struct cannot use the fields of the struct.
    [Theory]
    [InlineData("class Counter(first: Int, least: Int) { var total: Int = first; var limit: Int = least;", true)]
    [InlineData("struct Counter { var total: Int; var limit: Int;", false)]
    public void AMethodHasASecondVersionThatCanUseItsFields(string start, bool hasVersions)
    {
        var source = $$"""
            {{start}}
                fn count(p: Array<Bool>, q: Array<Bool>, a: Array<Int>) -> Int {
                    var found = 0;
                    for k in 0..a.length {
                        if p[k] && !q[k] && a[k] > 2 { self.total += a[k]; found += self.limit; }
                    }
                    return found;
                }
            }

            fn main() -> Void {
                let p = Array<Bool>(1000);
                let q = Array<Bool>(1000);
                let a = Array<Int>(1000);
                var n = 1;
                for k in 0..1000 {
                    n = n * 421 % 65521;
                    p[k] = n % 2 == 0;
                    q[k] = n % 3 == 0;
                    a[k] = n % 5;
                }
                var counter = Counter(0, 2);
                print($"{counter.count(p, q, a)} {counter.total}");
                print($"{counter.count(q, p, a)} {counter.total}");
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(hasVersions, GeneratedProgram.Generate(source, optimize: true).Contains(".Starts(", StringComparison.Ordinal));
    }

    [Fact]
    public void EachThreadHasItsForecastsAndTheFunctionFindsThemFirst()
    {
        const string source = """
            fn count(p: Array<Bool>, q: Array<Bool>, a: Array<Int>) -> Int {
                var total = 0;
                for r in 0..3 { for k in 0..a.length { if p[k] && q[k] && a[k] > r { total += 1; } } }
                return total;
            }

            fn main() -> Void { print(count(Array<Bool>(3), Array<Bool>(3), Array<Int>(3))); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true).ReplaceLineEndings("\n");
        Assert.Contains("[global::System.ThreadStatic] private static global::System.ValueTuple<VelaForecast> __velaFunction_count_0;", generated, StringComparison.Ordinal);

        // Finding them can need a call. Later, it would take registers from the loops.
        Assert.Contains("VelaArray<int> a)\n    {\n        ref global::System.ValueTuple<VelaForecast> __velaForecasts = ref __velaFunction_count_0;\n", generated, StringComparison.Ordinal);

        // The turns of the normal version do not count the copy of it at the end of the other one.
        Assert.Contains("__velaForecast0.End();\n", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AFunctionInAValueHasItsOwnForecasts()
    {
        const string source = """
            fn main() -> Void {
                let p = Array<Bool>(300);
                let q = Array<Bool>(300);
                let a = Array<Int>(300);
                for k in 0..300 { p[k] = k % 7 > 2; a[k] = k * 37 % 11; }
                let count = fn(x: Int) -> Int {
                    var total = 0;
                    for k in 0..a.length { if p[k] && !q[k] && a[k] > x { total += k; } }
                    return total;
                };
                for r in 0..50 { print(count(r % 11)); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Contains("private static global::System.ValueTuple<VelaForecast> __velaFunction_main_", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void ThreadsThatRunTheSameLoopGiveTheSameResults()
    {
        const string source = """
            include vela.core.parallel as parallel;

            fn count(p: Array<Bool>, q: Array<Bool>, a: Array<Int>, x: Int) -> Int {
                var total = 0;
                for k in 0..a.length { if p[k] && !q[k] && a[k] > x { total += k; } }
                return total;
            }

            fn main() -> Void {
                let p = Array<Bool>(500);
                let q = Array<Bool>(500);
                let a = Array<Int>(500);
                for k in 0..500 { p[k] = k * 7919 % 13 > 4; q[k] = k * 104729 % 17 > 11; a[k] = k * 37 % 11; }
                let totals = parallel.map(0..400, fn(n: Int) -> Int { return count(p, q, a, n % 11); });
                for total in totals { print(total); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Contains("VelaForecast", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void AFunctionWithManyLoopsHasVersionsOfTheFirstOnes()
    {
        var loops = string.Concat(Enumerable.Repeat("for k in 0..a.length { if p[k] && q[k] && a[k] > 1 { total += 1; } } ", 20));
        var source = $$"""
            fn count(p: Array<Bool>, q: Array<Bool>, a: Array<Int>) -> Int {
                var total = 0;
                {{loops}}
                return total;
            }

            fn main() -> Void { print(count(Array<Bool>(3), Array<Bool>(3), Array<Int>(3))); }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("__velaForecasts.Item7;", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("__velaForecasts.Item8;", generated, StringComparison.Ordinal);
    }

    // Each loop that looks for its second version reads the function again. The minute is for a very busy computer: it takes about a second.
    [Theory]
    [InlineData("for k in 0..a.length { if p[k] && q[k] && a[k] > 1 { total += 1; } }")]
    [InlineData("k = 0; while total < 9 { if p[k] && q[k] && a[k] > 1 { total += 1; } k += 1; }")]
    [InlineData("k = 0; while total < 9 { if p[k] && q[k] && a[k] > 1 { total += text.length(word); } k += 1; }")]
    public void AFunctionWithThousandsOfLoopsDoesNotTakeLong(string loop)
    {
        var loops = string.Concat(Enumerable.Repeat(loop + "\n", 6000));
        var source = $$"""
            include vela.core.text as text;

            fn count(p: Array<Bool>, q: Array<Bool>, a: Array<Int>, line: Text) -> Int {
                let word = text.trim(line);
                var total = 0;
                var k = 0;
                {{loops}}
                return total;
            }

            fn main() -> Void { print(count(Array<Bool>(3), Array<Bool>(3), Array<Int>(3), " a ")); }
            """;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _ = GeneratedProgram.Generate(source, optimize: true);
        Assert.InRange(System.Diagnostics.Stopwatch.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }
}
