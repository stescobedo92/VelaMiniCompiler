using System.Text;
using Vela.Core.Diagnostics;
using Vela.Core.Formatting;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;
using Xunit;

namespace Vela.Core.Tests;

/// <summary>Line breaks, the messages and places of syntax errors, and the limit of nested levels.</summary>
public sealed class ParserRecoveryTests
{
    [Theory]
    [InlineData("let x = 1 +\n    2;")]
    [InlineData("let x = 1\n    + 2;")]
    [InlineData("let x =\n    2;")]
    [InlineData("let x: List\n<Int>\n= y;")]
    [InlineData("let x = a\n    .b\n    .c(1)\n    [2];")]
    [InlineData("let x = a\n    with {\n    b:\n    1 };")]
    [InlineData("let\n(a,\nb)\n=\nc;")]
    [InlineData("return\n    1;")]
    [InlineData("while a\n    && b\n{\n}")]
    [InlineData("fn f(\n)\n-> Int\n{\n}")]
    [InlineData("for i in 0\n..\n10\nstep\n2 {\n}")]
    [InlineData("match a {\n    case\n    Some(\n    x\n    )\n    {\n    }\n}")]
    [InlineData("public\nasync\nfn\nf() {\n}")]
    [InlineData("module a\n.b\n;")]
    [InlineData("enum A {\n    One\n    Two\n\n    Three, Four;\n    Five\n}")]
    public void ALineBreakIsASpace(string code) => Assert.Empty(Parse(code).Diagnostics);

    [Theory]
    // A missing token is reported where the previous line ends.
    [InlineData("let x = 1\nlet y = 2;", "P002 1:10 Expected the end of the statement.")]
    [InlineData("let x = f(1\nlet y = 2;", "P001 1:12 Expected ')', found 'let'.")]
    [InlineData("return\n}", "P002 1:7 Expected the end of the statement.")]
    [InlineData("fn f() -> Void { return\n}", "P002 1:24 Expected the end of the statement.")]
    [InlineData("fn f(a: Int -> Int { return a; }", "P001 1:13 Expected ')', found '->'.")]
    [InlineData("let x = a.;", "P001 1:11 Expected an identifier, found ';'.")]
    // A missing expression keeps the token that can follow it.
    [InlineData("let x = ;\nlet y = 2;", "P004 1:9 Expected an expression, found ';'.")]
    [InlineData("let x = f(;\nlet y = 2;", "P004 1:11 Expected an expression, found ';'.")]
    [InlineData("let x = [1, , 2];", "P004 1:13 Expected an expression, found ','.")]
    [InlineData("while { a(); }", "P004 1:7 Expected an expression, found '{'.")]
    [InlineData("let x =\nlet y = 2;", "P004 1:8 Expected an expression, found 'let'.")]
    // Any other token is skipped, and the expression after it is used.
    [InlineData("let x = 1 + * 2;", "P004 1:13 Expected an expression, found '*'.")]
    [InlineData("let x = 1 + ) 2;", "P004 1:13 Expected an expression, found ')'.")]
    [InlineData("let x = $5;", "L001 1:9 Unexpected character '$'.")]
    [InlineData("return $;", "L001 1:8 Unexpected character '$'.")]
    // A statement that cannot start here is skipped with its block.
    [InlineData("else { a; b; }\nlet y = 2;", "P004 1:1 Expected a statement, found 'else'.")]
    [InlineData("a();\n}\nb();", "P004 2:1 Expected a statement, found '}'.")]
    [InlineData("a b { c;\n d; } e();\nf();", "P002 1:3 Expected the end of the statement.")]
    // Members.
    [InlineData("record A {\n    let x: Int;\n    y: Int;\n}", "P005 2:5 Expected a field or method declaration, found 'let'.")]
    [InlineData("class A() {\n    return 1;\n    var y: Int = 1;\n}", "P005 2:5 Expected a field or method declaration, found 'return'.")]
    [InlineData("interface A {\n    name: Text;\n    fn f() -> Int;\n}", "P005 2:5 Expected a method declaration, found an identifier.")]
    [InlineData("enum A { One Two }\nlet y = 2;", "P009 1:14 Expected ',' or ';' after an enum member.")]
    [InlineData("let x = match a { case 1 => 2\n case 2 => 3 };", "P015 1:30 Expected ',' between match arms.")]
    [InlineData("switch a { case 1 { } b(); case 2 { } }", "P008 1:23 Expected 'case', 'default', or '}' in switch statement.")]
    public void OneMistakeIsOneMessage(string code, string expected)
    {
        var source = new SourceText(code);

        var diagnostic = Assert.Single(VelaParser.Parse(source).Diagnostics);

        var location = source.GetLocation(diagnostic.Span);
        Assert.Equal(expected, $"{diagnostic.Code} {location.Line}:{location.Column} {diagnostic.Message}");
    }

