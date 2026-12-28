using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vela.Backend;

/// <summary>
/// Checks the products of a loop with the overflow flag of the processor. C# reports such an overflow without saying which
/// product failed, so each one leaves its number in a variable, and a handler around the loop turns the failure into the one of
/// Vela, with the same text and place.
/// </summary>
/// <remarks>
/// Only products use it: the flag costs less than any other test of a product, but a sum has a test that costs less than
/// writing a number. A handler goes around the largest loop whose code cannot throw the exception of C# in another way, such as
/// in a call. .NET does not expand a function that has a handler, so a product outside of a loop keeps its own test.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    /// <summary>The products of the outermost loop that is being emitted, or null outside of one.</summary>
    private CheckedProducts? _checkedProducts;
    private int _checkedLoopIdentifier;

    /// <summary>
    /// The products of an outermost loop. Until it ends, each one has a mark with its number, and so do the ends of the loops
    /// inside it that can have a handler.
    /// </summary>
    /// <param name="nextVariable">Returns the name of another variable.</param>
    private sealed class CheckedProducts(Func<string> nextVariable)
    {
        // No generated code contains these characters, because a literal escapes them.
        private const char NumberMark = '\u0001';
        private const char LoopStart = '\u0002';
        private const char LoopEnd = '\u0003';

        // .NET takes much longer to compile a function with thousands of them.
        private const int MaximumProducts = 200;

        private readonly List<string> _failures = [];
        private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);

        /// <summary>Returns the mark of a product, before its first operand. The copies of a loop that the optimizer creates share it.</summary>
        /// <param name="failure">The C# expression that creates the failure of the product.</param>
        public string MarkOf(string failure)
        {
            if (!_numbers.TryGetValue(failure, out var number))
            {
                _failures.Add(failure);
                _numbers.Add(failure, number = _failures.Count);
            }

            return $"{NumberMark}{number.ToString(CultureInfo.InvariantCulture)}{NumberMark}";
        }

        /// <summary>Returns the code of a loop that has just been emitted.</summary>
        /// <param name="loop">The loop, with the marks of its products and of the loops inside it.</param>
        /// <param name="isOutermost">Whether no other loop will decide about its marks.</param>
        public string Finish(string loop, bool isOutermost)
        {
            if (!loop.Contains(NumberMark, StringComparison.Ordinal))
            {
                return loop;
            }

            if (!OtherCode().IsMatch(loop) && ProductMark().Count(loop) <= MaximumProducts)
            {
                loop = LoopEnds().Replace(loop, string.Empty);
                return isOutermost ? WithHandler(loop) : LoopStart + loop + LoopEnd;
            }

            var code = new StringBuilder(loop.Length);
            var position = 0;
            for (var start = loop.IndexOf(LoopStart); start >= 0; start = loop.IndexOf(LoopStart, position))
            {
                var end = loop.IndexOf(LoopEnd, start);
                _ = code.Append(ProductMark().Replace(loop[position..start], string.Empty)).Append(WithHandler(loop[(start + 1)..end]));
                position = end + 1;
            }

            return code.Append(ProductMark().Replace(loop[position..], string.Empty)).ToString();
        }

        private string WithHandler(string loop)
        {
            var variable = nextVariable();
            var used = new SortedSet<int>();
            loop = ProductMark().Replace(loop, mark =>
            {
                _ = used.Add(int.Parse(mark.Groups[1].ValueSpan, CultureInfo.InvariantCulture));
                return $"{mark.Groups[1].ValueSpan}, ref {variable}, ";
            });
            if (used.Count == 0)
            {
                return loop;
            }

            var failures = used.Select(number => (Pattern: number == used.Max ? "_" : number.ToString(CultureInfo.InvariantCulture), Failure: _failures[number - 1]));
            var writer = new CodeWriter();
            writer.WriteLine($"int {variable} = 0;");
            writer.WriteLine("try");
            writer.WriteLine("{");
            writer.AppendGenerated(loop);
            writer.WriteLine("}");
            writer.WriteLine("catch (global::System.OverflowException)");
            writer.WriteLine("{");
            writer.WriteLine($"    throw {variable} switch {{ {string.Join(", ", failures.Select(static item => $"{item.Pattern} => {item.Failure}"))} }};");
            writer.WriteLine("}");
            return writer.ToString();
        }
    }

    [GeneratedRegex("\u0001([0-9]+)\u0001")]
    private static partial Regex ProductMark();

    [GeneratedRegex("[\u0002\u0003]")]
    private static partial Regex LoopEnds();

    /// <summary>
    /// Finds code in a loop that could throw <see cref="OverflowException"/>, or run between a failure and the handler. It accepts
    /// the functions of the runtime that never do, conversions between numbers of the processor and loops over arrays. Anything
    /// that it does not know counts, even in a text: the loop is only slower.
    /// </summary>
    [GeneratedRegex("""
        (?<![\w.@])
        (?!
            (?:if|for|foreach|in|while|switch|return|when|throw|is|and|or|not)\ \(
            | Vela(?:Numeric|Elements|Replay|Loops)\.\w+\(
            | __velaReplay\d+\(
            | System\.Runtime\.CompilerServices\.MethodImpl\(
        )
        [\w.@]+\s?\(
        | [>\]]\(
        | (?<!\((?:int|long|uint|ulong|float|double))\)\(
        | \b(?:new|decimal|default|catch|finally|await)\b
        | \bforeach\b(?!\ \(var\ [\w@]+\ in\ (?:__velaItems\d+|\([\w.@]+\)\.Storage)\))
        | =>
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    internal static partial Regex OtherCode();

    /// <summary>Emits a loop, with handlers for its products.</summary>
    private void EmitCheckedLoop(Action emit)
    {
        if (!_optimize || _semantic is not null)
        {
            emit();
            return;
        }

        var outer = _checkedProducts;
        var products = outer ?? new CheckedProducts(() => "__velaProduct" + _checkedLoopIdentifier++.ToString(CultureInfo.InvariantCulture));
        var start = _writer.Length;
        _checkedProducts = products;
        try
        {
            emit();
        }
        finally
        {
            _checkedProducts = outer;
        }

        var loop = _writer.Since(start);
        _writer.Truncate(start);
        _writer.AppendGenerated(products.Finish(loop, isOutermost: outer is null));
    }

    /// <summary>Returns what goes before the first operand of a product, which depends on the loop that it is in.</summary>
    private string? MarkOfProduct(VelaType type, string location) =>
        _checkedProducts?.MarkOf($"new global::Vela.Runtime.VelaOverflowException({QuoteString(type.Name + " multiplication")}, {location})");
}
