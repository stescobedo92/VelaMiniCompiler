using Xunit;

namespace Vela.Backend.Tests;

/// <summary>An assignment is an expression in Vela and in C#, but only in C# it takes the operators that follow it.</summary>
public sealed class AssignmentValueTests
{
    private const string Declarations = """
        class Box(value: Int) { var size: Int = value; }
        const JOINED: Text = "ab" + "cd";
        fn yes() -> Bool { return true; }
        fn no() -> Bool { return false; }

        """;

    [Theory]
    [InlineData("var a = false; if (a = yes()) && no() { print(0); } print(a);", "True")]
    [InlineData("var a = false; if no() || (a = yes()) { print(a); }", "True")]
    [InlineData("var a = \"\"; let b = (a = \"x\") + \"y\"; print(a); print(b);", "x xy")]
    [InlineData("var a = 0; let b = (a = 2) * 3 + 1; print(a); print(b);", "2 7")]
    [InlineData("var a = 0; let b = 3 * (a = 2); print(a); print(b);", "2 6")]
    [InlineData("var a = 0; let b = (a = 2147483600) & 1; print(a); print(b);", "2147483600 0")]
    [InlineData("var a = 0; print(-(a = 2)); print(a);", "-2 2")]
    [InlineData("var a = true; print(!(a = no())); print(a);", "True False")]
    [InlineData("var a = 0; print(((a = 2)) == 2); print(a);", "True 2")]
    [InlineData("var a = 0; let b: Double = (a = 3) / 2; print(a); print(b);", "3 1")]
    [InlineData("var a = 0.5; let b = (a = 1.5) * 2.0; print(a); print(b);", "1.5 3")]
    [InlineData("let a = Box(1); let b = (a.size = 5) + 2; print(a.size); print(b);", "5 7")]
    [InlineData("let a = HashMap<Text, Int>(); let b = (a[\"x\"] = 5) + 2; print(a[\"x\"]); print(b);", "5 7")]
    [InlineData("var a: Int? = nil; let b = (a = some<Int>(3)).value; print(a.value); print(b);", "3 3")]
    [InlineData("var a = false; let b = if a = yes() { 1 } else { 2 }; print(a); print(b);", "True 1")]
    [InlineData("var a = 0; let b = if yes() { a = 3 } else { a = 4 }; print(a); print(b);", "3 3")]
    [InlineData("var a = 0; let b = match a = 12 { case 12 => 1, default => 2 }; print(a); print(b);", "12 1")]
    [InlineData("var a = 0; var b = 0; let c: Double = a = b = 4; print(a); print(b); print(c);", "4 4 4")]
    public void TheValueOfAnAssignmentCanBePartOfAnExpression(string statements, string expected) => AssertPrints(expected, statements);

    [Theory]
    [InlineData("var a = 0; (a = 7); ((a = a + 1)); print(a);", "8")]
    [InlineData("var a = 1; (a += 2); ((a *= 3)); print(a);", "9")]
    [InlineData("var a = 1.5; (a = a * 2.0); a = a * 2.0; print(a);", "6")]
    [InlineData("let a = Box(1); (a.size = 9); print(a.size);", "9")]
    [InlineData("let a = [1, 2]; (a[0] = 5); print(a[0]);", "5")]
    [InlineData("let a = fn() -> Void { print(1); }; (a());", "1")]
    public void AStatementCanHaveParentheses(string statements, string expected) => AssertPrints(expected, statements);

    [Theory]
    [InlineData("let a = \"ab\"; let b = \"cd\"; print(match a + b { case \"abcd\" => 1, default => 2 });", "1")]
    [InlineData("print(match JOINED { case \"abcd\" => 1, default => 2 });", "1")]
    [InlineData("const LOCAL = \"x\" + \"yz\"; print(match LOCAL { case \"xyz\" => 1, default => 2 });", "1")]
    [InlineData("let a = 1; let b = 2; print(match a < b { case true => 1, case false => 2 });", "1")]
    [InlineData("let a = 1; print(match (a) { case 1 => 1, default => 2 });", "1")]
    public void AMatchComparesTheWholeValue(string statements, string expected) => AssertPrints(expected, statements);

    private static void AssertPrints(string expected, string statements)
    {
        var source = Declarations + "fn main() -> Void { " + statements + " }";
        foreach (var optimize in new[] { false, true })
        {
            Assert.Equal(expected.Split(' '), GeneratedProgram.Run(source, optimize).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }
}
