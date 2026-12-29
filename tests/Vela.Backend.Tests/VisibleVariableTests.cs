using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Variables with the name of a function or of a module, which hide it only in the code that sees them.</summary>
public sealed class VisibleVariableTests
{
    // Each program adds to a map with one search because the function that it calls is still the short one.
    [Theory]
    [InlineData("if k > 5 { let twice = change; print(twice(1)); } SUM")]
    [InlineData("SUM let twice = change; print(twice(1));")]
    [InlineData("for twice in [change] { print(twice(1)); } SUM")]
    [InlineData("for (twice, n) in [(change, 1)] { print(twice(n)); } SUM")]
    [InlineData("let run = fn(twice: Fn<(Int), Int>) -> Int { return twice(1); }; print(run(change)); SUM")]
    [InlineData("let twice = twice(k); print(twice); SUM")]
    [InlineData("let twice = fn(x: Int) -> Int { SUM return x; }; print(twice(1));")]
    [InlineData("let twice = sizes[0]; print(twice); SUM")]
    [InlineData("for size in sizes { let twice = size; print(twice); SUM }")]
    [InlineData("var twice = 0; for size in sizes { twice = m.get_or(size, 1); SUM } print(twice);")]
    [InlineData("let math = change; print(math(1)); m.set(k, m.get_or(k, 0) + math.max(k, 3));")]
    [InlineData("MANY SUM")]
    public void AVariableThatACallDoesNotSeeHidesNothing(string body)
    {
        var code = Check(body, "let twice = 1; print(twice);");
        Assert.Equal(1, code.Split("VelaHashMap.AddOr(").Length - 1);
    }

    [Theory]
    [InlineData("let twice = change; SUM")]
    [InlineData("if k > 0 { let twice = change; if k > 1 { SUM } }")]
    [InlineData("for twice in [change] { SUM }")]
    [InlineData("for (n, twice) in [(1, change)] { print(n); SUM }")]
    [InlineData("let run = fn(twice: Fn<(Int), Int>) -> Void { SUM }; run(change);")]
    [InlineData("let twice = 3; print(twice); if k > 0 { let twice = change; SUM }")]
    [InlineData("let twice = functions[0]; SUM")]
    [InlineData("let Work { twice } = Work(change); SUM")]
    [InlineData("MANY if k > 0 { let twice = change; SUM }")]
    [InlineData("if k > 0 { let twice = change; SUM } OTHERS")]
    public void AVariableWithAFunctionHidesTheFunctionOfTheProgram(string body)
    {
        var code = Check(body, "let twice = change; print(twice(1));");
        Assert.DoesNotContain("VelaHashMap.AddOr(", code, StringComparison.Ordinal);
    }

    [Fact]
    public void AnErrorThatIsCaughtIsNotAFunction()
    {
        var code = GeneratedProgram.Generate("""
            fn twice(x: Int) -> Int { return x * 2; }
            fn work(m: HashMap<Int, Int>, change: Fn<(Int), Int>, k: Int) -> Void {
                let twice = change;
                try { print(twice(1) / k); } catch VelaRuntimeException twice { print(twice.message); m.set(k, m.get_or(k, 0) + twice(3)); }
            }
            fn main() -> Void { work(HashMap<Int, Int>(), fn(x: Int) -> Int { return x; }, 0); }
            """, optimize: true);
        Assert.Contains("VelaHashMap.AddOr(", code, StringComparison.Ordinal);
    }

