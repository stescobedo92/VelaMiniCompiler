using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Assignments that are a part of another expression, whose value is the one that they store.</summary>
public sealed class AssignmentTests
{
    private const string Declarations = """
        include vela.core.text as text;
        record Point { a: Int; b: Int; }
        struct Pair { var id: Int; var size: Double; }
        enum Color { Red, Blue }
        interface Named { fn name() -> Text; }
        class Gauge(start: Double) { public var level: Double = start; }
        class Dog(label: Text) implements Named { public fn name() -> Text { return label; } }
        class Counter(start: Int) {
            public var value: Int = start;
            public fn add(n: Int) -> Int { return (self.value = self.value + n) * 2; }
        }
        fn join(a: Int, b: Int) -> Int { return a * 10 + b; }
        fn half(a: Double) -> Double { return a / 2.0; }
        fn same(a: Int) -> Int { return a; }

        """;

    /// <summary>In C# every other operator goes before an assignment, so without parentheses the variable gets another value.</summary>
    [Theory]
    [InlineData("if n > 0 && (x = n) > 0 { print(x); }", "3")]
    [InlineData("if (x = n) > 0 && n > 0 { print(x); }", "3")]
    [InlineData("if n < 0 || (x = n) > 2 { print(x); }", "3")]
    [InlineData("if n > 5 { print(1); } else if n > 1 && (x = n) > 2 { print(x); }", "3")]
    [InlineData("let ok = n > 0 && (x = n) > 2 || (x = 9) > 100; print(ok); print(x);", "True 3")]
    [InlineData("var b = false; if n > 0 && (b = n > 1) { print(b); }", "True")]
    [InlineData("var b = false; if !(b = n > 5) { print(b); }", "False")]
    [InlineData("var b = false; print(true ^ (b = n > 0)); print(b);", "False True")]
    [InlineData("while x < 10 && (x = x + 1) < n { print(x); } print(x);", "1 2 3")]
    [InlineData("while (x = x + 1) < n { print(x); } print(x);", "1 2 3")]
    [InlineData("var ready = false; if ready = true { print(ready); } while (ready = false) { } print(if ready = true { 1 } else { 2 });", "True 1")]
    [InlineData("print((x = n) % 2); print(x);", "1 3")]
    [InlineData("print((x = n) | 4); print(x);", "7 3")]
    [InlineData("print((x = n) << 2); print(x);", "12 3")]
    [InlineData("print((x = n) == 3); print(x);", "True 3")]
    [InlineData("print((x = n) * 2 + 1); print(-(x = 5)); print(x);", "7 -5 5")]
    [InlineData("x = 1; print(x < (x = n) && x == n); print(x + (x = 5) + x);", "True 13")]
    [InlineData("var y = 0; print(((x = n) + (y = x * 2)) * ((x = y) - 1)); print(x + y);", "45 12")]
    [InlineData("var z = 0L; print((z = 5L) % 3L); print(z); var d = 0.0; print((d = 2.5) > 2.0); print(d);", "2 5 True 2.5")]
    [InlineData("""var s = ""; print((s = "abc") + "d"); print("z" + (s = s + "e")); print(s);""", "abcd zabce abce")]
    [InlineData("""var s = ""; let t = "a,b"; if n > 0 && (s = text.slice(t, 2, 1)) == "b" { print(s); }""", "b")]
    [InlineData("var p = Point(1, 2); let q = (p = Point(n, 4)) with { b: 9 }; print(q.a + q.b); print(p.b); print((p = Point(7, 8)).a);", "12 4 7")]
    [InlineData("var o: Int? = nil; if n > 0 && (o = some<Int>(n)).has_value { print(o.value); }", "3")]
    [InlineData("let y = if (x = n) > 2 { x = 8 } else { 0 }; print(y); print(x);", "8 8")]
    [InlineData("let y = match x = n { case 3 => 1, default => 0 }; print(y); print(x);", "1 3")]
    [InlineData("let y = match n { case 4 => 0, default => x = n }; print(y); print(x);", "3 3")]
    [InlineData("""let m = HashMap<Text, Int>(); print(match m["a"] = n { case 3 => 1, default => 0 }); print(m["a"]);""", "1 3")]
    [InlineData("""let m = OrderedMap<Text, Int>(); print(match m["a"] = n { case 3 => 1, default => 0 }); print(m["a"]);""", "1 3")]
    [InlineData("""let m = SortedMap<Text, Int>(); print(match m["a"] = n { case 3 => 1, default => 0 }); print(m["a"]);""", "1 3")]
    [InlineData("""var s = ""; match s = "b" { case "b" { print("yes"); } default { print("no"); } } print(s);""", "yes b")]
    [InlineData("var c = Color.Red; print(match c = Color.Blue { case Color.Red => 1, case Color.Blue => 2 }); print(c == Color.Blue);", "2 True")]
    [InlineData("switch (x = n) + 1 { case 4 { print(x); } default { print(0); } }", "3")]
    [InlineData("let d: Double = x = n; print(half(x = 5) + d); print(x);", "5.5 5")]
    [InlineData("var y = 0; x = y = n; print(join(x = 1, x) + y); print(x);", "14 1")]
    [InlineData("let c = Counter(1); print(c.add(n)); if n > 0 && (c.value = n) > 0 { print(c.value); }", "8 3")]
    [InlineData("var s = Pair(1, 2.0); if n > 0 && (s.id = n) > 2 { print(s.id); } print((s.size = 2.5) * 2.0); print(s.size);", "3 5 2.5")]
    [InlineData("""let m = HashMap<Text, Int>(); if n > 0 && (m["a"] = n) > 0 { print(m["a"]); }""", "3")]
    [InlineData("var s = 0; for i in 0..n { if (x = i) > s { s = x; } s = s + (x = i) * 2; } print(s); print(x);", "7 2")]
    [InlineData("print((x = 2147483647) + n);", "error: Arithmetic overflow during 'Int addition'.")]
    public void AnAssignmentHasTheValueThatItStores(string statements, string expected) => Check(statements, expected);

