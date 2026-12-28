using System.Globalization;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class OptimizerTests
{
    // VELA_RANDOM_PROGRAMS sets how many programs to try, and VELA_RANDOM_SEED where to start.
    private static readonly int ProgramCount = Setting("VELA_RANDOM_PROGRAMS", 6);
    private static readonly int FirstSeed = Setting("VELA_RANDOM_SEED", 1);

    private static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var value) ? value : fallback;

    [Fact]
    public void RandomProgramsGiveTheSameResultsAndFailures()
    {
        // Half of the processors, because the other tests run at the same time.
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(FirstSeed, FirstSeed + ProgramCount, options, seed =>
        {
            var source = RandomProgram.Create(seed);
            var folder = Environment.GetEnvironmentVariable("VELA_RANDOM_OUTPUT");
            if (!string.IsNullOrEmpty(folder))
            {
                File.WriteAllText(Path.Combine(folder, $"{seed.ToString(CultureInfo.InvariantCulture)}.vela"), source);
            }

            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            if (expected == actual)
            {
                return;
            }

            var left = expected.Split('\n');
            var right = actual.Split('\n');
            var line = Enumerable.Range(0, Math.Min(left.Length, right.Length)).FirstOrDefault(index => left[index] != right[index]);
            var file = Path.Combine(Path.GetTempPath(), $"vela-random-{seed.ToString(CultureInfo.InvariantCulture)}.vela");
            File.WriteAllText(file, source);
            Assert.Fail($"Seed {seed}, output line {line + 1}, program {file}\nchecked:   {left[line]}\noptimized: {right[line]}\nbefore:    {(line > 0 ? left[line - 1] : string.Empty)}");
        });
    }

    [Fact]
    public void SmallRecursiveFunctionsDoSeveralCallsByThemselves()
    {
        const string source = """
            fn fib(n: Int) -> Int {
                if n < 2 { return n; }
                return fib(n - 1) + fib(n - 2);
            }

            fn sum(values: List<Int>, from: Int) -> Int {
                return values[from] + sum(values, from + 1);
            }

            fn main() -> Void {
                print(fib(20));
                let values = List<Int>();
                values.append(1); values.append(2); values.append(3); values.append(4); values.append(5);
                try { print(sum(values, 0)); } catch VelaRuntimeException error { print(error.message); }
            }
            """;

        Assert.Contains("fib__velaLevel2", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.DoesNotContain("__velaLevel", GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        Assert.StartsWith("6765", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void AGroupOfStatementsReportsItsFirstFailureAndKeepsWhatCameBefore()
    {
        const string source = """
            class Point(px: Double, py: Double) {
                var x: Double = px;
                var y: Double = py;
            }

            fn move(p: Point, q: Point, factor: Double) -> Void {
                p.x = p.x + 1.0;
                let dx = p.x * factor;
                q.x = q.x + dx;
                p.y = p.y / (q.x - q.x);
                q.y = 7.0;
            }

            fn main() -> Void {
                for factor in [2.0, 1.0e308] {
                    let p = Point(5.0, 6.0);
                    let q = Point(1.0, 2.0);
                    try { move(p, q, factor); } catch VelaRuntimeException error { print(error.message); }
                    print($"{p.x} {p.y} {q.x} {q.y}");
                }
                let same = Point(3.0, 4.0);
                try { move(same, same, 2.0); } catch VelaRuntimeException error { print(error.message); }
                print($"{same.x} {same.y}");
            }
            """;

        var lines = GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("6 6 13 2", lines[1]);
        Assert.Contains("Double multiplication", lines[2], StringComparison.Ordinal);
        Assert.Equal("6 6 1 2", lines[3]);
        Assert.Equal("12 4", lines[5]);
    }

    [Fact]
    public void ACallInsideRealArithmeticRunsOnceAndInItsPlace()
    {
        const string source = """
            class Counter(start: Double) {
                var value: Double = start;
                var calls: Int = 0;
            }

            fn step(counter: Counter, limit: Double) -> Double {
                counter.calls += 1;
                counter.value = counter.value + 1.0;
                if counter.calls > 3 { return counter.value / (limit - limit); }
                return counter.value;
            }

            fn total(counter: Counter, factor: Double) -> Double {
                let first = factor * 2.0;
                let second = first + step(counter, factor) * factor;
                let third = counter.value * step(counter, factor) + second;
                counter.value = third * step(counter, factor) - counter.value;
                return counter.value + third * factor;
            }

            fn main() -> Void {
                for factor in [0.5, 1.0e200, 1.7e308] {
                    let counter = Counter(1.0);
                    try { print(total(counter, factor)); } catch VelaRuntimeException error { print(error.message); }
                    print($"{counter.value} {counter.calls}");
                    try { print(total(counter, factor)); } catch VelaRuntimeException error { print(error.message); }
                    print($"{counter.value} {counter.calls}");
                }
            }
            """;

        Assert.Contains("VelaElements.Keep(step(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        var lines = GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n").Split('\n');
        Assert.EndsWith(" 3", lines[1], StringComparison.Ordinal);
        Assert.Contains("by zero", lines[2], StringComparison.Ordinal);
        Assert.EndsWith(" 4", lines[3], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("values[box.place] = move(box, 1.5) * 2.0;")]
    [InlineData("values[box.place] += move(box, 1.5) * 2.0;")]
    [InlineData("items[box.place] = move(box, 1.5) * 2.0;")]
    [InlineData("box.values[box.place] = move(box, 1.5) * 2.0;")]
    [InlineData("box.child.value = move(box, 1.5) * 2.0;")]
    [InlineData("box.child.value -= move(box, 1.5) * 2.0;")]
    [InlineData("let first = box.child.value * 3.0; box.child.value = first + move(box, 1.5) * 2.0;")]
    [InlineData("box.child.values[box.child.place] = move(box, 1.5) * 2.0;")]
    [InlineData("values[limit + 1] = move(box, 1.5) * 2.0;")]
    [InlineData("values[limit] = move(box, 1.5) * 2.0;")]
    public void ACallCannotChangeThePlaceThatAnAssignmentAlreadyChose(string statement)
    {
        var source = $$"""
            class Child(start: Double) {
                var value: Double = start;
                var place: Int = 0;
                var values: Array<Double> = Array<Double>(3);
            }

            class Box(first: Child) {
                var place: Int = 0;
                var child: Child = first;
                var values: Array<Double> = Array<Double>(3);
            }

            fn move(box: Box, amount: Double) -> Double {
                box.place += 1;
                box.child.place += 1;
                box.child = Child(50.0);
                box.values = Array<Double>(3);
                return amount + 1.0;
            }

            fn work(box: Box, values: Array<Double>, items: List<Double>, limit: Int) -> Void {
                {{statement}}
            }

            fn main() -> Void {
                let child = Child(4.0);
                let box = Box(child);
                let old = box.values;
                let values = Array<Double>(3);
                let items = List<Double>();
                items.append(1.0); items.append(2.0); items.append(3.0);
                try { work(box, values, items, 2147483647); } catch VelaRuntimeException error { print(error.message); }
                for index in 0..3 {
                    print($"{values[index]} {items[index]} {old[index]} {box.values[index]} {child.values[index]} {box.child.values[index]}");
                }
                print($"{child.value} {box.child.value} {box.place}");
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AVariableOfAnArrayFollowsItsAssignments()
    {
        const string source = """
            fn swap(first: Array<Int>, second: Array<Int>, times: Int) -> Int {
                var from = first;
                var to = second;
                for time in 0..times {
                    for index in 0..from.length { to[index] = from[index] + time; }
                    let old = from;
                    from = to;
                    to = old;
                }
                var sum = 0;
                for value in from { sum += value; }
                return sum;
            }

            fn replaced(values: Array<Int>) -> Int {
                var current = values;
                let shrink = fn() -> Void { current = Array<Int>(1); };
                current[2] = 5;
                shrink();
                return current[2];
            }

            async fn later(values: Array<Double>) -> Double {
                var current = values;
                current[0] = 2.5;
                await done();
                return current[0] + values[1];
            }

            async fn done() -> Void { }

            async fn main() -> Void {
                let first = Array<Int>(3);
                first[0] = 4; first[1] = 5; first[2] = 6;
                print(swap(first, Array<Int>(3), 4));
                try { print(swap(first, Array<Int>(2), 1)); } catch VelaRuntimeException error { print(error.message); }
                try { print(replaced(first)); } catch VelaRuntimeException error { print(error.message); }
                print(first[2]);
                print(await later(Array<Double>(2)));
            }
            """;

        Assert.Contains("VelaElements.Get(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        var lines = GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("33", lines[0]);
        Assert.Contains("program.vela:5:", lines[1], StringComparison.Ordinal);
        Assert.Contains("program.vela:20:", lines[2], StringComparison.Ordinal);
        Assert.Equal("5", lines[3]);
        Assert.Equal("2.5", lines[4]);
    }

    [Theory]
    [InlineData("a + b")]
    [InlineData("a - b")]
    [InlineData("b + a")]
    [InlineData("a * b")]
    [InlineData("a / b")]
    [InlineData("a % b")]
    public void OperationsWithAKnownSignStillFindEveryOverflow(string expression)
    {
        // The index of a loop is not negative, so its additions and subtractions use a shorter test.
        foreach (var (type, start, values) in new[]
        {
            ("Int", "2147483640", "2147483647, 2147483640, 1, 0, -1, -2147483640, -2147483647"),
            ("Long", "9223372036854775800L", "9223372036854775807L, 9223372036854775800L, 1L, 0L, -1L, -9223372036854775800L, -9223372036854775807L"),
            ("Double", "0.0", "1.7e308, 0.0, -1.7e308, 1.0")
        })
        {
            var source = $$"""
                fn work(a: {{type}}, b: {{type}}) -> {{type}} { return {{expression}}; }

                fn main() -> Void {
                    for value in [{{values}}] {
                        for index in 0..6 {
                            let a = value;
                            let b = {{type}}(index) + {{start}};
                            try { print({{expression}}); } catch VelaRuntimeException error { print(error.message); }
                            try { print(work({{type}}(index), value)); } catch VelaRuntimeException error { print(error.message); }
                        }
                    }
                }
                """;
            _ = GeneratedProgram.RunBothWays(source);
        }
    }

    [Theory]
    [InlineData("a[j] += 2.0 * b[j]", true)]
    [InlineData("a[j] = a[j + row] * 0.5", true)]
    [InlineData("a[j + row] = a[j] * 0.5", true)]
    [InlineData("a[j] = a[j + 1] * 0.5", false)]
    [InlineData("a[j + 1] = a[j] * 0.5", false)]
    [InlineData("a[row * 8 + j] -= b[j] / b[3]", true)]
    [InlineData("a[j] = math.max(b[j] / x, a[2])", true)]
    [InlineData("a[j * 2] = b[j]", false)]
    [InlineData("a[j] = b[39 - j]", false)]
    [InlineData("a[j] = Double(j)", false)]
    public void LoopsOverRealElementsUseVectors(string statement, bool expected)
    {
        foreach (var end in new[] { "38", "30", "41" })
        {
            var source = $$"""
                include vela.core.math as math;

                fn work(a: Array<Double>, b: List<Double>, row: Int, x: Double) -> Void {
                    for j in 0..{{end}} { {{statement}}; }
                }

                fn main() -> Void {
                    for limit in [1.5, 1.0e308, 0.0] {
                        let a = Array<Double>(40);
                        let b = List<Double>();
                        for i in 0..40 { a[i] = Double(i % 5) - 2.0; b.append(Double(i % 7) + 0.5); }
                        b[21] = limit;
                        try { work(a, b, 1, limit); } catch VelaRuntimeException error { print(error.message); }
                        for i in 0..40 { print(a[i]); }
                    }
                }
                """;
            _ = GeneratedProgram.RunBothWays(source);
            Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaLoops.Window", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AVectorLoopCanWriteARowOfAMatrix()
    {
        const string source = """
            class Matrix(rows: Int, columns: Int) {
                data: Array<Double> = Array<Double>(rows * columns);
                width: Int = columns;

                fn scale(row: Int, factor: Double) -> Void {
                    for column in 0..self.width {
                        let place = row * self.width + column;
                        let old = self.data[place];
                        self.data[place] = old * factor + 1.0;
                    }
                }
            }

            fn main() -> Void {
                let table = List<Array<Double>>();
                for row in 0..3 { table.append(Array<Double>(20)); }
                for row in 0..3 {
                    for column in 0..20 { table[row][column] = Double(row + column); }
                }
                for row in 1..3 {
                    for column in 0..20 { table[row][column] -= table[row - 1][column] * 0.25; }
                }
                try {
                    for column in 0..20 { table[3][column] = table[0][column]; }
                } catch VelaRuntimeException error { print(error.message); }
                let matrix = Matrix(3, 20);
                matrix.scale(1, 2.0);
                matrix.scale(1, 3.0);
                for column in 0..20 { print($"{table[1][column]} {table[2][column]} {matrix.data[column]} {matrix.data[20 + column]}"); }
            }
            """;

        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("VelaLoops.Row(table", generated, StringComparison.Ordinal);
        Assert.Contains("VelaLoops.Window(this.data", generated, StringComparison.Ordinal);
        Assert.Contains("Index 3 is outside", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void AnOptionalFieldCanStartWithoutValue()
    {
        var output = GeneratedProgram.RunBothWays("""
            class Node(number: Int) {
                value: Int = number;
                var next: Node? = nil;
                var label: Text? = nil;
            }

            fn main() -> Void {
                let node = Node(1);
                print(node.next.has_value);
                node.next = some<Node>(Node(2));
                node.label = some<Text>("two");
                print(node.next.value.value);
                print(node.label.value);
                node.next = nil;
                print(node.next.has_value);
            }
            """);

        Assert.Equal("False\n2\ntwo\nFalse\n", output.ReplaceLineEndings("\n"), ignoreCase: true);
    }

    [Fact]
    public void ATypeCanHaveTheNameOfOneThatTheOptimizerUses()
    {
        var output = GeneratedProgram.RunBothWays("""
            include vela.core.math as math;

            record Math { x: Double; }
            record Exception { x: Double; }
            record Matrix { x: Double; }
            record MemoryMarshal { x: Double; }

            fn length(v: Matrix, m: Math, e: Exception) -> Double {
                let a = v.x * v.x + m.x * m.x;
                return math.sqrt(a + e.x * e.x);
            }

            fn main() -> Void {
                let values = Array<Double>(16);
                let factor = MemoryMarshal(3.0);
                for i in 0..16 { values[i] = factor.x; }
                print(length(Matrix(values[0] - 1.0), Math(values[15]), Exception(6.0)));
            }
            """);

        Assert.Equal("7", output.Trim());
    }

    [Theory]
    [InlineData("row * width + column", true)]
    [InlineData("(row * width + column) - start", true)]
    [InlineData("start + (row * width - column)", true)]
    [InlineData("(row + column) * 2 + start", true)]
    [InlineData("((row + column) + start) + width", true)]
    [InlineData("(row - column) - (start - width)", false)]
    public void AnIndexThatOverflowsAndComesBackIsAFailure(string index, bool isVerifiedLater)
    {
        var source = $$"""
            fn read(a: Array<Double>, row: Int, width: Int, column: Int, start: Int) -> Double {
                let first = a[{{index}}] * 2.0;
                let second = first + a[{{index}}];
                return second;
            }

            fn main() -> Void {
                let a = Array<Double>(12);
                for i in 0..12 { a[i] = Double(i) + 0.5; }
                for row in [0, 1, 2, -1, 65536, -65536, 2147483647, -2147483647] {
                    for width in [0, 1, 4, -3, 32768, 65536, 2147483647] {
                        for column in [0, 3, -2, 2147483647, -2147483647] {
                            for start in [0, 1, -5, 2147483647, -2147483647] {
                                try { print(read(a, row, width, column, start)); } catch VelaRuntimeException error { print(error.message); }
                            }
                        }
                    }
                }
            }
            """;

        Assert.Equal(isVerifiedLater, GeneratedProgram.Generate(source, optimize: true).Contains("VelaElements.Read(", StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("(a + b) * (a + b + 1) / 2 + a", "int.MaxValue")]
    [InlineData("(a + 7) * (b + 3) % 1000", "int.MaxValue")]
    [InlineData("a * b - a * 3 + b * b", "uint.MaxValue")]
    [InlineData("((c * a) + b) * (c - a)", "uint.MaxValue")]
    [InlineData("(c * 31 + a) / 7 - b * c", "uint.MaxValue")]
    [InlineData("c * 31 + b", null)]
    [InlineData("(a * b) / (c * b + 1) + a * a", null)]
    [InlineData("((a & 4095) | b) * ((a ^ b) + 1) + a", "int.MaxValue")]
    public void OneTestFindsTheOverflowOfAnyOperation(string expression, string? test)
    {
        var source = $$"""
            fn work(first: Int, second: Int, c: Int) -> Int {
                var result = 0;
                for a in first..first + 2 {
                    if a >= 0 && second >= 0 {
                        let b = second;
                        result = {{expression}};
                    }
                }
                return result;
            }

            fn main() -> Void {
                for a in [0, 1, 5, 46340, 65535, 65536, 1000000000, 2147483640] {
                    for b in [0, 1, 3, 32767, 46341, 65536, 2147483647] {
                        for c in [0, 1, -1, 7, -46341, 65536, 2147483647, -2147483647, -1 - 2147483647] {
                            try { print(work(a, b, c)); } catch VelaRuntimeException error { print(error.message); }
                        }
                    }
                }
            }
            """;

        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal(test == "int.MaxValue", generated.Contains(") <= int.MaxValue ?", StringComparison.Ordinal));
        Assert.Equal(test == "uint.MaxValue", generated.Contains(") <= uint.MaxValue ?", StringComparison.Ordinal));
        var output = GeneratedProgram.RunBothWays(source);
        Assert.Contains("overflow", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(a + a + a + a + b) * c + (a + a + a + a + b)")]
    [InlineData("(a + a + a + a + b) + c * (a + a + a + a + b)")]
    [InlineData("((a + a + a + a + b) * c + 1) + (a + a + a + a + b)")]
    [InlineData("(a + a + a + a + b) * c + (a + a + a + a + b) + 1")]
    public void ASumDoesNotHideTheOverflowOfAnOperandThatItUsesTwice(string expression)
    {
        // The repeated sum is 2^33. Its product with 2^31 - 1, plus itself, is 2^64, which is zero in 64 bits.
        var output = GeneratedProgram.RunBothWays($$"""
            fn work(first: Int, second: Int, third: Int) -> Int {
                var result = 0;
                for a in first..first + 1 {
                    if a >= 0 && second >= 0 && third >= 0 {
                        let b = second;
                        let c = third;
                        result = {{expression}};
                    }
                }
                return result;
            }

            fn main() -> Void {
                try { print(work(1717986918, 1717986920, 2147483647)); } catch VelaRuntimeException error { print(error.message); }
                print(work(2, 3, 4));
            }
            """);
        Assert.Contains("overflow", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x * x + y * y <= limit", true)]
    [InlineData("x * x < limit", true)]
    [InlineData("limit > x * x * 2.0", true)]
    [InlineData("limit <= x * x + 1.0", true)]
    [InlineData("(x * x) / (y * y) > limit", false)]
    [InlineData("math.sqrt(x) >= limit", true)]
    [InlineData("math.abs(x - y) < limit", true)]
    [InlineData("math.abs(x * y) * Double(turns & 3) > limit", true)]
    [InlineData("x * y < limit", false)]
    [InlineData("x * x - y * y < limit", false)]
    [InlineData("x * x < y * y", false)]
    [InlineData("-(x * x) < limit", false)]
    [InlineData("x * x < limit * 2.0", false)]
    [InlineData("x * x == limit", false)]
    public void AComparisonFindsTheFailureOfItsOperands(string condition, bool comparesFirst)
    {
        var source = $$"""
            include vela.core.math as math;

            fn count(x: Double, y: Double, limit: Double) -> Int {
                var turns = 0;
                for i in 0..3 {
                    if {{condition}} { turns += 1; }
                }
                while turns < 9 && {{condition}} { turns += 4; }
                return turns;
            }

            fn main() -> Void {
                let numbers = [0.0, -0.0, 1.0, -2.5, 1.0e154, -1.0e160, 1.7e308, -1.7e308, 1.0e-200];
                for x in numbers {
                    for y in numbers {
                        for limit in [0.0, 4.0, -4.0, 1.7e308, -1.7e308] {
                            try { print(count(x, y, limit)); } catch VelaRuntimeException error { print(error.message); }
                        }
                    }
                }
            }
            """;

        Assert.Equal(comparesFirst, System.Text.RegularExpressions.Regex.IsMatch(GeneratedProgram.Generate(source, optimize: true), @"IsFinite\(\w+\) \? (true|false) : throw"));
        Assert.Contains("(program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cell(i, j)", true)]
    [InlineData("cell(j, 3) + cell(i, i)", true)]
    [InlineData("cell(i + 1, j + 2)", true)]
    [InlineData("cell(i, j - i)", false)]
    [InlineData("twice(i, j)", true)]
    [InlineData("cell(j, count(box))", false)]
    [InlineData("cell(box.size, j)", false)]
    [InlineData("cell(b: i, a: j)", false)]
    [InlineData("even(j)", false)]
    public void ACallToAShortFunctionBecomesItsExpression(string call, bool isExpanded)
    {
        var source = $$"""
            class Box() { var size: Int = 0; }

            fn cell(a: Int, b: Int) -> Double {
                return 1.0 / Double((a + b) * (a + b + 1) / 2 + a + 1);
            }

            fn twice(a: Int, b: Int) -> Double { return cell(a, b) + cell(b, a) * 0.5; }

            fn even(n: Int) -> Double { return if n <= 0 { 1.0 } else { odd(n - 1) }; }

            fn odd(n: Int) -> Double { return if n <= 0 { 0.0 } else { even(n - 1) }; }

            fn count(box: Box) -> Int {
                box.size += 1;
                print($"count {box.size}");
                return box.size;
            }

            fn work(from: Int, to: Int, box: Box) -> Double {
                var sum = 0.25;
                for i in from..to {
                    for j in 0..3 { sum = sum * 0.5 + {{call}}; }
                }
                return sum;
            }

            fn main() -> Void {
                let box = Box();
                for from in [0, 3, -1, -4, 46340, 65535, 2147483640] {
                    try { print(work(from, from + 3, box)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;

        var generated = GeneratedProgram.Generate(source, optimize: true);
        var start = generated.IndexOf(" work(int from", StringComparison.Ordinal);
        var body = generated[start..generated.IndexOf(" main(", start, StringComparison.Ordinal)];
        Assert.Equal(!isExpanded, body.Contains(call[..(call.IndexOf('(', StringComparison.Ordinal) + 1)], StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AShortFunctionReportsItsOwnErrorsOnce()
    {
        const string source = """
            fn broken(a: Int) -> Int { return a + missing; }
            fn never(a: Int) -> Int { return a + 1 / 0; }
            fn main() -> Void {
                for i in 0..3 { print(broken(i) + broken(i) + never(i) + never(3)); }
            }
            """;

        var diagnostics = VelaCompiler.Compile(new SourceText(source, "program.vela")).Diagnostics;
        Assert.Single(diagnostics, static diagnostic => diagnostic.Code == "VEL3001");
        Assert.Single(diagnostics, static diagnostic => diagnostic.Code == "VELW004");
    }

    [Fact]
    public void AModuleCanHaveAFunctionWithTheNameOfAMathFunction()
    {
        VelaSourceDocument[] program =
        [
            new(new SourceText("module app.shapes;\nfn min(a: Double, b: Double) -> Double { return a - b; }", "src/shapes.vela")),
            new(new SourceText("""
                include app.shapes as shapes;
                fn work(a: Array<Double>, b: Array<Double>) -> Void {
                    for i in 0..a.length { a[i] = shapes.min(a[i], b[i]); }
                }
                fn main() -> Void { work(Array<Double>(40), Array<Double>(40)); }
                """, "src/main.vela"))
        ];

        var compilation = VelaCompiler.Compile(program);
        Assert.False(compilation.HasErrors, string.Join('\n', compilation.Diagnostics));
        Assert.DoesNotContain(".Min(", compilation.GeneratedSource, StringComparison.Ordinal);
    }
}
