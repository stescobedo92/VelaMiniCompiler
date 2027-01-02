using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Reads once, before a loop, the rows that all its iterations use of a table that is an array of arrays, as <c>t[i]</c> and
/// <c>t[i - 1]</c> in a loop over <c>t[i][j]</c>. Their indexes can then be tested with the ones of any other array.
/// </summary>
/// <remarks>
/// A row that does not exist is no failure there, because the loop could end before it, or never use it. The normal loop
/// runs, and fails where the program uses the row.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // How far the declaration of a variable is followed to know its type.
    private const int MaximumTypeSteps = 8;

    // Each row is compared with the others, so a very long body would take a long time.
    private const int MaximumFixedRows = 32;

    /// <summary>A row that is the same in all the iterations of a loop.</summary>
    /// <param name="Table">The C# code of the array with the row.</param>
    /// <param name="Index">The C# code of the index of the row.</param>
    /// <param name="Name">The C# variable with the row.</param>
    /// <param name="Type">The type of the row.</param>
    /// <param name="IsPlain">Whether the variable has the elements of the row and not the array itself.</param>
    private sealed record LinearRow(string Table, string Index, string Name, VelaType Type, bool IsPlain)
    {
        /// <summary>Gets the part of the condition of the loop that reads the row and tests that it exists.</summary>
        public string Test => $"({Name} = VelaLoops.Row({Table}, {Index}){(IsPlain ? "?.Storage" : string.Empty)}) is not null";
    }

    /// <summary>An array that is the same in all the iterations of a loop.</summary>
    /// <param name="Code">The C# code of the array, which a plain one does not need.</param>
    /// <param name="Items">The C# code of its elements.</param>
    private readonly record struct LinearArray(string? Code, string Items, VelaType Element);

    /// <summary>Whether a type is a table whose rows can be read before a loop.</summary>
    private bool IsTable(VelaType type) => type is { Name: "Array", TypeArguments: [var row] } && (PlainElement(row) is not null || IsTable(row));

    /// <summary>Returns the array that an expression gives in all the iterations of a loop, or null when it can be another one.</summary>
    private LinearArray? LinearArrayOf(ExpressionSyntax expression, LinearLoop linear, Scope scope)
    {
        switch (expression)
        {
            case NameExpressionSyntax { Identifier.Text: var name }:
                return linear.Names.ContainsKey(name) || !scope.TryLookup(name, out var variable) ? null
                    : variable.Items is { } items ? new(null, items, variable.Type.TypeArguments[0])
                    // A function value could change a variable that it shares.
                    : IsTable(variable.Type) && IsCSharpName(variable.CSharpCode) && !(variable.Mutable && _hasClosures)
                        ? new(variable.CSharpCode, variable.CSharpCode + ".Storage", variable.Type.TypeArguments[0])
                        : null;
            case IndexExpressionSyntax index when LinearRowOf(index, linear, scope) is { } row:
                return new(row.IsPlain ? null : row.Name, row.IsPlain ? row.Name : row.Name + ".Storage", row.Type.TypeArguments[0]);
            default:
                return null;
        }
    }

    /// <summary>Returns the row that an expression gives in all the iterations of a loop, or null when it can be another one.</summary>
    private LinearRow? LinearRowOf(IndexExpressionSyntax index, LinearLoop linear, Scope scope)
    {
        if (linear.RowReads.TryGetValue(index, out var known))
        {
            return known;
        }

        // An index can have other rows inside, so nothing looks at them again when this is none.
        linear.RowReads[index] = null;
        if (LinearArrayOf(index.Receiver, linear, scope) is not { Code: { } table, Element: var type }
            || LinearIndexOf(index.Index, linear, scope) is not { Variable: null } form || !CanBeIndex(form) || !KeepsRows(linear, scope))
        {
            return null;
        }

        var place = form.Fixed.Code;
        var row = linear.FixedRows.Find(row => row.Table == table && row.Index == place);
        if (row is null)
        {
            if (linear.FixedRows.Count == MaximumFixedRows)
            {
                return null;
            }

            row = new LinearRow(table, place, linear.Name("Row", linear.FixedRows.Count), type, PlainElement(type) is not null);
            linear.FixedRows.Add(row);
        }

        var tests = new List<string>();
        form.AddElementTests("0", tests);
        tests.Add(row.Test);
        tests.ForEach(linear.Add);
        linear.RowReads[index] = row;
        return row;
    }

    /// <summary>Whether an index is the one of an element in some array.</summary>
    private static bool CanBeIndex(LinearIndex index) => index.Range.Max >= 0 && index.Range.Min < Array.MaxLength;

    /// <summary>Whether no iteration can put another row in a table, which is any array of arrays.</summary>
    private bool KeepsRows(LinearLoop linear, Scope scope)
    {
        if (linear.KeepsRows is { } known)
        {
            return known;
        }

        // The variables of the loop, with what gives each one its value, or null when two of them have the same name.
        var declared = new Dictionary<string, ExpressionSyntax?>(StringComparer.Ordinal);
        foreach (var (name, value) in OperationTree.Walk(linear.Syntax).Select(Declaration).OfType<(string, ExpressionSyntax)>())
        {
            declared[name] = declared.ContainsKey(name) ? null : value;
        }

        linear.KeepsRows = OperationTree.Walk(linear.Syntax).All(node => node switch
        {
            // Only these run code that the loop does not have.
            CallExpressionSyntax call => IsPlainFunction(call, CallsVariable) || TextOperation(call) is not null,
            // In a generic function, a value of type T can be a row.
            AssignmentExpressionSyntax { Target: IndexExpressionSyntax target } => TypeOf(target, MaximumTypeSteps) is { Name: not "Array" } type && !IsGenericParameter(type),
            AssignmentExpressionSyntax assignment => assignment.Target is NameExpressionSyntax or MemberAccessExpressionSyntax,
            BlockSyntax or LetStatementSyntax or VarStatementSyntax or ExpressionStatementSyntax or IfStatementSyntax or ElseClauseSyntax
                or ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax or ForStatementSyntax or WhileStatementSyntax
                or LiteralExpressionSyntax or NameExpressionSyntax or MemberAccessExpressionSyntax or IndexExpressionSyntax or UnaryExpressionSyntax
                or BinaryExpressionSyntax or ParenthesizedExpressionSyntax or IfExpressionSyntax or RangeExpressionSyntax or CallArgumentSyntax or TypeSyntax => true,
            _ => false
        });
        return linear.KeepsRows.Value;

        static (string, ExpressionSyntax)? Declaration(SyntaxNode node) => node switch
        {
            LetStatementSyntax let => (let.Identifier.Text, let.Initializer),
            VarStatementSyntax variable => (variable.Identifier.Text, variable.Initializer),
            _ => null
        };

        VelaType? TypeOf(ExpressionSyntax expression, int steps) => expression switch
        {
            _ when steps == 0 => null,
            // A name of the loop that is also one from outside it can be any of the two.
            NameExpressionSyntax { Identifier.Text: var name } => (declared.TryGetValue(name, out var value), scope.TryLookup(name, out var variable)) switch
            {
                (true, false) when value is not null => TypeOf(value, steps - 1),
                (false, true) => variable!.Type,
                _ => null
            },
            IndexExpressionSyntax index => TypeOf(index.Receiver, steps - 1) is { Name: "Array" or "List", TypeArguments: [var element] } ? element : null,
            _ => null
        };
    }

    /// <summary>Returns the lines that declare the rows that the condition of a loop reads.</summary>
    private static IEnumerable<string> LinearRowDeclarations(LinearLoop linear) =>
        linear.FixedRows.Select(row => row.IsPlain ? $"{CSharpType(row.Type.TypeArguments[0])}[] {row.Name};" : $"{CSharpType(row.Type)} {row.Name};");

    /// <summary>
    /// Returns the reading of a row that changes with the loop, whose index has an element that can be missing. The repetition of the
    /// arithmetic finds it in the table, because it cannot use a reference.
    /// </summary>
    private ExpressionResult LinearRowRead(ExpressionResult read, string element, VelaType table, SyntaxNode source) => read with
    {
        Code = $"VelaGuards.NotNull({element}, {SourceLocationCode(source)})",
        CheckedCode = read.CheckedCode,
        Elements = new PureValue($"VelaLoops.Items({element})") { Reads = [table + "[]"] }
    };

    /// <summary>Returns the reading of a row that the condition of the loop has found, or the same one for any other element.</summary>
    private ExpressionResult LinearRowRead(IndexExpressionSyntax index, ExpressionResult read)
    {
        if (_linearLoop is not { } linear || !linear.RowReads.TryGetValue(index, out var found) || found is not { } row)
        {
            return read;
        }

        // The repetition of the arithmetic is in another function, which would have to share the variable.
        return row.IsPlain ? read with { Items = row.Name, Elements = new PureValue(row.Name) } : read with { Code = row.Name, CheckedCode = read.CheckedCode };
    }

    /// <summary>Returns the place among the tests of a loop where its condition has read all the rows that some limits need.</summary>
    private static int FirstTestWithRows(LinearLoop linear, IEnumerable<LoopInterval> limits)
    {
        var code = string.Concat(limits.Select(static each => each.Low?.Code + each.High?.Code));
        var last = linear.FixedRows.FindLast(row => code.Contains(row.Name + ".", StringComparison.Ordinal));
        return last is null ? 0 : linear.Tests.IndexOf(last.Test) + 1;
    }

    /// <summary>Whether an expression is a row that the condition of the loop has read.</summary>
    private bool IsFixedRow(ExpressionSyntax expression) => _linearLoop is { } linear && expression is IndexExpressionSyntax index && linear.RowReads.GetValueOrDefault(index) is not null;
}
