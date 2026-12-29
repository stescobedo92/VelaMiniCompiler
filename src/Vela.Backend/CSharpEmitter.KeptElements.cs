using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop whose iterations share elements, such as <c>row[j]</c> and <c>row[j - 1]</c>, with variables for them, and
/// chooses the smaller or the larger of two numbers without a jump. The processor cannot guess a choice that depends on
/// the data, and each wrong guess costs as much as the rest of a short iteration.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private KeptLoop? _keptLoop;

    // Whether the value being emitted goes to a variable from outside the current loop.
    private bool _assignsOuterVariable;

    /// <summary>A loop that is written with variables for its elements.</summary>
    private sealed class KeptLoop(KeptElements elements)
    {
        public KeptElements Elements { get; } = elements;

        public Dictionary<KeptElement, string> Names { get; } = [];

        public Dictionary<FixedElement, string> FixedNames { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets or sets whether the loop does something that the variables do not allow.</summary>
        public bool IsAbandoned { get; set; }
    }

    /// <summary>
    /// Returns a version of a loop for arrays that are different objects and have the elements that the first iteration
    /// needs, or null when the loop has nothing to keep. The normal loop does the rest and reports those failures.
    /// </summary>
    /// <param name="first">The C# variable with the first value of the loop.</param>
    /// <param name="condition">Whether the loop has iterations.</param>
    /// <param name="header">The line that starts the loop.</param>
    /// <param name="binding">The line that declares the loop variable.</param>
    /// <param name="variable">The loop variable.</param>
    /// <param name="linear">The indexes that the program can also test before the loop, or null when there is none.</param>
    private string? KeptLoopText(HirFor loop, Scope scope, VelaType returnType, string identifier, string first, string condition, string header, string binding, VariableSymbol variable, LinearLoop? linear)
    {
        if (_semantic is not null || _keptLoop is not null
            || KeptElements.Of(loop.Body, loop.Syntax.Identifier.Text, name => ItemsOf(name, scope) is not null, IsPlainArithmetic) is not { } elements)
        {
            return null;
        }

        var kept = new KeptLoop(elements);
        string Name() => $"__velaKept{identifier}_{(kept.Names.Count + kept.FixedNames.Count).ToString(CultureInfo.InvariantCulture)}";
        var conditions = new List<string> { condition };
        var declarations = new List<string>();
        var wasRecording = Intermediate.IsRecording;
        var start = _writer.Length;
        var diagnostics = _diagnostics.Items.Count;
        Intermediate.IsRecording = false;
        try
        {
            foreach (var element in elements.Carried)
            {
                var (items, type) = ItemsOf(element.Array, scope)!.Value;
                var place = $"(long){first} + ({element.Offset.ToString(CultureInfo.InvariantCulture)})";
                kept.Names[element] = Name();
                conditions.Add($"(ulong)({place}) < (ulong){items}.Length");
                declarations.Add($"{CSharpType(type)} {kept.Names[element]} = {items}[{place}];");
            }

            foreach (var element in elements.Elements)
            {
                if (!kept.Names.ContainsKey(element))
                {
                    kept.Names[element] = Name();
                    declarations.Add($"{CSharpType(ItemsOf(element.Array, scope)!.Value.Type)} {kept.Names[element]} = 0;");
                }
            }

            foreach (var element in elements.Fixed)
            {
                // An index that can fail does it in the normal place.
                if (ElementIndex(EmitExpression(element.Index, scope)) is { } place)
                {
                    var (items, type) = ItemsOf(element.Array, scope)!.Value;
                    kept.FixedNames[element] = Name();
                    conditions.Add($"(ulong)(long)({place}) < (ulong){items}.Length");
                    declarations.Add($"{CSharpType(type)} {kept.FixedNames[element]} = {items}[(long)({place})];");
                }
            }

            conditions.AddRange(DifferentArrays(kept, scope));
            if (linear is not null)
            {
                _writer.WriteLine(LastNumber(linear.Range!));
                foreach (var row in LinearRowDeclarations(linear))
                {
                    _writer.WriteLine(row);
                }

                conditions.Add(LinearCondition(linear));
                declarations.AddRange(LinearDeclarations(linear));
            }

            _writer.WriteLine($"if ({string.Join(" && ", conditions)})");
            _writer.WriteLine("{");
            _writer.Indent();
            foreach (var declaration in declarations)
            {
                _writer.WriteLine(declaration);
            }

            _writer.WriteLine(linear is null ? header : LinearHeader(linear));
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine(linear is null ? binding : LinearBinding(linear, variable));
            _keptLoop = kept;
            _linearLoop = linear;
            _loopDepth++;
            _ = EmitBlock(loop.Body, scope, returnType, isTailBlock: false);
            foreach (var element in elements.Carried)
            {
                _writer.WriteLine($"{kept.Names[element]} = {kept.Names[element with { Offset = element.Offset + 1 }]};");
            }

            _loopDepth--;
            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.Unindent();
            _writer.WriteLine("}");
            return kept.IsAbandoned || _diagnostics.HasErrors ? null : _writer.Since(start);
        }
        finally
        {
            _keptLoop = null;
            _linearLoop = null;
            _writer.Truncate(start);
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }
    }

    /// <summary>Returns the tests that no array that the loop writes is one whose elements have a variable.</summary>
    private static IEnumerable<string> DifferentArrays(KeptLoop kept, Scope scope)
    {
        var tested = new HashSet<(string, string)>();
        foreach (var written in kept.Elements.Written.Order(StringComparer.Ordinal))
        {
            var (items, type) = ItemsOf(written, scope)!.Value;
            foreach (var array in kept.Names.Keys.Select(static element => element.Array).Concat(kept.FixedNames.Keys.Select(static element => element.Array)).Distinct())
            {
                var (others, otherType) = ItemsOf(array, scope)!.Value;
                var pair = string.CompareOrdinal(items, others) < 0 ? (items, others) : (others, items);
                if (array != written && type.IsSameAs(otherType) && tested.Add(pair))
                {
                    yield return $"{pair.Item1} != {pair.Item2}";
                }
            }
        }
    }

    /// <summary>Returns the C# variable with the elements of an array of whole numbers, and their type.</summary>
    private static (string Items, VelaType Type)? ItemsOf(string name, Scope scope) =>
        scope.TryLookup(name, out var variable) && variable is { Items: { } items, Type.TypeArguments: [var element] } && HasRange(element) ? (items, element) : null;

    /// <summary>Returns the variable of an element, or null when the element has none.</summary>
    private ExpressionResult? KeptRead(KeptLoop loop, IndexExpressionSyntax index, Scope scope)
    {
        if (loop.Elements.TryReadFixed(index, out var known) && loop.FixedNames.TryGetValue(known!, out var fixedName))
        {
            return Variable(((NameExpressionSyntax)index.Receiver).Identifier.Text, fixedName);
        }

        if (!loop.Elements.TryRead(index, out var element, out var isFirst))
        {
            return null;
        }

        var name = loop.Names[element];
        if (!isFirst)
        {
            return Variable(element.Array, name);
        }

        // The array is read in the normal place, so that a wrong index fails after everything that comes before it.
        var read = EmitElement(index, scope);
        return new ExpressionResult(read.Type, $"({name} = {read.Code})");

        ExpressionResult Variable(string array, string code) => new(ItemsOf(array, scope)!.Value.Type, code) { Pure = new PureValue(code) };
    }

    /// <summary>
    /// Gets whether a choice between two numbers has no jump. One that finds the smallest number of a loop keeps it: it
    /// seldom changes, so the processor guesses it well and does not wait for the previous iteration.
    /// </summary>
    private bool ChoosesWithoutJump => _optimize && _loopDepth > 0 && !_assignsOuterVariable;

    /// <summary>Creates the smaller or the larger of two Ints.</summary>
    private static ExpressionResult ChosenNumber(bool isSmaller, ExpressionResult left, ExpressionResult right) =>
        new(VelaType.Int, $"VelaNumeric.{(isSmaller ? "Smaller" : "Larger")}({left.Code}, {right.Code})")
        {
            Range = FunctionRange(isSmaller ? "min" : "max", [left, right])
        };

    /// <summary>
    /// Writes <c>if value &lt; best { best = value; }</c> as a choice, when each iteration has its own <c>best</c>. The
    /// second value is the same as the first one, because nothing changes between them.
    /// </summary>
    private bool TryEmitChoice(HirBranch conditional, Scope scope)
    {
        if (!_optimize || _semantic is not null || _hasClosures || _loopDepth == 0 || conditional.Otherwise is not null
            || conditional.Then.Statements is not [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { IsCompound: false, Target: NameExpressionSyntax target } assignment }]
            || conditional.Condition is not BinaryExpressionSyntax comparison
            || !scope.TryLookup(target.Identifier.Text, out var variable)
            || variable is not { Mutable: true, Kind: BindingKind.Local } || variable.LoopDepth != _loopDepth || !variable.Type.IsSameAs(VelaType.Int))
        {
            return false;
        }

        var isLeft = IsVariable(comparison.Right) && KeptElements.IsSame(comparison.Left, assignment.Value);
        if (!isLeft && !(IsVariable(comparison.Left) && KeptElements.IsSame(comparison.Right, assignment.Value)))
        {
            return false;
        }

        var operation = isLeft ? comparison.OperatorToken.Kind : Mirror(comparison.OperatorToken.Kind);
        var chosen = isLeft ? comparison.Left : comparison.Right;
        if (operation is not (TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual) || !IsPlainArithmetic(chosen))
        {
            return false;
        }

        var diagnostics = _diagnostics.Items.Count;
        var value = EmitExpression(chosen, scope);
        var before = EmitExpression(target, scope);
        if (!value.Type.IsSameAs(VelaType.Int) || _diagnostics.Items.Count != diagnostics)
        {
            // The normal statement reports what is wrong.
            _diagnostics.Truncate(diagnostics);
            return false;
        }

        var result = ChosenNumber(operation is TokenKind.Less or TokenKind.LessOrEqual, value, before);
        variable.IsAssigned = true;
        _writer.WriteLine($"{variable.CSharpCode} = {result.Code};");
        SetRange(scope, variable, result);
        return true;

        bool IsVariable(ExpressionSyntax expression) => expression is NameExpressionSyntax name && name.Identifier.Text == target.Identifier.Text;
    }
}
