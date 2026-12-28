using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop that changes the real numbers of the objects of a list, such as the steps of a simulation, so that it
/// checks its results every 64 iterations instead of after each operation. It goes before the normal loop, which finishes
/// the work. If a result of a batch is not finite, the objects that the batch changed get their old values back, and the
/// normal loop repeats it and reports the failure.
/// </summary>
/// <remarks>
/// <para>
/// A result that is not finite never gets lost. Adding, subtracting, multiplying, negating and the square root keep it, and
/// so does the dividend of a division. Everything else that could hide it goes to a total that the end of the batch tests:
/// each divisor, each field that a plain assignment replaces, and each variable that its own block does not use again.
/// </para>
/// <para>
/// Only the objects that the batch reached are restored, because other threads can be working with the rest of the list.
/// </para>
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // Whether a loop around the one that is being written already has a version with batches.
    private bool _isInBatch;

    /// <summary>A list whose objects the loop reads.</summary>
    /// <param name="Items">The C# variable with the elements.</param>
    /// <param name="Code">The C# code of the list.</param>
    private sealed record BatchList(string Items, string Code, VelaType Element, ObjectSymbol Symbol)
    {
        public bool IsChanged { get; set; }

        public string Marks => Items + "Marks";

        public string Mark => Items + "Mark";

        public string Places => Items + "Places";

        public string Saved => Items + "Saved";

        public string Count => Items + "Count";
    }

    /// <summary>Two values that the same operations compute.</summary>
    /// <param name="Code">The C# code of the vector with both.</param>
    /// <param name="IsRepeated">Whether they are the same value.</param>
    private readonly record struct BatchPair(string Code, bool IsRepeated);

    private sealed class BatchLoop(string identifier, IReadOnlyDictionary<string, List<string>> fields)
    {
        private int _names;

        /// <summary>Gets the fields that the loop changes in the objects of each class, which a first pass finds.</summary>
        public IReadOnlyDictionary<string, List<string>> Fields { get; } = fields;

        /// <summary>Gets the same fields as this pass finds them.</summary>
        public Dictionary<string, List<string>> Changed { get; } = new(StringComparer.Ordinal);

        public string Prefix { get; } = "__velaBatch" + identifier;

        public string Total => Prefix + "Total";

        public string Work => Prefix + "Work";

        public string Failed => Prefix + "Failed";

        public string Shift => Prefix + "Shift";

        public Dictionary<string, BatchList> Lists { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the list of each C# variable with an object.</summary>
        public Dictionary<string, BatchList> Objects { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the vector and the position in it of each C# variable that was computed together with another one.</summary>
        public Dictionary<string, (string Vector, int Lane)> Lanes { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the pairs of fields that have to be together in memory.</summary>
        public HashSet<(BatchList List, string First, string Second)> Together { get; } = [];

        /// <summary>Gets the names of the variables whose objects the loop changes.</summary>
        public HashSet<string> ChangedNames { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the names of the fields that a plain assignment replaces.</summary>
        public HashSet<string> ReplacedFields { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the variables of the current block that nothing has used yet.</summary>
        public HashSet<string> Unused { get; set; } = new(StringComparer.Ordinal);

        /// <summary>Gets or sets how many loops of the text are around the current block.</summary>
        public int Depth { get; set; }

        /// <summary>Gets how many iterations the inner loops have in the first iteration, as far as it is known before it.</summary>
        public List<string> FirstWork { get; } = [];

        /// <summary>Gets or sets how many objects that no other iteration uses each iteration saves.</summary>
        public int OwnObjects { get; set; }

        public string Cursor { get; set; } = string.Empty;

        /// <summary>Gets or sets the C# variable with the first value of the loop.</summary>
        public string Start { get; init; } = string.Empty;

        /// <summary>Gets or sets the most iterations that the inner loops have in one iteration, or null when nothing limits them.</summary>
        public Int128? MaximumWork { get; set; } = 0;

        /// <summary>Adds the iterations of an inner loop, unless they depend on something that the iteration computes.</summary>
        public void AddWork(string count, Int128? most)
        {
            if (Depth == 0)
            {
                MaximumWork += most;
            }

            var first = count.Replace(Cursor, Start, StringComparison.Ordinal);
            if (Depth == 0 && !first.Contains(Prefix + "_", StringComparison.Ordinal))
            {
                FirstWork.Add(first);
            }
        }

        public bool CanFail { get; set; }

        public string Name(string kind) => $"{Prefix}_{kind}{(_names++).ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Returns the version with batches of a loop, or null if it does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the text advances.</param>
    /// <param name="end">The C# variable with the end of the loop, which is not part of it.</param>
    private string? BatchLoopText(HirFor loop, Scope scope, VariableSymbol variable, string identifier, string start, string end)
    {
        if (!_optimize || _semantic is not null || _isInBatch || !loop.Body.Statements.OfType<ForStatementSyntax>().Any())
        {
            return null;
        }

        var text = _writer.Length;
        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            // What an object has to save is only known at the end of the loop.
            var first = new BatchLoop(identifier, new Dictionary<string, List<string>>()) { Start = start };
            if (!TryWriteBatch(loop, scope, variable, first, start, end) || first.Changed.Count == 0 || _diagnostics.Items.Count != diagnostics)
            {
                return null;
            }

            _writer.Truncate(text);
            return TryWriteBatch(loop, scope, variable, new BatchLoop(identifier, first.Changed) { Start = start }, start, end) ? _writer.Since(text) : null;
        }
        finally
        {
            _writer.Truncate(text);
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }
    }

    private bool TryWriteBatch(HirFor loop, Scope scope, VariableSymbol variable, BatchLoop batch, string start, string end)
    {
        foreach (var assignment in OperationTree.Walk(loop.Body).OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Target is not MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax changed } field)
            {
                return false;
            }

            _ = batch.ChangedNames.Add(changed.Identifier.Text);
            if (!assignment.IsCompound)
            {
                _ = batch.ReplacedFields.Add(field.Member.Text);
            }
        }

        var body = _writer.Length;
        var type = CSharpType(variable.Type);
        var cursor = batch.Cursor = batch.Name("s");
        var iteration = new Scope(scope);
        _ = iteration.TryAdd(loop.Syntax.Identifier.Text, new VariableSymbol(variable.Type, false, cursor) { Name = loop.Syntax.Identifier.Text, Range = variable.Range });
        for (var level = 0; level < 4; level++)
        {
            _writer.Indent();
        }

        var isWritten = TryWriteBatchBlock(loop.Body, iteration, batch);
        for (var level = 0; level < 4; level++)
        {
            _writer.Unindent();
        }

        if (!isWritten || batch.FirstWork.Count == 0 || (batch.MaximumWork is { } most && !Runtime.VelaBatch.IsWorth((long)most, batch.OwnObjects)))
        {
            return false;
        }

        var operations = _writer.Since(body);
        _writer.Truncate(body);
        var lists = batch.Lists.Values.ToArray();
        var changedLists = lists.Where(static list => list.IsChanged).ToArray();
        _writer.WriteLine($"if (VelaBatch.IsLong({start}, {end}) && VelaBatch.IsWorth({string.Join(" + ", batch.FirstWork)}, {batch.OwnObjects.ToString(CultureInfo.InvariantCulture)}))");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var list in lists)
        {
            _writer.WriteLine($"ReadOnlySpan<{CSharpType(list.Element)}> {list.Items} = {list.Code}.Items;");
        }

        IEnumerable<string> conditions =
        [
            .. lists.Select(list => list.IsChanged ? $"VelaBatch.CanSave({list.Items}.Length, {start}, {end})" : $"{list.Items}.Length > 0"),
            .. batch.Together.Select(static pair => $"VelaBatch.AreTogether(in {pair.List.Items}[0].{pair.First}, in {pair.List.Items}[0].{pair.Second})")
        ];
        _writer.WriteLine($"if ({string.Join(" && ", conditions)})");
        _writer.WriteLine("{");
        _writer.Indent();
        if (batch.Together.Count > 0)
        {
            var pair = batch.Together.First();
            _writer.WriteLine($"nint {batch.Shift} = VelaBatch.Shift(in {pair.List.Items}[0].{pair.First}, in {pair.List.Items}[0].{pair.Second});");
        }

        foreach (var list in changedLists)
        {
            _writer.WriteLine($"byte[] {list.Marks} = VelaBatch.Marks({list.Items}.Length);");
            _writer.WriteLine($"ref byte {list.Mark} = ref VelaBatch.First({list.Marks});");
            _writer.WriteLine($"int[] {list.Places} = VelaBatch.Rent<int>({list.Items}.Length);");
            _writer.WriteLine($"double[] {list.Saved} = VelaBatch.Rent<double>({list.Items}.Length * {FieldsOf(list).Count.ToString(CultureInfo.InvariantCulture)});");
        }

        var stop = batch.Name("stop");
        var reached = string.Join(" + ", changedLists.Select(static list => list.Count));
        _writer.WriteLine($"while ({start} < {end})");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"{type} {stop} = VelaBatch.End({start}, {end});");
        _writer.WriteLine($"long {batch.Work} = 0;");
        _writer.WriteLine($"double {batch.Total} = 0;");
        foreach (var list in changedLists)
        {
            _writer.WriteLine($"int {list.Count} = 0;");
        }

        _writer.WriteLine($"{type} {cursor} = {start};");
        _writer.WriteLine($"for (; {cursor} < {stop} && {batch.Work} < VelaBatch.MaximumWork; {cursor}++)");
        _writer.WriteLine("{");
        _writer.AppendGenerated(operations);
        _writer.WriteLine("}");
        _writer.WriteLine();
        var place = batch.Name("k");
        var item = batch.Name("o");
        foreach (var list in changedLists)
        {
            // Another list can have the same objects, so the marks go in the same pass as the values.
            _writer.WriteLine($"for (int {place} = 0; {place} < {list.Count}; {place}++)");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine($"{CSharpType(list.Element)} {item} = {list.Items}[{list.Places}[{place}]];");
            _writer.WriteLine($"{list.Marks}[{list.Places}[{place}]] = 0;");
            _writer.WriteLine($"{batch.Total} += {string.Join(" + ", FieldsOf(list).Select(field => $"{item}.{EscapeIdentifier(field)}"))};");
            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine();
        }

        _writer.WriteLine($"if (VelaNumeric.IsFinite({batch.Total}))");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"{start} = {cursor};");
        _writer.WriteLine($"if (VelaBatch.IsWorth({batch.Work}, {reached}))");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine("continue;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.WriteLine("break;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        if (batch.CanFail)
        {
            _writer.WriteLine($"{batch.Failed}:");
        }

        foreach (var list in changedLists)
        {
            // An object that is twice in the list was saved twice, and the first time is the one that counts.
            var saved = batch.Name("v");
            _writer.WriteLine($"for (int {place} = {list.Count} - 1; {place} >= 0; {place}--)");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine($"{CSharpType(list.Element)} {item} = {list.Items}[{list.Places}[{place}]];");
            _writer.WriteLine($"int {saved} = {place} * {FieldsOf(list).Count.ToString(CultureInfo.InvariantCulture)};");
            foreach (var (index, field) in FieldsOf(list).Index())
            {
                _writer.WriteLine($"{item}.{EscapeIdentifier(field)} = {list.Saved}[{saved} + {index.ToString(CultureInfo.InvariantCulture)}];");
            }

            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine();
        }

        _writer.WriteLine("break;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        foreach (var list in changedLists)
        {
            _writer.WriteLine($"VelaBatch.Return({list.Marks});");
            _writer.WriteLine($"VelaBatch.Return({list.Places});");
            _writer.WriteLine($"VelaBatch.Return({list.Saved});");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        return true;

        List<string> FieldsOf(BatchList list) => batch.Fields.GetValueOrDefault(list.Element.Name) ?? batch.Changed[list.Element.Name];
    }

    private bool TryWriteBatchBlock(BlockSyntax block, Scope scope, BatchLoop batch)
    {
        var outer = batch.Unused;
        batch.Unused = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < block.Statements.Count; index++)
        {
            var statement = block.Statements[index];
            var next = index + 1 < block.Statements.Count ? block.Statements[index + 1] : null;
            switch (statement)
            {
                case LetStatementSyntax let when next is LetStatementSyntax second && TryWriteBatchPair(let, second, scope, batch):
                case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } when next is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax other }
                    && TryWriteBatchPair(assignment, other, scope, batch):
                    index++;
                    break;
                case LetStatementSyntax let when TryWriteBatchVariable(let, scope, batch):
                case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } when TryWriteBatchField(assignment, scope, batch):
                case ForStatementSyntax inner when TryWriteBatchFor(inner, scope, batch):
                    break;
                default:
                    return false;
            }
        }

        foreach (var name in batch.Unused.Order(StringComparer.Ordinal))
        {
            _writer.WriteLine($"{batch.Total} += {name};");
        }

        batch.Unused = outer;
        return true;
    }

    private bool TryWriteBatchFor(ForStatementSyntax loop, Scope scope, BatchLoop batch)
    {
        if (loop.IsDestructuring)
        {
            return false;
        }

        var body = new Scope(scope);
        var name = loop.Identifier.Text;
        if (loop.Collection is not RangeExpressionSyntax range)
        {
            if (BatchListOf(loop.Collection, scope, batch) is not { } list)
            {
                return false;
            }

            var place = batch.Name("k");
            batch.AddWork($"{list.Code}.Items.Length", null);
            WriteBatchWork($"{list.Items}.Length", batch);
            _writer.WriteLine($"for (int {place} = 0; {place} < {list.Items}.Length; {place}++)");
            _writer.WriteLine("{");
            _writer.Indent();
            batch.Depth++;
            if (!TryWriteBatchObject(name, list, place, body, batch) || !TryWriteBatchBlock(loop.Body, body, batch))
            {
                return false;
            }

            batch.Depth--;
            _writer.Unindent();
            _writer.WriteLine("}");
            return true;
        }

        var start = EmitExpression(range.Start, scope);
        var end = EmitExpression(range.End, scope);
        if (range.Step is not null || range.IsInclusive || BatchIndex(start) is not { } from || BatchIndex(end) is not { } to)
        {
            return false;
        }

        var variable = batch.Name(name);
        var first = batch.Name("from");
        var last = batch.Name("to");
        var least = RangeOf(start).Min;
        _ = body.TryAdd(name, new VariableSymbol(VelaType.Int, false, variable)
        {
            Name = name,
            Range = new ValueRange(least, Math.Max(least, RangeOf(end).Max - 1)).Intersect(ValueRange.Int)
        });
        batch.AddWork($"((long){to} - {from})", Int128.Max(0, (Int128)RangeOf(end).Max - RangeOf(start).Min));
        _writer.WriteLine($"int {first} = {from};");
        _writer.WriteLine($"int {last} = {to};");
        WriteBatchWork($"(long){last} - {first}", batch);
        _writer.WriteLine($"for (int {variable} = {first}; {variable} < {last}; {variable}++)");
        _writer.WriteLine("{");
        _writer.Indent();
        batch.Depth++;
        if (!TryWriteBatchBlock(loop.Body, body, batch))
        {
            return false;
        }

        batch.Depth--;
        _writer.Unindent();
        _writer.WriteLine("}");
        return true;
    }

    private void WriteBatchWork(string steps, BatchLoop batch)
    {
        batch.CanFail = true;
        _writer.WriteLine($"{batch.Work} += {steps};");
        _writer.WriteLine($"if ({batch.Work} > VelaBatch.LargestWork)");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"goto {batch.Failed};");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
    }

    private bool TryWriteBatchVariable(LetStatementSyntax let, Scope scope, BatchLoop batch)
    {
        var name = let.Identifier.Text;
        if (let.Initializer is IndexExpressionSyntax element && BatchListOf(element.Receiver, scope, batch) is { } list)
        {
            if (BatchIndex(EmitExpression(element.Index, scope)) is not { } index || !HasType(let, list.Element))
            {
                return false;
            }

            if (batch.Depth == 0 && index.Contains(batch.Prefix, StringComparison.Ordinal) && batch.ChangedNames.Contains(name))
            {
                batch.OwnObjects++;
            }

            var place = batch.Name("at");
            batch.CanFail = true;
            _writer.WriteLine($"int {place} = {index};");
            _writer.WriteLine($"if ((uint){place} >= (uint){list.Items}.Length)");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine($"goto {batch.Failed};");
            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine();
            return TryWriteBatchObject(name, list, place, scope, batch);
        }

        var value = EmitExpression(let.Initializer, scope);
        if (!HasType(let, value.Type))
        {
            return false;
        }

        var variable = batch.Name(name);
        if (value.Type.IsSameAs(VelaType.Int))
        {
            if (BatchIndex(value) is not { } whole)
            {
                return false;
            }

            _writer.WriteLine($"int {variable} = {whole};");
            return scope.TryAdd(name, new VariableSymbol(VelaType.Int, false, variable) { Name = name, Range = RangeOf(value) });
        }

        if (!value.Type.IsSameAs(VelaType.Double) || BatchNumber(let.Initializer, scope, batch) is not { } number)
        {
            return false;
        }

        _writer.WriteLine($"double {variable} = {number};");
        return TryAddBatchNumber(let, variable, scope, batch);
    }

    private bool HasType(LetStatementSyntax let, VelaType type) => let.Type is null || TextOf(let.Type) == type.Name;

    private static bool TryAddBatchNumber(LetStatementSyntax let, string variable, Scope scope, BatchLoop batch)
    {
        // A field or a literal was not computed here, so nothing has to test it.
        if (Unwrap(let.Initializer) is not (MemberAccessExpressionSyntax or LiteralExpressionSyntax))
        {
            _ = batch.Unused.Add(variable);
        }

        return scope.TryAdd(let.Identifier.Text, new VariableSymbol(VelaType.Double, false, variable) { Name = let.Identifier.Text });
    }

    /// <summary>Declares a variable with an object of a list, and saves its fields if the loop changes them.</summary>
    /// <param name="place">The C# variable with the index, which is right.</param>
    private bool TryWriteBatchObject(string name, BatchList list, string place, Scope scope, BatchLoop batch)
    {
        var variable = batch.Name(name);
        _writer.WriteLine($"{CSharpType(list.Element)} {variable} = {list.Items}[{place}];");
        if (batch.ChangedNames.Contains(name))
        {
            // Objects that come from two lists could be the same, and only one of them knows the first values.
            if (batch.Lists.Values.Any(other => other != list && other.IsChanged && other.Element.IsSameAs(list.Element)))
            {
                return false;
            }

            list.IsChanged = true;
            var fields = batch.Fields.GetValueOrDefault(list.Element.Name) ?? [];
            var saved = batch.Name("v");
            _writer.WriteLine($"if (VelaBatch.IsNew(ref {list.Mark}, {place}))");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine($"int {saved} = {list.Count} * {fields.Count.ToString(CultureInfo.InvariantCulture)};");
            _writer.WriteLine($"{list.Places}[{list.Count}++] = {place};");
            foreach (var (index, field) in fields.Index())
            {
                _writer.WriteLine($"{list.Saved}[{saved} + {index.ToString(CultureInfo.InvariantCulture)}] = {variable}.{EscapeIdentifier(field)};");
            }

            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine();
        }

        batch.Objects[variable] = list;
        return scope.TryAdd(name, new VariableSymbol(list.Element, false, variable) { Name = name });
    }

    /// <summary>Returns a list of objects that is the same during the whole loop.</summary>
    private BatchList? BatchListOf(ExpressionSyntax expression, Scope scope, BatchLoop batch)
    {
        var list = EmitExpression(expression, scope);
        if (list.Type is not { Name: "List", TypeArguments: [{ TypeArguments.Count: 0 } element] }
            || !_objects.TryGetValue(element.Name, out var symbol) || symbol.Syntax.Kind != ObjectDeclarationKind.Class || symbol.GenericNames.Length > 0
            || list.Pure is not { Checks: 0, Steps.Count: 0, Kept.Count: 0 } pure || pure.Code.Contains(batch.Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        if (!batch.Lists.TryGetValue(pure.Code, out var known))
        {
            known = new BatchList(batch.Name("list"), pure.Code, element, symbol);
            batch.Lists.Add(pure.Code, known);
        }

        return known;
    }

    /// <summary>Returns the code of an Int that cannot fail.</summary>
    private static string? BatchIndex(ExpressionResult value) =>
        value.Type.IsSameAs(VelaType.Int) && PureOf(value) is { Checks: 0, Steps.Count: 0, Kept.Count: 0, MayBeMissing: false } pure ? pure.Code : null;

    private bool TryWriteBatchField(AssignmentExpressionSyntax assignment, Scope scope, BatchLoop batch)
    {
        if (BatchFieldOf(assignment.Target, scope, batch) is not { } field || BatchOperator(assignment) is not { } operation)
        {
            return false;
        }

        var isDivision = operation == "/";
        if ((isDivision ? BatchDivisor(assignment.Value, scope, batch) : BatchNumber(assignment.Value, scope, batch)) is not { } value)
        {
            return false;
        }

        ChangeBatchField(field, batch);
        var place = $"{field.Object}.{EscapeIdentifier(field.Name)}";
        var result = operation.Length == 0 ? value : $"{place} {operation} {value}";
        if (!batch.ReplacedFields.Contains(field.Name))
        {
            _writer.WriteLine($"{place} = {result};");
            return true;
        }

        var name = batch.Name("new");
        _writer.WriteLine($"double {name} = {result};");
        _writer.WriteLine($"{place} = {name};");
        _writer.WriteLine($"{batch.Total} += {name};");
        return true;
    }

    /// <summary>Returns the operator of an assignment, which is empty when it replaces the value, or null when a batch cannot do it.</summary>
    private static string? BatchOperator(AssignmentExpressionSyntax assignment) => assignment.EqualsToken.Kind switch
    {
        TokenKind.Equals => string.Empty,
        TokenKind.PlusEquals => "+",
        TokenKind.MinusEquals => "-",
        TokenKind.StarEquals => "*",
        TokenKind.SlashEquals => "/",
        _ => null
    };

    private static void ChangeBatchField((string Object, string Name, BatchList List) field, BatchLoop batch)
    {
        var type = field.List.Element.Name;
        if (!batch.Changed.TryGetValue(type, out var fields))
        {
            batch.Changed.Add(type, fields = []);
        }

        if (!fields.Contains(field.Name))
        {
            fields.Add(field.Name);
        }
    }

    /// <summary>Returns a real field of an object of a list.</summary>
    private (string Object, string Name, BatchList List)? BatchFieldOf(ExpressionSyntax expression, Scope scope, BatchLoop batch) =>
        expression is MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax receiver } member
        && scope.TryLookup(receiver.Identifier.Text, out var variable) && batch.Objects.TryGetValue(variable.CSharpCode, out var list)
        && BatchField(list, member.Member.Text) >= 0
            ? (variable.CSharpCode, member.Member.Text, list)
            : null;

    /// <summary>Returns the position of a real field in its class, or -1.</summary>
    private int BatchField(BatchList list, string name)
    {
        var fields = list.Symbol.Syntax.Members.OfType<ObjectFieldSyntax>().ToArray();
        var index = Array.FindIndex(fields, field => field.Identifier.Text == name);
        return index >= 0 && ResolveType(fields[index].Type, [], fields[index].Type.Span).IsSameAs(VelaType.Double) ? index : -1;
    }

    /// <summary>Returns the code of a real number without its checks, after writing what the batch has to test apart.</summary>
    private string? BatchNumber(ExpressionSyntax expression, Scope scope, BatchLoop batch)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return BatchNumber(group.Expression, scope, batch);
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus, Operand: not LiteralExpressionSyntax } negation:
                return BatchNumber(negation.Operand, scope, batch) is { } operand ? $"(-{operand})" : null;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus } sum when Unwrap(sum.Left) is BinaryExpressionSyntax
                && TryBatchPair(sum.Left, sum.Right, scope, batch) is { IsRepeated: false } both:
                var terms = batch.Name("terms");
                _writer.WriteLine($"var {terms} = {both.Code};");
                return $"({Lane(terms, 0)} + {Lane(terms, 1)})";
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash } binary:
                return BatchNumber(binary.Left, scope, batch) is { } left
                    && (binary.OperatorToken.Kind == TokenKind.Slash ? BatchDivisor(binary.Right, scope, batch) : BatchNumber(binary.Right, scope, batch)) is { } right
                        ? $"({left} {binary.OperatorToken.Text} {right})"
                        : null;
            case CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Member.Text: "sqrt" or "abs" } function, Arguments: [{ IsNamed: false } argument] } call when IsMathFunction(call):
                return BatchNumber(argument.Expression, scope, batch) is { } value
                    ? $"global::System.Math.{(function.Member.Text == "sqrt" ? "Sqrt" : "Abs")}({value})"
                    : null;
            case NameExpressionSyntax name when scope.TryLookup(name.Identifier.Text, out var variable) && variable.Type.IsSameAs(VelaType.Double) && variable.CSharpCode.StartsWith(batch.Prefix, StringComparison.Ordinal):
                _ = batch.Unused.Remove(variable.CSharpCode);
                return variable.CSharpCode;
        }

        var result = EmitExpression(expression, scope);
        if (!result.Type.IsSameAs(VelaType.Double) || PureOf(result) is not { Kept.Count: 0 } pure)
        {
            return null;
        }

        foreach (var step in pure.Steps)
        {
            _writer.WriteLine($"{step.Type} {step.Name} = {step.Code};");
            _writer.WriteLine($"{batch.Total} += {step.Name};");
        }

        return pure.Code;
    }

    /// <summary>Returns the code of a divisor. A division by infinity gives zero, so the batch tests what it divides by.</summary>
    private string? BatchDivisor(ExpressionSyntax expression, Scope scope, BatchLoop batch)
    {
        var divisor = BatchNumber(expression, scope, batch);
        if (divisor is null || Unwrap(expression) is LiteralExpressionSyntax or MemberAccessExpressionSyntax)
        {
            return divisor;
        }

        var name = batch.Name("divisor");
        _writer.WriteLine($"double {name} = {divisor};");
        _writer.WriteLine($"{batch.Total} += {name};");
        return name;
    }

    /// <summary>Declares two variables that the same operations compute, such as the distances in two directions.</summary>
    private bool TryWriteBatchPair(LetStatementSyntax first, LetStatementSyntax second, Scope scope, BatchLoop batch)
    {
        if (!HasType(first, VelaType.Double) || !HasType(second, VelaType.Double)
            || OperationTree.Walk(second.Initializer).Any(node => node is NameExpressionSyntax name && name.Identifier.Text == first.Identifier.Text)
            || TryBatchPair(first.Initializer, second.Initializer, scope, batch) is not { IsRepeated: false } pair)
        {
            return false;
        }

        var vector = batch.Name("pair");
        _writer.WriteLine($"var {vector} = {pair.Code};");
        foreach (var (lane, let) in new[] { first, second }.Index())
        {
            var variable = batch.Name(let.Identifier.Text);
            _writer.WriteLine($"double {variable} = {Lane(vector, lane)};");
            batch.Lanes[variable] = (vector, lane);
            if (!TryAddBatchNumber(let, variable, scope, batch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Changes two fields that are together in memory with the same operations.</summary>
    private bool TryWriteBatchPair(AssignmentExpressionSyntax first, AssignmentExpressionSyntax second, Scope scope, BatchLoop batch)
    {
        // The second assignment runs before the first one ends, so it cannot read what that one writes.
        if (first.EqualsToken.Kind != second.EqualsToken.Kind || BatchOperator(first) is not { } operation || operation == "/"
            || BatchFieldsOf(first.Target, second.Target, scope, batch) is not { } fields
            || OperationTree.Walk(second.Value).Any(node => node is MemberAccessExpressionSyntax read && read.Member.Text == fields.First.Name)
            || TryBatchPair(first.Value, second.Value, scope, batch) is not { } pair)
        {
            return false;
        }

        ChangeBatchField(fields.First, batch);
        ChangeBatchField(fields.Second, batch);
        var place = $"{fields.First.Object}.{EscapeIdentifier(fields.First.Name)}";
        var result = operation.Length == 0 ? pair.Code : $"VelaBatch.Load(in {place}, {batch.Shift}) {operation} {pair.Code}";
        if (!batch.ReplacedFields.Contains(fields.First.Name) && !batch.ReplacedFields.Contains(fields.Second.Name))
        {
            _writer.WriteLine($"VelaBatch.Store(ref {place}, {batch.Shift}, {result});");
            return true;
        }

        var name = batch.Name("new");
        _writer.WriteLine($"var {name} = {result};");
        _writer.WriteLine($"VelaBatch.Store(ref {place}, {batch.Shift}, {name});");
        _writer.WriteLine($"{batch.Total} += {Lane(name, 0)} + {Lane(name, 1)};");
        return true;
    }

    /// <summary>Returns two real fields of the same object that follow each other in its class.</summary>
    private ((string Object, string Name, BatchList List) First, (string Object, string Name, BatchList List) Second)? BatchFieldsOf(
        ExpressionSyntax first, ExpressionSyntax second, Scope scope, BatchLoop batch)
    {
        if (BatchFieldOf(first, scope, batch) is not { } one || BatchFieldOf(second, scope, batch) is not { } two || one.Object != two.Object
            || BatchField(two.List, two.Name) != BatchField(one.List, one.Name) + 1)
        {
            return null;
        }

        _ = batch.Together.Add((one.List, EscapeIdentifier(one.Name), EscapeIdentifier(two.Name)));
        return (one, two);
    }

    /// <summary>Returns the vector with the values of two expressions that do the same operations, or null if they do not.</summary>
    private BatchPair? TryBatchPair(ExpressionSyntax first, ExpressionSyntax second, Scope scope, BatchLoop batch)
    {
        var start = _writer.Length;
        var pair = BatchPairOf(Unwrap(first), Unwrap(second), scope, batch);
        if (pair is null)
        {
            _writer.Truncate(start);
        }

        return pair;
    }

    private BatchPair? BatchPairOf(ExpressionSyntax first, ExpressionSyntax second, Scope scope, BatchLoop batch)
    {
        if (TextOf(first) == TextOf(second))
        {
            return IsPlainCode(first) && BatchNumber(first, scope, batch) is { } number ? new BatchPair($"VelaBatch.Both({number})", true) : null;
        }

        switch (first, second)
        {
            case (NameExpressionSyntax one, NameExpressionSyntax two):
                if (!scope.TryLookup(one.Identifier.Text, out var left) || !scope.TryLookup(two.Identifier.Text, out var right)
                    || !batch.Lanes.TryGetValue(left.CSharpCode, out var start) || !batch.Lanes.TryGetValue(right.CSharpCode, out var end)
                    || start.Vector != end.Vector || (start.Lane, end.Lane) != (0, 1))
                {
                    return null;
                }

                _ = batch.Unused.Remove(left.CSharpCode);
                _ = batch.Unused.Remove(right.CSharpCode);
                return new BatchPair(start.Vector, false);
            case (MemberAccessExpressionSyntax, MemberAccessExpressionSyntax):
                return BatchFieldsOf(first, second, scope, batch) is { } fields
                    ? new BatchPair($"VelaBatch.Load(in {fields.First.Object}.{EscapeIdentifier(fields.First.Name)}, {batch.Shift})", false)
                    : null;
            case (UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } one, UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } two):
                return BatchPairOf(Unwrap(one.Operand), Unwrap(two.Operand), scope, batch) is { } operand ? operand with { Code = $"(-{operand.Code})" } : null;
            case (BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash } one, BinaryExpressionSyntax two)
                when one.OperatorToken.Kind == two.OperatorToken.Kind:
                if (BatchPairOf(Unwrap(one.Left), Unwrap(two.Left), scope, batch) is not { } before)
                {
                    return null;
                }

                if (one.OperatorToken.Kind != TokenKind.Slash)
                {
                    return BatchPairOf(Unwrap(one.Right), Unwrap(two.Right), scope, batch) is { } after
                        ? new BatchPair($"({before.Code} {one.OperatorToken.Text} {after.Code})", before.IsRepeated && after.IsRepeated)
                        : null;
                }

                return TextOf(one.Right) == TextOf(two.Right) && IsPlainCode(one.Right) && BatchDivisor(one.Right, scope, batch) is { } divisor
                    ? before with { Code = $"({before.Code} / VelaBatch.Both({divisor}))" }
                    : null;
            default:
                return null;
        }
    }

    /// <summary>Whether an expression calls no function of the program, which could read a field that is about to change.</summary>
    private bool IsPlainCode(ExpressionSyntax expression) => OperationTree.Walk(expression).OfType<CallExpressionSyntax>().All(IsPlainCall);

    private bool IsPlainCall(CallExpressionSyntax call) =>
        IsMathFunction(call) || (call.Callee is NameExpressionSyntax name && TryGetNumericType(name.Identifier.Text, out _));

    private static string Lane(string vector, int lane) => $"VelaBatch.{(lane == 0 ? "Low" : "High")}({vector})";

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression) => expression is ParenthesizedExpressionSyntax group ? Unwrap(group.Expression) : expression;

    private string TextOf(SyntaxNode node) => _source.Text.Substring(node.Span.Start, node.Span.Length);
}
