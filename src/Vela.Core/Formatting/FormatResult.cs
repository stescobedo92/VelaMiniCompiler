using Vela.Core.Diagnostics;

namespace Vela.Core.Formatting;

/// <summary>The outcome of formatting one Vela source file.</summary>
public sealed class FormatResult
{
    internal FormatResult(string text, bool isChanged, IReadOnlyList<Diagnostic> errors)
    {
        Text = text;
        IsChanged = isChanged;
        Errors = errors;
    }

    /// <summary>
    /// Gets the formatted source, or the original source unchanged when <see cref="HasErrors"/> is true.
    /// </summary>
    public string Text { get; }

    /// <summary>Gets whether <see cref="Text"/> differs from the original source.</summary>
    public bool IsChanged { get; }

    /// <summary>
    /// Gets the lexical and syntax errors that prevented formatting. Empty when the file was formatted.
    /// </summary>
    public IReadOnlyList<Diagnostic> Errors { get; }

    /// <summary>Gets whether syntax errors prevented formatting; <see cref="Text"/> is then the original source.</summary>
    public bool HasErrors => Errors.Count > 0;

    /// <summary>Gets whether the file parsed and already matches the formatter's output.</summary>
    public bool IsFormatted => !HasErrors && !IsChanged;
}
