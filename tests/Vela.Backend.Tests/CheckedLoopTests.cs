using System.Text.RegularExpressions;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Loops that check their products with the overflow flag of the processor and one handler.</summary>
public sealed class CheckedLoopTests
{
    private const string Handler = "catch (global::System.OverflowException)";

    [Theory]
    [InlineData("Int", "+", "2147483640", "Int addition")]
    [InlineData("Int", "-", "-2147483640", "Int subtraction")]
    [InlineData("Int", "*", "1073741824", "Int multiplication")]
    [InlineData("Long", "+", "9223372036854775800L", "Long addition")]
    [InlineData("Long", "-", "-9223372036854775800L", "Long subtraction")]
    [InlineData("Long", "*", "4611686018427387904L", "Long multiplication")]
    public void AnOperationFailsInItsPlaceAndKeepsWhatTheLoopDidBefore(string type, string operation, string start, string name)
    {
        var suffix = type == "Long" ? "L" : string.Empty;
        var source = $$"""
            fn work(items: List<{{type}}>, seen: List<{{type}}>, start: {{type}}) -> {{type}} {
                var value = start;
                for i in 0..items.count {
                    seen.append(value);
                    value = value {{operation}} items[i];
                    items[i] = value;
                }
                return value;
            }
            fn main() -> Void {
                let items = [1{{suffix}}, 1{{suffix}}, 1{{suffix}}, 9{{suffix}}, 1{{suffix}}];
                let seen = List<{{type}}>();
                try { print(work(items, seen, {{start}})); } catch VelaRuntimeException error { print(error.message); }
                for value in items { print(value); }
                print(seen.count);
            }
            """;
        var lines = GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n").Split('\n');
        Assert.Equal($"Arithmetic overflow during '{name}'. (program.vela:5:23)", lines[0]);
        Assert.Equal(["9", "1", "4"], lines[4..7]);
    }