    // The compiler stops looking at each variable when many have one name.
    [Fact]
    public void ManyVariablesWithOneNameDoNotForgetTheParameterOfTheConstructor()
    {
        var output = GeneratedProgram.RunBothWays($$"""
            fn twice(x: Int) -> Int { return x * 2; }
            class Adder(m: HashMap<Int, Int>) { fn append(k: Int) -> Void { m[k] = 100; } }
            class Work(m: HashMap<Int, Int>, twice: Fn<(Int), Int>, List: Fn<(), Adder>) {
                fn run(k: Int) -> Int {
                    {{string.Concat(Enumerable.Repeat("if k > 100 { let twice = 1; let List = 1; print(twice + List); } ", 65))}}
                    m.set(k, m.get_or(k, 0) + twice(k));
                    if m.contains(k) { let z = twice(k); let ys = List(); print(m[k] + z); ys.append(k); return m[k]; }
                    return 0;
                }
            }
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                m[1] = 10;
                print(Work(m, fn(x: Int) -> Int { m[x] = 77; return 1; }, fn() -> Adder { return Adder(m); }).run(1));
                print(twice(1));
            }
            """);
        Assert.Equal(["78", "100", "2"], output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    // `quad` calls the function `twice`, and not the parameter of the class that calls `quad`.
    [Fact]
    public void AShortFunctionDoesNotSeeTheParametersOfTheClassThatCallsIt()
    {
        const string Source = """
            fn twice(x: Int) -> Int { return x * 2; }
            fn quad(x: Int) -> Int { return twice(x) * 2; }
            class Counter(m: HashMap<Int, Int>, twice: Fn<(Int), Int>) {
                fn add(k: Int) -> Int { m.set(k, m.get_or(k, 0) + quad(k)); return m[k]; }
                fn other(k: Int) -> Int { return twice(k); }
            }
            fn main() -> Void { let c = Counter(HashMap<Int, Int>(), fn(x: Int) -> Int { return x * 7; }); print(c.add(3) * 100 + c.other(1)); }
            """;
        Assert.Contains("VelaHashMap.AddOr(", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Equal("1207", GeneratedProgram.RunBothWays(Source).Trim());
    }

    [Fact]
    public void AFieldOfAClassCanStillUseShortFunctions()
    {
        const string Source = """
            fn twice(x: Int) -> Int { return x * 2; }
            class Counter(m: HashMap<Int, Int>, half: Fn<(Int), Int>) {
                add: Fn<(Int), Int> = fn(k: Int) -> Int { m.set(k, m.get_or(k, 0) + twice(k)); return m[k]; };
                other: Fn<(Int), Int> = fn(k: Int) -> Int { m[k] = m.get_or(k, 0) + half(k); return m[k]; };
                fn both(k: Int) -> Int { return self.add(k) * 1000 + self.other(k); }
            }
            fn half(x: Int) -> Int { return x / 2; }
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                print(Counter(m, fn(x: Int) -> Int { m[x] = 500; return x; }).both(4));
                print(half(6));
            }
            """;
        Assert.Equal(1, GeneratedProgram.Generate(Source, optimize: true).Split("VelaHashMap.AddOr(").Length - 1);
        Assert.StartsWith("8012", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Fact]
    public void TheMethodsOfAClassShareTheParametersOfItsConstructor()
    {
        const int Size = 1_500;
        var few = Bytes(1);
        var many = Bytes(Size);
        Assert.True(many < few * 3, $"{Size} parameters used {many} bytes, and one {few}.");

        static long Bytes(int parameters)
        {
            // The two sources have the same length.
            var names = string.Join(", ", Enumerable.Range(0, parameters).Select(static index => $"p{index}: Int"));
            var source = new SourceText($$"""
                fn twice(x: Int) -> Int { return x * 2; }
                class Wide({{names.PadRight(Size * 12)}}) {
                    {{string.Concat(Enumerable.Range(0, Size).Select(static index => $"f{index}: Int = twice({index}); fn m{index}(m: HashMap<Int, Int>) -> Void {{ m[1] = m.get_or(1, 0) + twice(3); }} "))}}
                }
                fn main() -> Void { print(1); }
                """, "program.vela");
            _ = VelaCompiler.Compile(source);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.False(VelaCompiler.Compile(source).HasErrors);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    // The caller writes the default value, where the names are the ones of the other function.
    [Fact]
    public void ADefaultValueSeesTheParametersOfItsFunction()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn twice(x: Int) -> Int { return x * 2; }
            fn run(work: Fn<(), Int>) -> Int { return work(); }
            fn add(m: HashMap<Int, Int>, twice: Fn<(Int), Int>, total: Int = run(fn() -> Int { m.set(1, m.get_or(1, 0) + twice(3)); return m[1]; })) -> Int { return total; }
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                m[1] = 5;
                print(add(m, fn(x: Int) -> Int { m[1] = 100; return x; }));
                print(twice(1));
            }
            """);
        Assert.StartsWith("8", output, StringComparison.Ordinal);
    }

    // A variable hides a module of the program, but not one of the library.
    [Theory]
    [InlineData("let tools = Tools(m); m.set(1, m.get_or(1, 0) + tools.twice(3));", false)]
    [InlineData("if m.count > 5 { let tools = Tools(m); print(tools.twice(1)); } m.set(1, m.get_or(1, 0) + tools.twice(3));", true)]
    [InlineData("let math = 3; print(math); m.set(1, m.get_or(1, 0) + math.max(3, 2));", true)]
    public void AVariableHidesAModuleOfTheProgram(string body, bool isSum)
    {
        var compilation = VelaCompiler.Compile(
        [
            new VelaSourceDocument(new SourceText("module app.tools;\npublic fn twice(x: Int) -> Int { return x * 2; }", "tools.vela")),
            new VelaSourceDocument(new SourceText($$"""
                include app.tools as tools;
                include vela.core.math as math;
                class Tools(m: HashMap<Int, Int>) { fn twice(x: Int) -> Int { m[1] = 100; return x; } }
                fn main() -> Int { let m = HashMap<Int, Int>(); m[1] = 5; {{body}} return m[1]; }
                """, "main.vela"))
        ]);
        Assert.False(compilation.HasErrors, string.Join('\n', compilation.Diagnostics));
        Assert.Equal(isSum, compilation.GeneratedSource!.Contains("VelaHashMap.AddOr(", StringComparison.Ordinal));
    }

    [Fact]
    public void ALoopKeepsItsVectorsWhenAnotherBlockHasAVariableWithTheNameOfTheModule()
    {
        const string Source = """
            include vela.core.math as math;
            fn roots(a: Array<Double>, b: Array<Double>, extra: Bool) -> Double {
                for i in 0..a.length { b[i] = math.sqrt(a[i]) + 1.0; }
                var t = b[5];
                if extra { let math = 3.0; t += math; }
                return t;
            }
            fn main() -> Void {
                let a = Array<Double>(40);
                for i in 0..40 { a[i] = Double(i * i); }
                print(roots(a, Array<Double>(40), true));
            }
            """;
        Assert.Contains("Vector", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Equal("9", GeneratedProgram.RunBothWays(Source).Trim());
    }

    private static string Check(string body, string repeated)
    {
        body = body.Replace("SUM", "m.set(k, m.get_or(k, 0) + twice(3));", StringComparison.Ordinal)
            .Replace("MANY", Repeat(repeated), StringComparison.Ordinal)
            .Replace("OTHERS", Repeat("let twice = 1; print(twice);"), StringComparison.Ordinal);
        var source = $$"""
            include vela.core.math as math;
            fn twice(x: Int) -> Int { return x * 2; }
            record Work { twice: Fn<(Int), Int>; }
            fn work(m: HashMap<Int, Int>, change: Fn<(Int), Int>, functions: List<Fn<(Int), Int>>, sizes: List<Int>, k: Int) -> Void { {{body}} }
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                let change = fn(x: Int) -> Int { m[2] = m.get_or(2, 0) * 3 + 100; return x; };
                for k in 0..7 { work(m, change, [change], [4, 2, 1], k); }
                for k in 0..7 { print(m.get_or(k, -1)); }
                print(twice(1) + functions(m.count));
            }
            fn functions(x: Int) -> Int { return x; }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        return GeneratedProgram.Generate(source, optimize: true);

        static string Repeat(string code) => string.Concat(Enumerable.Repeat($"if k > 5 {{ {code} }} ", 70));
    }
}
