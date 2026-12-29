using Xunit;

namespace Vela.Backend.Tests;

public sealed class ShiftTests
{
    [Theory]
    [InlineData("for k in 0..4 { total = (total ^ (x >> (k * 8))) & 1023; }", false)]
    [InlineData("for k in 0..32 { total = (total ^ (x >> k)) & 1023; }", false)]
    [InlineData("for k in 0..32 { total = (total ^ (x << (31 - k))) & 1023; }", false)]
    [InlineData("for k in 0..64 { wide = (wide ^ (Long(x) >> k)) & 1023L; }", false)]
    [InlineData("total = x >> (x & 31);", false)]
    [InlineData("if x >= 0 && x < 32 { total = 5 << x; }", false)]
    [InlineData("for k in 0..33 { total = (total ^ (x >> k)) & 1023; }", true)]
    [InlineData("for k in -1..4 { total = (total ^ (x << k)) & 1023; }", true)]
    [InlineData("for k in 0..65 { wide = (wide ^ (Long(x) >> k)) & 1023L; }", true)]
    [InlineData("total = x >> (x & 32);", true)]
    [InlineData("total = 5 << x;", true)]

    // The values of the result are the ones of a small and of a large count, also below zero.
    [InlineData("for k in 0..4 { let y = (x % 9) >> k; total = 2147483639 + y; wide += Long(total); }", false)]
    [InlineData("for k in 1..4 { let y = (x % 9) >> k; total = 2147483644 + y; wide += Long(total); }", false)]
    [InlineData("for k in 1..4 { let y = (x % 9) >> k; total = -2147483644 + y; wide += Long(total); }", false)]
    [InlineData("for k in 1..4 { let y = (x % 9) >> k; total = 2147483645 + y; wide += Long(total); }", false)]
    [InlineData("for k in 2..4 { let y = (-20 - (x & 3)) >> k; total = -2147483643 + y; wide += Long(total); }", false)]
    public void AShiftTestsItsCountOnlyWhenItCanBeWrong(string statement, bool isTested)
    {
        var source = $$"""
            fn run(x: Int) -> Text {
                var total = 0;
                var wide = 0L;
                try {
                    {{statement}}
                } catch VelaRuntimeException error {
                    return $"{total} {wide} {error.message}";
                }
                return $"{total} {wide}";
            }

            fn main() -> Void { for x in [0, 1, 8, 31, 32, 33, -1, -8, -9, 1234567, 2147483647, -2147483647 - 1] { print(run(x)); } }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isTested, GeneratedProgram.Generate(source, optimize: true).Contains("VelaNumeric.Shift", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("small = n", "k")]
    [InlineData("small = n + k", "(k & 7)")]
    [InlineData("wide = Long(n)", "k")]
    [InlineData("bits = UInt(k) + 40U", "k")]
    [InlineData("box.size = n", "k")]
    [InlineData("n", "(small = 3)")]
    public void AnAssignmentReceivesItsValueBeforeTheShift(string number, string count)
    {
        var source = $$"""
            class Box(start: Int) { var size: Int = start; }

            fn run(n: Int) -> Text {
                let box = Box(0);
                var small = 0;
                var wide = 0L;
                var bits = 0U;
                var text = "";
                for k in 0..4 {
                    text += $"{({{number}}) >> {{count}}} {small} {wide} {bits} {box.size};";
                    text += $"{({{number}}) << {{count}}} {small} {wide} {bits} {box.size};";
                }
                return text;
            }

            fn main() -> Void { print(run(40)); }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }
}