    [Fact]
    public void EachOperationSaysItsOwnPlace()
    {
        const string Source = """
            fn work(a: Int, b: Int, c: Int, n: Int) -> Int {
                var x = 1;
                for i in 0..n {
                    x = (x + a) - b;
                    x = x * c - a;
                }
                return x;
            }
            fn attempt(a: Int, b: Int, c: Int, n: Int) -> Void {
                try { print(work(a, b, c, n)); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                attempt(2147483647, 1, 1, 1);
                attempt(-2147483647, 9, 1, 1);
                attempt(70000, 1, 70000, 1);
                attempt(-2147483000, -2147483000, -2147483000, 1);
                attempt(2147483000, 3, -1, 1);
                attempt(3, 4, 5, 3);
            }
            """;
        Assert.Equal(
            """
            Arithmetic overflow during 'Int addition'. (program.vela:4:16)
            Arithmetic overflow during 'Int subtraction'. (program.vela:4:21)
            Arithmetic overflow during 'Int multiplication'. (program.vela:5:15)
            0
            Arithmetic overflow during 'Int subtraction'. (program.vela:5:19)
            -123

            """.ReplaceLineEndings("\n"),
            GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void OneHandlerIsForAllTheLoopsOfAFunction()
    {
        const string Source = """
            fn work(n: Int, m: Int) -> Int {
                var x = 1;
                for i in 0..n {
                    var j = 0;
                    while j < n { x = x - x * m; j += 1; }
                    for k in 0..n { if x * k > 90000 { return x; } if k == m { break; } }
                }
                return x;
            }
            fn main() -> Void {
                for m in [1, 3, 400000000, -9] {
                    try { print(work(9, m)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        Assert.Equal(1, CountHandlers(Source));
        Assert.Contains("'Int multiplication'. (program.vela:5:33)", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for i in 0..n { x = x + m; }")]
    [InlineData("for i in 0..n { x = x * 3 - m; }")]
    [InlineData("for i in 0..n { x = i * 5; }")]
    [InlineData("var i = 0; while i < n { x = once(x) - m; i += 1; }")]
    [InlineData("x = x * m;")]
    public void ALoopWithoutProductsHasNoHandler(string statements)
    {
        var source = $$"""
            fn once(x: Int) -> Int { if x == 4 { return 5; } return x; }
            fn work(start: Int, m: Int, n: Int) -> Int {
                var x = start;
                {{statements}}
                return x;
            }
            fn main() -> Void { for m in [1, 900000000] { try { print(work(4, m, 5)); } catch VelaRuntimeException error { print(error.message); } } }
            """;
        Assert.Equal(0, CountHandlers(source));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("for i in 0..n { x = x * m; }")]
    [InlineData("for i in 0..n { x = x * m - m; }")]
    [InlineData("for value in items { x = x * value; items[0] = 3; }")]
    [InlineData("for value in items { x = x * value; }")]
    [InlineData("for i in 0..n { if x > (Int(Long(m) % 7L) + 1) { x = x * m; } else { x = x - m; } }")]
    [InlineData("for i in 0..n { x = x * m; price = price + Decimal(x); }")]
    [InlineData("for i in 0..n { print(x); for j in 0..n { x = x * m; } }")]
    [InlineData("for i in 0..n { print(x * m); for j in 0..n { for k in 0..j { x = x * m; } } }")]
    [InlineData("for i in 0..n { try { while x < 90000 { x = x * m; } x = x * m; } catch VelaOverflowException error { print(error.message); x = 5; } }")]
    public void TheLargestLoopWithoutOtherCodeHasTheHandler(string statement)
    {
        var source = LoopWith(statement);
        Assert.Equal(1, CountHandlers(source));
        Assert.Contains("(program.vela:7:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for i in 0..n { let (a, b) = same((x, m)); x = a * b; }")]
    [InlineData("for i in 0..n { x = x * m; print(x); }")]
    [InlineData("for i in 0..n { x = x * once(m); }")]
    [InlineData("for i in 0..n { x = x * work(m); }")]
    [InlineData("for i in 0..n { let f = fn(y: Int) -> Int { return y * m; }; x = x * f(m); }")]
    [InlineData("for i in 0..n { let more = [x, m]; x = x * more[1]; }")]
    [InlineData("for i in 0..n { x = x * m; name = $\"{x}\"; }")]
    [InlineData("for i in 0..n { x = x * map[m]; }")]
    [InlineData("for i in 0..n { try { x = x * m; } finally { items[0] = (items[0] ^ i) * m; } }")]
    public void ALoopWithOtherCodeHasNoHandler(string statement)
    {
        var source = LoopWith(statement);
        Assert.Equal(0, CountHandlers(source));
        Assert.Contains("(program.vela:7:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200, 1)]
    [InlineData(201, 0)]
    public void ALoopWithTooManyProductsHasNoHandler(int products, int handlers)
    {
        var source = LoopWith($"for i in 0..n {{ {string.Concat(Enumerable.Repeat("x = x * m; ", products))}}}");
        Assert.Equal(handlers, CountHandlers(source));
        Assert.Contains("(program.vela:7:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    /// <summary>
    /// .NET computes a product before the loop when its operands do not change there, but the failure must not happen before what
    /// the program does first.
    /// </summary>
    [Theory]
    [InlineData("steps = j + 1; y = y ^ (b * c);", "0 1")]
    [InlineData("steps = j + 1; y = y ^ (a * a); y = y ^ (b * c);", "0 1")]
    [InlineData("y = y ^ (b * c); y = y ^ (a * a); steps = j + 1;", "0 0")]
    [InlineData("steps = j + 5; y = y ^ (a * a) ^ (b * c); steps = j + 1;", "0 5")]
    [InlineData("items[0] = 7L; steps = j + 1; y = y ^ (b * c);", "7 1")]
    [InlineData("if j == 2 { steps = 8; y = y ^ (b * c); } steps = j + 1;", "0 8")]
    public void AFailureDoesNotHappenBeforeItsTime(string statements, string state)
    {
        var source = $$"""
            fn work(items: Array<Long>, a: Long, b: Long, c: Long, n: Int) -> Void {
                var y = b;
                var steps = 0;
                try {
                    for i in 0..n {
                        for j in 0..n {
                            {{statements}}
                        }
                    }
                } catch VelaRuntimeException error { print(error.message); }
                print($"{items[0]} {steps} {y != b}");
            }
            fn main() -> Void {
                work(Array<Long>(30), 5L, 3L, 7L, 3);
                work(Array<Long>(30), 5L, 9223372036854775000L, 7L, 3);
            }
            """;
        Assert.Equal(1, CountHandlers(source));
        var lines = GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n").Split('\n');
        Assert.StartsWith("Arithmetic overflow during 'Long multiplication'. (program.vela:7:", lines[1], StringComparison.Ordinal);
        Assert.StartsWith(state, lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void TheFailureOfAFunctionThatTheLoopCallsIsNotOneOfTheLoop()
    {
        const string Source = """
            fn twice(x: Int) -> Int { return x + x; }
            fn count(x: Int) -> Int {
                var total = x;
                for i in 0..3 { total = total * x; }
                return total;
            }
            fn work(work: Fn<(Int), Int>, x: Int) -> Int {
                var total = 0;
                for i in 0..4 { total = total * x - work(x + total) * work(i); }
                return total;
            }
            fn attempt(call: Fn<(), Int>) -> Void {
                try { print(call()); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                for x in [1, 3, 2000, 2000000000, -2147483648] {
                    attempt(fn() -> Int { return work(twice, x); });
                    attempt(fn() -> Int { return work(count, x); });
                    attempt(fn() -> Int { return work(fn(y: Int) -> Int { return y - x * 2; }, x); });
                }
            }
            """;
        var output = GeneratedProgram.RunBothWays(Source);
        Assert.Contains("'Int addition'. (program.vela:1:36)", output, StringComparison.Ordinal);
        Assert.Contains("'Int multiplication'. (program.vela:4:35)", output, StringComparison.Ordinal);
        Assert.Contains("'Int multiplication'. (program.vela:19:76)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHandlersOfTheProgramReceiveTheSameFailure()
    {
        const string Source = """
            fn work(values: List<Long>, factor: Long) -> Long {
                var total = 1L;
                for value in values {
                    total = total * factor;
                    try {
                        total = total * value;
                        for i in 0..2 { total = (total ^ value) * factor; }
                    } catch VelaRuntimeException error {
                        print(error.message);
                        total = value - 5L;
                    } finally {
                        total = total - factor;
                    }
                }
                return total;
            }
            fn main() -> Void {
                for factor in [1L, 7L, 3037000500L, 9223372036854775807L] {
                    try { print(work([3L, 3037000500L, 9223372036854775807L, -9223372036854775807L], factor)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        Assert.Equal(1, CountHandlers(Source));
        var output = GeneratedProgram.RunBothWays(Source);
        Assert.Contains("(program.vela:4:23)", output, StringComparison.Ordinal);
        Assert.Contains("(program.vela:6:27)", output, StringComparison.Ordinal);
        Assert.Contains("(program.vela:7:53)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ATypeOfTheProgramDoesNotHideTheOneOfTheHandler()
    {
        const string Source = """
            class OverflowException(first: Int) { var value: Int = first; }
            fn work(x: Int, n: Int) -> Int {
                let last = OverflowException(x);
                for i in 0..n { last.value = last.value * x; }
                return last.value;
            }
            fn main() -> Void {
                for x in [3, 70000] { try { print(work(x, 2)); } catch VelaRuntimeException error { print(error.message); } }
            }
            """;
        Assert.Contains("'Int multiplication'. (program.vela:4:45)", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OverflowException")]
    [InlineData("VelaOverflowException")]
    public void ATypeParameterDoesNotHideTheTypesOfTheHandler(string name)
    {
        var source = $$"""
            fn work<{{name}}>(value: {{name}}, x: Int, n: Int) -> Int {
                var total = x;
                for i in 0..n { total = total * x; }
                return total;
            }
            fn main() -> Void {
                for x in [3, 70000] { try { print(work("a", x, 2)); } catch VelaRuntimeException error { print(error.message); } }
            }
            """;
        Assert.Contains("'Int multiplication'. (program.vela:3:35)", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void ADeferredCallSeesTheFailureOfItsBlock()
    {
        const string Source = """
            class Log(first: Int) { var steps: Int = first; }
            fn close(log: Log, value: Int) -> Void {
                log.steps += 1;
                print(value);
                for i in 0..2 { print(value % 3000 * 1000000 - i); }
            }
            fn work(log: Log, x: Int, n: Int) -> Int {
                var total = x;
                for i in 0..n {
                    defer close(log, total);
                    total = total * x;
                }
                return total;
            }
            fn main() -> Void {
                let log = Log(0);
                for x in [2, 100, 2999, 65999] {
                    try { print(work(log, x, 5)); } catch VelaRuntimeException error { print(error.message); }
                    print(log.steps);
                }
            }
            """;
        var output = GeneratedProgram.RunBothWays(Source);
        Assert.Contains("'Int multiplication'. (program.vela:11:23)", output, StringComparison.Ordinal);
        Assert.Contains("'Int multiplication'. (program.vela:5:40)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ALoopThatTheOptimizerMovesFailsInTheSamePlace()
    {
        const string Source = """
            fn product(a: Array<Double>, b: Array<Double>, c: Array<Double>, n: Int, step: Int) -> Void {
                for i in 0..n {
                    for k in 0..n {
                        let place = k * n;
                        let _far = k * step;
                        let x = a[i * n + k];
                        for j in 0..n { c[i * n + j] += x * b[place + j]; }
                    }
                }
            }
            fn main() -> Void {
                for n in [3, 16] {
                    for step in [0, 1500000000, 500000000] {
                        let a = Array<Double>(400);
                        let c = Array<Double>(400);
                        for i in 0..400 { a[i] = Double(i % 7) - 2.0; }
                        try { product(a, a, c, n, step); } catch VelaRuntimeException error { print(error.message); }
                        for x in c { print(x); }
                    }
                }
            }
            """;
        Assert.Contains("VelaLoops.HasRows<", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Contains("'Int multiplication'. (program.vela:5:26)", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("3", "Long multiplication")]
    [InlineData("-3", "Long multiplication")]
    [InlineData("2", "Long multiplication")]
    [InlineData("-2", "Long multiplication")]
    [InlineData("7", "Long multiplication")]
    [InlineData("1000003", "Long multiplication")]
    [InlineData("-1", "Long multiplication")]
    [InlineData("1", null)]
    [InlineData("0", null)]
    [InlineData("4611686018427387904", "Long multiplication")]
    [InlineData("-9223372036854775807", "Long multiplication")]
    [InlineData("9223372036854775807", "Long multiplication")]
    public void AProductByAConstantFailsAtTheSameLimits(string constant, string? failure)
    {
        var source = $$"""
            fn once(x: Long) -> Long { return x * {{constant}}L; }
            fn many(values: List<Long>) -> Long {
                var last = 0L;
                for value in values { last = {{constant}}L * value; }
                return last;
            }
            fn main() -> Void {
                let factor = {{constant}}L;
                let isSmall = factor > -2L && factor < 2L;
                for edge in [-9223372036854775807L - 1L, 9223372036854775807L, 0L] {
                    let near = if isSmall { edge } else { edge / factor };
                    for step in -2..3 {
                        let x = if isSmall { near ^ Long(step) } else { near + Long(step) };
                        try { print(once(x)); } catch VelaRuntimeException error { print(error.message); }
                        try { print(many([1L, x])); } catch VelaRuntimeException error { print(error.message); }
                    }
                }
            }
            """;
        var output = GeneratedProgram.RunBothWays(source);
        if (failure is null)
        {
            Assert.DoesNotContain("overflow", output, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"'{failure}'. (program.vela:1:37)", output, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("31L", true)]
    [InlineData("-10L", true)]
    [InlineData("1000003L", true)]
    [InlineData("4611686018427387904L", true)]
    [InlineData("-1L", false)]
    public void AProductByAConstantOnlyComparesTheOtherNumber(string constant, bool compares)
    {
        var code = GeneratedProgram.Generate($$"""
            fn once(x: Long) -> Long { return x * {{constant}}; }
            fn many(x: Long, n: Int) -> Long {
                var last = x;
                for i in 0..n { last = {{constant}} * last; }
                return last;
            }
            fn main() -> Void { print(once(2L) + many(1L, 1)); }
            """, optimize: true);
        Assert.Equal(compares, code.Contains($"VelaNumeric.MultiplyBy(x, ", StringComparison.Ordinal));
        Assert.Equal(compares, code.Contains($"last = VelaNumeric.MultiplyBy(last, ", StringComparison.Ordinal));
        Assert.Equal(!compares, code.Contains(Handler, StringComparison.Ordinal));
    }

    [Fact]
    public void AFunctionThatWaitsHasHandlersInTheLoopsThatDoNot()
    {
        const string Source = """
            async fn next(x: Int) -> Int { return x * 2; }
            async fn grow(start: Int, m: Int) -> Int {
                var total = start;
                for i in 0..4 {
                    total = total * m;
                    total = total + await next(m);
                    for j in 0..3 { total = total * m; }
                }
                return total;
            }
            async fn main() -> Void {
                for start in [5, 715827880, 1000000000] {
                    try { print(await grow(start, 3)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        Assert.Equal(1, CountHandlers(Source));
        Assert.Equal(
            """
            302403213
            Arithmetic overflow during 'Int multiplication'. (program.vela:7:39)
            Arithmetic overflow during 'Int multiplication'. (program.vela:5:23)

            """.ReplaceLineEndings("\n"),
            GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AFunctionInsideALoopHasItsOwnHandlers()
    {
        const string Source = """
            fn work(items: List<Int>, m: Int, n: Int) -> Int {
                var x = 1;
                for i in 0..n {
                    x = x + items.map(fn(v: Int) -> Int { var t = v; for k in 0..3 { t = t * m; } return t * m; }).sum();
                    x = x * m;
                }
                return x;
            }
            fn main() -> Void {
                for m in [3, 2000, 1000] {
                    try { print(work([1, 2, 3], m, 2)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        Assert.Equal(1, CountHandlers(Source));
        Assert.Equal(
            """
            5841
            Arithmetic overflow during 'Int multiplication'. (program.vela:4:80)
            Arithmetic overflow during 'Int multiplication'. (program.vela:4:96)

            """.ReplaceLineEndings("\n"),
            GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("x = (x + 1); if (x > (y + 1)) { return (x); }")]
    [InlineData("while (x < 3 && !(y == 2)) { VelaElements.Set(items, (int)(x), VelaNumeric.Add(x, y, \"a:1:2\"), \"a:1:2\"); }")]
    [InlineData("foreach (var x in __velaItems12)\n{ total = VelaNumeric.Add(total, x, \"a:1:2\"); }")]
    [InlineData("foreach (var x in (this.items).Storage)\n{ total = __velaReplay3(total, x); }")]
    public void CodeThatCannotThrowTheExceptionOfTheHandlerIsKnown(string code) => Assert.DoesNotMatch(CSharpEmitter.OtherCode(), code);

    [Theory]
    [InlineData("x = work(y);")]
    [InlineData("x = work (y);")]
    [InlineData("x = box.Get(y);")]
    [InlineData("x = box.VelaNumeric.Add(y);")]
    [InlineData("x = work<(int, int)>(y);")]
    [InlineData("x = works[0](y);")]
    [InlineData("x = (work)(y);")]
    [InlineData("x = new int[y];")]
    [InlineData("decimal x = y;")]
    [InlineData("x = default;")]
    [InlineData("try { x = y; } finally { y = x; }")]
    [InlineData("try { x = y; } catch { y = x; }")]
    [InlineData("foreach (var x in y) { }")]
    [InlineData("foreach (var x in __velaItems1.Rest) { }")]
    [InlineData("work = x => y;")]
    [InlineData("x = await y;")]
    public void OtherCodeCounts(string code) => Assert.Matches(CSharpEmitter.OtherCode(), code);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomCheckedLoops.Create(seed));

    private static string LoopWith(string statement) => $$"""
        fn once(x: Int) -> Int { if x == 4 { return 5; } return x; }
        fn same<T>(value: T) -> T { return value; }
        fn run(items: Array<Int>, map: HashMap<Int, Int>, work: Fn<(Int), Int>, start: Int, m: Int, n: Int) -> Void {
            var x = start;
            var name = "";
            var price = Decimal(1);
            {{statement}}
            print(x);
            print(name);
            print(price);
        }
        fn main() -> Void {
            let map = HashMap<Int, Int>();
            for m in [2, 3, 70000] {
                let items = Array<Int>(3);
                for i in 0..3 { items[i] = m; }
                map[m] = m;
                try { run(items, map, once, 5, m, 3); } catch VelaRuntimeException error { print(error.message); }
            }
        }
        """;

    private static int CountHandlers(string source) => Regex.Count(GeneratedProgram.Generate(source, optimize: true), Regex.Escape(Handler));
}