    [Theory]
    [InlineData("fn f() -> Int {\n    if a {\n        return 1;\n    return 2;\n}\n\nfn g() -> Int { return 1; }", 2, 2)]
    [InlineData("class A() {\n    var x: Int = 1;\n    fn f() -> Int { return 1; }\n\nrecord B { y: Int; }", 1, 2)]
    [InlineData("fn f() -> Int {\n    return 1;\n", 1, 1)]
    [InlineData("let x = match a {\n    case 1 => 2,", 1, 1)]
    public void AMissingBraceNamesTheLineOfTheOpenOne(string code, int line, int members)
    {
        var result = Parse(code);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("P001", diagnostic.Code);
        Assert.Equal($"Close the '{{' of line {line}.", diagnostic.Help);
        Assert.True(result.Root.Members.Count <= members);
    }

    [Fact]
    public void TheStatementsAfterAnErrorAreKept()
    {
        var result = Parse("fn f() -> Int {\n    let a = ;\n    let b = g(1, ;\n    c(1 2);\n    return b;\n}\nfn h() -> Int { return 1; }");

        Assert.Equal(3, result.Diagnostics.Count);
        Assert.Equal(2, result.Root.Members.Count);
        Assert.Equal(4, Assert.IsType<FunctionDeclarationSyntax>(result.Root.Members[0]).Body.Statements.Count);
    }

    [Theory]
    [InlineData("Vector<(Int, Text)>()")]
    [InlineData("HashMap<Text, Fn<(Int, Int), List<Int>>>()")]
    [InlineData("Vector<Fn<(), Void>>()")]
    [InlineData("Vector<shop.Order?>()")]
    [InlineData("Vector<List<List<Int>>>()")]
    public void ACallAcceptsAnyTypeArgument(string code)
    {
        var result = Parse($"let x = {code};");

        Assert.Empty(result.Diagnostics);
        var call = Assert.IsType<CallExpressionSyntax>(Assert.IsType<LetStatementSyntax>(result.Root.Members[0]).Initializer);
        Assert.NotEmpty(call.TypeArguments);
    }

    [Theory]
    [InlineData("a < b")]
    [InlineData("a < b && c > (d)")]
    [InlineData("a < (b) > (c)")]
    [InlineData("a < b >> (c)")]
    [InlineData("a < b >= (c)")]
    public void AnythingElseIsAComparison(string code)
    {
        var result = Parse($"let x = {code};");

        Assert.Empty(result.Diagnostics);
        Assert.IsType<BinaryExpressionSyntax>(Assert.IsType<LetStatementSyntax>(result.Root.Members[0]).Initializer);
    }

    public static TheoryData<string, string, string, string> Nested => new()
    {
        { "let x = ", "(", "1", ")" },
        { "let x = ", "[", "", "]" },
        { "let x = ", "- ", "1", "" },
        { "let x = ", "1 + ", "1", "" },
        { "let x = ", "\"a\" + (", "\"b\"", ")" },
        { "let x = a", ".b", "", "" },
        { "let x = a", ".b()", "", "" },
        { "let x = a", "[0]", "", "" },
        { "let x = ", "f(", "1", ")" },
        { "let x = ", "f(1, ", "1", ")" },
        { "x", " = x", "", "" },
        { "let x = ", "if a { ", "1", " } else { 0 }" },
        { "let x = ", "match a { case 1 => ", "1", ", default => 0 }" },
        { "let x = ", "fn() -> Int { return ", "1", "; }" },
        { "let x = p", " with { x: 1 }", "", "" },
        { "let x: ", "List<", "Int", "> " },
        { "let x: ", "Fn<(), ", "Int", "> " },
        { "try { } finally { } ", "try { ", "", "} finally { }" },
        { "let x = ", "$\"{", "1", "}\"" },
        { "if a { } ", "else if a { } ", "", "" },
        { "", "if a { ", "", "}" },
        { "", "while a { ", "", "}" }
    };

    [Theory]
    [MemberData(nameof(Nested))]
    public void AVeryDeepProgramIsAnErrorAndNotACrash(string before, string open, string middle, string close)
    {
        foreach (var levels in new[] { VelaParser.MaxDepth + 1, 100_000 })
        {
            var code = Repeat(before, open, middle, close, levels);

            var diagnostic = Assert.Single(Parse(code).Diagnostics);

            Assert.Equal("P019", diagnostic.Code);
            Assert.InRange(diagnostic.Span.Start, 0, code.Length);
        }

        // Every kind of level leaves room for programs that people write.
        var deepest = VelaFormatter.FormatWithDiagnostics(new SourceText(Repeat(before, open, middle, close, 120)));
        Assert.Empty(deepest.Errors);
    }

    [Fact]
    public void LevelsAreCountedInTheTreeAndNotInTheText()
    {
        // Two chains of 400 in different arguments do not add up; one inside the first operand of the other does.
        var chain = string.Concat(Enumerable.Repeat("1 + ", 400)) + "1";

        Assert.Empty(Parse($"let x = f({chain}, {chain}); let y = {chain};").Diagnostics);
        Assert.Equal("P019", Assert.Single(Parse($"let x = ({chain}) + {chain};").Diagnostics).Code);
    }

