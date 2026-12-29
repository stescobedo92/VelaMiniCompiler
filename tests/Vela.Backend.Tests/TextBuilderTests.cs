using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>
/// A function that creates a text builder which nobody else has uses a free one of its thread and gives it back on every way
/// out, after the last use.
/// </summary>
public sealed class TextBuilderTests
{
    [Theory]
    [InlineData("let line = text.builder(); line.append_int(n); line.append(\"-\"); return line.to_text();", 1, 0, 1)]
    [InlineData("let line: TextBuilder = text.builder(); line.append_line(\"a\"); line.append_char(233 + n); return \"<\" + line.to_text() + \">\";", 1, 0, 1)]
    [InlineData("let line = text.builder(); if n == 0 { return \"none\"; } line.append_int(n); return line.to_text();", 1, 1, 1)]
    [InlineData("let line = text.builder(); if n == 0 { return line.to_text(); } line.append_int(n); if n > 5 { return line.to_text(); } else { return $\"{n}{line.to_text()}\"; }", 1, 0, 3)]
    [InlineData("let line = text.builder(); for i in 0..n { if i == 3 { return line.to_text(); } if i == 1 { continue; } line.append_int(i); } return text.trim(line.to_text());", 1, 0, 2)]
    [InlineData("let line = text.builder(); line.append_int(n); let size = line.length; if n == 1 { return \"one\"; } return $\"{size}\";", 1, 1, 0)]
    [InlineData("let line = text.builder(); line.append_int(n); line.to_text();", 1, 0, 1)]
    [InlineData("let line = text.builder(); line.append_int(n); if n > 1 { return line.to_text(); } \"few\";", 1, 1, 1)]
    [InlineData("let line = text.builder(); line.append(\"a\"); if n > 1 { line.to_text(); } else { \"few\"; }", 0, 0, 0)]
    [InlineData("let line = text.builder(); line.append(\"a\"); return line.to_text() + line.to_text();", 0, 0, 0)]
    [InlineData("let line = text.builder(); line.append(\"a\"); return if n > 1 { line.to_text() } else { \"few\" };", 0, 0, 0)]
    [InlineData("let line = text.builder(); let other = text.builder(); line.append(\"a\"); other.append(line.to_text()); other.append(line.to_text()); return other.to_text();", 2, 0, 2)]
    [InlineData("let line = text.builder(); if n == 2 { let line = text.builder(); line.append(\"b\"); return line.to_text(); } line.append(\"a\"); return line.to_text();", 2, 1, 2)]
    [InlineData("let work = fn(size: Int) -> Text { let line = text.builder(); line.append_int(size); return line.to_text(); }; return work(n) + work(n + 1);", 1, 0, 1)]
    [InlineData("let line = text.builder(); line.append_int(n); let first = line.to_text(); let next = text.builder(); next.append(first); return next.to_text();", 2, 0, 2)]
    [InlineData("return \"no builder\";", 0, 0, 0)]
    public void AFunctionGivesBackItsTextBuilder(string statements, int taken, int given, int finished) =>
        Check($"fn work(n: Int) -> Text {{ {statements} }}", taken, given, finished);

