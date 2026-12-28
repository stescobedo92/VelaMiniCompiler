using System.Globalization;
using System.Text.RegularExpressions;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Checks the whole numbers of a loop with the overflow flag of the processor. C# reports such an overflow without saying
/// which operation failed, so each operation leaves its number in a variable, and one handler around the outermost loop
/// turns the failure into the one of Vela, with the same text and place.
/// </summary>
/// <remarks>
/// A handler costs nothing until it runs, but .NET does not expand a function that has one, so only loops have it. Code that
/// handles exceptions inside the loop, or that runs in another function, does not use the variable: its loops have their own.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // What comes before the number of an operation until its loop ends. No generated code contains it, because a literal escapes it.
    private const char OperationMark = '\u0001';

    /// <summary>The operations of the outermost loop that is being emitted, or null outside of one.</summary>
    private CheckedOperations? _checkedOperations;
    private int _checkedLoopIdentifier;

    /// <summary>The operations of a loop that can overflow.</summary>
    /// <param name="Variable">The C# variable with the number of the last operation.</param>
    private sealed record CheckedOperations(string Variable)
    {
        private readonly List<string> _failures = [];
        private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);

        /// <summary>Returns the last argument of an operation. The copies of a loop that the optimizer creates share its number.</summary>
        /// <param name="failure">The C# expression that creates the failure of the operation.</param>
        public string ArgumentOf(string failure)
        {
            if (!_numbers.TryGetValue(failure, out var number))
            {
                _failures.Add(failure);
                _numbers.Add(failure, number = _failures.Count);
            }

            return OperationMark + number.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Writes a loop with a handler for the operations in its text. The optimizer may have left some out.</summary>
        public void Write(CodeWriter writer, string loop)
        {
            var used = new SortedSet<int>();
            for (var index = loop.IndexOf(OperationMark); index >= 0; index = loop.IndexOf(OperationMark, index))
            {
                var number = 0;
                while (char.IsAsciiDigit(loop[++index]))
                {
                    number = number * 10 + loop[index] - '0';
                }

                _ = used.Add(number);
            }

            if (used.Count == 0)
            {
                writer.AppendGenerated(loop);
                return;
            }

            // Other code can throw the same exception of C#, so the variable says when no operation is running. Without other
            // code it only says which one failed, and a single operation does not need it.
            var hasOtherCode = OtherCode().IsMatch(loop);
            var needsVariable = hasOtherCode || used.Count > 1;
            if (needsVariable)
            {
                writer.WriteLine($"int {Variable} = 0;");
            }

            writer.WriteLine("try");
            writer.WriteLine("{");
            writer.AppendGenerated(loop.Replace(OperationMark.ToString(), hasOtherCode ? $"ref {Variable}, " : needsVariable ? $"{Variable} = " : string.Empty, StringComparison.Ordinal));
            writer.WriteLine("}");
            writer.WriteLine($"catch (OverflowException){(hasOtherCode ? $" when ({Variable} != 0)" : string.Empty)}");
            writer.WriteLine("{");
            writer.WriteLine(used.Count == 1
                ? $"    throw {_failures[used.Min - 1]};"
                : $"    throw {Variable} switch {{ {string.Join(", ", used.Select(number => $"{(number == used.Max ? "_" : number.ToString(CultureInfo.InvariantCulture))} => {_failures[number - 1]}"))} }};");
            writer.WriteLine("}");
        }
    }

    /// <summary>
    /// Finds code that could throw <see cref="OverflowException"/> in a loop. It accepts the functions of the runtime that never
    /// do, conversions between numbers of the processor and loops over arrays. Anything that it does not know counts, even in a
    /// text: the loop is only slower.
    /// </summary>
    [GeneratedRegex("""
        (?<![\w.@])
        (?!
            (?:if|for|foreach|in|while|switch|return|when|throw|is|and|or|not)\ \(
            | Vela(?:Checked|Numeric|Elements|Replay|Loops)\.\w+(?:<[^()]*>)?\(
            | __velaReplay\d+\(
            | System\.Runtime\.CompilerServices\.MethodImpl\(
        )
        [\w.@]+(?:<[^()]*>)?\s*\(
        | \)[^();]*>\(
        | (?<!\((?:int|long|uint|ulong|float|double))\)\(
        | \b(?:new|decimal|default)\b
        | \bforeach\b(?!\ \(var\ [\w@]+\ in\ (?:__velaItems\d+|\([\w.@]+\)\.Storage)\))
        | =>
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex OtherCode();

    /// <summary>
    /// Emits a loop, with a handler for its operations if it is not inside another one that has it. The loops of a function that
    /// can wait do not have it, because C# keeps their variables in an object.
    /// </summary>
    private void EmitCheckedLoop(Action emit)
    {
        if (!_optimize || _semantic is not null || _checkedOperations is not null || _isEmittingAsyncFunction)
        {
            emit();
            return;
        }

        var operations = new CheckedOperations("__velaOperation" + _checkedLoopIdentifier++.ToString(CultureInfo.InvariantCulture));
        var start = _writer.Length;
        _checkedOperations = operations;
        try
        {
            emit();
        }
        finally
        {
            _checkedOperations = null;
        }

        var loop = _writer.Since(start);
        _writer.Truncate(start);
        operations.Write(_writer, loop);
    }

    /// <summary>Returns an operation that uses the flag of the processor, or null outside of a loop with a handler.</summary>
    private string? CheckedOperation(TokenKind operation, string method, VelaType type, ExpressionResult left, ExpressionResult right, string location)
    {
        var name = operation switch
        {
            TokenKind.Plus => "addition",
            TokenKind.Minus => "subtraction",
            TokenKind.Star => "multiplication",
            _ => null
        };
        return name is null || _checkedOperations is not { } operations
            ? null
            : $"VelaChecked.{method}({left.Code}, {right.Code}, {operations.ArgumentOf($"new VelaOverflowException({QuoteString($"{type.Name} {name}")}, {location})")})";
    }
}
