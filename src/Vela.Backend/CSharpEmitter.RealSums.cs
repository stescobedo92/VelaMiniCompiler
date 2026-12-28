using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Tests the operations of a loop such as <c>for shape in shapes { total += shape.area(scale); }</c> once for each batch of
/// iterations. A sum that is infinite or NaN stays so, whatever is added later, so the last sum of a batch shows a failure of any
/// of them. What a sum would hide, such as a divisor, goes to another one that has only zeros while nothing fails.
/// </summary>
/// <remarks>
/// The loop can do nothing but compute numbers and keep them in local variables, which change when the batch is right. If it is
/// not, the normal loop repeats the batch and reports the failure in its place. It also does the few iterations that are left.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // The batch whose statements are being written. They test nothing, because its end does it.
    private RealBatch? _realBatch;

    /// <summary>A variable that a batch changes in place of the one of the program.</summary>
    /// <param name="IsOnce">Whether only one statement changes it.</param>
    private readonly record struct SumVariable(VariableSymbol Variable, bool IsOnce);

    /// <summary>The iterations of a loop that share a test.</summary>
    /// <param name="Hidden">The C# variable with what no sum shows.</param>
    private sealed record RealBatch(string Hidden, SumVariable[] Numbers)
    {
        /// <summary>Gets or sets how many statements only compute numbers.</summary>
        public int Statements { get; set; }

        /// <summary>Gets the C# variables that the end of the batch tests.</summary>
        public HashSet<string> Tests { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Returns the version with batches of a loop over a collection, or null if it does something else.</summary>
    /// <param name="scope">The scope with the variable of the loop.</param>
    /// <param name="normalLoop">The loop without this optimization, which does the elements that are left.</param>
    private string? RealSumOver(HirFor loop, ExpressionResult collection, Scope scope, VelaType returnType, string normalLoop)
    {
        // A list that has its elements in another one, or in local storage, does not give them as a span of its own.
        if (loop.Syntax.IsDestructuring || collection.Place != ListPlace.Own || collection.IsSpan || collection.Type is not { Name: "Array" or "List", TypeArguments: [var element] }
            || (collection.Type.Name == "Array" && PlainElement(collection.Type) is null) || !scope.TryLookup(loop.Syntax.Identifier.Text, out var variable))
        {
            return null;
        }

        var identifier = _rangeIdentifier.ToString(CultureInfo.InvariantCulture);
        var (items, done, next) = ("__velaSummed" + identifier, "__velaDone" + identifier, "__velaNext" + identifier);
        if (RealBatchText(loop, scope, returnType, identifier, done, next, items + ".Length", $"foreach (var {variable.CSharpCode} in {items}[{done}..{next}])") is not { } batches)
        {
            return null;
        }

        _rangeIdentifier++;
        var start = _writer.Length;
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"ReadOnlySpan<{CSharpType(element)}> {items} = {collection.Items ?? $"({collection.Code}).Items"};");

        // With this test around the batches, .NET leaves a short loop as fast as it was.
        _writer.WriteLine($"if (VelaBatch.IsLongSum({items}.Length))");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"int {done} = 0;");
        _writer.AppendGenerated(batches);
        _writer.WriteLine($"{items} = {items}[{done}..];");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.WriteLine($"foreach (var {variable.CSharpCode} in {items})");
        _writer.AppendGenerated(normalLoop.AsSpan(normalLoop.IndexOf('\n', StringComparison.Ordinal) + 1));
        _writer.Unindent();
        _writer.WriteLine("}");
        var text = _writer.Since(start);
        _writer.Truncate(start);
        return text;
    }

    /// <summary>Returns the batches of a loop, or null if it does something else than computing real numbers.</summary>
    /// <param name="done">The C# variable with the number of elements that the batches did.</param>
    /// <param name="next">The C# variable with the end of a batch.</param>
    /// <param name="count">The C# code of the number of elements.</param>
    /// <param name="header">The line that starts the loop of a batch.</param>
    private string? RealBatchText(HirFor loop, Scope scope, VelaType returnType, string identifier, string done, string next, string count, string header)
    {
        if (!_optimize || _semantic is not null || _hasClosures || _isInBatch || _keptLoop is not null || _options.Profile || _diagnostics.HasErrors
            || ChangedNumbers(loop.Body, scope) is not { } changed)
        {
            return null;
        }

        // .NET keeps a variable that only the batch uses in a register. The one of the program changes when the batch is right.
        var names = new Scope(scope);
        var numbers = changed.Select((number, index) => (number.Variable, Number: new SumVariable(
            new VariableSymbol(number.Variable.Type, true, $"__velaTotal{identifier}_{index.ToString(CultureInfo.InvariantCulture)}") { Name = number.Variable.Name, Kind = BindingKind.Local },
            number.IsOnce))).ToArray();
        foreach (var (variable, number) in numbers)
        {
            _ = names.TryAdd(variable.Name, number.Variable);
        }

        var batch = _realBatch = new RealBatch("__velaHidden" + identifier, [.. numbers.Select(static number => number.Number)]);
        var start = _writer.Length;
        for (var level = 0; level < 4; level++)
        {
            _writer.Indent();
        }

        try
        {
            if (Attempt<object>(() => EmitBlock(loop.Body, names, returnType, isTailBlock: false) ? null : batch) is null
                || batch.Statements != loop.Body.Statements.Count || batch.Tests.Count == 0)
            {
                return null;
            }

            var body = _writer.Since(start);
            _writer.Truncate(start);
            _writer.Unindent();
            _writer.Unindent();
            _writer.WriteLine($"while (VelaBatch.EndOfSum({done}, {count}) is > 0 and var {next})");
            _writer.WriteLine("{");
            _writer.Indent();
            foreach (var (variable, number) in numbers)
            {
                _writer.WriteLine($"{CSharpType(variable.Type)} {number.Variable.CSharpCode} = {variable.CSharpCode};");
            }

            if (batch.Tests.Contains(batch.Hidden))
            {
                _writer.WriteLine($"double {batch.Hidden} = 0;");
            }

            _writer.WriteLine(header);
            _writer.WriteLine("{");
            _writer.AppendGenerated(body);
            _writer.WriteLine("}");
            _writer.WriteLine();
            _writer.WriteLine($"if ({string.Join(" || ", batch.Tests.Select(static test => $"!VelaNumeric.IsFinite({test})"))})");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine("break;");
            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine();
            foreach (var (variable, number) in numbers)
            {
                _writer.WriteLine($"{variable.CSharpCode} = {number.Variable.CSharpCode};");
            }

            _writer.WriteLine($"{done} = {next};");
            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.Indent();
            _writer.Indent();
            return _writer.Since(start);
        }
        finally
        {
            for (var level = 0; level < 4; level++)
            {
                _writer.Unindent();
            }

            _realBatch = null;
            _writer.Truncate(start);
        }
    }

    /// <summary>
    /// Returns the variables that a loop changes, and whether only one statement does it, or null if the loop has other
    /// statements than declarations and assignments to local variables with real numbers.
    /// </summary>
    private List<(VariableSymbol Variable, bool IsOnce)>? ChangedNumbers(BlockSyntax body, Scope scope)
    {
        var changed = new List<(VariableSymbol Variable, bool IsOnce)>();
        foreach (var statement in body.Statements)
        {
            var value = statement switch
            {
                LetStatementSyntax let => let.Initializer,
                ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax } assignment } => assignment.Value,
                _ => null
            };
            if (value is null || !OperationTree.Walk(value).All(IsPartOfSum))
            {
                return null;
            }

            if (statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax target } })
            {
                if (!scope.TryLookup(target.Identifier.Text, out var variable) || variable is not { Mutable: true, Kind: BindingKind.Local } || !IsReal(variable.Type)
                    || body.Statements.Any(other => other is LetStatementSyntax let && let.Identifier.Text == target.Identifier.Text))
                {
                    return null;
                }

                var known = changed.FindIndex(number => ReferenceEquals(number.Variable, variable));
                if (known < 0)
                {
                    changed.Add((variable, true));
                }
                else
                {
                    changed[known] = (variable, false);
                }
            }
        }

        return changed.Count == 0 ? null : changed;
    }

    /// <summary>Whether writing an expression again changes nothing in the rest of the program, as writing a lambda would.</summary>
    private bool IsPartOfSum(SyntaxNode node) => node switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax or MemberAccessExpressionSyntax or IndexExpressionSyntax or ParenthesizedExpressionSyntax
            or UnaryExpressionSyntax or BinaryExpressionSyntax or CallArgumentSyntax => true,
        CallExpressionSyntax call => call.Callee is MemberAccessExpressionSyntax || IsPlainFunction(call),
        _ => false
    };

    /// <summary>Keeps the tests of a group for the end of the batch.</summary>
    private void KeepTests(RealBatch batch, ArithmeticGroup group)
    {
        foreach (var (code, _, carries) in group.Tests)
        {
            // Only a variable that every iteration computes from its own value still shows the failure at the end.
            var name = batch.Numbers.FirstOrDefault(number => number.IsOnce && group.Locals.GetValueOrDefault(number.Variable) == code && carries.Contains(number.Variable.CSharpCode)).Variable?.CSharpCode;
            _ = batch.Tests.Add(name ?? batch.Hidden);
            if (name is null)
            {
                _writer.WriteLine($"{batch.Hidden} += {code} * 0d;");
            }
        }
    }
}
