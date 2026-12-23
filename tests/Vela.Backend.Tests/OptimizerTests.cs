using System.Globalization;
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

    [Theory]
    [InlineData("a[j] += 2.0 * b[j]", true)]
    [InlineData("a[j] = a[j + 1] * 0.5", true)]
    [InlineData("a[j + 1] = a[j] * 0.5", true)]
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

        Assert.Equal(isVerifiedLater, GeneratedProgram.Generate(source, optimize: true).Contains("VelaElements.Read(a", StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }
}