    /// <summary>The compiler can emit a default value inside another one, so the levels of all of them add up.</summary>
    [Fact]
    public void TheLevelsOfTheDefaultValuesAreCountedTogether()
    {
        var chain = string.Concat(Enumerable.Repeat("1 + ", 400)) + "1";

        var root = Parse($"fn f(a: Int = {chain}, b: Int = -1, c: Int = 1, d: Int = a) -> Int {{ return a; }} fn g(a: Int = {chain}, b: Int = -1) -> Int {{ return a; }}").Root;

        Assert.InRange(root.Depth, 400, 410);
        Assert.InRange(root.DefaultLevels, 800, 820);
        Assert.Equal(0, Parse("fn f(a: Int = 1, b: Int = a) -> Int { return a; }").Root.DefaultLevels);
    }

    [Theory]
    [InlineData("let x = a\n+ b\n* c;", "let x = a\n    + b\n    * c;\n")]
    [InlineData("let x =\nf(1);", "let x =\n    f(1);\n")]
    [InlineData("fn f() -> Int {\nreturn a.b\n.c(\n1,\n2\n)\n.d;\n}", "fn f() -> Int {\n    return a.b\n        .c(\n            1,\n            2\n        )\n        .d;\n}\n")]
    [InlineData("if a\n&& b {\nc();\n} else if d\n|| e {\nf();\n}", "if a\n    && b {\n    c();\n} else if d\n    || e {\n    f();\n}\n")]
    [InlineData("fn f()\n-> Int\n{\nreturn 1;\n}", "fn f()\n    -> Int\n{\n    return 1;\n}\n")]
    [InlineData("let x = a\n+ match b {\ncase 1 => 2,\ndefault => 3\n};", "let x = a\n    + match b {\n        case 1 => 2,\n        default => 3\n    };\n")]
    [InlineData("let x = f(a\n+ b,\nc);", "let x = f(a\n        + b,\n    c);\n")]
    [InlineData("let x = a // first\n// second\n+ b;", "let x = a // first\n    // second\n    + b;\n")]
    [InlineData("@test\nfn f() { }\nenum A {\nOne\nTwo\n}", "@test\nfn f() {}\nenum A {\n    One\n    Two\n}\n")]
    [InlineData("private fn f(a: Int)\n-> Int {\nreturn a;\n}", "private fn f(a: Int)\n    -> Int {\n    return a;\n}\n")]
    public void TheFormatterIndentsALineThatContinuesAnother(string code, string expected)
    {
        var formatted = VelaFormatter.Format(new SourceText(code));

        Assert.Equal(expected, formatted);
        Assert.Equal(expected, VelaFormatter.Format(new SourceText(formatted)));
    }

    [Theory]
    [InlineData(5, "let x = 5;", 4, 1)]
    [InlineData(0, "", 0, 1)]
    public void AShortLineIsShownWhole(int column, string line, int expectedColumn, int length)
    {
        var excerpt = SourceExcerpt.Create(new SourceText(line), new TextSpan(Math.Max(0, column - 1), 0));

        Assert.Equal(new SourceExcerpt(line, expectedColumn, length), excerpt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5_000)]
    [InlineData(9_999)]
    public void OnlyThePartOfALongLineAroundTheErrorIsShown(int position)
    {
        var line = new StringBuilder(new string('.', 10_000)) { [position] = 'X' }.ToString();

        var excerpt = SourceExcerpt.Create(new SourceText($"first\n{line}\nlast"), new TextSpan(6 + position, 10_000));

        Assert.InRange(excerpt.Text.Length, SourceExcerpt.MaxLength, SourceExcerpt.MaxLength + 6);
        Assert.Equal('X', excerpt.Text[excerpt.Column]);
        Assert.InRange(excerpt.Column + excerpt.Length, 1, excerpt.Text.Length);
    }

    [Fact]
    public void ALineInAHintBelongsToTheFileOfTheError()
    {
        const string Before = "fn one() -> Int {\n    return 1;\n}\n";
        const string Code = "fn two() -> Int {\n    if true {\n        return 2;\n}\n";
        var result = VelaParser.ParseDocument(new SourceText(Before + Code), new SourceText(Code, "two.vela"), Before.Length);

        Assert.Equal("Close the '{' of line 2.", Assert.Single(result.Diagnostics).Help);
    }

    [Fact]
    public void AnErrorBeforeTheFirstTokenStaysInItsFile()
    {
        const string Before = "let a = 1;\n";
        const string Code = "\n}\n";
        var result = VelaParser.ParseDocument(new SourceText(Before + Code), new SourceText(Code, "two.vela"), Before.Length);

        Assert.All(result.Diagnostics, static diagnostic => Assert.InRange(diagnostic.Span.Start, Before.Length, Before.Length + Code.Length));
        Assert.NotEmpty(result.Diagnostics);
    }

    private static ParseResult Parse(string code) => VelaParser.Parse(new SourceText(code));

    private static string Repeat(string before, string open, string middle, string close, int levels) =>
        before + string.Concat(Enumerable.Repeat(open, levels)) + middle + string.Concat(Enumerable.Repeat(close, levels))
        + (before.StartsWith("let x:", StringComparison.Ordinal) ? "= 1;" : before.StartsWith("let", StringComparison.Ordinal) || before == "x" ? ";" : "");
}
