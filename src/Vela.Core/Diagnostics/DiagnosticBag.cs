using Vela.Core.Source;

namespace Vela.Core.Diagnostics;

/// <summary>Collects independent diagnostics so the compiler can report more than one error.</summary>
public sealed class DiagnosticBag
{
    private readonly List<Diagnostic> _items = [];
    private int _errorCount;

    public IReadOnlyList<Diagnostic> Items => _items;

    public bool HasErrors => _errorCount > 0;

    public void ReportError(string code, TextSpan span, string message, string? help = null) =>
        Add(new Diagnostic(code, DiagnosticSeverity.Error, span, message, help));

    public void ReportWarning(string code, TextSpan span, string message, string? help = null) =>
        Add(new Diagnostic(code, DiagnosticSeverity.Warning, span, message, help));

    public void AddRange(IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Add(diagnostic);
        }
    }

    private void Add(Diagnostic diagnostic)
    {
        _items.Add(diagnostic);
        if (diagnostic.Severity == DiagnosticSeverity.Error)
        {
            _errorCount++;
        }
    }
}
