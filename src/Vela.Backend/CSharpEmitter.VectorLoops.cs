using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop that computes several elements at the same time, for loops such as <c>c[i * n + j] += x * b[k * n + j]</c>.
/// It goes before the normal loop, which finishes the work and reports the failures.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // With more operations than this in each element, a block of four vectors does not fit in the registers.
    private const int MaximumOperationsOfWideBlock = 5;

    // The smallest block has two vectors, and the smallest vector has two elements.
    private const int LeastIterationsOfBlock = 4;

    /// <summary>The value of an expression in one vector of a block.</summary>
    /// <param name="Code">Creates the code for a vector of the block.</param>
    /// <param name="IsComputed">Whether an operation produced the value, so it may not be finite.</param>
    private readonly record struct VectorValue(Func<int, string> Code, bool IsComputed);

    /// <summary>The sizes of the Int variables that a loop declares. An index has the code of the ones that it uses, up to a limit.</summary>
    /// <param name="outer">The variables of the loop around this one.</param>
    private sealed class IndexSizes(IndexSizes? outer = null)
    {
        private const int MaximumNodes = 40;

        private readonly Dictionary<string, int> _nodes = outer is null ? new(StringComparer.Ordinal) : new(outer._nodes, StringComparer.Ordinal);

        /// <summary>Adds a variable, and returns whether an index can have its code.</summary>
        public bool TryAdd(string name, ExpressionSyntax value)
        {
            var nodes = OperationTree.Walk(value).Sum(node => node is NameExpressionSyntax used ? _nodes.GetValueOrDefault(used.Identifier.Text, 1) : 1);
            _nodes[name] = nodes;
            return nodes <= MaximumNodes;
        }
    }

    private sealed class VectorLoop(string identifier, string variable, Scope first, Scope last, string? count = null, string? position = null)
    {
        private int _names;

        /// <summary>Gets the scope where the loop variable has the value of the first iteration.</summary>
        public Scope First { get; } = first;

        /// <summary>Gets the scope where the loop variable has the value of the last iteration.</summary>
        public Scope Last { get; } = last;

        public string Count { get; } = count ?? "__velaCount" + identifier;

        public string Position { get; } = position ?? "__velaPosition" + identifier;

        /// <summary>
        /// Gets or sets whether several iterations of the loop around this one run together, so none can read what the loop writes.
        /// </summary>
        public bool IsJoined { get; set; }

        public VelaType Element { get; set; } = VelaType.Double;

        public string? Target { get; set; }

        /// <summary>Gets or sets the element that the loop writes.</summary>
        public IndexExpressionSyntax? Written { get; set; }

        /// <summary>Gets or sets the code of the collection that the loop writes, if it is a list.</summary>
        public string? WrittenList { get; set; }

        /// <summary>Gets or sets the index that the first iteration writes.</summary>
        public string? FirstWritten { get; set; }

        /// <summary>Gets the variables of type Int that each iteration declares.</summary>
        public List<LetStatementSyntax> Integers { get; } = [];

        /// <summary>Gets the sizes of those variables and of the ones that the loop around this one declares.</summary>
        public IndexSizes Sizes { get; init; } = new();

        /// <summary>Gets how much each Int of an iteration grows in the next one.</summary>
        public Dictionary<string, int> Slopes { get; } = new(StringComparer.Ordinal) { [variable] = 1 };

        /// <summary>Gets the real numbers that each iteration declares. They have no value until they are computed.</summary>
        public Dictionary<string, VectorValue?> Values { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Windows { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the conditions about the distance between two indexes, which come before the setup.</summary>
        public List<string> Distances { get; } = [];

        public List<string> Setup { get; } = [];

        public List<string> Conditions { get; } = [];

        public List<string> References { get; } = [];

        public List<Func<int, string>> Body { get; } = [];

        public List<Func<int, string>> Tests { get; } = [];

        public int Operations { get; set; }

        /// <summary>Gets or sets whether the loop calls a function that only works with vectors.</summary>
        public bool HasFunctions { get; set; }

        public string Name(string kind) => $"__vela{kind}{identifier}_{(_names++).ToString(CultureInfo.InvariantCulture)}";

        public bool Varies(ExpressionSyntax expression) => OperationTree.Walk(expression)
            .Any(node => node is NameExpressionSyntax name && (Slopes.GetValueOrDefault(name.Identifier.Text) != 0 || Values.ContainsKey(name.Identifier.Text)));
    }

    /// <summary>Returns the lines of a loop that does the first iterations in blocks, or null if the loop does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    private List<string>? VectorLoopLines(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end, bool isLongCursor)
    {
        if (_semantic is not null || range.Step is not null || !variable.Type.IsSameAs(VelaType.Int) || loop.Body.Statements is not [.., ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: IndexExpressionSyntax target } assignment }]
            || !IsPlainArithmetic(target) || !IsPlainArithmetic(assignment.Value))
        {
            return null;
        }

        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            var firstName = "__velaFirst" + identifier;
            var lastName = "__velaLast" + identifier;
            var name = loop.Syntax.Identifier.Text;
            var vector = new VectorLoop(identifier, name, IterationScope(scope, name, variable, firstName), IterationScope(scope, name, variable, lastName));
            if (!DeclareIterationValues(loop.Body, vector))
            {
                return null;
            }

            var receiver = EmitExpression(target.Receiver, vector.First);
            if (receiver.Type.TypeArguments is not [var element] || !IsReal(element))
            {
                return null;
            }

            vector.Element = element;
            if (VectorWindow(target, vector) is not { } written || !ComputeBlock(loop.Body, assignment, written, vector))
            {
                return null;
            }

            return WriteVectorLoop(vector, range.IsInclusive, start, end, firstName, lastName, isLongCursor);
        }
        finally
        {
            Intermediate.IsRecording = wasRecording;
        }
    }

    private static Scope IterationScope(Scope scope, string name, VariableSymbol variable, string code)
    {
        var iteration = new Scope(scope);
        _ = iteration.TryAdd(name, new VariableSymbol(variable.Type, false, code) { Name = name, Kind = variable.Kind, Range = variable.Range });
        return iteration;
    }

    /// <summary>
    /// Tells whether a variable has the name of another one that the body has already used, which is from outside it. The
    /// optimizations of a loop only know one variable for each name, so the normal loop does these bodies.
    /// </summary>
    /// <param name="used">The names that the statements before have used, to which this adds the ones of the variable.</param>
    private static bool HidesUsedName(LetStatementSyntax let, HashSet<string> used)
    {
        used.UnionWith(OperationTree.Walk(let.Initializer).OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text));
        return used.Contains(let.Identifier.Text);
    }

    /// <summary>Declares the variables of an iteration. An Int can only be part of an index.</summary>
    private bool DeclareIterationValues(BlockSyntax body, VectorLoop vector)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in body.Statements.Take(body.Statements.Count - 1))
        {
            if (statement is not LetStatementSyntax let || !IsPlainArithmetic(let.Initializer) || HidesUsedName(let, used))
            {
                return false;
            }

            var name = let.Identifier.Text;
            var slope = Slope(let.Initializer, vector);
            var first = EmitExpression(let.Initializer, vector.First);
            var last = EmitExpression(let.Initializer, vector.Last);
            if (let.Type is not null && _source.Text.Substring(let.Type.Span.Start, let.Type.Span.Length) != first.Type.Name)
            {
                return false;
            }

            var isReal = IsReal(first.Type);
            if (!isReal && (slope is null || ElementIndex(first) is null || ElementIndex(last) is null || !vector.Sizes.TryAdd(name, let.Initializer)))
            {
                return false;
            }

            vector.Slopes.Remove(name);
            vector.Values.Remove(name);
            if (isReal)
            {
                vector.Values[name] = null;
            }
            else
            {
                vector.Slopes[name] = slope!.Value;
                vector.Integers.Add(let);
                RequireNoOverflow(first, vector.Conditions);
                RequireNoOverflow(last, vector.Conditions);
            }

            if (!vector.First.TryAdd(name, new VariableSymbol(first.Type, false, name) { Name = name, Value = isReal ? null : first })
                || !vector.Last.TryAdd(name, new VariableSymbol(last.Type, false, name) { Name = name, Value = isReal ? null : last }))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Adds the condition that the operations of an Int are exact. The value may not be the index of any element, so no
    /// other condition would find the overflow. One that grows by the same amount each time is exact between two exact ends.
    /// </summary>
    private static void RequireNoOverflow(ExpressionResult value, List<string> conditions)
    {
        if (PureOf(value) is null)
        {
            conditions.Add($"VelaLoops.IsIndex({ElementIndex(value)})");
        }
    }

    /// <summary>Returns how much an Int grows in each iteration, or null if it does not grow by a constant amount.</summary>
    private static int? Slope(ExpressionSyntax expression, VectorLoop vector) => expression switch
    {
        _ when !vector.Varies(expression) => 0,
        NameExpressionSyntax name when vector.Slopes.TryGetValue(name.Identifier.Text, out var slope) => slope,
        ParenthesizedExpressionSyntax group => Slope(group.Expression, vector),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus } sum => Slope(sum.Left, vector) + Slope(sum.Right, vector),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } difference => Slope(difference.Left, vector) - Slope(difference.Right, vector),
        _ => null
    };

    /// <summary>Writes the operations of a block. The assignment is the last one, so a block that fails changes nothing.</summary>
    private bool ComputeBlock(BlockSyntax body, AssignmentExpressionSyntax assignment, string written, VectorLoop vector)
    {
        // A name can only be used after its declaration.
        var declared = vector.Values.Keys.ToArray();
        foreach (var let in body.Statements.OfType<LetStatementSyntax>().Where(let => declared.Contains(let.Identifier.Text)))
        {
            if (!EmitExpression(let.Initializer, vector.First).Type.IsSameAs(vector.Element) || VectorOf(let.Initializer, vector) is not { } value)
            {
                return false;
            }

            vector.Values[let.Identifier.Text] = NameValue(value, vector);
        }

        if (VectorOf(assignment.Value, vector) is not { } result)
        {
            return false;
        }

        if (assignment.IsCompound)
        {
            var operation = assignment.EqualsToken.Kind switch
            {
                TokenKind.PlusEquals => "+",
                TokenKind.MinusEquals => "-",
                TokenKind.StarEquals => "*",
                TokenKind.SlashEquals => "/",
                _ => null
            };
            if (operation is null)
            {
                return false;
            }

            result = CombineVectors(operation, new VectorValue(WindowVector(written, vector), false), result, vector);
        }

        var stored = NameValue(result, vector);
        vector.Body.Add(lane => lane == SingleElement
            ? $"VelaLoops.At(ref {written}, {vector.Position}) = {stored.Code(lane)};"
            : $"VelaLoops.Store({stored.Code(lane)}, ref {written}, {vector.Position}, {lane});");
        return true;
    }

    /// <summary>Gives a value a name in each vector of the block, and tests it if an operation produced it.</summary>
    private static VectorValue NameValue(VectorValue value, VectorLoop vector)
    {
        var name = vector.Name("Vector");
        string Named(int lane) => $"{name}_{(lane == SingleElement ? "One" : lane.ToString(CultureInfo.InvariantCulture))}";
        vector.Body.Add(lane => $"var {Named(lane)} = {value.Code(lane)};");
        if (value.IsComputed)
        {
            vector.Tests.Add(Named);
        }

        return new VectorValue(Named, false);
    }

    private VectorValue? VectorOf(ExpressionSyntax expression, VectorLoop vector)
    {
        if (!vector.Varies(expression) && RepeatedValue(expression, vector) is { } repeated)
        {
            return repeated;
        }

        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return VectorOf(group.Expression, vector);
            case NameExpressionSyntax name:
                return vector.Values.GetValueOrDefault(name.Identifier.Text);
            case IndexExpressionSyntax index:
                return VectorWindow(index, vector) is { } window
                    ? new VectorValue(vector.Varies(index) ? WindowVector(window, vector) : lane => lane == SingleElement ? window + "Value" : window, false)
                    : null;
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation:
                return VectorOf(negation.Operand, vector) is { } operand ? operand with { Code = lane => $"(-{operand.Code(lane)})" } : null;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash } binary:
                return VectorOf(binary.Left, vector) is { } left && VectorOf(binary.Right, vector) is { } right
                    ? CombineVectors(binary.OperatorToken.Text, left, right, vector)
                    : null;
            case CallExpressionSyntax { Callee: MemberAccessExpressionSyntax function } call when !vector.IsJoined && IsMathFunction(call):
                return VectorFunction(function.Member.Text, call.Arguments.Select(argument => VectorOf(argument.Expression, vector)).ToArray(), vector);
            default:
                return null;
        }
    }

    private static VectorValue CombineVectors(string operation, VectorValue left, VectorValue right, VectorLoop vector)
    {
        vector.Operations++;
        if (operation == "/" && right.IsComputed)
        {
            // A division by infinity gives zero, which would hide it.
            right = NameValue(right, vector);
        }

        return new VectorValue(lane => $"({left.Code(lane)} {operation} {right.Code(lane)})", true);
    }

    private static VectorValue? VectorFunction(string function, VectorValue?[] arguments, VectorLoop vector)
    {
        const string vectors = "global::System.Numerics.Vector";
        vector.Operations++;
        vector.HasFunctions = true;
        switch (function, arguments)
        {
            case ("sqrt", [{ } operand]) when vector.Element.IsSameAs(VelaType.Double):
                return new VectorValue(lane => $"{vectors}.SquareRoot({operand.Code(lane)})", true);
            case ("abs", [{ } operand]):
                return operand with { Code = lane => $"{vectors}.Abs({operand.Code(lane)})" };
            case ("min" or "max", [{ } left, { } right]):
                // The operand that is not chosen may be the one that is not finite.
                left = left.IsComputed ? NameValue(left, vector) : left;
                right = right.IsComputed ? NameValue(right, vector) : right;
                var method = function == "min" ? "Min" : "Max";
                return new VectorValue(lane => $"{vectors}.{method}({left.Code(lane)}, {right.Code(lane)})", false);
            default:
                return null;
        }
    }

    /// <summary>Returns a value that is the same in all iterations.</summary>
    private VectorValue? RepeatedValue(ExpressionSyntax expression, VectorLoop vector)
    {
        var value = EmitExpression(expression, vector.First);
        if (!value.Type.IsSameAs(vector.Element))
        {
            if (!vector.Element.IsSameAs(VelaType.Double) || !value.Type.IsNumeric)
            {
                return null;
            }

            value = ConvertNumeric(vector.Element, value, expression);
        }

        // The loop could change an element of a collection with the type of the one that it writes.
        if (PureOf(value) is not { Kept.Count: 0 } pure || !value.Type.IsSameAs(vector.Element) || pure.Reads.Any(static read => read.EndsWith("[]", StringComparison.Ordinal)))
        {
            return null;
        }

        var type = CSharpType(vector.Element);
        foreach (var step in pure.Steps)
        {
            vector.Setup.Add($"{step.Type} {step.Name} = {step.Code};");
            vector.Conditions.Add($"VelaNumeric.IsFinite({step.Name})");
        }

        var name = vector.Name("Value");
        vector.Setup.Add($"{type} {name} = {pure.Code};");
        if (pure.Checks > 0)
        {
            vector.Conditions.Add($"VelaNumeric.IsFinite({name})");
        }

        var repeated = vector.Name("Repeated");
        vector.References.Add($"var {repeated} = new global::System.Numerics.Vector<{type}>({name});");
        return new VectorValue(lane => lane == SingleElement ? name : repeated, false);
    }

    private static Func<int, string> WindowVector(string window, VectorLoop vector) => lane => lane == SingleElement
        ? $"VelaLoops.At(ref {window}, {vector.Position})"
        : $"VelaLoops.Load(ref {window}, {vector.Position}, {lane})";

    /// <summary>
    /// Tells whether the loop reads what an iteration so near writes that they are always in the same block. The conditions
    /// of such a loop would never be true.
    /// </summary>
    private static bool IsOfNearIteration(IndexExpressionSyntax index, VectorLoop vector) =>
        vector.Written is { } written && KeptElements.IsSame(index.Receiver, written.Receiver)
        && DistanceOf(index.Index, written.Index, vector.Integers) is not (null or 0 or <= -LeastIterationsOfBlock or >= LeastIterationsOfBlock);

    /// <summary>
    /// Returns the name of a reference to the elements that the loop reads or writes, or the name of a vector if all
    /// iterations use the same element.
    /// </summary>
    private string? VectorWindow(IndexExpressionSyntax index, VectorLoop vector)
    {
        var slope = Slope(index.Index, vector);
        if (slope is not (0 or 1) || vector.Varies(index.Receiver) || (slope == 0 && vector.Target is null) || IsOfNearIteration(index, vector)
            || VectorCollection(index.Receiver, vector) is not { } collection
            || ElementIndex(EmitExpression(index.Index, vector.First)) is not { } first || ElementIndex(EmitExpression(index.Index, vector.Last)) is not { } last)
        {
            return null;
        }

        var key = $"{collection}[{first}]";
        if (vector.Windows.TryGetValue(key, out var known))
        {
            return known;
        }

        var window = vector.Name("Window");
        vector.Setup.Add($"var {window} = VelaLoops.Window({collection}, {first}, {last}, {(slope == 0 ? "1" : vector.Count)});");
        vector.Conditions.Add($"{window}.Length > 0");
        if (vector.Target is null)
        {
            vector.Target = window;
            vector.Written = index;
            vector.WrittenList = EmitExpression(index.Receiver, vector.First).Type.Name == "List" ? collection : null;
            vector.FirstWritten = first;
        }
        else if (slope == 1 && !vector.IsJoined && KeptElements.IsSame(index.Receiver, vector.Written!.Receiver))
        {
            vector.Distances.Add($"VelaLoops.AreIndependent({vector.FirstWritten}, {first}, {vector.Count})");
        }
        else
        {
            vector.Conditions.Add($"VelaLoops.{(slope == 0 || vector.IsJoined ? "AreApart" : "AreIndependent")}({vector.Target}, {window})");
        }

        var type = CSharpType(vector.Element);
        var name = vector.Name("Elements");
        if (slope == 0)
        {
            var value = name + "Value";
            vector.References.Add($"{type} {value} = {window}[0];");
            vector.References.Add($"var {name} = new global::System.Numerics.Vector<{type}>({value});");
        }
        else
        {
            vector.References.Add($"ref {type} {name} = ref VelaLoops.Start({window});");
        }

        return vector.Windows[key] = name;
    }

    /// <summary>Returns the code for a collection that is a variable, a field or a row of another collection.</summary>
    private string? VectorCollection(ExpressionSyntax receiver, VectorLoop vector)
    {
        var collection = EmitExpression(receiver, vector.First);

        // The runtime methods of these loops take the collection, and an array in local storage is only a span.
        if (collection.IsSpan || collection.Type.Name is not ("Array" or "List") || collection.Type.TypeArguments is not [var element] || !element.IsSameAs(vector.Element))
        {
            return null;
        }

        if (collection.Pure is { } pure)
        {
            return pure.Code;
        }

        return receiver is IndexExpressionSyntax row && EmitExpression(row.Receiver, vector.First) is { Pure: { } rows, Type.Name: "Array" or "List" }
            && ElementIndex(EmitExpression(row.Index, vector.First)) is { } index
                ? $"VelaLoops.Row({rows.Code}, {index})"
                : null;
    }

    private static List<string> WriteVectorLoop(VectorLoop vector, bool isInclusive, string start, string end, string first, string last, bool isLongCursor)
    {
        var type = CSharpType(vector.Element);
        var vectors = vector.Operations <= MaximumOperationsOfWideBlock ? 4 : 2;
        var size = $"{vectors.ToString(CultureInfo.InvariantCulture)} * global::System.Numerics.Vector<{type}>.Count";
        List<string> lines =
        [
            .. vector.Setup.Select(static line => "    " + line),
            $"    if ({string.Join(" && ", vector.Conditions)})",
            "    {",
            .. vector.References.Select(static line => "        " + line),
            $"        nint {vector.Position} = 0;",
            $"        for (; {vector.Position} <= (nint){vector.Count} - {size}; {vector.Position} += {size})",
            "        {"
        ];
        var lanes = Enumerable.Range(0, vectors).ToArray();
        lines.AddRange(vector.Body.SkipLast(1).SelectMany(line => lanes.Select(lane => "            " + line(lane))));
        if (vector.Tests.Count > 0)
        {
            var tests = vector.Tests.SelectMany(test => lanes.Select(lane => $"VelaLoops.Test({test(lane)})"));
            lines.Add($"            if (({string.Join(" | ", tests)}) != global::System.Numerics.Vector<{type}>.Zero)");
            lines.Add("            {");
            lines.Add("                break;");
            lines.Add("            }");
            lines.Add(string.Empty);
        }

        lines.AddRange(lanes.Select(lane => "            " + vector.Body[^1](lane)));
        lines.Add("        }");
        lines.Add(string.Empty);
        if (!vector.HasFunctions)
        {
            // The elements after the last block, or before a failure, need no other test of their indexes.
            lines.Add($"        for (; {vector.Position} < (nint){vector.Count}; {vector.Position}++)");
            lines.Add("        {");
            lines.AddRange(vector.Body.SkipLast(1).Select(static line => "            " + line(SingleElement)));
            if (vector.Tests.Count > 0)
            {
                lines.Add($"            if ({string.Join(" || ", vector.Tests.Select(static test => $"!VelaNumeric.IsFinite({test(SingleElement)})"))})");
                lines.Add("            {");
                lines.Add("                break;");
                lines.Add("            }");
                lines.Add(string.Empty);
            }

            lines.Add("            " + vector.Body[^1](SingleElement));
            lines.Add("        }");
            lines.Add(string.Empty);
        }

        if (vector.WrittenList is not null)
        {
            lines.AddRange([$"        if ({vector.Position} > 0)", "        {", $"            VelaLoops.NoteChange({vector.WrittenList});", "        }", string.Empty]);
        }

        lines.Add($"        {start} += {(isLongCursor ? string.Empty : "(int)")}{vector.Position};");
        lines.Add("    }");
        if (vector.Distances.Count > 0)
        {
            lines = [$"    if ({string.Join(" && ", vector.Distances)})", "    {", .. lines.Select(static line => line.Length == 0 ? line : "    " + line), "    }"];
        }

        return
        [
            $"long {vector.Count} = (long){end} - {start}{(isInclusive ? " + 1" : string.Empty)};",
            $"if (VelaLoops.IsLong<{type}>({vector.Count}, {vectors.ToString(CultureInfo.InvariantCulture)}))",
            "{",
            $"    int {first} = (int){start};",
            $"    int {last} = (int)({start} + {vector.Count} - 1);",
            .. lines,
            "}"
        ];
    }
}
