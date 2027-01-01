using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Creates the text of an interpolated string without the buffer that .NET takes from a pool each time, when the parts of the
/// text say that it is not necessary. The text, the order of the values and their failures are the same.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const string InvariantCulture = "global::System.Globalization.CultureInfo.InvariantCulture";

    // The longest texts that have a form of their own. string.Concat does not need an array for the parts of these.
    private const int MaximumJoinedParts = 4;

    /// <summary>Creates the text of an interpolated string in the shortest way for its parts.</summary>
    /// <param name="interpolated">The interpolated string.</param>
    /// <param name="holes">The values, in order.</param>
    /// <param name="content">The interpolated string of C#, without its quotes.</param>
    private ExpressionResult InterpolatedText(InterpolatedStringExpressionSyntax interpolated, ExpressionResult[] holes, string content)
    {
        var general = $"string.Create({InvariantCulture}, $\"{content}\")";
        if (!_optimize)
        {
            return new ExpressionResult(VelaType.Text, general);
        }

        var parts = new List<string>();
        var numbers = new List<int>();
        for (var index = 0; index < interpolated.TextTokens.Count; index++)
        {
            if (interpolated.TextTokens[index].Value is string { Length: > 0 } text)
            {
                parts.Add(QuoteString(text));
            }

            if (index >= holes.Length)
            {
                continue;
            }

            var (type, code) = (holes[index].Type, $"({SeparateText(holes[index])})");
            if (type.IsNumeric)
            {
                numbers.Add(parts.Count);
                code = HoleCode(holes[index]);
            }
            else if (type.IsSameAs(VelaType.Bool))
            {
                code += ".ToString()";
            }
            else if (!type.IsSameAs(VelaType.Text))
            {
                return Create(general);
            }

            parts.Add(code);
        }

        var all = string.Join(", ", parts);
        return Create((numbers, parts.Count) switch
        {
            // A text can be without a value, which has no characters.
            ([], 1) => $"({all} ?? string.Empty)",
            ([], <= MaximumJoinedParts) => $"string.Concat({all})",
            ([0], 1) when holes[0].Type.Name is "Decimal" or "Double" => $"VelaNumberText.Of({holes[0].Code})",
            ([0], 1) => $"{all}.ToString({InvariantCulture})",
            ([_], <= MaximumJoinedParts) or ([0, 2], 3) or ([1, 3], 4) => $"VelaNumberText.Join({all})",
            _ => general
        });

        ExpressionResult Create(string text) => new(VelaType.Text, text) { Line = $"$\"{content}\"" };
    }

    /// <summary>Returns the code of a value inside an interpolated string.</summary>
    /// <remarks>The parentheses keep ':' and '?' in the value from being read as a format specifier.</remarks>
    private string HoleCode(ExpressionResult hole) => _optimize && hole.Type.IsSameAs(VelaType.Double) ? $"new VelaReal({hole.Code})" : $"({hole.Code})";
}