    [Theory]
    [InlineData("var l = [1, 2, 3]; if n > 0 && (l[0] = n) > 0 { print(l[0]); }", "3")]
    [InlineData("var l = [1, 2, 3]; x = l[0] = l[1] = n; print(x + l[0] + l[1]);", "9")]
    [InlineData("var l = [0, 0, 0]; print((l[x] = x = 2) + x); print(l[0]); print(l[2]);", "4 2 0")]
    [InlineData("var l = [1.5, 2.5]; print((l[0] = n) / 2.0); print(l[0]);", "1.5 3")]
    [InlineData("""var l = ["a", "b"]; if n > 0 && (l[0] = "zz") == "zz" { print(l[0]); }""", "zz")]
    [InlineData("var l = [Point(1, 2)]; print((l[0] = Point(n, 4)).a); print(l[0].b);", "3 4")]
    [InlineData("var l = List<Int?>(); l.append(nil); print((l[0] = some<Int>(n)).value);", "3")]
    [InlineData("""var l = List<Named>(); l.append(Dog("a")); print((l[0] = Dog("b")).name()); print(l[0].name());""", "b b")]
    [InlineData("var g = [[1, 2], [3, 4]]; print((g[1][0] = n + 2) * 5); print(g[1][0]);", "25 5")]
    [InlineData("var g = [Pair(1, 2.0)]; if (g[0].id = n) > 2 { print(g[0].id); }", "3")]
    [InlineData("let a = Array<Int>(4); print((a[2] = n) + (a[3] = n * 2)); print(a[2] + a[3]);", "9 9")]
    [InlineData("let a = Array<Double>(4); print((a[2] = 1.5) + (a[3] = n)); print(a[2] + a[3]);", "4.5 4.5")]
    [InlineData("let a = Array<Text>(1); print((a[0] = \"b\") + \"c\"); print(a[0]);", "bc b")]
    [InlineData("let a = Array<Bool>(4); if (a[2] = n > 1) && !(a[3] = n > 5) { print(a[2]); } print(a[3]);", "True False")]
    [InlineData("let a = Array<Bool>(2000); var s = 0; for i in 0..2000 { if (a[i] = i % 3 == 0) { s += 1; } } for i in 0..2000 { if a[i] { s += 1; } } print(s);", "1334")]
    [InlineData("let a = Array<Int>(9); var s = 0; for i in 0..9 { if i > 2 && (a[i] = i * n) > 10 { s += a[i]; } } print(s);", "90")]
    [InlineData("let a = Array<Int>(3); print(a[n] = 4);", "error: Index 3 is outside the valid range [0, 2] for length 3.")]
    [InlineData("var l = [1, 2, 3]; print(1 + (l[n] = 4));", "error: Index 3 is outside the valid range [0, 2] for length 3.")]
    public void AnAssignmentToAnElementHasItsValue(string statements, string expected) => Check(statements, expected);

