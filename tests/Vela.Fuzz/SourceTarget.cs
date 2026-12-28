using System.Text;
using Vela.Core.Formatting;
using Vela.Core.Source;

namespace Vela.Fuzz;

/// <summary>Lexer, parser and formatter over a source file.</summary>
internal sealed class SourceTarget : FuzzTarget
{
    public override void Run(ReadOnlySpan<byte> data)
    {
        var text = Encoding.UTF8.GetString(data);

        // The formatter parses the text first and leaves a file with syntax errors alone.
        var formatted = VelaFormatter.FormatWithDiagnostics(new SourceText(text));
        if (formatted.HasErrors)
        {
            Require(formatted.Text == text, "the formatter changed a file that does not parse");
            return;
        }

        var again = VelaFormatter.FormatWithDiagnostics(new SourceText(formatted.Text));
        Require(!again.HasErrors, "the formatted text does not parse");
        Require(again.Text == formatted.Text, "formatting twice gives a different text");
    }

    public override IEnumerable<byte[]> Seeds(string repository) => Files(repository, "*.vela", maximumBytes: 8 * 1024);
}