    [Theory]
    [InlineData("let line = text.builder(); line.append_int(i); line.append(\"-\"); out.append(line.to_text());", 1, 0, 1)]
    [InlineData("var line = text.builder(); if i == 1 { continue; } line.append_line(\"a\"); line.append_char(233 + i); out.append(line.to_text());", 1, 1, 1)]
    [InlineData("let line = text.builder(); line.append(\"a\"); if i == 2 { break; } for j in 0..i { if j == 1 { break; } line.append_int(j); } out.append(line.to_text());", 1, 1, 1)]
    [InlineData("let line = text.builder(); for j in 0..i { let part = text.builder(); part.append_int(j); line.append(part.to_text()); line.append(part.to_text()); } out.append(line.to_text());", 2, 0, 2)]
    [InlineData("let line = text.builder(); line.append(text.repeat(\"long\", i * 700)); out.append($\"{line.length}{text.length(line.to_text())}\");", 1, 1, 0)]
    [InlineData("let line = text.builder(); line.append(\"a\"); while line.length < i { line.append(line.to_text()); } out.append(\"-\");", 1, 1, 0)]
    [InlineData("let line = text.builder(); line.append_int(i); match i { case 0 { out.append(line.to_text()); } case 1 { continue; } default { line.append(\"b\"); out.append(line.to_text()); } }", 1, 2, 2)]
    [InlineData("let line = text.builder(); if i == 1 { let line = text.builder(); line.append(\"b\"); out.append(line.to_text()); } line.append(\"a\"); out.append(line.to_text());", 2, 0, 2)]
    [InlineData("let line = text.builder(); if i == 1 { line.append(\"a\"); break; } line.append(\"b\"); while true { if line.length > 3 { return \"long\"; } line.append(\"c\"); }", 1, 3, 0)]
    [InlineData("let line = text.builder(); out.append(\"no use\");", 0, 0, 0)]
    public void AnIterationGivesBackItsTextBuilder(string statements, int taken, int given, int finished) => Check(Loop(statements), taken, given, finished);

    [Theory]
    [InlineData("let line = text.builder(); try { line.append_int(i); line.append_char(-i); } catch VelaRuntimeException error { line.append(error.message); } out.append(line.to_text());", 1, 0, 1)]
    [InlineData("let line = text.builder(); line.append(\"a\"); try { line.append_char(-i); } catch VelaRuntimeException error { continue; } out.append(line.to_text());", 1, 1, 1)]
    [InlineData("try { let line = text.builder(); line.append_char(1 - i); if i == 0 { continue; } out.append(line.to_text()); } catch VelaRuntimeException error { out.append(\"failed\"); }", 1, 1, 1)]
    [InlineData("let line = text.builder(); try { line.append(\"a\"); if i == 1 { continue; } line.append_char(-i); } catch VelaRuntimeException error { line.append(error.message); } out.append(line.to_text());", 0, 0, 0)]
    [InlineData("let line = text.builder(); try { line.append(\"a\"); return fail(line.to_text(), i); } catch VelaRuntimeException error { line.append(\"b\"); out.append(line.to_text()); }", 0, 0, 0)]
    [InlineData("let line = text.builder(); try { return fail(\"no use\", i); } catch VelaRuntimeException error { line.append(\"b\"); } out.append(line.to_text());", 0, 0, 0)]
    [InlineData("let line = text.builder(); line.append(\"a\"); try { out.append(\"b\"); } finally { out.append(line.to_text()); }", 1, 1, 1)]
    [InlineData("let line = text.builder(); try { fail(\"a\", i); } catch VelaRuntimeException error { return \"left\"; } finally { out.append(line.to_text()); }", 0, 0, 0)]
    public void AHandlerNeverUsesATextBuilderThatIsFree(string statements, int taken, int given, int finished) => Check(Loop(statements), taken, given, finished);