    /// <summary>The place is chosen before the value, which can change the variables that choose it.</summary>
    [Theory]
    [InlineData("let a = [0.0, 0.0, 0.0, 5.0]; x = 2; a[x] = (a[(x = n)] + 0.5) * 0.5; print(a[2]); print(a[3]);", "2.75 5")]
    [InlineData("let a = [0.0, 0.0, 0.0, 5.0]; for i in 0..n { x = i; a[x] = a[x = n] * 0.5 + 1.0; } print(a[0] + a[1] + a[2]); print(a[3]);", "10.5 5")]
    [InlineData("let a = Array<Double>(3); x = 2; a[x] = ((match n { case 3 => (x = 1), default => 0 }) + 0.5) * 0.5; print(a[1]); print(a[2]);", "0 0.75")]
    [InlineData("var a = [1.0, 2.0]; let b = a; let c = [5.0, 6.0]; a[0] = ((a = c)[1] + 0.5) * 0.5; print(b[0]); print(a[0]);", "3.25 5")]
    [InlineData("var g = Gauge(1.0); let h = g; g.level = ((g = Gauge(4.0)).level + 0.5) * 0.5; print(h.level); print(g.level);", "2.25 4")]
    [InlineData("let a = [0.0]; x = n; let r = (Double(x) + a[x = 0]) * 1.0e308; print(r);", "error: Arithmetic overflow during 'Double multiplication'.")]
    [InlineData("let a = [0.0]; x = n; var r = 0.0; r = (Double(x) + a[x = 0]) * 1.0e308; print(r);", "error: Arithmetic overflow during 'Double multiplication'.")]
    public void AnAssignmentInsideTheValueDoesNotChangeThePlace(string statements, string expected) => Check(statements, expected);

    [Theory]
    [InlineData("(x = n); ((x = x + 1)); print(x);", "4")]
    [InlineData("var l = [1, 2, 3]; (l[0] = n); print(l[0]);", "3")]
    [InlineData("let c = Counter(1); (c.value = n); print(c.value);", "3")]
    [InlineData("""let m = HashMap<Text, Int>(); (m["a"] = n); print(m["a"]);""", "3")]
    [InlineData("var a = 1.5; var b = 0.0; for i in 0..5 { (a = a * 1.5); let c = a + 1.0; (b = b + c); } print(a); print(b);", "11.390625 34.671875")]
    [InlineData("var a = 1.0e200; (a = a * a); print(a);", "error: Arithmetic overflow during 'Double multiplication'.")]
    [InlineData("(print(n)); ((print(4)));", "3 4")]
    [InlineData("let c = Counter(1); (c.add(n)); print(c.value);", "4")]
    public void ParenthesesDoNotChangeAStatement(string statements, string expected) => Check(statements, expected);

    [Theory]
    [InlineData("fn result(l: List<Int>, n: Int) -> Int { var x = 0; (x = n); }", "3")]
    [InlineData("fn result(l: List<Int>, n: Int) -> Int { l[0] = n; }", "3")]
    [InlineData("fn result(l: List<Int>, n: Int) -> Int { return l[0] = l[1] = n; }", "3")]
    [InlineData("fn result(l: List<Int>, n: Int) -> Bool { var x = 0; return n > 0 && (x = n) > 2; }", "True")]
    [InlineData("""include vela.core.text as text; fn result(l: List<Int>, n: Int) -> Text { var s = "abc"; s = text.slice(s, 0, 2); }""", "ab")]
    [InlineData("""include vela.core.text as text; fn result(l: List<Int>, n: Int) -> Text { var s = "abc"; (s = text.slice(s, 0, 2)); }""", "ab")]
    [InlineData("""include vela.core.text as text; fn result(l: List<Int>, n: Int) -> Text { var s = ""; if n > 5 { s = "x"; } else { s = text.trim(" ab "); } }""", "ab")]
    public void AFunctionCanReturnAnAssignment(string function, string expected) =>
        Assert.Equal(expected, GeneratedProgram.RunBothWays(function + " fn main() -> Void { print(result([1, 2], 3)); }").Trim());

