using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class StorageTests
{
    [Fact]
    public void LocalDeclarationsKeepTheirMeaningWhenStorageNamesAreAdded()
    {
        var output = GeneratedProgram.RunBothWays("""
            record Tensor { value: Int; }
            fn Slice(n: Int) -> Int { return n + 1; }
            fn main() -> Void {
                let value: Tensor = Tensor(41);
                print(Slice(value.value));
            }
            """);
        Assert.Equal("42", output.Trim());
    }

    [Fact]
    public void JsonVisitsCompleteNestedElementsInOrder()
    {
        const string code = """
            include vela.core.json as json;
            fn main() -> Void {
                print(json.each("[1,[2,3],4]", fn(item: Text) -> Bool {
                    print(item);
                    return item == "1";
                }));
            }
            """;
        Assert.Equal(["1", "[2,3]", "2"], GeneratedProgram.RunBothWays(code).Trim().Split(Environment.NewLine));
    }

    [Theory]
    [InlineData("""
        let m = HashMap<Int, Int>();
        m[1] = 7;
        let frozen: FrozenMap<Int, Int> = FrozenMap<Int, Int>(m);
        m[1] = 8;
        let s = HashSet<Int>();
        s.add(5);
        let keys = FrozenSet<Int>(s);
        s.clear();
        if keys.contains(5) { print(frozen[1] + frozen.get_or(9, 10)); }
        """, "17")]
    [InlineData("""
        let t = Tensor<Int>([2, 3, 4]);
        t.set([0, 1, 3], 21);
        t.set([1, 0, 1], 12);
        print(t.get([0, 1, 3]) + t.get([1, 0, 1]) + t.count);
        """, "57")]
    [InlineData("""
        let m = Matrix<Double>(2, 3);
        let n = Matrix<Double>(3, 1);
        m.set(1, 2, 4.0);
        n.set(2, 0, 3.0);
        print(Int(m.multiply(n).get(1, 0)));
        """, "12")]
    [InlineData("""
        let graph = CsrGraph([[0, 1], [0]]);
        print(graph.degree(0) + graph.neighbor(0, 1));
        """, "3")]
    [InlineData("""
        let small = SmallList<Int>();
        for i in 0..9 { small.append(i); }
        print(small[2] + small[8] + small.count);
        """, "19")]
    [InlineData("""
        let data = Array<Int>(10);
        let table = ColumnarTable<Int>(10);
        table.put("a", data);
        let view = Slice<Int>(table.column("a"), 2, 3);
        view.set(1, 6);
        print(view[1] + data[3] + table.count);
        """, "22")]
    public void StorageOperations(string body, string expected) =>
        Assert.Equal(expected, GeneratedProgram.RunBothWays("fn main() -> Void { " + body + " }").Trim());

    [Theory]
    [InlineData("map(fn(x: Int) -> Int { return x + 1; })", "MapSum", "9")]
    [InlineData("filter(fn(x: Int) -> Bool { return x > 1; })", "FilterSum", "5")]
    public void Reductions(string method, string expectedMethod, string expected)
    {
        var code = $"fn main() -> Void {{ print([1, 2, 3].{method}.sum()); }}";
        Assert.Contains(expectedMethod, GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        Assert.Equal(expected, GeneratedProgram.RunBothWays(code).Trim());
    }

    [Fact]
    public void ArenaSlicesAreSeparateAndChecked()
    {
        const string code = """
            fn main() -> Void {
                let a = Array<Int>(16);
                let b = Array<Int>(16);
                a[0] = 2;
                b[0] = 3;
                print(a[0] + b[0] + b[1]);
            }
            """;
        Assert.Contains("stackalloc int[32]", GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        Assert.Equal("5", GeneratedProgram.RunBothWays(code).Trim());
        var pooled = code.Replace("(16)", "(300)", StringComparison.Ordinal);
        Assert.Contains("VelaIntArena(600)", GeneratedProgram.Generate(pooled, true), StringComparison.Ordinal);
        Assert.Equal("5", GeneratedProgram.RunBothWays(pooled).Trim());
        _ = GeneratedProgram.RunBothWays(code.Replace("b[1]", "b[16]", StringComparison.Ordinal));
    }

    [Fact]
    public void PackedFlagsRespectAdjacentBitsAndAliasing()
    {
        const string code = """
            fn main() -> Void {
                let a = Array<Bool>(1025);
                a[63] = true;
                a[64] = true;
                a[63] = false;
                a[1024] = true;
                print(a[64] && a[1024] && !a[63]);
            }
            """;
        Assert.Contains("VelaPackedFlags", GeneratedProgram.Generate(code, true), StringComparison.Ordinal);
        Assert.Equal("True", GeneratedProgram.RunBothWays(code).Trim());
        var alias = code.Replace("a[64] = true;", "let other = a; other[64] = true;", StringComparison.Ordinal);
        Assert.DoesNotContain("VelaPackedFlags", GeneratedProgram.Generate(alias, true), StringComparison.Ordinal);
        Assert.Equal("True", GeneratedProgram.RunBothWays(alias).Trim());
    }

    [Fact]
    public void AllocationBudgetWarnsWithoutChangingCode()
    {
        var input = new SourceText("fn main() -> Void { let a = Array<Int>(100); print(a[20]); }");
        var events = new List<string>();
        var output = VelaCompiler.Compile(input, new VelaCompileOptions
        {
            AllocationBudget = 399,
            OptimizationReport = (_, _, message) => events.Add(message)
        });
        Assert.Equal(VelaCompiler.Compile(input).GeneratedSource, output.GeneratedSource);
        Assert.Contains(events, text => text.Contains("400 bytes", StringComparison.Ordinal));
        Assert.Contains(events, text => text.Contains("Proved index", StringComparison.Ordinal));
    }
}
