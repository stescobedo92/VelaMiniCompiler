using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class CapacityAndTailTests
{
    [Fact]
    public void CapacityAfterFillingIsTheSameEvenThroughAnAlias()
    {
        const string source = """
            fn main() -> Void {
                let limit = 34;
                let data = List<Int>();
                for i in 2..=limit { data.append(i); }
                let alias = data;
                print(alias.capacity);
                print(alias[32]);
            }
            """;
        Assert.Contains("new VelaVector<int>(64)", GeneratedProgram.Generate(source, true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("if i < 5 { data.append(i); }")]
    [InlineData("data.append(data.capacity);")]
    [InlineData("data.append(i); if i > 6 { break; }")]
    [InlineData("data.append(i); data.append(i);")]
    [InlineData("let other = data; other.append(i);")]
    public void RejectsUnknownGrowthAndObservableCapacity(string statements)
    {
        var source = $$"""
            fn main() -> Void {
                let data = List<Int>();
                for i in 0..100 { {{statements}} }
                print(data.capacity);
                print(data[0]);
            }
            """;
        Assert.Contains("new VelaVector<int>()", GeneratedProgram.Generate(source, true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void OnlyDirectKeysProveTheMapSize()
    {
        const string source = """
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                for i in 0..137 { m[i] = i; }
                let few = HashMap<Int, Int>();
                for i in 0..137 { few[i % 5] = i; }
                print(m.count + few.count);
            }
            """;
        var changes = new List<string>();
        var compilation = VelaCompiler.Compile(new SourceText(source, "test.vela"), new VelaCompileOptions
        {
            OptimizationReport = (site, applied, message) => changes.Add($"{site} {applied} {message}")
        });
        Assert.Contains(changes, line => line.Contains("test.vela:2:5 True Reserved 137", StringComparison.Ordinal));
        Assert.Contains(changes, line => line.Contains("test.vela:4:5 False Capacity unknown", StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void SimultaneousAssignmentsKeepArgumentOrderAndAllowDeepCalls()
    {
        const string source = """
            fn rotate(n: Int, a: Int, b: Int) -> Int {
                if n == 0 { return a; }
                return rotate(n - 1, b, a);
            }
            fn main() -> Void { print(rotate(101, 5, 9)); }
            """;
        Assert.Contains("goto __velaTail;", GeneratedProgram.Generate(source, true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal("9", GeneratedProgram.Run(source.Replace("101,", "1000001,", StringComparison.Ordinal), true).Trim());
    }

    [Theory]
    [InlineData("defer print(n); return go(n - 1);")]
    [InlineData("return 2 + go(n - 1);")]
    [InlineData("return go(n: n - 1);")]
    public void KeepsCallsThatNeedTheirFrame(string body)
    {
        var source = $$"""
            fn go(n: Int) -> Int { if n == 0 { return 1; } {{body}} }
            fn main() -> Void { print(go(4)); }
            """;
        Assert.DoesNotContain("goto __velaTail;", GeneratedProgram.Generate(source, true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }
}