    [Theory]
    [InlineData("let line = text.builder(); line.append_line(\"a\"); for part in text.lines(line.to_text()) { let other = text.builder(); other.append(part); if i == 2 { break; } out.append(other.to_text()); }", 2, 1, 2, "Lines(VelaTextBuilders.Finish(line))")]
    [InlineData("let line = text.builder(); line.append_int(i); if i > 1 { for part in text.lines(line.to_text()) { if i == 3 { return \"left\"; } out.append(part); } } else if i == 1 { out.append(line.to_text()); out.append(\"b\"); }", 1, 2, 2, "Finish(line, line = null!)")]
    [InlineData("let line = text.builder(); line.append_int(i); match i { case 0 { out.append(line.to_text()); out.append(line.to_text()); } case 1 { out.append(line.to_text()); } default { out.append(\"c\"); } }", 1, 1, 2, "Finish(line, line = null!)")]
    [InlineData("let line = text.builder(); line.append_int(i); match line.to_text() { case \"0\" { continue; } case \"3\" { return \"left\"; } default { out.append(\"c\"); } }", 1, 0, 1, "Finish(line)")]
    [InlineData("let line = text.builder(); line.append_int(i); if i > 0 && line.to_text() == \"2\" { out.append(\"d\"); }", 1, 1, 1, "Finish(line, line = null!)")]
    [InlineData("let line = text.builder(); line.append_int(i); out.append(if i > 1 { line.to_text() } else { text.trim(line.to_text()) });", 1, 1, 2, "Finish(line, line = null!)")]
    [InlineData("let line = text.builder(); line.append_int(i); try { out.append(line.to_text()); out.append(fail(\"e\", i)); } catch VelaRuntimeException error { out.append(error.message); }", 1, 1, 1, "Finish(line, line = null!)")]
    [InlineData("let line = text.builder(); line.append_int(i); for j in 0..2 { out.append(line.to_text()); }", 1, 1, 0, "line.ToString()")]
    [InlineData("let line = text.builder(); line.append_int(i); for part in text.lines(line.to_text()) { out.append(part); line.append(\"f\"); out.append(line.to_text()); }", 1, 1, 0, "Lines(line.ToString())")]
    [InlineData("let line = text.builder(); line.append_int(i); if line.to_text() == \"1\" { out.append(line.to_text()); }", 1, 1, 1, "line.ToString()")]
    [InlineData("let line = text.builder(); line.append_int(i); let k = i + 1; out.append(match k { case 1 => line.to_text(), case 2 => text.trim(line.to_text()), default => \"g\" });", 1, 1, 2, "Finish(line, line = null!)")]
    [InlineData("let line = text.builder(); line.append(\"hh\"); var k = 0; while k < text.length(line.to_text()) { k += 1; } out.append($\"{k}\");", 1, 1, 0, "line.ToString()")]
    [InlineData("let line = text.builder(); line.append_int(i); var k = 0; while k < 3 { k += 1; out.append(line.to_text()); }", 1, 1, 0, "line.ToString()")]
    [InlineData("let line = text.builder(); line.append_int(i); var k = 0; while more(line.to_text(), k) { k += 1; } out.append($\"{k}\");", 1, 1, 0, "more(line.ToString(), k)")]
    [InlineData("let a = text.builder(); let b = text.builder(); let c = text.builder(); let d = text.builder(); a.append_int(i); b.append(\"b\"); c.append(\"c\"); d.append(\"d\"); match a.to_text() { case \"1\" { continue; } default { let e = text.builder(); e.append(\"e\"); out.append(e.to_text()); } } out.append(b.to_text() + c.to_text() + d.to_text());", 5, 3, 5, "Finish(e)")]
    public void TheLastTextDoesNotWaitForTheEndOfItsStatement(string statements, int taken, int given, int finished, string code)
    {
        Check(Loop(statements), taken, given, finished);
        Assert.Contains(code, GeneratedProgram.Generate($"include vela.core.text;\n{Loop(statements)}\nfn main() -> Void {{ print(work(3)); }}", optimize: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let line = text.builder(); line.append(\"a\"); keep.append(line);")]
    [InlineData("let line = text.builder(); fill(line); out.append(line.to_text());")]
    [InlineData("let line = text.builder(); let same = line; same.append(\"a\"); out.append(line.to_text());")]
    [InlineData("var line = text.builder(); line.append(\"a\"); line = text.builder(); out.append(line.to_text());")]
    [InlineData("let line = text.builder(); let work = fn() -> Text { return line.to_text(); }; line.append(\"a\"); out.append(work());")]
    [InlineData("let line = text.builder(); defer print(line.to_text()); line.append(\"a\");")]
    [InlineData("let line = if i == 0 { text.builder() } else { keep[0] }; line.append_int(i); keep.append(line);")]
    [InlineData("let pair = (text.builder(), i); let (line, _) = pair; line.append_int(i); out.append(line.to_text());")]
    [InlineData("let line = text.builder(); line.append(\"secret\"); line.clear(); line.append_int(i); out.append(line.to_text());")]
    [InlineData("let line = (text.builder()); line.append_int(i); if i == 1 { return line.to_text(); } out.append(line.to_text());")]
    public void ATextBuilderThatSomethingElseCanHaveIsNew(string statements) => Check(Loop(statements), 0, 0, 0);

    [Fact]
    public void RandomProgramsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1_004, 1_010, options, seed =>
        {
            var source = RandomTextBuilders.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            Assert.True(expected == GeneratedProgram.Run(source, optimize: true), $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            var generated = GeneratedProgram.Generate(source, optimize: true);
            Assert.InRange(Count(generated, "Take()"), 10, int.MaxValue);
            Assert.InRange(Count(generated, "Give("), 10, int.MaxValue);
            Assert.InRange(Count(generated, "Finish("), 10, int.MaxValue);
            Assert.Contains(" = null!)", generated, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EachCallOfARecursiveFunctionHasItsOwnTextBuilder()
    {
        const string Source = """
            class Tree() {
                fn show(depth: Int) -> Text {
                    let line = text.builder();
                    for i in 0..2 { line.append_int(i); if depth > 0 { line.append(self.show(depth - 1)); } }
                    return line.to_text();
                }
            }
            fn even(depth: Int) -> Text {
                let line = text.builder();
                line.append_int(depth);
                if depth > 0 { line.append(odd(depth - 1)); line.append(odd(depth - 1)); }
                return line.to_text();
            }
            fn odd(depth: Int) -> Text {
                let line = text.builder();
                line.append("<");
                line.append(even(depth));
                line.append(">");
                return line.to_text();
            }
            fn count(n: Int, all: Text) -> Text {
                if n == 0 { return all; }
                let line = text.builder();
                line.append(all);
                line.append_int(n);
                return count(n - 1, line.to_text());
            }
            fn work(n: Int) -> Text { return even(n / 2) + Tree().show(n / 2) + count(n, ""); }
            """;
        Check(Source, 4, 0, 4);
    }

    [Theory]
    [InlineData("fn size(n: Int) -> Int { let line = text.builder(); line.append_int(n); let rest = if n > 0 { size(n - 1) } else { 0 }; return rest + text.length(line.to_text()); }", 0, 0, 0)]
    [InlineData("fn size(n: Int) -> Int { let line = text.builder(); for i in 0..n { line.append_int(i); } let own = text.length(line.to_text()); return if n > 0 { own + size(n - 1) } else { own }; }", 1, 0, 1)]
    [InlineData("fn size(n: Int) -> Int { for i in 0..n { let line = text.builder(); line.append_int(i); if i > 2 { line.append_int(size(i - 2)); } let part = text.builder(); part.append(line.to_text()); let all = part.length; if all > 3 { return all; } } return n; }", 1, 1, 0)]
    [InlineData("fn size(n: Int) -> Int { let line = text.builder(); for i in 0..n { line.append_line(\"a\"); } var all = 0; for part in text.lines(line.to_text()) { all += text.length(part) + size(n - 1) % 9; } return all; }", 1, 0, 1)]
    [InlineData("class Steps() { fn size(n: Int) -> Int { let line = text.builder(); line.append_int(n); if n > 0 { line.append_int(self.size(n - 1)); } return line.length; } } fn size(n: Int) -> Int { return Steps().size(n); }", 0, 0, 0)]
    public void AFunctionThatCallsItselfWhileItFillsATextHasNewTextBuilders(string function, int taken, int given, int finished) =>
        Check(function + " fn work(n: Int) -> Text { return $\"{size(n)}\"; }", taken, given, finished);

    [Fact]
    public void AFunctionWithManyTextBuildersTakesTheFirstOnes()
    {
        var names = Enumerable.Range(0, 7).Select(static index => $"line{index}").ToArray();
        var source = $$"""
            fn work(n: Int) -> Text {
                {{string.Concat(names.Select(static name => $"let {name} = text.builder(); {name}.append(\"{name}\"); "))}}
                {{string.Concat(names.Select(static name => $"{name}.append_int(n); "))}}
                let all = [{{string.Join(", ", names.Select(static name => name + ".to_text()"))}}];
                let next = text.builder();
                next.append(text.join(all, ","));
                return next.to_text();
            }
            """;
        Check(source, 5, 4, 5);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(4, 0)]
    public void TheSearchStopsAfterSomeTextBuildersThatCannotBeTaken(int others, int taken)
    {
        // In a long function with thousands of them, each search would go through the whole function.
        var names = Enumerable.Range(0, others).Select(static index => $"line{index}").ToArray();
        var source = $$"""
            fn work(n: Int) -> Text {
                {{string.Concat(names.Select(static name => $"let {name} = text.builder(); {name}.append_int(n); "))}}
                let last = text.builder();
                last.append_int(n);
                if n == 1 { return last.to_text(); }
                return {{string.Join(" + ", names.Select(static name => $"{name}.to_text() + {name}.to_text()"))}};
            }
            """;
        Check(source, taken, taken, taken);
    }

    [Theory]
    [InlineData("if n > 0 {", 1, 4)]
    [InlineData("for i in 0..1 {", 4, 16)]
    public void AWayOutOfManyBlocksGivesBackSomeTextBuilders(string block, int each, int taken)
    {
        // Each way out gives them back one by one, so a function with many of both would have a lot of code.
        const int Blocks = 9;
        var levels = Enumerable.Range(0, Blocks).ToArray();
        var source = $$"""
            fn work(n: Int) -> Text {
                {{string.Concat(levels.Select(level => string.Concat(Enumerable.Range(0, each).Select(index => $"let line{level}{index} = text.builder(); line{level}{index}.append_int(n); ")) + block))}}
                if n == 1 { return "one"; }
                {{string.Concat(levels.Reverse().Select(level => "} " + string.Concat(Enumerable.Range(0, each).Select(index => $"print(line{level}{index}.length); "))))}}
                return "many";
            }
            """;
        Check(source, taken, 2 * taken, 0);
    }

    [Fact]
    public void EachThreadHasItsOwnTextBuilder()
    {
        const string Source = """
            include vela.core.text;
            include vela.core.parallel as parallel;
            fn row(i: Int) -> Text {
                let line = text.builder();
                for j in 0..i % 50 { line.append_int(i); line.append(","); }
                return line.to_text();
            }
            fn main() -> Void {
                let rows = Array<Text>(2000);
                parallel.for_each(0..2000, fn(i: Int) -> Void {
                    let line = text.builder();
                    line.append(row(i));
                    line.append(row(i + 1));
                    rows[i] = line.to_text();
                });
                for i in 0..2000 { if rows[i] != row(i) + row(i + 1) { print($"{i}"); } }
                print("end");
            }
            """;
        Assert.Equal("end", GeneratedProgram.RunBothWays(Source).Trim());
    }

    [Fact]
    public void AnAsynchronousFunctionHasItsOwnTextBuilders()
    {
        const string Source = """
            include vela.core.text;
            async fn part(n: Int) -> Text { return $"{n}"; }
            async fn work(n: Int) -> Text {
                let line = text.builder();
                for i in 0..n { line.append(await part(i)); }
                return line.to_text();
            }
            async fn main() -> Void { print(await work(5)); }
            """;
        Assert.DoesNotContain("VelaTextBuilders", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(Source);
    }

    private static string Loop(string statements) => $$"""
        fn fill(line: TextBuilder) -> Void { line.append("filled"); }
        fn fail(value: Text, i: Int) -> Text { return $"{value}{10 / (i - i)}"; }
        fn more(value: Text, count: Int) -> Bool { return count < text.length(value) + 1; }
        fn work(n: Int) -> Text {
            let keep = List<TextBuilder>();
            let out = List<Text>();
            for i in 0..n { {{statements}} }
            for line in keep { print(line.to_text()); }
            return $"{n}: " + text.join(out, "|");
        }
        """;

    private static void Check(string functions, int taken, int given, int finished)
    {
        var source = $$"""
            include vela.core.text;
            {{functions}}
            fn main() -> Void { for n in [0, 1, 2, 5, 9, 3, 1] { try { print(work(n)); } catch VelaRuntimeException error { print(error.message); } } }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal((taken, given, finished), (Count(generated, "Take()"), Count(generated, "Give("), Count(generated, "Finish(")));
        Assert.DoesNotContain("VelaTextBuilders", GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    private static int Count(string generated, string operation) => generated.Split("VelaTextBuilders." + operation).Length - 1;
}
