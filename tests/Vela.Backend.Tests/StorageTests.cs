using System.Text.RegularExpressions;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class StorageTests
{
    [Fact]
    public void LocalDeclarationsKeepTheirMeaningWhenStorageNamesAreAdded()
    {
        var output = GeneratedProgram.RunBothWays("""
            record Tensor { value: Int; }
            fn Slice(n: Int) -> Int { return n + 1; }
            fn main() -> Void {
                let value: Tensor = Tensor(41);
                print(Slice(value.value));
            }
            """);
        Assert.Equal("42", output.Trim());
    }

    [Fact]
    public void JsonVisitsCompleteNestedElementsInOrder()
    {
        const string code = """
            include vela.core.json as json;
            fn main() -> Void {
                print(json.each("[1,[2,3],4]", fn(item: Text) -> Bool {
                    print(item);
                    return item == "1";
                }));
            }
            """;
        Assert.Equal(["1", "[2,3]", "2"], GeneratedProgram.RunBothWays(code).Trim().Split(Environment.NewLine));
    }

    [Theory]
    [InlineData("""
        let m = HashMap<Int, Int>();
        m[1] = 7;
        let frozen: FrozenMap<Int, Int> = FrozenMap<Int, Int>(m);
        m[1] = 8;
        let s = HashSet<Int>();
        s.add(5);
        let keys = FrozenSet<Int>(s);
        s.clear();
        if keys.contains(5) { print(frozen[1] + frozen.get_or(9, 10)); }
        """, "17")]
    [InlineData("""
        let t = Tensor<Int>([2, 3, 4]);
        t.set([0, 1, 3], 21);
        t.set([1, 0, 1], 12);
        print(t.get([0, 1, 3]) + t.get([1, 0, 1]) + t.count);
        """, "57")]
    [InlineData("""
        let m = Matrix<Double>(2, 3);
        let n = Matrix<Double>(3, 1);
        m.set(1, 2, 4.0);
        n.set(2, 0, 3.0);
        print(Int(m.multiply(n).get(1, 0)));
        """, "12")]
    [InlineData("""
        let graph = CsrGraph([[0, 1], [0]]);
        print(graph.degree(0) + graph.neighbor(0, 1));
        """, "3")]
    [InlineData("""
        let small = SmallList<Int>();
        for i in 0..9 { small.append(i); }
        print(small[2] + small[8] + small.count);
        """, "19")]
    [InlineData("""
        let data = Array<Int>(10);
        let table = ColumnarTable<Int>(10);
        table.put("a", data);
        let view = Slice<Int>(table.column("a"), 2, 3);
        view.set(1, 6);
        print(view[1] + data[3] + table.count);
        """, "22")]
    public void StorageOperations(string body, string expected) =>
        Assert.Equal(expected, GeneratedProgram.RunBothWays("fn main() -> Void { " + body + " }").Trim());

    [Theory]
    [InlineData("map(fn(x: Int) -> Int { return x + 1; })", "MapSum", "9")]
    [InlineData("filter(fn(x: Int) -> Bool { return x > 1; })", "FilterSum", "5")]
    public void Reductions(string method, string expectedMethod, string expected)
    {
        var code = $"fn main() -> Void {{ print([1, 2, 3].{method}.sum()); }}";
        Assert.Contains(expectedMethod, GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        Assert.Equal(expected, GeneratedProgram.RunBothWays(code).Trim());
    }

    /// <summary>A small array of a function can be in its arena, which a function value inside it cannot use.</summary>
    [Theory]
    [InlineData("let last = fn(n: Int) -> Int { let seen = Array<Int>(4); for i in 0..4 { seen[i] = i * n; } return seen[3]; }; print(last(5));", "15")]
    [InlineData("each([1, 2], fn(i: Int) -> Void { let mine = Array<Int>(1); mine[0] = i; print(mine[0]); });", "1 2")]
    [InlineData("let a = Array<Int>(4); a[0] = 7; let copy = fn(n: Int) -> Int { let b = Array<Int>(4); b[0] = n; return b[0]; }; print(copy(5)); print(a[0]);", "5 7")]
    [InlineData("print([1, 2].map(fn(n: Int) -> Int { let b = Array<Int>(2); b[1] = n + 1; return b[1]; }).sum());", "5")]
    [InlineData("let outer = fn(n: Int) -> Int { let inner = fn(m: Int) -> Int { let b = Array<Int>(3); b[2] = m; return b[2]; }; return inner(n) + 1; }; print(outer(4));", "5")]
    [InlineData("print(Holder().last(4));", "4")]
    public void AFunctionValueCanHaveASmallArray(string body, string expected) =>
        Assert.Equal(expected, string.Join(' ', GeneratedProgram.RunBothWays("""
            class Holder() { fn last(n: Int) -> Int { let work = fn(m: Int) -> Int { let b = Array<Int>(3); b[1] = m; return b[1]; }; return work(n); } }
            fn each(items: List<Int>, work: Fn<(Int), Void>) -> Void { for item in items { work(item); } }

            """ + "fn main() -> Void { " + body + " }").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public void ArenaSlicesAreSeparateAndChecked()
    {
        const string code = """
            fn main() -> Void {
                let a = Array<Int>(16);
                let b = Array<Int>(16);
                a[0] = 2;
                b[0] = 3;
                print(a[0] + b[0] + b[1]);
            }
            """;
        Assert.Contains("stackalloc int[32]", GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        Assert.Equal("5", GeneratedProgram.RunBothWays(code).Trim());
        var pooled = code.Replace("(16)", "(300)", StringComparison.Ordinal);
        Assert.Contains("VelaIntArena(600)", GeneratedProgram.Generate(pooled, true), StringComparison.Ordinal);
        Assert.Equal("5", GeneratedProgram.RunBothWays(pooled).Trim());
        _ = GeneratedProgram.RunBothWays(code.Replace("b[1]", "b[16]", StringComparison.Ordinal));
    }

    [Fact]
    public void PackedFlagsRespectAdjacentBitsAndAliasing()
    {
        const string code = """
            fn main() -> Void {
                let a = Array<Bool>(1025);
                a[63] = true;
                a[64] = true;
                a[63] = false;
                a[1024] = true;
                print(a[64] && a[1024] && !a[63]);
            }
            """;
        Assert.Contains("VelaPackedFlags", GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        Assert.Equal("True", GeneratedProgram.RunBothWays(code).Trim());
        var alias = code.Replace("a[64] = true;", "let other = a; other[64] = true;", StringComparison.Ordinal);
        Assert.DoesNotContain("VelaPackedFlags", GeneratedProgram.Generate(alias, true), StringComparison.Ordinal);
        Assert.Equal("True", GeneratedProgram.RunBothWays(alias).Trim());
    }

    // The function that finds the failure receives the arrays, which are not a VelaArray.
    [Theory]
    [InlineData("totals[order[i]] += 1.5;", "3.5;5;2;2")]
    [InlineData("totals[order[i]] += Double(Int(2.9));", "4;6;2;2")]
    [InlineData("totals[order[i]] *= Double(i) / Double(Long(SCALE));", "0;1;2;2")]
    [InlineData("totals[order[order[i]]] -= 0.5 * Double(i);", "2;0.5;2;2")]
    [InlineData("totals[if flags[i] { 1 } else { 0 }] += 1.5;", "5;3.5;2;2")]
    [InlineData("totals[if flags[order[i]] { 3 } else { 2 }] -= Double(Int(2.9));", "2;2;0;-2")]
    [InlineData("totals[order[i]] = totals[order[i]] * 1e200 * 1e200;", "Double multiplication")]
    public void AnArrayWithAFormOfItsOwnSelectsTheElementOfASum(string statement, string expected)
    {
        var code = $$"""
            const SCALE: Double = 2.5;
            fn main() -> Void {
                let totals = Array<Double>(4);
                let order = Array<Int>(4);
                let flags = Array<Bool>(2000);
                flags[1] = true;
                order[1] = 1;
                order[2] = 1;
                for i in 0..4 { totals[i] = 2.0; }
                try { for i in 0..3 { {{statement}} } } catch VelaRuntimeException error { print(error.message); }
                print($"{totals[0]};{totals[1]};{totals[2]};{totals[3]}");
            }
            """;
        var generated = GeneratedProgram.Generate(code, optimize: true);
        Assert.Contains("__velaArena.Take(4)", generated, StringComparison.Ordinal);
        Assert.Contains("new VelaPackedFlags(", generated, StringComparison.Ordinal);
        Assert.Contains(expected, GeneratedProgram.RunBothWays(code), StringComparison.Ordinal);
    }

    // It also receives the table that has the lists of a list, one of its rows, or the struct of a function value.
    [Theory]
    [InlineData("VelaListTable<int> rows", "for i in 0..4 { totals[rows[i].count] += 1.5 * Double(i); }", "0;1.5;3;4.5")]
    [InlineData("VelaListTable<int> rows", "for i in 0..4 { totals[rows[i].count] += Double(Int(2.9)); }", "2;2;2;2")]
    [InlineData("VelaListTable<int> rows", "for i in 1..4 { totals[rows.count - i] += Double(Int(2.9)); }", "0;2;2;2")]
    [InlineData("VelaListRow<int> row", "for row in rows { totals[(row.count + 1) % 4] += 1.5; }", "1.5;1.5;1.5;1.5")]
    [InlineData("VelaListRow<int> row", "for row in rows { totals[3 - row.count] += Double(Int(2.9)); }", "2;2;2;2")]
    [InlineData("VelaListRow<int> row", "for row in rows { totals[3 - row.count] += 1.0; totals[3] += 1e308; }", "Double addition")]
    [InlineData("__TFunction1 place", "add(totals, fn(i: Int) -> Int { return i % size; });", "13.5;16.5;10;0")]
    public void AListOrAFunctionWithAFormOfItsOwnIsPartOfASum(string parameter, string statement, string expected)
    {
        var code = $$"""
            fn add(totals: Array<Double>, place: Fn<(Int), Int>) -> Void { for i in 0..8 { totals[place(i)] += 1.5 + Double(i) * Double(Int(1.9)); } }
            fn main() -> Void {
                let size = 3;
                let totals = Array<Double>(4);
                let rows = List<List<Int>>();
                for i in 0..4 { rows.append(List<Int>()); for j in 0..i { rows[i].append(j); } }
                try { {{statement}} } catch VelaRuntimeException error { print(error.message); }
                print($"{totals[0]};{totals[1]};{totals[2]};{totals[3]}");
            }
            """;
        Assert.Matches($@"Exception __velaReplay\d+\([^)]*{Regex.Escape(parameter)}[,)]", GeneratedProgram.Generate(code, optimize: true));
        Assert.Contains(expected, GeneratedProgram.RunBothWays(code), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2147483591, true)]
    [InlineData(2147483592, false)]
    [InlineData(2147483647, false)]
    public void AnArrayThatNetCannotHaveIsNotPacked(int length, bool isPacked)
    {
        // An index that overflows has to be outside the array, or a fill would not report the overflow.
        var code = $$"""
            fn main() -> Void {
                let a = Array<Bool>({{length}});
                for k in 2147483500..2147483580 { a[k + 40 - 50] = true; }
                print(a[2147483500]);
            }
            """;
        Assert.Equal(isPacked, GeneratedProgram.Generate(code, true).Contains("VelaPackedFlags", StringComparison.Ordinal));
    }

    // Reads all the flags, so a wrong bit anywhere changes the result.
    private const string FlagReader = """
            var count = 0;
            var places = 0L;
            for i in 0..a.length {
                if a[i] { count += 1; places = (places * 31L + Long(i)) % 1000000007L; }
            }
            print($"{a.length} {first} {last} {distance}: {count} {places}");
        """;

    [Theory]
    [InlineData("first..=last step distance")]
    [InlineData("first..last step distance")]
    [InlineData("first..=last")]
    [InlineData("first..last")]
    public void PackedFlagsFilledByALoopAreTheOnesThatItVisits(string range)
    {
        var code = $$"""
            fn fill(size: Int, first: Int, last: Int, distance: Int) -> Void {
                let a = Array<Bool>(size);
                for j in {{range}} { a[j] = true; }
            {{FlagReader}}
            }
            fn clear(size: Int, first: Int, last: Int, distance: Int) -> Void {
                let a = Array<Bool>(size);
                for i in 0..size { a[i] = true; }
                for j in {{range}} { a[j] = false; }
            {{FlagReader}}
            }
            fn main() -> Void {
                for distance in [1, 2, 3, 7, 31, 32, 63, 64, 65, 200] {
                    for size in [0, 1, 64, 65, 1000, 20000] {
                        for first in [0, 1, 63, 64, 130] {
                            fill(size, first, size - 1, distance);
                            clear(size, first, size - 1, distance);
                            fill(size, first, size - 70, distance);
                            clear(size, first, size - 70, distance);
                        }
                    }
                }
            }
            """;
        Assert.Equal(3, GeneratedProgram.Generate(code, true).Split(".TryFill(").Length - 1);
        _ = GeneratedProgram.RunBothWays(code);
    }

    [Fact]
    public void ALoopThatLeavesPackedFlagsFailsInItsPlaceAndKeepsWhatItWrote()
    {
        const string code = $$"""
            fn fill(size: Int, first: Int, last: Int, distance: Int) -> Void {
                let a = Array<Bool>(size);
                try {
                    for j in first..=last step distance { a[j] = true; }
                } catch VelaRuntimeException error { print(error.message); }
            {{FlagReader}}
            }
            fn main() -> Void {
                fill(1000, 5, 1000, 1);
                fill(1000, 5, 1001, 3);
                fill(1000, 5, 5000, 63);
                fill(1000, 5, 5000, 64);
                fill(1000, 5, 5000, 65);
                fill(1000, -1, 999, 1);
                fill(1000, 1000, 3000, 1);
                fill(1000, 1000, 999, 1);
                fill(0, 0, 100, 1);
                fill(1000, 5, 2147483647, 1);
                fill(1000, 5, 2147483647, 1000000000);
                fill(1000, 5, 999, 2147483647);
                fill(1000, 5, 999, 0);
                fill(1000, 999, 3, -7);
                fill(1000, 40, -5, -1);
                fill(1000, -2147483648, 2147483647, 2147483647);
            }
            """;
        Assert.Contains(".TryFill(", GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        var lines = GeneratedProgram.RunBothWays(code).Trim().Split(Environment.NewLine);
        Assert.Contains("1000", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("1000 5 1000 1: 995 ", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void TheNumbersOfTheRangeStillFailBeforeTheLoop()
    {
        const string code = """
            fn fill(size: Int, first: Int) -> Void {
                let a = Array<Bool>(size);
                try {
                    for j in (first * first)..=size - 1 step first { a[j] = true; }
                } catch VelaRuntimeException error { print(error.message); }
                print(a[size - 1]);
            }
            fn main() -> Void {
                fill(5000, 3);
                fill(5000, 46341);
            }
            """;
        Assert.Contains(".TryFill(", GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        Assert.Contains("overflow", GeneratedProgram.RunBothWays(code), StringComparison.OrdinalIgnoreCase);
    }

    // Every index grows by the same amount in each iteration, which can be negative, zero or larger than the array.
    [Theory]
    [InlineData("j + shift")]
    [InlineData("shift + j")]
    [InlineData("j - shift")]
    [InlineData("shift - j")]
    [InlineData("j * width + shift")]
    [InlineData("shift + width * j")]
    [InlineData("(j - 1) * 3")]
    public void AFillOfRegularPositionsIsTheSameAsItsLoop(string index)
    {
        var code = $$"""
            fn mark(size: Int, first: Int, last: Int, distance: Int, width: Int, shift: Int, flag: Bool) -> Void {
                let a = Array<Bool>(size);
                var j = first;
                try {
                    for j in 0..size step 5 { a[j] = true; }
                    for j in first..last { a[{{index}}] = flag; }
                    for j in first..=last step distance { a[{{index}}] = !flag; }
                } catch VelaRuntimeException error { print(error.message); }
                try {
                    while j < last { a[{{index}}] = flag; j += distance; }
                    j = first + 3;
                    while j <= last { a[{{index}}] = false; j = j + 2; }
                    while j > first { a[{{index}}] = true; j -= distance; }
                    for j in last..=first step -distance { a[{{index}}] = flag; }
                } catch VelaRuntimeException error { print(error.message); }
            {{FlagReader}}
                print($"{width} {shift} {j}");
            }
            fn main() -> Void {
                for width in [-3, 0, 1, 2, 40, 65, 46341, 2147483647] {
                    for shift in [-1, 0, 1, 700, 2147483647, -2147483647] {
                        for last in [3, 60, 700, 3000] {
                            mark(3000, 0, last, 1, width, shift, true);
                            mark(3000, 2, last, 7, width, shift, false);
                        }
                    }
                }
            }
            """;
        var generated = GeneratedProgram.Generate(code, true);
        Assert.Equal(6, generated.Split(".TryFill(").Length - 1);
        _ = GeneratedProgram.RunBothWays(code);
    }

    [Fact]
    public void AWhileWithNumbersThatCanFailDoesNotComputeThemBefore()
    {
        const string code = """
            fn step(size: Int, k: Int, limit: Int) -> Void {
                let a = Array<Bool>(size);
                var j = 0;
                try { while j < limit { a[j] = true; j += k * k; } } catch VelaRuntimeException error { print(error.message); }
                print($"{j} {a[0]}");
                try { while j < limit { a[j + 1] = true; j += size / (k - 46341); } } catch VelaRuntimeException error { print(error.message); }
                print($"{j} {a[1]}");
            }
            fn limit(size: Int, k: Int) -> Void {
                let a = Array<Bool>(size);
                var j = 0;
                try { while j < size / k { a[j] = true; j += 1; } } catch VelaRuntimeException error { print(error.message); }
                try { while j < k - 2147483647 - 2 { a[j] = true; j += 1; } } catch VelaRuntimeException error { print(error.message); }
                print($"{j} {a[0]}");
            }
            fn main() -> Void {
                step(3000, 46341, 0);
                step(3000, 46341, 3000);
                step(3000, 5, 3000);
                limit(3000, 0);
                limit(3000, -5);
                limit(3000, 3);
            }
            """;
        var lines = GeneratedProgram.RunBothWays(code).Trim().Split(Environment.NewLine);
        Assert.Equal("0 False", lines[0]);
        Assert.Equal("0 True", lines[3]);
    }

    [Fact]
    public void AWhileWhoseStepHasTheWrongSignIsNotFilled()
    {
        const string code = $$"""
            fn mark(first: Int, last: Int, distance: Int) -> Void {
                let a = Array<Bool>(3000);
                var j = first;
                try { while j < last { a[j] = true; j += distance; } } catch VelaRuntimeException error { print(error.message); }
                print(j);
                try { while j >= last { a[j] = true; j -= distance; } } catch VelaRuntimeException error { print(error.message); }
                print(j);
            {{FlagReader}}
            }
            fn main() -> Void {
                for distance in [1, 7, 100, -1, -7, -100, -2147483648, 2147483647] {
                    mark(2900, 10, distance);
                    mark(10, 2900, distance);
                    mark(10, 10, distance);
                }
            }
            """;
        Assert.Equal(2, GeneratedProgram.Generate(code, true).Split(".TryFill(").Length - 1);
        _ = GeneratedProgram.RunBothWays(code);
    }

    [Fact]
    public void AFillIsInTheReportAndDoesNotRepeatWarnings()
    {
        const string code = """
            @deprecated("Use another one.")
            fn shift(n: Int) -> Int { return n + 1; }
            fn main() -> Void {
                let a = Array<Bool>(3000);
                for j in 0..1000 { a[j + shift(3)] = true; }
                for j in 0..50 { a[j * j] = true; }
                print(a[5]);
            }
            """;
        var filled = new List<string>();
        var compilation = VelaCompiler.Compile(new SourceText(code, "fill.vela"), new VelaCompileOptions
        {
            OptimizationReport = (place, isApplied, message) =>
            {
                if (isApplied && message.StartsWith("Filled", StringComparison.Ordinal))
                {
                    filled.Add(place);
                }
            }
        });
        Assert.Equal(["fill.vela:5:5"], filled);
        Assert.Single(compilation.Diagnostics);
    }

    [Fact]
    public void AWhileThatFillsPackedFlagsLeavesItsVariableAsBefore()
    {
        const string code = $$"""
            fn mark(size: Int, first: Int, last: Int, distance: Int) -> Void {
                let a = Array<Bool>(size);
                var j = first;
                try {
                    while j <= last { a[j] = true; j += distance; }
                } catch VelaRuntimeException error { print(error.message); }
                print(j);
            {{FlagReader}}
            }
            fn main() -> Void {
                for distance in [1, 2, 63, 64, 65, 1999, 2000] {
                    for last in [-1, 0, 15, 16, 17, 1998, 1999, 2000, 2147483647] {
                        mark(2000, 0, last, distance);
                        mark(2000, 7, last, distance);
                    }
                }
                mark(2000, -3, 1999, 1);
            }
            """;
        Assert.Contains(".TryFill(", GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(code);
    }

    [Theory]
    [InlineData("for j in 0..50 { a[j * j] = true; }")]
    [InlineData("for j in 0..size { a[j / 2] = true; }")]
    [InlineData("for j in 0..size { a[j % 7] = true; }")]
    [InlineData("for j in 0..50 { a[j * k * j] = true; }")]
    [InlineData("for j in 0..size { a[j] = j % 3 == 0; }")]
    [InlineData("for j in 0..size { a[j] = a[size - 1]; }")]
    [InlineData("for j in 1..size { a[j] = true; a[j - 1] = false; }")]
    [InlineData("for j in 0..size { a[k] = true; }")]
    [InlineData("for j in 0..size { if j % 5 == 0 { a[j] = true; } }")]
    [InlineData("for j in 0..size { let k = 2; a[k] = true; }")]
    [InlineData("var j = 0; while j < size { j += 1; a[j - 1] = true; }")]
    [InlineData("var j = 1; while j < size { a[j] = true; j += j; }")]
    [InlineData("var j = 1; while j < size - j { a[j] = true; j += 1; }")]
    [InlineData("var j = 1; while j < size { a[j] = true; j -= 0 - 1; }")]
    [InlineData("var j = 1; while j < size { a[j] = true; j += k * k; }")]
    [InlineData("var j = 1; while j < size / k { a[j] = true; j += 1; }")]
    [InlineData("var j = 1; var m = k; while j < size { a[j] = true; m += 1; } print(m);", false)]
    [InlineData("var j = 5; while j < size && !a[j] { a[j] = true; j += 1; }")]
    [InlineData("for j in 0..16 { a[j] = true; }")]
    [InlineData("for j in 1..=16 { a[j] = true; }")]
    [InlineData("for j in 100..=0 step -10 { a[j] = true; }")]
    public void OtherLoopsOverPackedFlagsStayAsTheyAre(string loop, bool ends = true)
    {
        var code = $$"""
            fn check(size: Int, k: Int) -> Void {
                let a = Array<Bool>(size);
                a[size - 1] = true;
                {{loop}}
                var count = 0;
                for i in 0..size { if a[i] { count += i; } }
                print(count);
            }
            fn main() -> Void { check(3000, 7); }
            """;
        var generated = GeneratedProgram.Generate(code, true);
        Assert.Contains("VelaPackedFlags", generated, StringComparison.Ordinal);
        Assert.DoesNotContain(".TryFill(", generated, StringComparison.Ordinal);
        if (ends)
        {
            _ = GeneratedProgram.RunBothWays(code);
        }
    }

    [Fact]
    public void AllocationBudgetWarnsWithoutChangingCode()
    {
        var input = new SourceText("fn main() -> Void { let a = Array<Int>(100); print(a[20]); }");
        var events = new List<string>();
        var output = VelaCompiler.Compile(input, new VelaCompileOptions
        {
            AllocationBudget = 399,
            OptimizationReport = (_, _, message) => events.Add(message)
        });
        Assert.Equal(VelaCompiler.Compile(input).GeneratedSource, output.GeneratedSource);
        Assert.Contains(events, text => text.Contains("400 bytes", StringComparison.Ordinal));
        Assert.Contains(events, text => text.Contains("Proved index", StringComparison.Ordinal));
    }
}
