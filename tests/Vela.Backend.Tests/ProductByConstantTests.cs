using System.Globalization;
using System.Text;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A product by a number that the compiler knows compares the other operand with two limits.</summary>
public sealed class ProductByConstantTests
{
    [Theory]
    [InlineData("n * 48271L", 14, "LongBy48271", "48271L, -191074807583326L, 191074807583326L")]
    [InlineData("48271L * n", 19, "LongBy48271", "48271L, -191074807583326L, 191074807583326L")]
    [InlineData("n * STEP", 14, "LongBy60", "60L, -153722867280912930L, 153722867280912930L")]
    [InlineData("n * WIDE", 14, "LongBy48271", "48271L, -191074807583326L, 191074807583326L")]
    [InlineData("n * local", 14, "LongBy48271", "48271L, -191074807583326L, 191074807583326L")]
    [InlineData("n * -5L", 14, "LongByMinus5", "-5L, -1844674407370955161L, 1844674407370955161L")]
    [InlineData("n * known", 14, "LongBy11", "11L, -838488366986797800L, 838488366986797800L")]
    public void AProductComparesTheOtherOperandWithTwoLimits(string product, int column, string name, string numbers)
    {
        var generated = Generate(product);
        Assert.Contains($"return (global::Vela.Generated.VelaProducts.{name}(n, \"program.vela:5:{column}\") ^ others);", generated, StringComparison.Ordinal);
        Assert.Contains($"internal static long {name}(long value, string location) => VelaNumeric.MultiplyBy(value, {numbers}, location);", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("n * m", "VelaNumeric.Multiply(n, m, \"program.vela:5:14\")")]
    [InlineData("n * -1L", "VelaNumeric.Multiply(n, (-1L), \"program.vela:5:14\")")]
    [InlineData("n * 1L", "(n * 1L)")]
    [InlineData("n * 0L", "(n * 0L)")]
    [InlineData("n % WIDE * STEP", "((n % 48271L) * 60L)")]
    [InlineData("n % local * STEP", "((n % 48271L) * 60L)")]
    public void AProductThatNeedsNoLimitsHasNone(string product, string expected)
    {
        var generated = Generate(product);
        Assert.Contains(expected, generated, StringComparison.Ordinal);
        Assert.DoesNotContain("MultiplyBy", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AConstantWithLongCodeKeepsItsValue()
    {
        static string Program(string factor) => $$"""
            const WIDE: Long = {{factor}};
            fn global(n: Long) -> Long { return n * WIDE; }
            fn work(n: Long) -> Long { const local: Long = {{factor}}; return n * local; }
            fn main() -> Void { print(global(3L) + work(3L)); try { print(work(191074807583327L)); } catch VelaRuntimeException error { print(error.message); } }
            """;
        var source = Program(new string('(', 70) + "48271L" + new string(')', 70));
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("VelaConstants.", generated, StringComparison.Ordinal);
        Assert.Equal(2, generated.Split("global::Vela.Generated.VelaProducts.LongBy48271(").Length - 1);
        Assert.Contains("VelaNumeric.MultiplyBy(value, 48271L, -191074807583326L, 191074807583326L, location);", generated, StringComparison.Ordinal);

        var output = GeneratedProgram.RunBothWays(source);
        Assert.Equal(GeneratedProgram.RunBothWays(Program("48271L")).Split(" (")[0], output.Split(" (")[0]);
        Assert.StartsWith("289626", output, StringComparison.Ordinal);
        Assert.Contains("'Long multiplication'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AllTheProductsByTheSameNumberShareTheirLimits()
    {
        const string Source = """
            fn typed<T>(value: T, n: Int) -> Int { print(value); return n * 31; }
            class Scale(factor: Int) { start: Int = factor * 31; fn apply(n: Int) -> Int { return n * 31 + self.start; } }
            class Holder<T>(item: T) { fn apply(n: Int) -> Int { return n * 31; } }
            record Point { x: Int; fn scaled(n: Int) -> Int { let more = n * 31; return more; } }
            async fn later(n: Int) -> Int { return n * 31; }
            fn work(n: Int) -> Int { let more = n * 31; return more; }
            fn wide(n: Long) -> Long { return n * 31L; }
            async fn main() -> Void {
                print(typed("a", 4)); print(Scale(2).apply(3)); print(Holder<Text>("b").apply(6)); print(Point(1).scaled(4)); print(await later(7)); print(work(5)); print(wide(155L));
            }
            """;
        Assert.Equal("a\n124\n155\n186\n124\n217\n155\n4805\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
        var generated = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Equal(7, generated.Split("global::Vela.Generated.VelaProducts.IntBy31(").Length - 1);
        Assert.Equal(2, generated.Split("VelaNumeric.MultiplyBy(").Length - 1);
    }

    [Fact]
    public void AScriptAndAFunctionCanHaveProducts()
    {
        const string Source = """
            fn script(n: Int) -> Int { return n * 60; }
            var total = 0;
            for i in 0..1000 { total = script(i) - total; }
            print(total * 60);
            """;
        Assert.Equal("1800000\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("fn work(n: Int) -> Int { let VelaProducts = n + 1; return n * 60 + VelaProducts; }")]
    [InlineData("fn work(VelaProducts: Int) -> Int { return VelaProducts * 60 + VelaProducts + 1; }")]
    [InlineData("fn VelaProducts(n: Int) -> Int { return n * 60; } fn work(n: Int) -> Int { return VelaProducts(n) + n + 1; }")]
    [InlineData("class VelaProducts(n: Int) { fn twice() -> Int { return n * 60 + n + 1; } } fn work(n: Int) -> Int { return VelaProducts(n).twice(); }")]
    [InlineData("class Box(n: Int) { VelaProducts: Int = n * 60; fn more() -> Int { return self.VelaProducts + 4; } } fn work(n: Int) -> Int { return Box(n).more(); }")]
    [InlineData("enum VelaProducts { One, Two } fn work(n: Int) -> Int { return match VelaProducts.One { case One => n * 60 + 4, case Two => 0 }; }")]
    [InlineData("fn same<VelaProducts>(value: VelaProducts, n: Int) -> Int { return n * 60 + 4; } fn work(n: Int) -> Int { return same(\"a\", n); }")]
    public void AProgramCanUseTheNameOfTheClassWithTheProducts(string declarations) =>
        Assert.Equal("184", GeneratedProgram.RunBothWays($"{declarations}\nfn main() -> Void {{ print(work(3)); }}").TrimEnd());

    [Theory]
    [InlineData("VelaProducts.IntBy0(")]
    [InlineData("VelaProducts.IntBy60(")]
    [InlineData("VelaProducts.LongByMinus1(")]
    [InlineData("VelaProducts.IntBy2147483648(")]
    [InlineData("VelaProducts.LongBy9999999999999999999(")]
    public void ATextOfTheProgramCanLookLikeAProduct(string text)
    {
        var source = $$"""
            fn scaled(n: Int) -> Int { return n * 60; }
            fn main() -> Void { print("{{text}}"); print(scaled(2)); }
            """;
        Assert.Equal($"{text}\n120\n", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AProductBeforeALoopDoesNotTakeItsVectorsAway()
    {
        const string Source = """
            fn work(a: Array<Double>, b: Array<Double>, c: Array<Double>, n: Int, wide: Int) -> Int {
                let used = wide * 3;
                for i in 0..n {
                    for k in 0..n {
                        let factor = a[i * wide + k]; let from = k * 3;
                        for j in 0..wide { c[i * wide + j] += factor * b[from * wide + j]; }
                    }
                }
                return used;
            }
            fn main() -> Void { let c = Array<Double>(64); print(work(Array<Double>(64), Array<Double>(192), c, 8, 8)); print(c[63]); }
            """;
        var generated = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Contains("global::Vela.Generated.VelaProducts.IntBy3(k, ", generated, StringComparison.Ordinal);
        Assert.Contains("VelaLoops.HasRows<", generated, StringComparison.Ordinal);
        Assert.Equal("24\n0\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ADefaultValueKnowsTheConstantsOfTheCall()
    {
        const string Source = """
            fn work(n: Long, more: Long = n * 3L) -> Long { return n + more; }
            fn main() -> Void { print(work(5L)); }
            """;
        Assert.Contains("work(5L, (5L * 3L))", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Equal("20\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AProductFailsFromTheSameNumberAsWithoutTheOptimizer()
    {
        var source = new StringBuilder();
        var calls = new StringBuilder();
        foreach (var (type, suffix, smallest, largest, constants) in new (string, string, Int128, Int128, long[])[]
        {
            ("Int", "", int.MinValue, int.MaxValue, [int.MinValue, -65536, -46341, -10, -3, -2, -1, 0, 1, 2, 3, 7, 31, 1000003, int.MaxValue]),
            ("Long", "L", long.MinValue, long.MaxValue, [long.MinValue, -4294967296L, -10, -3, -2, -1, 0, 1, 2, 3, 7, 31, 1000003, 3037000500L, long.MaxValue])
        })
        {
            // The smallest Long has no literal.
            string Number(Int128 value) => value == long.MinValue ? "(-9223372036854775807L - 1L)" : value.ToString(CultureInfo.InvariantCulture) + suffix;
            foreach (var constant in constants)
            {
                var name = $"{type.ToLowerInvariant()}{constant.ToString(CultureInfo.InvariantCulture).Replace('-', 'm')}";
                source.AppendLine(CultureInfo.InvariantCulture, $"fn {name}(n: {type}) -> {type} {{ return n * {Number(constant)}; }}");
                source.AppendLine(CultureInfo.InvariantCulture, $"fn left_{name}(n: {type}) -> {type} {{ var r = n; r = {Number(constant)} * r; return r; }}");
                var limits = constant is 0 or -1 ? [smallest, largest] : new[] { smallest / constant, largest / constant };
                foreach (var value in limits.SelectMany(static limit => Enumerable.Range(-2, 5).Select(step => limit + step)).Append(0).Append(smallest).Append(largest).Distinct())
                {
                    if (value >= smallest && value <= largest)
                    {
                        calls.AppendLine(CultureInfo.InvariantCulture, $"    try {{ print({name}({Number(value)})); }} catch VelaRuntimeException error {{ print(error.message); }}");
                        calls.AppendLine(CultureInfo.InvariantCulture, $"    try {{ print(left_{name}({Number(value)})); }} catch VelaRuntimeException error {{ print(error.message); }}");
                    }
                }
            }
        }

        // It fails unless both versions write the same.
        var output = GeneratedProgram.RunBothWays($"{source}fn main() -> Void {{\n{calls}}}\n");
        Assert.Contains("'Int multiplication'", output, StringComparison.Ordinal);
        Assert.Contains("'Long multiplication'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOperandsKeepTheirOrder()
    {
        const string Source = """
            include vela.core.math as math;
            fn next(name: Text, value: Int) -> Int { print(name); return value; }
            fn main() -> Void {
                print(math.max(math.min(next("left", 9), 5), 5) * next("right", 7));
                print(next("left", 7) * math.max(math.min(next("right", 9), 5), 5));
            }
            """;
        Assert.Equal(["left", "right", "35", "left", "right", "35"], GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public void AFactorKeepsTheValueThatItHadBeforeTheOtherOperandChangesIt()
    {
        const string Source = """
            fn same(value: Int) -> Int { return value; }
            async fn later(value: Int) -> Int { return value; }
            fn assigned(n: Int) -> Int { var x = 5; return x * (x = n); }
            fn called(n: Int) -> Int { var x = 5; let product = x * same(x = n); return product + x; }
            fn reversed(n: Int) -> Int { var x = 5; return (x = n) * x; }
            fn generic<T>(value: T, n: Int) -> Int { print(value); var x = 5; return x * same(x = n); }
            async fn awaited(n: Int) -> Int { var x = 5; return x * await later(x = n); }
            async fn main() -> Void {
                print(assigned(3)); print(called(100000)); print(reversed(3)); print(generic("a", 3)); print(await awaited(3));
                var step = 2; var total = 0;
                while step < 40 { total += step * same(step = step + 9); }
                print(total);
            }
            """;
        Assert.Equal(["15", "600000", "9", "a", "15", "15", "3710"], GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public void AFactorThatAlwaysOverflowsStillFailsInItsPlace()
    {
        const string Source = """
            fn work(n: Int, m: Long) -> Long {
                let factor = -1073741824 * -60;
                return Long(n * factor) + m * factor;
            }
            fn main() -> Void { try { print(work(0, 0L)); } catch VelaRuntimeException error { print(error.message); } }
            """;
        Assert.Contains("program.vela:2:30", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Fact]
    public void ALambdaKeepsTheNumbersThatOnlyItsPairsRead()
    {
        const string Source = """
            fn main() -> Void {
                let factor = 7; let items = [1000000, 2, 300000000, -4];
                try { for value in items.map(fn(v: Int) -> Int { return v * factor; }) { print(value); } } catch VelaRuntimeException error { print(error.message); }
                var total = 0L;
                for value in items.map(fn(v: Int) -> Long { return Long(v) * factor; }) { total += value; }
                print(total);
            }
            """;
        Assert.Contains("2106999986\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x % LOCAL * LOCAL", 77, true)]
    [InlineData("x / LOCAL", 7, true)]
    [InlineData("x - LOCAL", 39, true)]
    [InlineData("x * WIDE", 180000000000, false)]
    public void ASumReadsALocalConstant(string added, long expected, bool isPaired)
    {
        var source = $$"""
            fn total(items: List<Long>) -> Long {
                const LOCAL: Long = 7L; const WIDE = 3000000000L; const SMALL = 1;
                var sum = 0L;
                for x in items { sum += {{added}}; }
                return sum * SMALL + (LOCAL - 7L) + (WIDE - WIDE);
            }
            fn main() -> Void { print(total([10L, 20L, 30L])); }
            """;
        Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), GeneratedProgram.RunBothWays(source).TrimEnd());
        Assert.Equal(isPaired, GeneratedProgram.Generate(source, optimize: true).Contains("VelaWholes.Add(", StringComparison.Ordinal));
    }

    private static string Generate(string product) => GeneratedProgram.Generate($$"""
        const STEP: Long = 60; const WIDE: Long = 48271L;
        fn work(n: Long, m: Long) -> Long {
            const local = 48271L; let known = 11L;
            let others = local + known;
            return {{product}} ^ others;
        }
        fn main() -> Void { print(work(5L, 7L)); }
        """, optimize: true);
}
