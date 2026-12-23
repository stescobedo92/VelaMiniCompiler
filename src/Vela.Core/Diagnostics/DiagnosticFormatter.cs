using Vela.Core.Source;

namespace Vela.Core.Diagnostics;

/// <summary>Renders structured diagnostics in a stable command-line format.</summary>
public static class DiagnosticFormatter
{
    public static string Format(SourceText source, Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(diagnostic);

        var location = source.GetLocation(diagnostic.Span);
        var excerpt = SourceExcerpt.Create(source, diagnostic.Span);
        var marker = new string(' ', excerpt.Column) + new string('^', excerpt.Length);
        var prefix = diagnostic.Severity == DiagnosticSeverity.Error ? "error" : "warning";
        var result = $"{prefix} {diagnostic.Code}: {diagnostic.Message} at {location.FilePath}:{location.Line}:{location.Column}{Environment.NewLine}" +
                     $"  |{Environment.NewLine}" +
                     $"{location.Line,2} | {excerpt.Text}{Environment.NewLine}" +
                     $"  | {marker}";

        return diagnostic.Help is null
            ? result
            : result + Environment.NewLine + $"  = help: {diagnostic.Help}";
    }
}
