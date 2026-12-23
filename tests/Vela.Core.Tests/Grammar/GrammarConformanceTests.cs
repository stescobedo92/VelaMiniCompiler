using System.Text;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;
using Xunit.Abstractions;

namespace Vela.Core.Tests.Grammar;

/// <summary>Compares the productions of docs/language/grammar.md with the parser.</summary>
public sealed class GrammarConformanceTests(ITestOutputHelper output)
{
    private static readonly string Root = FindRepositoryRoot();
    private static readonly string Text = Productions.Extract(File.ReadAllText(Path.Combine(Root, "docs", "language", "grammar.md")));

    private static readonly string[] Folders = ["examples", "packages"];

    [Fact]
    public void BothLanguagesOfTheDocumentationHaveTheSameGrammar() =>
        Assert.Equal(Text, Productions.Extract(File.ReadAllText(Path.Combine(Root, "docs", "es", "language", "grammar.md"))));

    [Fact]
    public void TheGrammarAcceptsEveryProgramOfTheRepository()
    {
        var recognizer = CreateRecognizer();
        var files = Sources();
        foreach (var path in files)
        {
            var tokens = Lex(File.ReadAllText(path)).Tokens;
            Assert.True(recognizer.Accepts(tokens), $"{path}: the grammar stops near '{string.Join(' ', tokens.Where(static token => token.Kind != TokenKind.NewLine).Skip(Math.Max(0, recognizer.Furthest - 8)).Take(10).Select(static token => token.Text))}'.");
        }

        Assert.True(files.Length > 100);
    }

    [Fact]
    public void TheParserAcceptsProgramsWrittenFromTheGrammar()
    {
        var generator = new SentenceGenerator(Productions.Parse(Text), seed: 20261223);
        var recognizer = CreateRecognizer();
        var accepted = 0;
        for (var index = 0; index < 6_000; index++)
        {
            var text = generator.Next(index % 3 == 0 ? "declaration" : "statement", budget: 20 + (index % 120));

            // The generator does not look ahead, so a program can break a rule written with '!'.
            if (!recognizer.Accepts(Lex(text).Tokens))
            {
                continue;
            }

            accepted++;
            var error = FindSyntaxError(text);
            Assert.True(error is null, $"{error?.Code} {error?.Message} at {error?.Span}\n{text}");
        }

        output.WriteLine($"{accepted} programs");
        Assert.True(accepted > 4_000, $"Only {accepted} programs follow the grammar.");
    }

    [Fact]
    public void TheParserAndTheGrammarAgreeOnDamagedPrograms()
    {
        var recognizer = CreateRecognizer();
        var random = new Random(20261223);
        var generator = new SentenceGenerator(Productions.Parse(Text), seed: 7);
        var fragments = Sources().SelectMany(static path => Split(File.ReadAllText(path)))
            .Concat(Enumerable.Range(0, 1_500).Select(index => generator.Next("statement", 15 + (index % 60))))
            .ToArray();
        var (valid, invalid) = (0, 0);
        for (var index = 0; index < 30_000; index++)
        {
            var text = Damage(fragments[random.Next(fragments.Length)], random);
            var lex = Lex(text);
            if (lex.Diagnostics.Count > 0)
            {
                continue;
            }

            var expected = recognizer.Accepts(lex.Tokens);
            var error = FindSyntaxError(text);
            Assert.True(
                expected == error is null,
                $"The grammar {(expected ? "accepts" : "rejects")} this program and the parser reports '{error?.Code} {error?.Message}' at {error?.Span}:\n{text}");
            if (expected)
            {
                valid++;
            }
            else
            {
                invalid++;
            }
        }

        output.WriteLine($"{valid} valid and {invalid} invalid programs");
        Assert.True(valid > 1_000 && invalid > 10_000, $"{valid} valid and {invalid} invalid programs");
    }

    private static Recognizer CreateRecognizer() => new(Productions.Parse(Text));

    private static LexResult Lex(string text) => new VelaLexer(new SourceText(text)).Lex();

    /// <summary>The first error that says that a text does not fit the grammar. The page lists the rules left out.</summary>
    private static Diagnostic? FindSyntaxError(string text) => VelaParser.Parse(new SourceText(text)).Diagnostics.FirstOrDefault(static item =>
        item.Severity == DiagnosticSeverity.Error
        && item.Code is not ("P006" or "P014")
        && !item.Message.StartsWith("Duplicate", StringComparison.Ordinal)
        && !item.Message.StartsWith("Tuple expressions", StringComparison.Ordinal));

    /// <summary>Divides a file at its blank lines, so a damaged fragment stays small.</summary>
    private static IEnumerable<string> Split(string text) =>
        text.ReplaceLineEndings("\n").Split("\n\n").Where(static fragment => fragment.Length is > 10 and < 900);

    private static string Damage(string text, Random random)
    {
        var tokens = Lex(text).Tokens.Where(static token => token.Kind != TokenKind.EndOfFile).Select(static token => token.Text).ToList();
        for (var changes = random.Next(1, 3); changes > 0 && tokens.Count > 1; changes--)
        {
            var at = random.Next(tokens.Count);
            var other = random.Next(tokens.Count);
            switch (random.Next(5))
            {
                case 0:
                    tokens.RemoveAt(at);
                    break;
                case 1:
                    tokens.Insert(at, tokens[at]);
                    break;
                case 2:
                    (tokens[at], tokens[other]) = (tokens[other], tokens[at]);
                    break;
                case 3:
                    tokens[at] = tokens[other];
                    break;
                default:
                    tokens.Insert(at, tokens[other]);
                    break;
            }
        }

        var result = new StringBuilder();
        foreach (var token in tokens)
        {
            result.Append(token).Append(token is "\n" ? "" : " ");
        }

        return result.ToString();
    }

    private static string[] Sources() =>
    [
        .. Folders
            .SelectMany(static folder => Directory.EnumerateFiles(Path.Combine(Root, folder), "*.vela", SearchOption.AllDirectories))
            .Where(static path => !VelaParser.Parse(new SourceText(File.ReadAllText(path))).HasErrors)
            .Order(StringComparer.Ordinal)
    ];

    private static string FindRepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Vela.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new DirectoryNotFoundException("The tests run outside the repository.");
    }
}
