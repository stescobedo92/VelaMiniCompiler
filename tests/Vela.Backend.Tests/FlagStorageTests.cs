using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Tests which arrays of Bool have a byte for each flag, and that this changes nothing else.</summary>
public sealed class FlagStorageTests
{
    private const string Bits = "new VelaPackedFlags(";
    private const string Bytes = "new VelaArray<bool>(";

    // The places of the loops are in the array because the borders are left out.
    private const string Program = """
        fn random(seed: Int) -> Int { return Int(Long(seed) * 48271L % 2147483647L); }
        fn check(width: Int, size: Int) -> Void {
            let flags = Array<Bool>(size);
            let cells = Array<Int>(size + 1);
            let steps = [-1, 1, 0 - width, width];
            let rows = [0, 0, -1, 1];
            var seed = 7;
            for i in 0..size { seed = random(seed); flags[i] = seed % 3 == 0; cells[i] = width + seed % (size - 2 * width); }
            var count = 0;
            {LOOP}
            for i in 0..size { if flags[i] { count = (count * 31 + i) % 1000003; } }
            print(count);
        }
        fn main() -> Void { check(50, 2500); }
        """;

    private static string With(string loop) => Program.Replace("{LOOP}", loop, StringComparison.Ordinal);

    [Theory]
    // Neighbours of a cell from a list, from a loop and from its row and its column.
    [InlineData("for i in 0..size { let at = cells[i]; if !flags[at - width] && flags[at + 1] { count += 1; } }")]
    [InlineData("var top = size; while top > 0 { top -= 1; let at = cells[top]; if flags[at - 1] || flags[at] { count += at; } }")]
    [InlineData("for y in 1..width - 1 { for x in 1..width - 1 { let at = y * width + x; if flags[at - width - 1] != flags[at + width + 1] { count += x; } } }")]
    [InlineData("for i in 0..size { let row = cells[i] / width; let column = cells[i] % width; if flags[(row - 1) * width + column] && flags[row * width + column] { count += 1; } if flags[row * width + (column + 1) % width] { count += 1; } }")]
    [InlineData("for i in 1..size { if flags[i] != flags[i - 1] { count += i; } }")]
    [InlineData("for i in 1..size { flags[i] = flags[i - 1] == flags[i]; }")]
    [InlineData("for i in 0..size { if flags[(i + size - 1) % size] != flags[(i + 1) % size] { count += i; } }")]
    [InlineData("var i = 2; while i < size { if flags[i] && flags[i - 2] { count += i; } i += 1; }")]
    // The marks of a sum that can be made with some weights.
    [InlineData("for k in 1..20 { let weight = cells[k] / 9; for i in size - 1..=weight step -1 { if flags[i - weight] { flags[i] = true; } } }")]
    // Places around one that the loop does not move.
    [InlineData("for i in 0..size { for step in steps { if flags[cells[i] + step] { count += 1; } } }")]
    [InlineData("for i in 0..size { let at = cells[i]; for side in 0..4 { let next = at + steps[side]; if !flags[next] { count += 1; } } }")]
    [InlineData("for i in 0..size { let y = cells[i] / width; let x = cells[i] % width; for side in 0..4 { if !flags[(y + rows[side]) * width + x] { count += 1; } } }")]
    [InlineData("for y in 1..width - 1 { for x in 1..width - 1 { for dy in -1..2 { for dx in -1..2 { if flags[(y + dy) * width + x + dx] { count += 1; } } } } }")]
    [InlineData("for y in 0..width { for x in 0..width { if flags[y * width + x] { count += x; } } }")]
    [InlineData("for i in 0..size { let y = cells[i] / 50; for side in 0..4 { if !flags[(y + rows[side]) * 50 + 9] { count += 1; } } }")]
    [InlineData("for y in 0..width { for x in 0..width { flags[y * width + x] = x * x + y * y < size; } }")]
    // The reach of the nodes of a graph, with a table of rows.
    [InlineData("for a in 0..width { for i in 0..width { if flags[i * width + a] { for j in 0..width { if flags[a * width + j] { flags[i * width + j] = true; } } } } }")]
    // A line of the border is not enough to need bits.
    [InlineData("for y in 0..width { flags[y * width] = true; } for i in 1..size { if flags[i] && flags[i - 1] { count += 1; } }")]
    [InlineData("for t in 0..3 { for i in 0..size { flags[i] = false; } flags[t] = true; for i in 1..size { if flags[i - 1] && !flags[i] { flags[i] = true; count += 1; } } }")]
    public void NearFlagsHaveAByte(string loop)
    {
        var generated = GeneratedProgram.Generate(With(loop), true);
        Assert.Contains(Bytes, generated, StringComparison.Ordinal);
        Assert.DoesNotContain(Bits, generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(With(loop));
    }

    [Theory]
    [InlineData("for i in 0..size { if flags[i] { count += i; } }")]
    // Marks at regular distances, also when another loop uses near flags.
    [InlineData("for i in 2..width { for j in i * i..size step i { flags[j] = true; } } for i in 2..size { if !flags[i] && !flags[i - 2] { count += i; } }")]
    [InlineData("for i in 2..width { var j = i * i; while j < size { flags[j] = true; j += i; } } for i in 2..size { if !flags[i] && !flags[i - 2] { count += i; } }")]
    [InlineData("for i in 2..width { for k in i..size / i { flags[i * k] = true; } } for i in 2..size { if !flags[i] && !flags[i - 2] { count += i; } }")]
    // Rows that a loop only fills.
    [InlineData("for y in 1..width { for x in 0..width { flags[y * width + x] = true; } }")]
    // Places that have nothing to do with the one before.
    [InlineData("for i in 0..size { if !flags[cells[i]] { flags[cells[i]] = true; count += 1; } }")]
    [InlineData("for i in 0..size { if !flags[cells[i]] && !flags[cells[size - 1 - i]] { count += 1; } }")]
    [InlineData("for i in 0..size { seed = random(seed); let at = width + seed % (size - 2 * width); if !flags[at - width] && !flags[at + 1] { flags[at] = true; } }")]
    [InlineData("for i in 0..size { seed = random(seed); let at = width + seed % (size - 2 * width); for step in steps { if flags[at + step] { count += 1; } } }")]
    [InlineData("for i in 0..size { seed = random(seed); let start = seed % size; for k in 0..size { let at = (start + k) % size; if !flags[at] { flags[at] = true; break; } } }")]
    // Neither do the nodes of a second group, nor the ones of a graph with several states.
    [InlineData("let half = size / 2; for i in 0..size { for k in i..i + 1 { if !flags[half + cells[k] / 2] { count += 1; } } }")]
    [InlineData("for i in 0..size { let state = i % 4; for k in i..i + 1 { if !flags[cells[k] / 4 * 4 + state] { count += 1; } } }")]
    public void OtherFlagsStayInBits(string loop)
    {
        var generated = GeneratedProgram.Generate(With(loop), true);
        Assert.Contains(Bits, generated, StringComparison.Ordinal);
        Assert.DoesNotContain(Bytes, generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(With(loop));
    }

    [Theory]
    [InlineData("for i in 0..size { flags[i] = {VALUE}; }")]
    [InlineData("for i in size - 1..=0 step -1 { flags[i] = {VALUE}; }")]
    [InlineData("for i in 3..size step 7 { flags[i] = {VALUE}; }")]
    [InlineData("for y in 0..width { flags[y * width + 4] = {VALUE}; }")]
    [InlineData("var i = 5; while i < size { flags[i] = {VALUE}; i += 3; } count = i;")]
    // One iteration leaves the array, after some that write.
    [InlineData("for i in 0..size + 5 { flags[i] = {VALUE}; }")]
    [InlineData("for i in size - 1..=-3 step -2 { flags[i] = {VALUE}; }")]
    [InlineData("let end = size + 9; var i = 5; while i < end { flags[i] = {VALUE}; i += 3; } count = i;")]
    public void AFillOfBytesWritesTheSameFlags(string loop)
    {
        foreach (var value in new[] { "true", "false", "isMarked" })
        {
            // The program goes on after the failure, so its result shows what the loop had written.
            var code = With($$"""
                let isMarked = size > width;
                    try { {{loop.Replace("{VALUE}", value, StringComparison.Ordinal)}} }
                    catch VelaRuntimeException error { print(error.message); }
                    for i in 1..size { if flags[i] != flags[i - 1] { count = (count * 7 + i) % 1000003; } }
                """);
            var generated = GeneratedProgram.Generate(code, true);
            Assert.Contains(Bytes, generated, StringComparison.Ordinal);
            Assert.Contains("flags.TryFill(", generated, StringComparison.Ordinal);
            _ = GeneratedProgram.RunBothWays(code);
        }
    }

    [Theory]
    [InlineData("if flags[at - width] || flags[at + size] { count += 1; }")]
    [InlineData("if flags[at - size] || flags[at + 1] { count += 1; }")]
    [InlineData("flags[at] = !flags[at + 2147483647];")]
    public void ANeighbourOutsideFailsInTheSamePlace(string use)
    {
        var code = With($"for i in 0..size {{ let at = cells[i]; {use} }}");
        Assert.Contains(Bytes, GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(code);
    }

    [Fact]
    public void TheReportSaysWhyFlagsHaveAByte()
    {
        var messages = new List<string>();
        var code = With("for i in 1..size { if flags[i] != flags[i - 1] { count += i; } }");
        _ = VelaCompiler.Compile(new SourceText(code, "flags.vela"), new VelaCompileOptions
        {
            OptimizationReport = (place, isApplied, message) => messages.Add($"{place} {isApplied} {message}")
        });
        Assert.Contains("flags.vela:3:5 True Kept a Bool array in bytes, because a loop uses flags that are near each other", messages);
    }

    [Fact]
    public void AnIndexThatIsTooLongToFollowStaysInBits()
    {
        // Each variable uses the one before twice, so following all of them would never end.
        var lets = string.Concat(Enumerable.Range(1, 60).Select(static i => $"let v{i} = v{i - 1} + v{i - 1} - v{i - 1}; "));
        var sum = string.Concat(Enumerable.Repeat(" + 0", 400));
        foreach (var loop in new[]
        {
            $"for i in 1..size {{ let v0 = i; {lets} if flags[v60] != flags[v60 - 1] {{ count += 1; }} }}",
            $"for i in 1..size {{ if flags[i{sum}] != flags[i - 1{sum}] {{ count += 1; }} }}"
        })
        {
            Assert.Contains(Bits, GeneratedProgram.Generate(With(loop), true), StringComparison.Ordinal);
        }
    }
}
