using System.Diagnostics;
using System.Globalization;
using System.Text;
using Vela.Core.Formatting;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;
using Xunit.Abstractions;

namespace Vela.Core.Tests;

public sealed class VelaFormatterCorpusTests(ITestOutputHelper output)
{
    public static TheoryData<string> RepositorySources()
    {
        var root = FindRepositoryRoot();
        var data = new TheoryData<string>();
        foreach (var folder in new[] { "examples", "packages" })
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, folder), "*.vela", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                data.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RepositorySources))]
    public void FormattingRepositorySourcesPreservesTokensAndIsIdempotent(string relativePath)
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));
        var source = new SourceText(text, relativePath);
        var result = VelaFormatter.FormatWithDiagnostics(source);
        if (VelaParser.Parse(source).HasErrors)
        {
            Assert.True(result.HasErrors);
            Assert.Same(text, result.Text);
            return;
        }

        Assert.False(result.HasErrors);
        AssertEquivalentAfterFormatting(text, result.Text, relativePath);
    }

    [Fact]
    public void FormatsLargeGeneratedFileQuicklyAndIdempotently()
    {
        var messy = GenerateLargeSource(targetLines: 20_000);
        var lines = messy.Count(static character => character == '\n');
        var source = new SourceText(messy, "large.vela");
        Assert.False(VelaParser.Parse(source).HasErrors);

        // Warm up once so the measurement excludes JIT compilation.
        _ = VelaFormatter.Format(source);
        var timer = Stopwatch.StartNew();
        const int Runs = 5;
        string formatted = string.Empty;
        for (var run = 0; run < Runs; run++)
        {
            formatted = VelaFormatter.Format(source);
        }

        timer.Stop();
        var perRun = timer.Elapsed.TotalMilliseconds / Runs;
        output.WriteLine($"Formatted {lines} lines ({messy.Length} chars) in {perRun:F1} ms per run.");

        AssertEquivalentAfterFormatting(messy, formatted, "large.vela");

        // A generous ceiling that still catches accidental quadratic behavior.
        Assert.True(perRun < 5_000, $"Formatting took {perRun:F1} ms.");
    }

    private static void AssertEquivalentAfterFormatting(string original, string formatted, string name)
    {
        var reformatted = VelaFormatter.FormatWithDiagnostics(new SourceText(formatted, name));
        Assert.False(reformatted.HasErrors);
        Assert.Equal(formatted, reformatted.Text);

        var before = new VelaLexer(new SourceText(original, name)).Lex();
        var after = new VelaLexer(new SourceText(formatted, name)).Lex();
        Assert.Equal(Significant(before.Tokens), Significant(after.Tokens));
        Assert.Equal(Lines(before.Tokens), Lines(after.Tokens));
        Assert.Equal(Comments(before.Trivia), Comments(after.Trivia));

        foreach (var line in formatted.Split('\n'))
        {
            var content = line.TrimEnd('\r');
            Assert.False(content.EndsWith(' ') || content.EndsWith('\t'), $"Trailing whitespace in '{content}'.");
        }

        Assert.EndsWith("\n", formatted, StringComparison.Ordinal);
        Assert.False(formatted.EndsWith("\n\n", StringComparison.Ordinal) || formatted.EndsWith("\n\r\n", StringComparison.Ordinal));
        var crlf = original.Contains("\r\n", StringComparison.Ordinal) && !original.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\n', StringComparison.Ordinal);
        if (crlf)
        {
            Assert.DoesNotContain('\n', formatted.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        }
    }

    private static List<(TokenKind Kind, string Text)> Significant(IReadOnlyList<SyntaxToken> tokens) =>
        [.. tokens.Where(static token => token.Kind is not TokenKind.NewLine).Select(static token => (token.Kind, token.Text))];

    /// <summary>Groups token texts by source line, ignoring blank lines, to check the line structure is kept.</summary>
    private static List<string> Lines(IReadOnlyList<SyntaxToken> tokens)
    {
        var lines = new List<string>();
        var current = new StringBuilder();
        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.NewLine or TokenKind.EndOfFile)
            {
                if (current.Length > 0)
                {
                    lines.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(token.Text).Append('\u0001');
        }

        return lines;
    }

    /// <summary>Comment text with whitespace removed: formatting may re-indent comment lines but not change them.</summary>
    private static List<string> Comments(IReadOnlyList<SyntaxTrivia> trivia) =>
        [.. trivia.Select(static comment => $"{comment.Kind}:{string.Concat(comment.Text.Where(static character => !char.IsWhiteSpace(character)))}")];

    /// <summary>Builds a large, badly spaced but valid program that exercises most of the grammar.</summary>
    private static string GenerateLargeSource(int targetLines)
    {
        var builder = new StringBuilder(targetLines * 40);
        builder.Append("include vela.core;\n\n");
        var index = 0;
        var lines = 2;
        while (lines < targetLines)
        {
            builder.Append(
                CultureInfo.InvariantCulture,
                $$"""
                /// Computes value {{index}}.
                record Item{{index}}<T>{ value :T; count:Int; }
                fn compute{{index}}<T:Comparable>(items:List<List<T>>,limit : Int=-1)->Int{
                	var total=0;   // running total
                	for i in 0..limit step 2 { total+=i%3; }
                	if total<limit&&!(limit>100) { total-=-1; } else if total>=limit { total = -total; }
                	let label=$"item {{{index}}+total} of {limit}";
                	let size = match total { case 0 => "none", default => "some" };
                	let pick=if total<0 { -1 } else { convert<Int>(total) };


                	/* block
                	   comment */
                	let values = [ 1,2 , -3,
                	4 ];
                	return total*2+pick-values.count();
                }

                """);
            builder.Append('\n');
            lines += 18;
            index++;
        }

        // The raw literal takes this file's line endings; the generated program uses '\n' regardless of checkout.
        return builder.ToString().ReplaceLineEndings("\n");
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Vela.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Unable to locate the Vela repository root.");
    }
}
