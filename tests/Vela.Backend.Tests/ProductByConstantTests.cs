using System.Globalization;
using System.Text;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A product by a number that the compiler knows compares the other operand with two limits.</summary>
public sealed class ProductByConstantTests
{
    [Theory]
    [InlineData("n * 48271L", "VelaNumeric.MultiplyBy(n, 48271L, -191074807583326, 191074807583326, \"program.vela:5:14\")")]
    [InlineData("48271L * n", "VelaNumeric.MultiplyBy(n, 48271L, -191074807583326, 191074807583326, \"program.vela:5:19\")")]
    [InlineData("n * STEP", "VelaNumeric.MultiplyBy(n, 60L, -153722867280912930, 153722867280912930, \"program.vela:5:14\")")]
    [InlineData("n * WIDE", "VelaNumeric.MultiplyBy(n, 48271L, -191074807583326, 191074807583326, \"program.vela:5:14\")")]
    [InlineData("n * local", "VelaNumeric.MultiplyBy(n, 48271L, -191074807583326, 191074807583326, \"program.vela:5:14\")")]
    [InlineData("n * -5L", "VelaNumeric.MultiplyBy(n, (-5L), -1844674407370955161, 1844674407370955161, \"program.vela:5:14\")")]
    [InlineData("n * known", "VelaNumeric.MultiplyBy(n, known, -838488366986797800, 838488366986797800, \"program.vela:5:14\")")]
    [InlineData("n * m", "VelaNumeric.Multiply(n, m, \"program.vela:5:14\")")]
    [InlineData("n * -1L", "VelaNumeric.Multiply(n, (-1L), \"program.vela:5:14\")")]
    [InlineData("n * 1L", "(n * 1L)")]
    [InlineData("n * 0L", "(n * 0L)")]
    [InlineData("n % WIDE * STEP", "((n % 48271L) * 60L)")]
    [InlineData("n % local * STEP", "((n % 48271L) * 60L)")]
    public void AProductUsesWhatIsKnownOfItsOperands(string product, string expected)
    {
        var source = $$"""
            const STEP: Long = 60; const WIDE: Long = 48271L;
            fn work(n: Long, m: Long) -> Long {
                const local = 48271L; let known = 11L;
                let others = local + known;
                return {{product}} ^ others;
            }
            fn main() -> Void { print(work(5L, 7L)); }
            """;
        Assert.Contains(expected, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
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
}
