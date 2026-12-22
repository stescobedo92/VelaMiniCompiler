using Vela.Backend.Portable;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class PlatformTests
{
    private static VelaCompilation Compile(string program)
    {
        var result = VelaCompiler.Compile(new SourceText(program));
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
        return result;
    }

    private static VelaCompilation Tick(string body) => Compile("public fn tick(state: Int, sample: Int) -> Int { " + body + " }");

    [Theory]
    [InlineData("public fn initial() -> Int { return 0; }")]
    [InlineData("fn initial() -> Int { return 0; } public fn update(s: Int, a: Int) -> Int { return s; }")]
    [InlineData("public fn initial() -> Bool { return false; }")]
    [InlineData("public record R { n: Int; } public fn initial(r: R) -> Int { return r.n; }")]
    public void AppRequiresExactPublicEntryPoints(string code)
    {
        var program = Compile(code);
        Assert.Throws<NotSupportedException>(() => VelaPortable.EmitPlatform(program, PortableProfile.Application));
    }

    [Fact]
    public void DriverResultFieldOrderIsPartOfTheAbi()
    {
        var source = """
            public record Effect { state: Int; serial: Int; screen: Int; }
            public fn handle(s: Int, port: Int, value: Int) -> Effect {
                return Effect(s, port, value);
            }
            """;
        var module = VelaPortable.EmitPlatform(Compile(source), PortableProfile.KernelX86);
        Assert.Contains("define void @vela_handle", module.Ir, StringComparison.Ordinal);
        var swapped = Compile(source.Replace("serial: Int; screen: Int", "screen: Int; serial: Int", StringComparison.Ordinal));
        Assert.Throws<NotSupportedException>(() => VelaPortable.EmitPlatform(swapped, PortableProfile.KernelX86));
    }

    [Theory]
    [InlineData("while state > 0 { return 0; } return 1;")]
    [InlineData("return tick(sample, state);")]
    [InlineData("var n = sample; n = 0; return n;")]
    [InlineData("return state / sample;")]
    [InlineData("return state >> sample;")]
    [InlineData("return 256;")]
    [InlineData("return -1;")]
    [InlineData("return state + sample;")]
    [InlineData("return (sample * 2147483647) & 255;")]
    [InlineData("return if state < 0 { 256 } else { 2 };")]
    [InlineData("assert state == sample; return state;")]
    public void RealtimeRejectsUnboundedWorkAndUnprovenSafety(string body)
    {
        var program = Tick(body);
        Assert.Throws<NotSupportedException>(() => VelaPortable.EmitPlatform(program, PortableProfile.RealtimeX86));
        Assert.Throws<NotSupportedException>(() => VelaPortable.EmitAvr(program));
    }

    [Theory]
    [InlineData(17, false, "depth")]
    [InlineData(9, true, "nodes")]
    public void RealtimeBoundsExpandedCallGraphs(int count, bool twice, string reason)
    {
        var code = "fn f0(x: Int) -> Int { return x; }\n";
        for (var i = 1; i < count; i++)
        {
            var call = $"f{i - 1}(x)";
            code += $"fn f{i}(x: Int) -> Int {{ return {(twice ? $"({call} + {call}) >> 1" : call)}; }}\n";
        }

        var program = Compile(code + $"public fn tick(s: Int, n: Int) -> Int {{ return f{count - 1}(n); }}");
        var error = Assert.Throws<NotSupportedException>(() => VelaPortable.EmitAvr(program));
        Assert.Contains(reason, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RealtimeGeneratesCheckedIrAndEveryTransitionIncludingBranchLocalsAndNestedCalls()
    {
        var program = Compile("""
            fn avg(x: Int, y: Int) -> Int { return (x + y) >> 1; }
            public fn tick(s: Int, n: Int) -> Int {
                if s == 0 || s < n {
                    let inner = avg(s, n);
                    return avg(inner, avg(n, 255));
                }
                let diff = s - n;
                return if diff == 0 { 0 } else { diff & 255 };
            }
            """);
        var module = VelaPortable.EmitPlatform(program, PortableProfile.RealtimeX86);
        var firmware = VelaPortable.EmitAvr(program);
        Assert.Equal(module.Realtime, firmware.Analysis);
        Assert.Equal(2, firmware.Analysis.MaxCallDepth);
        var lines = firmware.IntelHex.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(":020000040001F9", lines[3]);
        Assert.Equal(":00000001FF", lines[^1]);
        Assert.Equal(4096 + 5, lines.Length);
        var address = 0;
        foreach (var line in lines)
        {
            var data = Convert.FromHexString(line[1..]);
            Assert.Equal(data[0] + 5, data.Length);
            Assert.Equal(0, data.Sum(x => (int)x) & 255);
        }

        foreach (var line in lines[4..^1])
        {
            var data = Convert.FromHexString(line[1..]);
            Assert.Equal(address, data[1] * 256 + data[2]);
            foreach (var value in data[4..^1])
            {
                var state = address >> 8;
                var sample = address & 255;
                var expected = state == 0 || state < sample ? ((state + sample) / 2 + (sample + 255) / 2) / 2 : state - sample;
                Assert.Equal(expected, value);
                address++;
            }
        }

        Assert.Equal(65536, address);
    }

    [Fact]
    public void AvrRespectsCancellationDuringEvaluation()
    {
        var program = Tick("return sample;");
        Assert.Throws<OperationCanceledException>(() => VelaPortable.EmitAvr(program, new CancellationToken(true)));
    }
}
