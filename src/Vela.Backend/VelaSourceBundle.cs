using System.Text;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>One Vela source document participating in a source-linked compilation.</summary>
public sealed record VelaSourceDocument
{
    /// <summary>Validates the source document supplied to a bundle.</summary>
    public VelaSourceDocument(SourceText source, string? packageName = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        PackageName = packageName;
    }

    /// <summary>Gets the physical Vela source document.</summary>
    public SourceText Source { get; }

    /// <summary>Gets the package that contributes this document, when it is a source library.</summary>
    public string? PackageName { get; }
}

/// <summary>Maps a compiler-only concatenation back to the original Vela source documents.</summary>
public sealed class VelaSourceBundle
{
    private readonly IReadOnlyList<Segment> _segments;

    private VelaSourceBundle(SourceText combinedSource, IReadOnlyList<Segment> segments, IReadOnlySet<string> sourcePackages)
    {
        CombinedSource = combinedSource;
        _segments = segments;
        SourcePackages = sourcePackages;
    }

    /// <summary>Gets the internal concatenated source consumed by the parser and emitter.</summary>
    public SourceText CombinedSource { get; }

    /// <summary>Gets the path of each document as the emitter sees it.</summary>
    internal IEnumerable<string> FilePaths => _segments.Select(static segment => segment.Source.FilePath).Distinct(StringComparer.Ordinal);

    /// <summary>Gets the package names that are linked directly as Vela source.</summary>
    public IReadOnlySet<string> SourcePackages { get; }

    /// <summary>Creates a deterministic bundle in dependency order followed by the application source.</summary>
    public static VelaSourceBundle Create(IReadOnlyList<VelaSourceDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        if (documents.Count == 0)
        {
            throw new ArgumentException("A Vela source bundle requires at least one document.", nameof(documents));
        }

        var builder = new StringBuilder();
        var segments = new List<Segment>(documents.Count);
        var sourcePackages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            var filePath = document.Source.FilePath.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
            builder.Append("// <vela-source: ").Append(filePath).AppendLine(">");
            var start = builder.Length;
            builder.Append(document.Source.Text);
            segments.Add(new Segment(start, document.Source, document.PackageName));
            if (!string.IsNullOrWhiteSpace(document.PackageName))
            {
                sourcePackages.Add(document.PackageName);
            }

            if (document.Source.Text.Length == 0 || document.Source.Text[^1] != '\n')
            {
                builder.AppendLine();
            }
        }

        var combined = new SourceText(builder.ToString(), documents[^1].Source.FilePath);
        return new VelaSourceBundle(combined, segments, sourcePackages);
    }

    internal ParseResult Parse(VelaSyntaxCache? cache)
    {
        var results = new ParseResult[_segments.Count];
        var next = cache is null ? null : new VelaSyntaxCache();
        var (memberCount, tokenCount, triviaCount) = (0, 1, 0);
        for (var index = 0; index < results.Length; index++)
        {
            var segment = _segments[index];
            var result = cache?.Find(segment.Source, segment.Start, segment.PackageName)
                ?? VelaParser.ParseDocument(CombinedSource, segment.Source, segment.Start);
            next?.Remember(segment.Source, segment.Start, segment.PackageName, result);
            results[index] = result;
            memberCount += result.Root.Members.Count;
            tokenCount += result.Lex!.Tokens.Count - 1;
            triviaCount += result.Lex.Trivia.Count;
        }

        // Large programs have millions of tokens, so these lists are created at their final size.
        var members = new List<StatementSyntax>(memberCount);
        var diagnostics = new List<Diagnostic>();
        var tokens = new List<SyntaxToken>(tokenCount);
        var lexDiagnostics = new List<Diagnostic>();
        var trivia = new List<SyntaxTrivia>(triviaCount);
        foreach (var result in results)
        {
            var lex = result.Lex!;
            members.AddRange(result.Root.Members);
            diagnostics.AddRange(result.Diagnostics);
            for (var index = 0; index < lex.Tokens.Count - 1; index++)
            {
                tokens.Add(lex.Tokens[index]);
            }

            lexDiagnostics.AddRange(lex.Diagnostics);
            trivia.AddRange(lex.Trivia);
        }

        cache?.ReplaceSyntax(next!);
        var end = new SyntaxToken(TokenKind.EndOfFile, new TextSpan(CombinedSource.Length, 0), string.Empty);
        tokens.Add(end);
        var root = new CompilationUnitSyntax(members, end)
        {
            Depth = results.Max(static result => result.Root.Depth),
            DefaultLevels = results.Sum(static result => result.Root.DefaultLevels)
        };
        return new ParseResult(root, diagnostics, new LexResult(tokens, lexDiagnostics, trivia));
    }

    /// <summary>Gets the offset where the first document owned by the root package starts.</summary>
    internal int ApplicationStart => _segments.FirstOrDefault(static segment => segment.PackageName is null)?.Start ?? CombinedSource.Length;

    /// <summary>Resolves an internal span to its original document location.</summary>
    public TextLocation GetLocation(TextSpan span)
    {
        var mapped = GetMappedSpan(span);
        return mapped.Source.GetLocation(mapped.Span);
    }

    /// <summary>Maps a diagnostic to the source document that owns its span.</summary>
    public VelaMappedDiagnostic MapDiagnostic(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var mapped = GetMappedSpan(diagnostic.Span);
        return new VelaMappedDiagnostic(mapped.Source, diagnostic with { Span = mapped.Span });
    }

    internal string? GetPackage(TextSpan span) => FindSegment(span.Start)?.PackageName;

    /// <summary>Maps a physical source offset to this compilation's coordinates.</summary>
    public int GetOffset(string file, int offset)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var segment = _segments.FirstOrDefault(s => s.Source.FilePath.Equals(file, comparison));
        return segment is not null && offset >= 0 && offset <= segment.Source.Length ? segment.Start + offset : -1;
    }

    /// <summary>Returns the original document and file-relative span of a symbol or reference.</summary>
    public MappedSpan GetMappedSpan(TextSpan span)
    {
        if (FindSegment(span.Start) is not { } segment)
        {
            return new MappedSpan(CombinedSource, span);
        }

        var localStart = span.Start - segment.Start;
        return new MappedSpan(segment.Source, new TextSpan(localStart, Math.Min(span.Length, segment.Source.Length - localStart)));
    }

    private Segment? FindSegment(int position)
    {
        var low = 0;
        var high = _segments.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var segment = _segments[middle];
            if (position < segment.Start)
            {
                high = middle - 1;
                continue;
            }

            if (position > segment.Start + segment.Source.Length)
            {
                low = middle + 1;
                continue;
            }

            return segment;
        }

        return null;
    }

    private sealed record Segment(int Start, SourceText Source, string? PackageName);

    public sealed record MappedSpan(SourceText Source, TextSpan Span);
}

/// <summary>Pairs a diagnostic with the original Vela document used for rendering it.</summary>
public sealed record VelaMappedDiagnostic(SourceText Source, Diagnostic Diagnostic);
