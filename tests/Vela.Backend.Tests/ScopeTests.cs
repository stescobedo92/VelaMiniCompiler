using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Vela lets a block reuse a name in cases that C# rejects.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class ScopeTests
{
    private const string Program = """
        record Pair { left: Int; right: Int; }

        fn after_a_block(flag: Bool) -> Int {
            if flag { let value = 1; print(value); }
            for value in 0..1 { print(value); }
            for value in [5] { print(value); }
            try { let empty = none<Int>(); print(empty.value); } catch VelaRuntimeException value { print("caught"); }
            var value = 2;
            value += 1;
            value = value + 1;
            return value;
        }

        fn around_a_block(value: Int) -> Int {
            var total = value;
            if value > 0 {
                let value = value * 10;
                total += value;
                while total < 100 {
                    var value = total;
                    value += 50;
                    total = value;
                }
            }
            return total + value;
        }

        fn with_functions() -> Int {
            let add = fn(value: Int) -> Int { let extra = 1; return value + extra; };
            let extra = 5;
            let value = add(extra);
            let again = fn(value: Int) -> Int { let add = fn(value: Int) -> Int { return value * 2; }; return add(value) + extra; };
            return again(value);
        }

        fn with_patterns() -> Int {
            let pairs = [Pair(1, 2)];
            for pair in pairs {
                let Pair { left, right } = pair;
                let (first, second) = (left, right);
                print(first + second);
            }
            let (first, second) = (7, 8);
            let Pair { left, right } = Pair(first, second);
            let found = some<Int>(3);
            match found { case Some(left) { let right = left; print(right); } default { } }
            return left + right;
        }

        fn main() -> Int {
            print(after_a_block(true));
            print(around_a_block(4));
            print(with_functions());
            print(with_patterns());
            return 0;
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABlockCanReuseANameOfAnotherScope(bool debugHooks)
    {
        var compilation = VelaCompiler.Compile(new SourceText(Program, "scopes.vela"), new VelaCompileOptions(DebugHooks: debugHooks));
        Assert.Empty(compilation.Diagnostics);
        Assert.Equal(["1", "0", "5", "caught", "4", "148", "17", "3", "3", "15"], await LanguageFeatureTests.RunAsync(compilation));
    }

    [Fact]
    public void SeparateBlocksKeepTheNameOfTheSource()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { for item in [1] { print(item); } for item in [2] { print(item); } }"));
        Assert.Empty(compilation.Diagnostics);
        Assert.DoesNotContain("item__2", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void OneScopeCannotDeclareANameTwice()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { let item = 1; let item = 2; print(item); }"));
        Assert.Contains(compilation.Diagnostics, static diagnostic => diagnostic.Code == "VEL3000");
    }
}
