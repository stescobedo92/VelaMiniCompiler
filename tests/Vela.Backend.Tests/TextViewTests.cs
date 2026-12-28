using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Parts of a text that the program only reads, for which no text is created.</summary>
public sealed partial class TextViewTests
{
    private const string Header = """
        include vela.core.text;

        record Entry { name: Text; id: Int; }
        fn size(value: Text) -> Int { return text.length(value); }

        """;

    [Fact]
    public void RandomProgramsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 5, options, seed =>
        {
            var source = RandomTexts.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            var generated = GeneratedProgram.Generate(source, optimize: true);
            Assert.InRange(ViewDeclaration().Count(generated), 100, int.MaxValue);
            Assert.All(["VelaNumberText.Join(", "string.Concat("], way => Assert.Contains(way, generated, StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("for line in text.lines(\"1;a;2\\n3;bc;4\\n\") { let f = text.split(line, \";\"); print(text.try_parse_int(f[0]).value_or(0) + text.length(f[1])); }", "2 5", "line f")]
    [InlineData("for part in text.split(\"a, b ,c\", \",\") { let clean = text.trim(part); if clean == \"b\" { print(\"found\"); } }", "found", "part clean")]
    [InlineData("var rest = \"a b c\"; var words = 0; while text.length(rest) > 0 { words += 1; rest = text.slice(rest, 1, text.length(rest) - 1); rest = text.trim(rest); } print(words);", "3", "rest")]
    [InlineData("let lines = text.lines(\"x\\ny\"); for line in lines { print(text.length(line)); } print(lines.count); print(lines[1] == \"y\"); print(lines.is_empty);", "1 1 2 True False", "lines line")]
    [InlineData("let names = List<Text>(); for line in text.lines(\"a=1\\nb=2\") { let f = text.split(line, \"=\"); names.append(f[0]); } print(text.join(names, \"+\"));", "a+b", "line f")]
    [InlineData("let f = text.split(\"7;ana\", \";\"); let entry = Entry(f[1], text.try_parse_int(f[0]).value_or(0)); print(entry.name); print(entry.id);", "ana 7", "f")]
    [InlineData("let part = text.trim(\" key \"); print(size(part)); if text.contains(part, \"e\") { print(\"yes\"); }", "3 yes", "part")]
    [InlineData("let builder = text.builder(); for part in text.split(\"a-b\", \"-\") { builder.append(part); builder.append_line(part); builder.append(part); } print(text.replace(builder.to_text(), \"\\n\", \".\"));", "aa.abb.b", "part")]
    [InlineData("let first = text.split(\"k=v=w\", \"=\")[1]; print(text.length(first)); print(text.split(\"a,b\", \",\").count);", "1 2", "first")]
    [InlineData("let show = fn(line: Text) -> Int { let f = text.split(line, \",\"); return text.length(f[1]); }; print(show(\"a,bcd\"));", "3", "f")]
    [InlineData("let part = (text.slice(\"hello\", 1, 3)); print((part) == \"ell\"); print(part != \"x\"); print(text.code_at(part, 1));", "True True 108", "part")]
    public void ReadsAPartWithoutATextOfItsOwn(string statements, string expected, string views)
    {
        var source = Program(statements);
        Assert.Equal(expected, Output(source));
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.All(views.Split(' '), name => Assert.Contains(ViewDeclaration().Matches(code), match => match.Groups[1].Value == name));
    }

    [Theory]
    [InlineData("let part = text.trim(\" a \"); let work = fn() -> Int { return text.length(part); }; print(work());", "1")]
    [InlineData("let f = text.split(\"a,bc\", \",\"); let work = fn(i: Int) -> Int { return text.length(f[i]); }; print(work(1));", "2")]
    [InlineData("var part = text.trim(\" a \"); let work = fn() -> Void { part = text.trim(\" bcd \"); }; work(); print(text.length(part));", "3")]
    [InlineData("let part = text.trim(\" a \"); defer print(text.length(part)); print(\"first\");", "first 1")]
    [InlineData("let f = text.split(\"a,b\", \",\"); print(text.join(f, \"-\"));", "a-b")]
    [InlineData("let f = text.split(\"b,a\", \",\"); f.append(\"c\"); f[0] = \"z\"; print(f.count); print(f[0]);", "3 z")]
    [InlineData("let part = text.trim(\" a \"); for i in 0..3 { print(size(part)); }", "1 1 1")]
    [InlineData("let part = text.trim(\" a \"); print(size(part)); print($\"{part}{part}\");", "1 aa")]
    [InlineData("let f = text.split(\"a,b\", \",\"); for i in 0..2 { print(f[i]); }", "a b")]
    [InlineData("var part = \"a\"; part += \"b\"; print(part);", "ab")]
    [InlineData("var part = text.trim(\" a \"); part += \"b\"; print(part);", "ab")]
    [InlineData("let part: Text? = some<Text>(text.trim(\" a \")); print(part.value);", "a")]
    public void KeepsATextThatIsNeededLaterOrMoreThanOnce(string statements, string expected)
    {
        var source = Program(statements);
        Assert.Equal(expected, Output(source));
        Assert.Empty(ViewDeclaration().Matches(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]
    [InlineData("for text_of in text.split(\"a,b\", \",\") { let work = fn() -> Int { return text.length(text_of); }; print(work()); print(text_of); }", "1 a 1 b")]
    [InlineData("let part = text.trim(\" a \"); if true { } print(part);", "a")]
    [InlineData("for x in text.split(\"a,b\", \",\") { print(x); } for x in text.lines(\"c\\nd\") { print(size(x)); print(x); print(x); }", "a b 1 c c 1 d d")]
    [InlineData("let a = text.trim(\" x \"); if true { let b = text.trim(a); print(text.length(b)); } if true { let b = 5; print(b); }", "1 5")]
    [InlineData("for line in text.lines(\"k=1\\nk\") { try { let f = text.split(line, \"=\"); print(text.length(f[1])); } catch VelaRuntimeException error { print(error.message); } }", "1 *")]
    [InlineData("var best = \"\"; for part in text.split(\"a,bbb,cc\", \",\") { if text.length(part) > text.length(best) { best = part; } } print(best);", "bbb")]
    [InlineData("var a = text.trim(\" one \"); var b = text.trim(\" two \"); let c = a; a = b; b = c; print(a == \"two\"); print(b == \"one\");", "True True")]
    [InlineData("switch text.trim(\" b \") { case \"a\" { print(1); } case \"b\" { print(2); } default { print(3); } }", "2")]
    [InlineData("match text.try_parse_int(text.trim(\" 12 \")) { case Some(value) { print(value); } case None { print(0); } }", "12")]
    [InlineData("let part = text.trim(\" x \"); let pair = (part, 1); let (name, _) = pair; print(name);", "x")]
    [InlineData("let list = [text.trim(\" x \"), text.slice(\"abc\", 1, 1)]; print(list[0] + list[1]);", "xb")]
    [InlineData("let part = if text.length(text.trim(\" \")) == 0 { text.trim(\" none \") } else { \"some\" }; print(part);", "none")]
    [InlineData("while text.contains(text.trim(\" a \"), \"b\") { } print(text.index_of(text.trim(\" ab \"), \"b\").value_or(-1)); print(text.last_index_of(text.trim(\" ab \"), \"\").value_or(-1));", "1 2")]
    [InlineData("try { for part in text.split(\"a\", text.trim(\"  \")) { print(part); } } catch VelaRuntimeException error { print(error.message); }", "*")]
    [InlineData("try { print(text.split(\"a,b\", \",\")[2]); } catch VelaRuntimeException error { print(error.message); }", "*")]
    [InlineData("try { let part = text.slice(text.trim(\" abc \"), 2, 2); print(text.length(part)); } catch VelaRuntimeException error { print(error.message); }", "*")]
    [InlineData("try { print(text.code_at(text.trim(\" abc \"), 3)); } catch VelaRuntimeException error { print(error.message); }", "*")]
    public void EveryPlaceGetsTheSameText(string statements, string expected) =>
        Assert.Matches("^" + Regex.Escape(expected).Replace("\\*", ".*program\\.vela.*", StringComparison.Ordinal) + "$", Output(Program(statements)));

    [Fact]
    public void AnAsynchronousFunctionKeepsItsTexts()
    {
        const string source = """
            include vela.core.text;
            include vela.concurrent as concurrent;

            async fn later(value: Text) -> Int { return text.length(value); }
            async fn work(input: Text) -> Int {
                var total = 0;
                for line in text.lines(input) {
                    let f = text.split(line, ";");
                    let clean = text.trim(f[0]);
                    total += await later(clean);
                    total += text.length(clean) + text.length(text.trim(f[1]));
                }
                return total;
            }
            async fn main() -> Void { print(await work(" ab ;c\n d;e")); }
            """;
        Assert.Equal("8", Output(source));
        Assert.DoesNotContain("ReadOnlySpan<char>", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void StatementsOutsideAFunctionUseThemToo()
    {
        const string source = """
            include vela.core.text;

            for line in text.lines("a;1\nb;2") {
                let f = text.split(line, ";");
                print(text.try_parse_int(f[1]).value_or(0));
            }
            """;
        Assert.Equal("1 2", Output(source));
        Assert.Equal(2, ViewDeclaration().Count(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void AVariableWithTheNameOfTheModuleHidesIt()
    {
        const string source = """
            include vela.core.text as tools;

            class Tools() { fn trim(value: Text) -> Text { return value + "!"; } }
            fn work(helper: Tools) -> Void { let part = helper.trim(" a "); print(part + part); }
            fn main() -> Void { work(Tools()); let part = tools.trim(" b "); print(tools.length(part)); }
            """;
        Assert.Equal(" a ! a !\n1", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n").TrimEnd());
    }

    private static string Program(string statements) => Header + "fn main() -> Void {\n    " + statements + "\n}\n";

    private static string Output(string source) => GeneratedProgram.RunBothWays(source).ReplaceLineEndings(" ").Trim();

    [GeneratedRegex(@"(?:ReadOnlySpan<char>|VelaTextParts) ((?!__)\w+) (?:=|in) ")]
    private static partial Regex ViewDeclaration();
}
