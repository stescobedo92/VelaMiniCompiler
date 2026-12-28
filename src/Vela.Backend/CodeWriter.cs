using System.Text;

namespace Vela.Backend;

internal sealed class CodeWriter
{
    private readonly StringBuilder _builder = new();
    private int _indentation;

    public void WriteLine(string? value = null)
    {
        if (value is not null)
        {
            _builder.Append(' ', _indentation * 4);
            _builder.Append(value);
        }

        _builder.AppendLine();
    }

    public int Length => _builder.Length;

    public string Since(int start) => _builder.ToString(start, _builder.Length - start);

    /// <summary>Removes everything written since <paramref name="start"/>.</summary>
    public void Truncate(int start) => _builder.Length = start;

    /// <summary>Writes text before the one that starts at <paramref name="position"/>.</summary>
    public void Insert(int position, string text) => _builder.Insert(position, text);

    /// <summary>Writes a line before the one that starts at <paramref name="position"/>.</summary>
    public void InsertLine(int position, string value) => _builder.Insert(position, new string(' ', _indentation * 4) + value + Environment.NewLine);

    public void AppendGenerated(ReadOnlySpan<char> text) => _builder.Append(text);

    /// <summary>Maps the next line to a source line, in the file of the previous directive when <paramref name="path"/> is null.</summary>
    public void WriteLineDirective(int line, string? path)
    {
        _builder.Append(' ', _indentation * 4).Append("#line ").Append(line);
        if (path is not null)
        {
            _builder.Append(" \"");
            foreach (var character in path)
            {
                // The name has no escapes: C# reads it as it is, up to the next quote or the end of the line. No control
                // character is kept, because the messages of the build also show the name.
                _builder.Append(character is '"' or '\u2028' or '\u2029' || char.IsControl(character) ? '\uFFFD' : character);
            }

            _builder.Append('"');
        }

        _builder.AppendLine();
    }

    public void Indent() => _indentation++;

    public void Unindent()
    {
        if (_indentation == 0)
        {
            throw new InvalidOperationException("Cannot unindent a writer that is already at the root level.");
        }

        _indentation--;
    }

    public override string ToString() => _builder.ToString();
}