    [Theory]
    [InlineData("(x += 1);", "VEL3031")]
    [InlineData("((x += 1));", "VEL3031")]
    [InlineData("(x + 1);", "VEL3053")]
    public void AStatementInParenthesesHasOneError(string statement, string expected)
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { var x = 1; " + statement + " print(x); }", "value.vela"));
        Assert.Equal(expected, Assert.Single(compilation.Diagnostics, static item => item.Severity == DiagnosticSeverity.Error).Code);
    }

    /// <summary>
    /// The C# parser can take twice as long with each assignment inside another one, so that 30 of them would take hours.
    /// </summary>
    [Theory]
    [InlineData("var y = 0; ", "x = y = ", "n", "", "; print(x + y);", "6")]
    [InlineData("var y = 0; ", "x = (y = ", "n", ")", "; print(x + y);", "6")]
    [InlineData("print(", "same(x = ", "n", ")", "); print(x);", "3 3")]
    [InlineData("let c = Counter(1); ", "c.value = ", "n", "", "; print(c.value);", "3")]
    [InlineData("""var s = ""; var t = ""; """, "s = t = ", "\"a\"", "", "; print(s + t);", "aa")]
    [InlineData("let m = HashMap<Text, Int>(); ", "m[\"a\"] = ", "n", "", "; print(m[\"a\"]);", "3")]
    [InlineData("var l = [1, 2, 3]; ", "l[0] = l[1] = ", "n", "", "; print(l[0] + l[1]);", "6")]
    public async Task ManyAssignmentsInsideOthersCompileSoon(string before, string open, string middle, string close, string after, string expected)
    {
        const int Levels = 100;
        var statements = before + string.Concat(Enumerable.Repeat(open, Levels)) + middle + string.Concat(Enumerable.Repeat(close, Levels)) + after;
        await Task.Run(() => Check(statements, expected)).WaitAsync(TimeSpan.FromMinutes(1));
    }

    /// <summary>These loops check their indexes before they start, and then write the elements directly.</summary>
    [Fact]
    public void AnAssignmentToAnElementHasAValueInALoopThatChecksItsIndexesOnce()
    {
        const string source = """
            fn rows(table: Array<Double>, marks: Array<Int>, width: Int, height: Int) -> Double {
                var sum = 0.0;
                for row in 0..height {
                    for column in 0..width {
                        table[row * width + column] = Double(marks[row * width + column] = row + column) * 2.0;
                        sum = sum + (table[row * width + column] = table[row * width + column] + 1.0) * 0.5;
                    }
                }
                return sum;
            }
            fn ends(items: Array<Int>, count: Int) -> Int {
                var low = 0;
                var high = count - 1;
                var sum = 0;
                while low < high {
                    sum = sum + ((items[low] = items[high] + 1) + items[low]) % 7;
                    low = low + 1;
                    high -= 1;
                }
                return sum;
            }
            fn main() -> Void {
                let table = Array<Double>(600);
                let marks = Array<Int>(600);
                print(rows(table, marks, 20, 30));
                print(ends(marks, 600));
                print(table[599] + Double(marks[0]));
            }
            """;

        Assert.Equal("14700 901 146", GeneratedProgram.RunBothWays(source).ReplaceLineEndings(" ").Trim());
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("((global::System.Runtime.CompilerServices.Unsafe.Add(ref __velaLinear1Element", generated, StringComparison.Ordinal);
        Assert.Contains("((global::System.Runtime.CompilerServices.Unsafe.Add(ref __velaLinear0Element", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomAssignments.Create(seed));

    private static void Check(string statements, string expected)
    {
        var output = GeneratedProgram.RunBothWays(Declarations + $$"""
            fn work(n: Int) -> Void {
                var x = 0;
                {{statements}}
            }
            fn main() -> Void { work(3); }
            """);

        // A failure also has its place and the exit code.
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, lines[0].StartsWith("error: ", StringComparison.Ordinal) ? lines[0][..(lines[0].IndexOf(" (program.vela", StringComparison.Ordinal))] : string.Join(' ', lines));
    }
}
