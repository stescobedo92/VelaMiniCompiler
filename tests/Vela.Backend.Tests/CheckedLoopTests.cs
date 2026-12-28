using System.Text.RegularExpressions;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Loops that check their whole numbers with the overflow flag of the processor and one handler.</summary>
public sealed class CheckedLoopTests
{
    private const string Handler = "catch (OverflowException)";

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
        Assert.Contains("VelaChecked.", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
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
                    while j < n { x = x - j * m; j += 1; }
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
        Assert.Contains("'Int subtraction'. (program.vela:5:29)", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for i in 0..n { print(i); }")]
    [InlineData("for i in 0..n { total += Double(i); } print(total);")]
    [InlineData("for i in 0..100 { print(i * i + 3); }")]
    [InlineData("var i = 0; while i < n { i += 1; } print(i);")]
    public void ALoopWithoutThoseOperationsHasNoHandler(string statements)
    {
        var source = $$"""
            fn work(n: Int) -> Void {
                var total = 0.0;
                {{statements}}
            }
            fn main() -> Void { work(5); }
            """;
        Assert.Equal(0, CountHandlers(source));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("for i in 0..n { x = x * m; }", false, false)]
    [InlineData("for i in 0..n { x = x * m - m; }", true, false)]
    [InlineData("for value in items { x = x * value; items[0] = 3; }", false, false)]
    [InlineData("for value in items { x = x * value; }", false, false)]
    [InlineData("for i in 0..n { let (a, b) = same((x, m)); x = a * b; }", true, true)]
    [InlineData("for i in 0..n { if x > Int(Long(m) % 7L) { x = x * m; } else { x = x - m; } }", true, false)]
    [InlineData("for i in 0..n { x = x * m; print(x); }", true, true)]
    [InlineData("for i in 0..n { x = x * once(m); }", true, true)]
    [InlineData("for i in 0..n { x = x * work(m); }", true, true)]
    [InlineData("for i in 0..n { let f = fn(y: Int) -> Int { return y; }; x = x * f(m); }", true, true)]
    [InlineData("for i in 0..n { let more = [x, m]; x = x * more[1]; }", true, true)]
    [InlineData("for i in 0..n { x = x * m; price = price + Decimal(x); }", false, false)]
    [InlineData("for i in 0..n { x = x * m; name = $\"{x}\"; }", true, true)]
    [InlineData("for i in 0..n { x = x * map[m]; }", true, true)]
    public void TheHandlerOnlyTakesTheFailuresOfItsLoop(string statement, bool hasVariable, bool hasFilter)
    {
        var source = $$"""
            fn once(x: Int) -> Int { if x == 4 { return 5; } return x; } fn same<T>(value: T) -> T { return value; }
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
        var code = GeneratedProgram.Generate(source, optimize: true);
        code = code[code.IndexOf(" run(", StringComparison.Ordinal)..];
        code = code[..code.IndexOf(" main()", StringComparison.Ordinal)];
        Assert.Contains("VelaChecked.Multiply(", code, StringComparison.Ordinal);
        Assert.Equal(hasVariable, code.Contains("int __velaOperation0 = 0;", StringComparison.Ordinal));
        Assert.Equal(hasFilter, code.Contains(Handler + " when (__velaOperation0 != 0)", StringComparison.Ordinal));
        Assert.Contains("(program.vela:6:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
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
                        for other in values { total = total + other * value; }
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
        Assert.Equal(2, CountHandlers(Source));
        var output = GeneratedProgram.RunBothWays(Source);
        Assert.Contains("(program.vela:4:23)", output, StringComparison.Ordinal);
        Assert.Contains("(program.vela:6:27)", output, StringComparison.Ordinal);
        Assert.Contains("(program.vela:7:57)", output, StringComparison.Ordinal);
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
    public void ALoopThatTheOptimizerMovesHasItsOwnHandler()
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
        Assert.Equal(2, CountHandlers(Source));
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
    [InlineData("33L", true)]
    [InlineData("-10L", true)]
    [InlineData("4611686018427387904L", true)]
    [InlineData("11L", false)]
    [InlineData("1000003L", false)]
    [InlineData("-1L", false)]
    public void AProductByAConstantOnlyComparesInALoopWhenAdditionsAndShiftsCanDoIt(string constant, bool compares)
    {
        var code = GeneratedProgram.Generate($$"""
            fn once(x: Long) -> Long { return x * {{constant}}; }
            fn many(x: Long, n: Int) -> Long {
                var last = x;
                for i in 0..n { last = last * {{constant}}; }
                return last;
            }
            fn main() -> Void { print(once(2L) + many(1L, 1)); }
            """, optimize: true);
        Assert.Contains($"last = {(compares ? "VelaNumeric.MultiplyBy" : "VelaChecked.Multiply")}(last, ", code, StringComparison.Ordinal);
        Assert.Contains($"{(constant == "-1L" ? "VelaNumeric.Multiply" : "VelaNumeric.MultiplyBy")}(x, ", code, StringComparison.Ordinal);
    }

    [Fact]
    public void ALoopThatWaitsChecksEachOperationByItself()
    {
        const string Source = """
            async fn next(x: Int) -> Int { return x * 2; }
            async fn grow(start: Int, m: Int) -> Int {
                var total = start;
                for i in 0..40 {
                    total = total * m;
                    total = total + await next(m);
                }
                return total;
            }
            async fn main() -> Void {
                for m in [1, 3] {
                    try { print(await grow(5, m)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        Assert.Equal(0, CountHandlers(Source));
        Assert.Equal("85\nArithmetic overflow during 'Int multiplication'. (program.vela:5:23)\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomCheckedLoops.Create(seed));

    private static int CountHandlers(string source) => Regex.Count(GeneratedProgram.Generate(source, optimize: true), Regex.Escape(Handler));
}
