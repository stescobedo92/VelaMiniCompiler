using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop that computes several elements at the same time and chooses what each one keeps, for loops such as
/// <c>let c = a[i - d] + k; if c &gt; b[i] { b[i] = c; }</c>. Shortest paths, tables of dynamic programming and the least or the
/// greatest of each column are computed in this way. It goes before the normal loop, which finishes the work and reports the
/// failures.
/// </summary>
/// <remarks>
/// <para>
/// Each condition is a mask, and the statements that depend on it keep the old value of the other elements. An operation only
/// fails in the elements whose conditions reach it, so the loop stops before the first block where the normal one fails.
/// </para>
/// <para>
/// A block reads everything before it writes anything. This is right when an iteration reads what a later one writes, or what
/// one at least a block earlier has written. The loop looks at the distance between the elements before it starts.
/// </para>
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // With more operations than these in each element, a block of four vectors, or of two, does not fit in the registers.
    private const int MaximumOperationsOfFourLanes = 8;
    private const int MaximumOperationsOfTwoLanes = 16;

    // Each block repeats the body for each of its vectors, so a very long one would be a lot of code.
    private const int MaximumChoiceNodes = 160;

    // Comparing whole numbers of 64 bits takes several instructions, so two at a time are not faster than one after the other.
    private const int LeastLanesOfLongChoices = 4;

    // An element that fewer iterations before have written is never far enough for a block, as in VelaChoices.AreFar.
    private const int LeastChoiceDistance = 8;

    // The instructions of the normal loop that take as long as calling the blocks, and as finding the elements of a window or the
    // distance between two.
    private const int CallInstructions = 30;
    private const int PlaceInstructions = 14;
    private const int LeastChoiceIterations = 12;

    // An index that is a sum of others has their code, so the code could double with each name.
    private const int MaximumIndexNodes = 40;

    // The smallest vectors, in bytes. The compiler does not know which ones the program will have.
    private const int LeastVectorSize = 16;

    // A processor starts about twice as many plain instructions as vector ones in each cycle.
    private const int PlainInstructionsPerVector = 2;

    // A division or a square root of a vector of 128 bits takes as long as this number of other instructions.
    private const int DivisionInstructions = 10;

    // The normal loop looks at the length of a collection before it reads an element, unless the program tests its indexes once.
    // The rule does not know yet whether it will, and counts the length.
    private const int LoadInstructions = 3;

    // What a vector needs to test an operation. With whole numbers it also has to copy an operand that it uses again.
    private const int RealTestInstructions = 2;
    private const int WholeTestInstructions = 5;

    // The instructions that an iteration of the normal loop needs only to advance.
    private const int LoopInstructions = 3;

    // What it takes to find the chosen elements of a vector, when only some of them are chosen, and to write them in each window.
    private const int ScanInstructions = 6;
    private const int ChosenStoreInstructions = 4;

    private const string VectorClass = "global::System.Numerics.Vector";

    /// <summary>The first and the last iteration of a loop that changes a number by one.</summary>
    /// <param name="Loop">The loop.</param>
    /// <param name="Name">The name of the variable of the loop.</param>
    /// <param name="Cursor">The variable of the loop.</param>
    /// <param name="Count">The C# code with the number of iterations.</param>
    /// <param name="Start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="IsUp">Whether the variable grows.</param>
    /// <param name="Conditions">What has to be true before the loop.</param>
    private sealed record ChoiceRange(SyntaxNode Loop, string Name, VariableSymbol Cursor, string Count, string Start, bool IsUp, params string[] Conditions);

    /// <summary>The elements of a collection that the iterations of a loop use.</summary>
    private sealed class ChoiceWindow(string name, IndexExpressionSyntax syntax, string first, string collection, bool isRepeated)
    {
        public string Name { get; } = name;

        public IndexExpressionSyntax Syntax { get; } = syntax;

        /// <summary>Gets the C# code of the index of the first iteration, before the loop.</summary>
        public string First { get; } = first;

        public string Collection { get; } = collection;

        /// <summary>Gets whether all the iterations use the same element.</summary>
        public bool IsRepeated { get; } = isRepeated;

        public bool IsList { get; init; }

        /// <summary>
        /// Gets or sets the code of the value that the elements have at this point of the iteration, or null when the loop has not
        /// read them.
        /// </summary>
        public Func<int, string>? Value { get; set; }

        public bool IsWritten { get; set; }

        /// <summary>Gets or sets whether every iteration writes the element.</summary>
        public bool IsAlwaysWritten { get; set; }

        /// <summary>
        /// Gets or sets whether every iteration uses the element. If one does not, another task can be using it, and writing the
        /// same value again would lose what that task writes.
        /// </summary>
        public bool IsAlwaysUsed { get; set; }

        /// <summary>Gets or sets the mask of the iterations that write the element, when not all of them do.</summary>
        public Func<int, string>? Stored { get; set; }

        /// <summary>Gets or sets the code of the values to write in those iterations. The ones of the others do not matter.</summary>
        public Func<int, string>? StoredValue { get; set; }

        /// <summary>Gets the windows that an iteration writes before it reads this one.</summary>
        public HashSet<ChoiceWindow> WrittenBefore { get; } = new(ReferenceEqualityComparer.Instance);
    }

    private sealed class ChoiceLoop(string prefix, VectorLoop names, VelaType element, int direction)
    {
        private int _names;

        public VectorLoop Names { get; } = names;

        public VelaType Element { get; } = element;

        public string Type { get; } = CSharpType(element);

        public bool IsReal { get; } = IsReal(element);

        /// <summary>Gets how much the variable of the loop changes in each iteration, which is 1 or -1.</summary>
        public int Direction { get; } = direction;

        /// <summary>Gets or sets how much the indexes change in each iteration, or 0 when it is not known yet.</summary>
        public int IndexStep { get; set; }

        /// <summary>Gets what the method of the loop receives: the C# type, the name and the value of each parameter.</summary>
        public List<(string Type, string Name, string Value)> Parameters { get; } = [];

        /// <summary>Gets the lines that find the elements of each window.</summary>
        public List<string> Setup { get; } = [];

        public List<string> References { get; } = [];

        /// <summary>Gets the lines that compute the values of a vector. None of them changes an element.</summary>
        public List<Func<int, string>> Body { get; } = [];

        public int Operations { get; set; }

        /// <summary>Gets how many instructions a vector needs.</summary>
        public int VectorInstructions { get; private set; }

        /// <summary>
        /// Gets or sets how many instructions each iteration of the normal loop needs, without the ones that some do not reach.
        /// </summary>
        public int NormalInstructions { get; set; } = LoopInstructions;

        /// <summary>
        /// Gets whether the blocks are not slower than the normal loop when no condition is true. They compute everything for all
        /// the elements, while the normal loop skips what is under a condition.
        /// </summary>
        public bool IsWorthIt => SavedInstructions >= 0;

        /// <summary>Gets the number of elements in the smallest vector that the loop runs with.</summary>
        private int Lanes => IsLongComparison ? LeastLanesOfLongChoices : LeastVectorSize / Size;

        /// <summary>
        /// Gets the windows in which the blocks write only the chosen elements, by their masks. The chosen elements of a mask are
        /// found once.
        /// </summary>
        public IEnumerable<IGrouping<string, ChoiceWindow>> Scans =>
            Windows.Values.Where(static window => window is { IsWritten: true, IsAlwaysUsed: false }).GroupBy(static window => window.Stored!(0));

        /// <summary>Gets how many instructions of the normal loop a vector saves when no condition is true.</summary>
        private int SavedInstructions
        {
            get
            {
                // A scan needs two more instructions to know that no element is chosen.
                var stores = Windows.Values.Count(static window => window is { IsWritten: true, IsAlwaysUsed: true }) + (Scans.Count() * 2);
                return (NormalInstructions * Lanes) - ((VectorInstructions + stores) * PlainInstructionsPerVector);
            }
        }

        /// <summary>Gets whether the loop only runs with vectors of 256 bits, because it compares whole numbers of 64.</summary>
        public bool IsLongComparison => Compares && Element.IsSameAs(VelaType.Long);

        /// <summary>Gets the size of an element in bytes.</summary>
        private int Size => Element.IsSameAs(VelaType.Long) || Element.IsSameAs(VelaType.Double) ? 8 : 4;

        /// <summary>Gets or sets whether an operation of the loop can fail.</summary>
        public bool HasTests { get; set; }

        /// <summary>Gets or sets whether the loop compares numbers, instead of only computing them.</summary>
        public bool Compares { get; set; }

        public string Tests { get; } = prefix + "Tests";

        public string Position { get; } = prefix + "Position";

        public Dictionary<string, ChoiceWindow> Windows { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Gets the elements that all the iterations read and that one of them may write, each one with the name of its place.
        /// </summary>
        public List<(ChoiceWindow Written, ChoiceWindow Read, string Place)> SharedElements { get; } = [];

        /// <summary>Gets the numbers that each iteration declares, with the values that they have at this point.</summary>
        public Dictionary<string, Func<int, string>> Variables { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the numbers that are the same in all the iterations.</summary>
        public Dictionary<string, string> Repeated { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the numbers of the vectors that only repeat one, by the names of the vectors.</summary>
        public Dictionary<string, string> Scalars { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the names of the conditions that are true in all the iterations of each mask.</summary>
        public Dictionary<string, HashSet<string>> Facts { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Gets the results of the operations by their code, and the masks in which each one has a test. The condition and the
        /// body of an <c>if</c> often compute the same.
        /// </summary>
        public Dictionary<string, (Func<int, string> Result, List<HashSet<string>> Tested)> Results { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets how many nodes the value of each name of an index has, with the ones of the names that it uses.</summary>
        public Dictionary<string, int> IndexNodes { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the names that the body has used or declared.</summary>
        public HashSet<string> Used { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the names of the blocks that have ended, which would now be other variables.</summary>
        public HashSet<string> Ended { get; } = new(StringComparer.Ordinal);

        /// <summary>Returns the parameter that receives a value, which is the same one for the same value.</summary>
        public string Parameter(string type, string kind, string value)
        {
            if (Parameters.Find(parameter => parameter.Type == type && parameter.Value == value) is { Name: { } known })
            {
                return known;
            }

            var name = Name(kind);
            Parameters.Add((type, name, value));
            return name;
        }

        /// <summary>Returns the number of iterations that pay for what goes before the first block.</summary>
        /// <param name="places">The number of windows and distances that the blocks need.</param>
        public int LeastIterations(int places)
        {
            // Some condition is true in most loops. Then the normal loop does more, and the vectors may have to find the elements
            // that they write.
            var scans = Scans.Sum(static scan => ScanInstructions + (ChosenStoreInstructions * scan.Count()));
            var saved = Math.Max(SavedInstructions - scans, NormalInstructions * Lanes / 4);
            return Math.Max(LeastChoiceIterations, ((CallInstructions + (PlaceInstructions * places)) * Lanes / saved) + 1);
        }

        /// <summary>Adds the instructions of a step, in a vector and in the normal loop.</summary>
        public void Spend(int vector, int normal)
        {
            VectorInstructions += vector;
            NormalInstructions += normal;
        }

        public string Name(string kind) => $"{prefix}{kind}{(_names++).ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Returns the lines that do the first iterations of a loop over a range in blocks, or null if it does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    private List<string>? ChoiceLoopLines(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end)
    {
        // As in a while: a function with an array in the stack or in bits keeps the loops that it had before the blocks.
        if (_localStorage || !variable.Type.IsSameAs(VelaType.Int) || (range.Step is not null && !IsOne(range.Step, out _)))
        {
            return null;
        }

        var isUp = range.Step is null || (IsOne(range.Step, out var isNegative) && !isNegative);
        var count = $"(long){(isUp ? end : start)} - {(isUp ? start : end)}{(range.IsInclusive ? " + 1" : string.Empty)}";
        return ChoiceLines(loop.Body.Statements, scope, identifier, new ChoiceRange(loop.Syntax, loop.Syntax.Identifier.Text, variable, count, start, isUp));

        static bool IsOne(ExpressionSyntax step, out bool isNegative)
        {
            var value = Unwrap(step);
            isNegative = value is UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus };
            return IsLiteralOne(value is UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation ? Unwrap(negation.Operand) : value);
        }
    }

    /// <summary>
    /// Returns the lines that do the first iterations of a <c>while</c> in blocks, when its last statement adds one to the
    /// variable of its condition, or subtracts one from it.
    /// </summary>
    private List<string>? ChoiceWhileLines(HirWhile loop, Scope scope)
    {
        if (!_optimize || _hasClosures || _hasShortRows || _localStorage || _diagnostics.HasErrors
            || loop.Body.Statements is not [.., _, ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax cursor } assignment }]
            || AddedValue(assignment) is not var (operation, added) || !IsLiteralOne(added)
            || Unwrap(loop.Condition) is not BinaryExpressionSyntax comparison
            || !scope.TryLookup(cursor.Identifier.Text, out var variable)
            || variable is not { Mutable: true, Kind: BindingKind.Local or BindingKind.Parameter, Shared: null, Value: null } || !variable.Type.IsSameAs(VelaType.Int))
        {
            return null;
        }

        var name = cursor.Identifier.Text;
        var isLeft = IsCursor(comparison.Left);
        var limit = isLeft ? comparison.Right : comparison.Left;
        var isUp = operation == "+";
        var order = isLeft ? comparison.OperatorToken.Kind : Mirror(comparison.OperatorToken.Kind);
        if (!(isLeft || IsCursor(comparison.Right)) || !IsPlainArithmetic(limit) || OperationTree.Walk(limit).Any(node => node is IndexExpressionSyntax || IsCursor(node))
            || order is not (TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual) || order is TokenKind.Less or TokenKind.LessOrEqual != isUp)
        {
            return null;
        }

        return Attempt<List<string>>(() =>
        {
            var value = EmitExpression(limit, scope);
            if (ElementIndex(value) is not { } end)
            {
                return null;
            }

            var conditions = new List<string>();
            RequireNoOverflow(value, conditions);
            var isInclusive = order is TokenKind.LessOrEqual or TokenKind.GreaterOrEqual;
            if (isInclusive)
            {
                // After the last iteration the variable goes one further, which fails at the end of the type.
                conditions.Add($"{end} != int.{(isUp ? "MaxValue" : "MinValue")}");
            }

            var identifier = _rangeIdentifier.ToString(CultureInfo.InvariantCulture);
            var count = (isUp ? $"(long)({end}) - {variable.CSharpCode}" : $"(long){variable.CSharpCode} - ({end})") + (isInclusive ? " + 1" : string.Empty);
            var lines = ChoiceLines([.. loop.Body.Statements.SkipLast(1)], scope, identifier, new ChoiceRange(loop.Syntax, name, variable, count, variable.CSharpCode, isUp, [.. conditions]));
            if (lines is not null)
            {
                _rangeIdentifier++;
            }

            return lines;
        });

        bool IsCursor(SyntaxNode node) => node is NameExpressionSyntax used && used.Identifier.Text == name;
    }

    private static bool IsLiteralOne(ExpressionSyntax expression) => Unwrap(expression) is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: 1L } };

    private List<string>? ChoiceLines(IReadOnlyList<StatementSyntax> statements, Scope scope, string identifier, ChoiceRange range)
    {
        // The first element that the loop changes gives the type of all the numbers.
        var nodes = statements.SelectMany(static statement => OperationTree.Walk(statement)).Take(MaximumChoiceNodes + 1).ToArray();
        if (_semantic is not null || nodes.Length > MaximumChoiceNodes || !Array.TrueForAll(nodes, IsChoiceNode)
            || nodes.OfType<AssignmentExpressionSyntax>().Select(static assignment => assignment.Target).OfType<IndexExpressionSyntax>().FirstOrDefault() is not { } target)
        {
            return null;
        }

        return Attempt<List<string>>(() =>
        {
            var prefix = "__velaChoice" + identifier;
            var (first, last, count) = (prefix + "First", prefix + "Last", prefix + "Count");
            var names = new VectorLoop(identifier, range.Name, IterationScope(scope, range.Name, range.Cursor, first), IterationScope(scope, range.Name, range.Cursor, last), count);
            if (!IsPlainArithmetic(target.Receiver) || names.Varies(target.Receiver)
                || EmitExpression(target.Receiver, names.First).Type is not { Name: "Array" or "List", TypeArguments: [var element] } || !(HasRange(element) || IsReal(element)))
            {
                return null;
            }

            names.Element = element;
            var loop = new ChoiceLoop(prefix, names, element, range.IsUp ? 1 : -1);
            _ = loop.Used.Add(range.Name);
            if (!TryWriteChoices(statements, null, loop) || WriteChoiceLoop(loop, range, prefix, first, last) is not { } lines)
            {
                return null;
            }

            Decision(range.Loop, true, loop.IsLongComparison
                ? "Chose the values of several elements at once, with scalar fallback, for processors with vectors of 256 bits (--cpu x86-64-v3)"
                : "Chose the values of several elements at once, with scalar fallback");
            return lines;
        });
    }

    /// <summary>Whether a part of a loop only computes numbers, so that writing it again changes nothing else in the program.</summary>
    private bool IsChoiceNode(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => IsMathFunction(call) && call.Arguments.All(static argument => !argument.IsNamed),
        LiteralExpressionSyntax or NameExpressionSyntax or MemberAccessExpressionSyntax or IndexExpressionSyntax or ParenthesizedExpressionSyntax or UnaryExpressionSyntax
            or BinaryExpressionSyntax or AssignmentExpressionSyntax or IfExpressionSyntax or CallArgumentSyntax or TypeSyntax or BlockSyntax or ElseClauseSyntax
            or LetStatementSyntax or VarStatementSyntax or IfStatementSyntax or ExpressionStatementSyntax => true,
        _ => false
    };

    /// <summary>Writes some statements for the iterations of a mask, or for all of them.</summary>
    private bool TryWriteChoices(IReadOnlyList<StatementSyntax> statements, Func<int, string>? mask, ChoiceLoop loop)
    {
        var declared = new List<string>();
        foreach (var statement in statements)
        {
            var isWritten = statement switch
            {
                LetStatementSyntax let => TryDeclareChoice(let.Identifier.Text, let.Type, let.Initializer, let, mask, loop, declared),
                VarStatementSyntax variable => TryDeclareChoice(variable.Identifier.Text, variable.Type, variable.Initializer, null, mask, loop, declared),
                IfStatementSyntax conditional => TryWriteLeast(conditional, mask, loop) || TryWriteBranches(conditional, mask, loop),
                ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } => TryAssignChoice(assignment, mask, loop),
                _ => false
            };
            if (!isWritten)
            {
                return false;
            }
        }

        foreach (var name in declared)
        {
            _ = loop.Variables.Remove(name);
            _ = loop.Names.Slopes.Remove(name);
            _ = loop.Names.Values.Remove(name);
            _ = loop.Ended.Add(name);
        }

        return true;
    }

    /// <summary>Declares a variable of the body for the iterations of a mask.</summary>
    /// <param name="let">The statement when the variable cannot change, or null.</param>
    private bool TryDeclareChoice(string name, TypeSyntax? annotation, ExpressionSyntax initializer, LetStatementSyntax? let, Func<int, string>? mask, ChoiceLoop loop, List<string> declared)
    {
        // The loop only knows one variable for each name.
        if (!UsesKnownNames(initializer, loop) || !loop.Used.Add(name))
        {
            return false;
        }

        var names = loop.Names;
        VariableSymbol first;
        VariableSymbol last;
        if (let is not null && !OperationTree.Walk(initializer).Any(static node => node is IndexExpressionSyntax) && IsPlainArithmetic(initializer) && Slope(initializer, names) is { } slope
            && EmitExpression(initializer, names.First) is var from && EmitExpression(initializer, names.Last) is var to && ElementIndex(from) is not null && ElementIndex(to) is not null)
        {
            // It can be the index of an element.
            var nodes = OperationTree.Walk(initializer).Sum(node => node is NameExpressionSyntax used ? loop.IndexNodes.GetValueOrDefault(used.Identifier.Text, 1) : 1);
            if ((annotation is not null && TextOf(annotation) != from.Type.Name) || nodes > MaximumIndexNodes)
            {
                return false;
            }

            loop.IndexNodes.Add(name, nodes);

            RequireNoOverflow(from, names.Conditions);
            RequireNoOverflow(to, names.Conditions);
            names.Slopes[name] = slope;
            names.Integers.Add(let);
            first = new VariableSymbol(from.Type, false, name) { Name = name, Value = from };
            last = new VariableSymbol(to.Type, false, name) { Name = name, Value = to };
        }
        else
        {
            if ((annotation is not null && TextOf(annotation) != loop.Element.Name) || !HasElementType(initializer, loop) || ChoiceOf(initializer, mask, loop) is not { } value)
            {
                return false;
            }

            loop.Variables[name] = Named(value, "Number", loop);
            names.Values[name] = null;
            var range = let is not null && HasRange(loop.Element) ? RangeOf(EmitExpression(initializer, names.First)) : (ValueRange?)null;
            first = last = new VariableSymbol(loop.Element, let is null, name) { Name = name, Range = range };
        }

        declared.Add(name);
        return names.First.TryAdd(name, first) && names.Last.TryAdd(name, last);
    }

    /// <summary>
    /// Records the names of an expression. Returns false when one of them belongs to a block that has ended, because here it is
    /// another variable.
    /// </summary>
    private static bool UsesKnownNames(SyntaxNode node, ChoiceLoop loop)
    {
        foreach (var name in OperationTree.Walk(node).OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text))
        {
            _ = loop.Used.Add(name);
            if (loop.Ended.Contains(name))
            {
                return false;
            }
        }

        return true;
    }

    private bool HasElementType(ExpressionSyntax expression, ChoiceLoop loop) => EmitExpression(expression, loop.Names.First).Type.IsSameAs(loop.Element);

    private static Func<int, string> Named(Func<int, string> value, string kind, ChoiceLoop loop)
    {
        var name = loop.Name(kind);
        loop.Body.Add(lane => $"var {InLane(name, lane)} = {value(lane)};");
        return lane => InLane(name, lane);
    }

    private static string InLane(string name, int lane) => $"{name}_{lane.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Writes <c>if value &lt; element { element = value; }</c>, which is the smaller of two numbers. The value is computed once,
    /// because nothing changes between the condition and the assignment.
    /// </summary>
    private bool TryWriteLeast(IfStatementSyntax conditional, Func<int, string>? mask, ChoiceLoop loop)
    {
        if (conditional.ElseClause is not null || Unwrap(conditional.Condition) is not BinaryExpressionSyntax comparison
            || conditional.ThenBlock.Statements is not [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { IsCompound: false } assignment }])
        {
            return false;
        }

        var isLeft = KeptElements.IsSame(comparison.Right, assignment.Target) && KeptElements.IsSame(comparison.Left, assignment.Value);
        var operation = isLeft ? comparison.OperatorToken.Kind : Mirror(comparison.OperatorToken.Kind);
        if ((!isLeft && !(KeptElements.IsSame(comparison.Left, assignment.Target) && KeptElements.IsSame(comparison.Right, assignment.Value)))
            || operation is not (TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual)
            || !UsesKnownNames(comparison, loop) || !HasElementType(assignment.Value, loop) || !HasElementType(assignment.Target, loop)
            || ChoiceOf(comparison.Left, mask, loop) is not { } left || ChoiceOf(comparison.Right, mask, loop) is not { } right)
        {
            return false;
        }

        loop.Operations++;
        loop.Compares = true;
        loop.Spend(vector: 1, normal: 2);
        if (mask is null && !loop.IsReal && !(assignment.Target is IndexExpressionSyntax index && ChoiceWindowOf(index, loop) is { IsList: true }))
        {
            // Two whole numbers that are equal are the same. The zeros of real numbers can have another sign, and a list has to
            // know whether something has changed.
            var method = operation is TokenKind.Less or TokenKind.LessOrEqual ? "Min" : "Max";
            return StoreChoice(assignment.Target, lane => $"{VectorClass}.{method}({left(lane)}, {right(lane)})", null, loop);
        }

        var test = NamedMask(Comparison(comparison.OperatorToken.Kind, left, right, loop)!, loop);
        return StoreChoice(assignment.Target, isLeft ? left : right, And(mask, test, loop), loop);
    }

    private static Func<int, string>? Comparison(TokenKind operation, Func<int, string> left, Func<int, string> right, ChoiceLoop loop)
    {
        var method = operation switch
        {
            TokenKind.EqualsEquals or TokenKind.BangEquals => "Equals",
            TokenKind.Less => "LessThan",
            TokenKind.LessOrEqual => "LessThanOrEqual",
            TokenKind.Greater => "GreaterThan",
            TokenKind.GreaterOrEqual => "GreaterThanOrEqual",
            _ => null
        };
        var denies = operation == TokenKind.BangEquals ? "~" : string.Empty;
        return method is null ? null : lane => $"{denies}{VectorClass}.{method}<{loop.Type}>({left(lane)}, {right(lane)})";
    }

    /// <summary>Writes both branches of a condition, each one with its mask.</summary>
    private bool TryWriteBranches(IfStatementSyntax conditional, Func<int, string>? mask, ChoiceLoop loop)
    {
        if (!UsesKnownNames(conditional.Condition, loop) || TestOf(conditional.Condition, mask, loop) is not { } test)
        {
            return false;
        }

        test = NamedMask(test, loop);
        return TryWriteEither(
            () => TryWriteChoices(conditional.ThenBlock.Statements, And(mask, test, loop), loop),
            () => conditional.ElseClause is not { } otherwise
                || TryWriteChoices(otherwise.ElseIf is { } next ? [next] : otherwise.Block.Statements, AndNot(mask, test, loop), loop),
            loop);
    }

    /// <summary>Writes two branches. Each iteration of the normal loop goes through one of them, which can be the shorter one.</summary>
    private static bool TryWriteEither(Func<bool> writeOne, Func<bool> writeOther, ChoiceLoop loop)
    {
        var before = loop.NormalInstructions;
        if (!writeOne())
        {
            return false;
        }

        var one = loop.NormalInstructions;
        loop.NormalInstructions = before;
        if (!writeOther())
        {
            return false;
        }

        loop.NormalInstructions = Math.Min(one, loop.NormalInstructions);
        return true;
    }

    /// <summary>Returns the mask of the iterations of another one where a condition is true.</summary>
    private static Func<int, string> And(Func<int, string>? mask, Func<int, string> test, ChoiceLoop loop)
    {
        if (mask is null)
        {
            return test;
        }

        loop.Spend(vector: 1, normal: 0);
        return NamedMask(lane => $"{mask(lane)} & {test(lane)}", loop, [.. FactsOf(mask, loop), .. FactsOf(test, loop)]);
    }

    /// <summary>Returns the mask of the iterations of another one where a condition is false.</summary>
    private static Func<int, string> AndNot(Func<int, string>? mask, Func<int, string> test, ChoiceLoop loop)
    {
        loop.Spend(vector: 1, normal: 0);
        var result = NamedMask(mask is null ? lane => $"~{test(lane)}" : lane => $"{VectorClass}.AndNot({mask(lane)}, {test(lane)})", loop);
        FactsOf(result, loop).UnionWith(FactsOf(mask, loop));
        return result;
    }

    /// <summary>Gives a name to a mask, if it does not have one.</summary>
    /// <param name="facts">The conditions that the mask joins, or null when it is a new one.</param>
    private static Func<int, string> NamedMask(Func<int, string> mask, ChoiceLoop loop, HashSet<string>? facts = null)
    {
        if (loop.Facts.ContainsKey(mask(0)))
        {
            return mask;
        }

        var named = Named(mask, "Mask", loop);
        loop.Facts.Add(named(0), facts ?? [named(0)]);
        return named;
    }

    /// <summary>Returns the conditions that are true in all the iterations of a mask.</summary>
    private static HashSet<string> FactsOf(Func<int, string>? mask, ChoiceLoop loop) => mask is null ? [] : loop.Facts[mask(0)];

    private bool TryAssignChoice(AssignmentExpressionSyntax assignment, Func<int, string>? mask, ChoiceLoop loop)
    {
        if (!UsesKnownNames(assignment, loop) || !HasElementType(assignment.Target, loop))
        {
            return false;
        }

        if (!assignment.IsCompound)
        {
            return HasElementType(assignment.Value, loop) && ChoiceOf(assignment.Value, mask, loop) is { } value && StoreChoice(assignment.Target, value, mask, loop);
        }

        // The old value comes before the operand, which can be a number of another type.
        return ChoiceOf(assignment.Target, mask, loop) is { } before && ChoiceOf(assignment.Value, mask, loop) is { } operand
            && ComputeChoice(assignment.BinaryOperatorKind, before, operand, ElementRange(assignment.Target, loop), ElementRange(assignment.Value, loop), mask, loop) is { } result
            && StoreChoice(assignment.Target, result, mask, loop);
    }

    /// <summary>Gives a variable or an element its value in the iterations of a mask.</summary>
    private bool StoreChoice(ExpressionSyntax target, Func<int, string> value, Func<int, string>? mask, ChoiceLoop loop)
    {
        if (target is NameExpressionSyntax name)
        {
            // A name that the loop has not declared would keep its value after it.
            if (!loop.Variables.TryGetValue(name.Identifier.Text, out var number))
            {
                return false;
            }

            loop.Spend(vector: mask is null ? 0 : 1, normal: 0);
            loop.Variables[name.Identifier.Text] = Chosen(number);
            return true;
        }

        if (target is not IndexExpressionSyntax index || ChoiceWindowOf(index, loop) is not { IsRepeated: false } window)
        {
            return false;
        }

        // The old value of an element that nobody reads does not matter, and reading it takes time in a large array.
        var before = window.Value ?? window.StoredValue;
        loop.Spend(vector: mask is null || before is null ? 0 : 1, normal: 2);
        var after = before is null ? value : Chosen(before);
        window.StoredValue = window.Stored is null ? value : after;
        window.IsWritten = true;
        if (mask is null)
        {
            window.Value = after;
            (window.IsAlwaysWritten, window.IsAlwaysUsed) = (true, true);
        }
        else
        {
            window.Value = window.Value is null ? null : after;
            window.Stored = window.Stored is { } stored ? NamedMask(lane => $"{stored(lane)} | {mask(lane)}", loop) : mask;
        }

        return true;

        Func<int, string> Chosen(Func<int, string> old) =>
            Named(mask is null ? value : lane => $"{VectorClass}.ConditionalSelect({mask(lane)}, {value(lane)}, {old(lane)})", "Number", loop);
    }

    /// <summary>Returns the value of an expression in the iterations of a mask, or null when the loop cannot compute it.</summary>
    private Func<int, string>? ChoiceOf(ExpressionSyntax expression, Func<int, string>? mask, ChoiceLoop loop)
    {
        expression = Unwrap(expression);
        if (!loop.Names.Varies(expression) && RepeatedChoice(expression, loop) is { } repeated)
        {
            return _ => repeated;
        }

        if (!HasElementType(expression, loop))
        {
            return null;
        }

        switch (expression)
        {
            case NameExpressionSyntax name:
                return loop.Variables.GetValueOrDefault(name.Identifier.Text);
            case IndexExpressionSyntax index:
                return ReadChoice(index, mask, loop);
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation when ChoiceOf(negation.Operand, mask, loop) is { } operand:
                loop.Operations++;
                loop.Spend(vector: 1, normal: 1);
                var negative = Named(lane => $"-{operand(lane)}", "Number", loop);
                if (loop.IsReal)
                {
                    AddTest(RealTest(negative), mask, loop);
                }
                else if (ElementRange(negation.Operand, loop).Min == FullRange(loop.Element).Min)
                {
                    // Only the least number and its opposite are both negative.
                    AddTest(lane => $"{operand(lane)} & {negative(lane)}", mask, loop);
                }

                return negative;
            case BinaryExpressionSyntax binary when ChoiceOf(binary.Left, mask, loop) is { } left && ChoiceOf(binary.Right, mask, loop) is { } right:
                return ComputeChoice(binary.OperatorToken.Kind, left, right, ElementRange(binary.Left, loop), ElementRange(binary.Right, loop), mask, loop);
            case CallExpressionSyntax { Callee: MemberAccessExpressionSyntax function } call when IsMathFunction(call):
                return CallChoice(function.Member.Text, call.Arguments, mask, loop);
            case IfExpressionSyntax choice when TestOf(choice.Condition, mask, loop) is { } condition:
                var test = NamedMask(condition, loop);
                Func<int, string>? then = null;
                Func<int, string>? otherwise = null;
                return TryWriteEither(
                    () => (then = ChoiceOf(choice.WhenTrue, And(mask, test, loop), loop)) is not null,
                    () => (otherwise = ChoiceOf(choice.WhenFalse, AndNot(mask, test, loop), loop)) is not null,
                    loop)
                        ? Counted(lane => $"{VectorClass}.ConditionalSelect({test(lane)}, {then!(lane)}, {otherwise!(lane)})", 1, 0, loop)
                        : null;
            default:
                return null;
        }
    }

    /// <summary>Writes an operation, which needs some instructions in a vector and in the normal loop.</summary>
    private static Func<int, string> Counted(Func<int, string> value, int vector, int normal, ChoiceLoop loop)
    {
        loop.Operations++;
        loop.Spend(vector, normal);
        return Named(value, "Number", loop);
    }

    private ValueRange ElementRange(ExpressionSyntax expression, ChoiceLoop loop) => loop.IsReal ? default : RangeOf(EmitExpression(expression, loop.Names.First));

    private static Func<int, string>? ComputeChoice(TokenKind operation, Func<int, string> left, Func<int, string> right, ValueRange leftRange, ValueRange rightRange, Func<int, string>? mask, ChoiceLoop loop)
    {
        var symbol = operation switch
        {
            TokenKind.Plus => "+",
            TokenKind.Minus => "-",
            TokenKind.Star => "*",
            TokenKind.Slash when loop.IsReal => "/",
            TokenKind.Ampersand when !loop.IsReal => "&",
            TokenKind.Pipe when !loop.IsReal => "|",
            TokenKind.Caret when !loop.IsReal => "^",
            _ => null
        };
        if (symbol is null)
        {
            return null;
        }

        var canFail = loop.IsReal
            || (operation is TokenKind.Plus or TokenKind.Minus or TokenKind.Star && !(ValueRange.Apply(operation, leftRange, rightRange) is { } range && range.IsInside(FullRange(loop.Element))));
        if (canFail && !loop.IsReal && operation == TokenKind.Star)
        {
            // A product needs twice the bits to know whether it fits.
            return null;
        }

        // The operands never change, because each new value has another name.
        var key = $"{left(0)} {symbol} {right(0)}";
        if (!loop.Results.TryGetValue(key, out var known))
        {
            var instructions = operation == TokenKind.Slash ? DivisionInstructions : 1;
            known = loop.Results[key] = (Counted(lane => $"{left(lane)} {symbol} {right(lane)}", instructions, instructions == 1 ? 1 : instructions * PlainInstructionsPerVector, loop), []);
        }

        var result = known.Result;
        var facts = FactsOf(mask, loop);
        if (canFail && !known.Tested.Exists(facts.IsSupersetOf))
        {
            known.Tested.Add(facts);
            AddTest(loop.IsReal ? RealTest(result) : lane => $"VelaChoices.{(operation == TokenKind.Plus ? "Sum" : "Difference")}Failures({left(lane)}, {right(lane)}, {result(lane)})", mask, loop);
        }

        return result;
    }

    private static Func<int, string> RealTest(Func<int, string> value) => lane => $"VelaLoops.Test({value(lane)})";

    /// <summary>Adds a test of an operation, which only counts in the iterations of a mask.</summary>
    private static void AddTest(Func<int, string> test, Func<int, string>? mask, ChoiceLoop loop)
    {
        loop.HasTests = true;
        loop.Spend(vector: (loop.IsReal ? RealTestInstructions : WholeTestInstructions) + (mask is null ? 0 : 1), normal: 2);
        loop.Body.Add(mask is null ? lane => $"{loop.Tests} |= {test(lane)};" : lane => $"{loop.Tests} |= {test(lane)} & {mask(lane)};");
    }

    private Func<int, string>? CallChoice(string function, IReadOnlyList<CallArgumentSyntax> arguments, Func<int, string>? mask, ChoiceLoop loop)
    {
        var operands = new List<Func<int, string>>();
        foreach (var argument in arguments)
        {
            if (ChoiceOf(argument.Expression, mask, loop) is not { } operand)
            {
                return null;
            }

            operands.Add(operand);
        }

        loop.Compares |= function != "sqrt";
        switch (function, operands)
        {
            case ("min" or "max", [var left, var right]):
                // The least of two real numbers is not a number when one of them is not, and the zeros have a sign.
                var instructions = loop.IsReal ? 5 : 2;
                return Counted(lane => $"{VectorClass}.{(function == "min" ? "Min" : "Max")}({left(lane)}, {right(lane)})", instructions, instructions, loop);
            case ("abs", [var operand]):
                var size = Counted(lane => $"{VectorClass}.Abs({operand(lane)})", 1, 2, loop);
                if (!loop.IsReal && ElementRange(arguments[0].Expression, loop).Min == FullRange(loop.Element).Min)
                {
                    // The least number has no opposite, so it stays negative.
                    AddTest(size, mask, loop);
                }

                return size;
            case ("sqrt", [var operand]) when loop.Element.IsSameAs(VelaType.Double):
                var root = Counted(lane => $"{VectorClass}.SquareRoot({operand(lane)})", DivisionInstructions, DivisionInstructions * PlainInstructionsPerVector, loop);
                AddTest(RealTest(root), mask, loop);
                return root;
            default:
                return null;
        }
    }

    /// <summary>Returns the mask of the iterations where a condition is true, or null when the loop cannot compute it.</summary>
    /// <param name="mask">The iterations that reach the condition.</param>
    private Func<int, string>? TestOf(ExpressionSyntax condition, Func<int, string>? mask, ChoiceLoop loop)
    {
        switch (Unwrap(condition))
        {
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } denial:
                return TestOf(denial.Operand, mask, loop) is { } denied ? lane => $"~({denied(lane)})" : null;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } both:
                if (TestOf(both.Left, mask, loop) is not { } known)
                {
                    return null;
                }

                // The second condition is only reached when the first one does not decide.
                var isAnd = both.OperatorToken.Kind == TokenKind.AmpersandAmpersand;
                var one = NamedMask(known, loop);
                var normal = loop.NormalInstructions;
                var second = TestOf(both.Right, isAnd ? And(mask, one, loop) : AndNot(mask, one, loop), loop);
                loop.NormalInstructions = normal;
                if (second is not { } two)
                {
                    return null;
                }

                two = NamedMask(two, loop);
                if (isAnd)
                {
                    return And(one, two, loop);
                }

                loop.Spend(vector: 1, normal: 0);
                return NamedMask(lane => $"{one(lane)} | {two(lane)}", loop);
            // Two constants of type Int can be different and have the same Float.
            case BinaryExpressionSyntax comparison when (!loop.Element.IsSameAs(VelaType.Float) || HasElementType(comparison.Left, loop) || HasElementType(comparison.Right, loop))
                && ChoiceOf(comparison.Left, mask, loop) is { } left && ChoiceOf(comparison.Right, mask, loop) is { } right:
                loop.Operations++;
                loop.Compares = true;
                loop.Spend(vector: 1, normal: 2);
                return Comparison(comparison.OperatorToken.Kind, left, right, loop);
            default:
                return null;
        }
    }

    /// <summary>Returns the name of a vector with a number that is the same in all the iterations.</summary>
    private string? RepeatedChoice(ExpressionSyntax expression, ChoiceLoop loop)
    {
        if (!IsPlainArithmetic(expression))
        {
            return null;
        }

        var value = EmitExpression(expression, loop.Names.First);
        if (!value.Type.IsSameAs(loop.Element))
        {
            if (!value.Type.IsSameAs(VelaType.Int) || (loop.Element.IsSameAs(VelaType.Float) && !value.IsConstant))
            {
                return null;
            }

            value = ConvertNumeric(loop.Element, value, expression);
        }

        // The loop could change an element of a collection.
        if (PureOf(value) is not { Kept.Count: 0, MayBeMissing: false, Steps.Count: 0, Checks: 0 } pure || !value.Type.IsSameAs(loop.Element)
            || pure.Reads.Any(static read => read.EndsWith("[]", StringComparison.Ordinal)))
        {
            return null;
        }

        if (!loop.Repeated.TryGetValue(pure.Code, out var name))
        {
            name = loop.Repeated[pure.Code] = loop.Name("Repeated");
            var scalar = loop.Scalars[name] = loop.Parameter(loop.Type, "Value", pure.Code);
            loop.References.Add($"var {name} = new {VectorClass}<{loop.Type}>({scalar});");
        }

        return name;
    }

    private Func<int, string>? ReadChoice(IndexExpressionSyntax index, Func<int, string>? mask, ChoiceLoop loop)
    {
        if (ChoiceWindowOf(index, loop) is not { } window)
        {
            return null;
        }

        window.IsAlwaysUsed |= mask is null;
        window.WrittenBefore.UnionWith(loop.Windows.Values.Where(other => other.IsWritten && other != window));
        return LoadedValue(window, LoadInstructions, loop);
    }

    /// <summary>Returns the value of the elements of a window at this point.</summary>
    /// <param name="normal">How many instructions the normal loop needs to read an element here.</param>
    private static Func<int, string> LoadedValue(ChoiceWindow window, int normal, ChoiceLoop loop)
    {
        if (window.Value is { } known)
        {
            return known;
        }

        if (window.IsRepeated)
        {
            loop.Spend(vector: 0, normal);
            return window.Value = _ => window.Name;
        }

        loop.Spend(vector: 1, normal);
        var elements = Named(lane => $"VelaLoops.Load(ref {window.Name}, {loop.Position}, {lane.ToString(CultureInfo.InvariantCulture)})", "Number", loop);
        if (window is { Stored: { } stored, StoredValue: { } changed })
        {
            // The loop has written some of them, and now it reads all.
            loop.Spend(vector: 1, normal: 0);
            var loaded = elements;
            elements = Named(lane => $"{VectorClass}.ConditionalSelect({stored(lane)}, {changed(lane)}, {loaded(lane)})", "Number", loop);
        }

        return window.Value = elements;
    }

    private ChoiceWindow? ChoiceWindowOf(IndexExpressionSyntax index, ChoiceLoop loop)
    {
        // An index that is an element could change in the loop.
        var names = loop.Names;
        if (!IsPlainArithmetic(index) || names.Varies(index.Receiver) || OperationTree.Walk(index.Index).Any(static node => node is IndexExpressionSyntax)
            || Slope(index.Index, names) is not { } slope || slope is not (-1 or 0 or 1) || (slope != 0 && loop.IndexStep != 0 && loop.IndexStep != slope * loop.Direction)
            || VectorCollection(index.Receiver, names) is not { } collection
            || ElementIndex(EmitExpression(index.Index, names.First)) is not { } first || ElementIndex(EmitExpression(index.Index, names.Last)) is not { } last)
        {
            return null;
        }

        var key = $"{collection}[{first}]";
        if (loop.Windows.TryGetValue(key, out var known))
        {
            return known;
        }

        var name = loop.Name("Window");
        var receiver = EmitExpression(index.Receiver, names.First);
        var type = receiver.Type;

        // The normal loop uses the elements when it has them, so the array itself would only take another register.
        var items = receiver.Items is { } elements ? loop.Parameter(loop.Type + "[]", "Items", elements) : loop.Parameter(CSharpType(type), "Items", collection);
        if (slope == 0)
        {
            var place = loop.Parameter("long", "Index", first);
            loop.Setup.Add($"var {name}Items = VelaLoops.Window({items}, {place}, {place}, 1);");
            loop.References.Add($"var {name} = new {VectorClass}<{loop.Type}>({name}Items[0]);");
        }
        else
        {
            loop.IndexStep = slope * loop.Direction;
            var (low, high) = loop.IndexStep > 0 ? (first, last) : (last, first);
            loop.Setup.Add($"var {name}Items = VelaLoops.Window({items}, {loop.Parameter("long", "Index", low)}, {loop.Parameter("long", "Index", high)}, {names.Count});");
            loop.References.Add($"ref {loop.Type} {name} = ref VelaLoops.Start({name}Items);");
        }

        return loop.Windows[key] = new ChoiceWindow(name, index, first, items, slope == 0) { IsList = type.Name == "List" };
    }

    /// <summary>
    /// Adds the distance between the elements that the loop writes and the ones that it uses, and the places of the elements that
    /// all the iterations read. Returns false when an iteration always reads what one of the few before it has written.
    /// </summary>
    private static bool TryAddDistances(ChoiceLoop loop, List<string> distances)
    {
        var isForward = loop.IndexStep > 0 ? "true" : "false";
        var windows = loop.Windows.Values.ToArray();
        for (var index = 0; index < windows.Length; index++)
        {
            var written = windows[index];
            if (!written.IsWritten)
            {
                continue;
            }

            for (var place = 0; place < windows.Length; place++)
            {
                var other = windows[place];
                if (place == index || (other.IsWritten && place < index))
                {
                    continue;
                }

                if (other.IsRepeated && !other.WrittenBefore.Contains(written))
                {
                    var name = loop.Name("Place");
                    _ = LoadedValue(written, 0, loop);
                    loop.SharedElements.Add((written, other, name));
                    loop.References.Add($"nint {name} = VelaChoices.PlaceOf({written.Name}Items, {other.Name}Items);");
                    continue;
                }

                if (other.IsWritten || other.IsRepeated)
                {
                    distances.Add($"VelaChoices.Distance({written.Name}Items, {other.Name}Items)");
                    continue;
                }

                if (written.Collection == other.Collection)
                {
                    var known = DistanceOf(other.Syntax.Index, written.Syntax.Index, loop.Names.Integers) * loop.IndexStep;
                    if (known is > -LeastChoiceDistance and < 0)
                    {
                        return false;
                    }

                    // The distance is only a subtraction, so a loop that cannot use the blocks does not call them.
                    var ahead = known?.ToString(CultureInfo.InvariantCulture) ?? (loop.IndexStep > 0 ? $"(long)({other.First}) - ({written.First})" : $"(long)({written.First}) - ({other.First})");
                    if (known is null or < 0)
                    {
                        loop.Names.Conditions.Add($"VelaChoices.AreFar<{loop.Type}>({ahead})");
                    }
                }

                distances.Add($"VelaChoices.Distance({written.Name}Items, {other.Name}Items, {isForward}, {(other.WrittenBefore.Contains(written) ? "true" : "false")})");
            }
        }

        return true;
    }

    /// <summary>
    /// Writes the lines that go before the loop. The blocks are in a method, so that a loop with few iterations, which does not
    /// call it, keeps the registers that they need.
    /// </summary>
    private static List<string>? WriteChoiceLoop(ChoiceLoop loop, ChoiceRange range, string prefix, string first, string last)
    {
        var distances = new List<string>();

        // A loop that only copies is often a short one, which the test of its length would slow down.
        if (loop.Operations == 0 || !loop.Windows.Values.Any(static window => window.IsWritten) || !TryAddDistances(loop, distances) || !loop.IsWorthIt)
        {
            return null;
        }

        var names = loop.Names;
        var (count, distance, done, end, chosen) = (names.Count, prefix + "Distance", prefix + "Done", prefix + "End", prefix + "Chosen");
        var written = loop.Windows.Values.Where(static window => window.IsWritten).ToArray();
        var changed = written.Where(static window => window is { IsList: true, IsAlwaysWritten: false }).ToArray();
        var pinned = loop.Scans.SelectMany(static scan => scan).ToArray();
        var lanes = loop.Operations <= MaximumOperationsOfFourLanes ? 4 : loop.Operations <= MaximumOperationsOfTwoLanes ? 2 : 1;
        var least = loop.LeastIterations(loop.Windows.Count + distances.Count).ToString(CultureInfo.InvariantCulture);
        List<string> conditions = [$"VelaChoices.HasBlocks<{loop.Type}>({range.Count}, {least})", .. range.Conditions];
        if (loop.IsLongComparison)
        {
            conditions.Insert(0, $"{VectorClass}<long>.Count >= {LeastLanesOfLongChoices.ToString(CultureInfo.InvariantCulture)}");
        }

        var advance = $"{range.Start} {(range.IsUp ? "+=" : "-=")} {prefix}({string.Join(", ", loop.Parameters.Select(static parameter => parameter.Value).Prepend(count))});";
        List<string> lines =
        [
            $"if ({string.Join(" && ", conditions)})",
            "{",
            $"    long {count} = {range.Count};",
            $"    int {first} = (int){range.Start};",
            $"    int {last} = (int)({range.Start} {(range.IsUp ? "+" : "-")} ({count} - 1));",
            .. names.Conditions.Count == 0 ? [$"    {advance}"] : new[] { $"    if ({string.Join(" && ", names.Conditions)})", "    {", $"        {advance}", "    }" },
            string.Empty,
            "    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]",
            $"    static {(pinned.Length > 0 ? "unsafe " : string.Empty)}int {prefix}({string.Join(", ", loop.Parameters.Select(static parameter => $"{parameter.Type} {parameter.Name}").Prepend($"long {count}"))})",
            "    {",
            .. loop.Setup.Select(static line => "        " + line),
            $"        if ({string.Join(" || ", loop.Windows.Values.Select(static window => $"{window.Name}Items.Length == 0"))})",
            "        {",
            "            return 0;",
            "        }",
            string.Empty,
            $"        long {distance} = {(distances.Count == 0 ? "long.MaxValue" : distances.Aggregate(static (one, other) => $"global::System.Math.Min({one}, {other})"))};",
            .. loop.References.Select(static line => "        " + line),
            .. changed.Select(window => $"        var {window.Name}Changed = {VectorClass}<{loop.Type}>.Zero;"),
            .. loop.Scans.Any() ? [$"        uint {chosen};"] : Array.Empty<string>(),
            $"        nint {done} = 0;"
        ];
        var blocks = lines.Count;
        foreach (var vectors in lanes == 1 ? [1] : new[] { lanes, 1 })
        {
            WriteBlocks(vectors);
        }

        if (pinned.Length > 0)
        {
            // The instruction that writes the chosen elements needs an address. Fixing it again in each vector would take longer.
            var inside = lines[blocks..].ConvertAll(static line => line.Length == 0 ? line : "    " + line);
            lines.RemoveRange(blocks, inside.Count);
            lines.Add($"        fixed ({loop.Type}* {string.Join(", ", pinned.Select(static window => $"{window.Name}Pinned = {window.Name}Items"))})");
            lines.AddRange(["        {", .. inside.SkipLast(1), "        }", string.Empty]);
        }

        var note = written.Where(static window => window.IsList).ToArray();
        if (note.Length > 0)
        {
            lines.Add($"        if ({done} > 0)");
            lines.Add("        {");
            foreach (var window in note)
            {
                var call = $"VelaChoices.NoteChange({window.Collection});";
                lines.Add("            " + (window.IsAlwaysWritten ? call : $"if ({VectorClass}.AsVectorByte({window.Name}Changed) != {VectorClass}<byte>.Zero)"));
                if (!window.IsAlwaysWritten)
                {
                    lines.AddRange(["            {", "                " + call, "            }"]);
                }
            }

            lines.Add("        }");
        }

        lines.Add($"        return (int){done};");
        lines.Add("    }");
        lines.Add("}");
        return lines;

        void WriteBlocks(int vectors)
        {
            var amount = vectors.ToString(CultureInfo.InvariantCulture);
            var size = $"{amount} * {VectorClass}<{loop.Type}>.Count";
            var indexes = Enumerable.Range(0, vectors).ToArray();
            lines.Add($"        for (nint {end} = VelaChoices.LastBlock<{loop.Type}>({count}, {distance}, {amount}); {done} <= {end}; {done} += {size})");
            lines.Add("        {");
            lines.Add($"            nint {loop.Position} = {(loop.IndexStep > 0 ? done : $"(nint){count} - {done} - ({size})")};");
            if (loop.HasTests)
            {
                lines.Add($"            var {loop.Tests} = {VectorClass}<{loop.Type}>.Zero;");
            }

            // The values of a vector need fewer registers than the ones of all of them.
            lines.AddRange(indexes.SelectMany(lane => loop.Body.Select(line => "            " + line(lane))));
            if (loop.HasTests)
            {
                lines.Add($"            if (VelaChoices.HaveFailed({loop.Tests}))");
                lines.Add("            {");
                lines.Add("                break;");
                lines.Add("            }");
                lines.Add(string.Empty);
            }

            foreach (var (window, element, place) in loop.SharedElements)
            {
                // The iterations after the one that changes the element need the new value.
                var changes = indexes.Select(lane => $"VelaChoices.Changes({window.Value!(lane)}, {element.Name}, {place} - {loop.Position}, {lane.ToString(CultureInfo.InvariantCulture)})");
                lines.Add($"            if ((nuint)({place} - {loop.Position}) < (nuint)({size}) && ({string.Join(" || ", changes)}))");
                lines.Add("            {");
                lines.Add("                break;");
                lines.Add("            }");
                lines.Add(string.Empty);
            }

            foreach (var window in written.Where(static window => window.IsAlwaysUsed))
            {
                lines.AddRange(indexes.Select(lane => $"            VelaLoops.Store({window.Value!(lane)}, {PlaceOf(window, lane)});"));
            }

            // The elements that the same iterations write are found once.
            foreach (var group in loop.Scans)
            {
                foreach (var lane in indexes)
                {
                    WriteChosen([.. group], lane);
                }
            }

            foreach (var window in changed)
            {
                lines.AddRange(indexes.Select(lane => $"            {window.Name}Changed |= {window.Stored!(lane)};"));
            }

            lines.Add("        }");
            lines.Add(string.Empty);
        }

        // Writes only the chosen elements. Another task may be using the other ones.
        void WriteChosen(ChoiceWindow[] windows, int lane)
        {
            // A write without any element is not free: in memory that the program has not used yet, a processor takes very long.
            lines.Add($"            if (({chosen} = VelaChoices.Chosen({windows[0].Stored!(lane)})) != 0)");
            lines.Add("            {");
            lines.Add($"                if (VelaChoices.AreAll<{loop.Type}>({chosen}))");
            lines.Add("                {");
            lines.AddRange(windows.Select(window => $"                    VelaLoops.Store({window.StoredValue!(lane)}, {PlaceOf(window, lane)});"));
            lines.Add("                }");
            lines.Add("                else if (VelaChoices.HasChosenStores)");
            lines.Add("                {");
            lines.AddRange(windows.Select(window => $"                    VelaChoices.StoreChosen({window.Stored!(lane)}, {window.StoredValue!(lane)}, {window.Name}Pinned, {loop.Position}, {lane.ToString(CultureInfo.InvariantCulture)});"));
            lines.Add("                }");
            lines.Add("                else");
            lines.Add("                {");

            // The elements of a vector are read one by one from memory. It goes there once, before all of them.
            var index = prefix + "Index";
            var elements = new Dictionary<string, string>(StringComparer.Ordinal);
            var reads = new List<string>();
            foreach (var value in windows.Select(window => window.StoredValue!(lane)).Distinct(StringComparer.Ordinal))
            {
                if (loop.Scalars.TryGetValue(value, out var scalar))
                {
                    elements.Add(value, scalar);
                    continue;
                }

                var number = reads.Count.ToString(CultureInfo.InvariantCulture);
                var element = elements[value] = $"{prefix}Element{number}";
                lines.Add($"                    var {prefix}Values{number} = {value};");
                reads.Add($"                        {loop.Type} {element} = VelaChoices.Element(ref {prefix}Values{number}, {index});");
            }

            lines.Add($"                    for (; {chosen} != 0; {chosen} &= {chosen} - 1)");
            lines.Add("                    {");
            lines.Add($"                        nint {index} = VelaChoices.First({chosen});");
            lines.AddRange(reads);
            lines.AddRange(windows.Select(window => $"                        VelaChoices.StoreElement({elements[window.StoredValue!(lane)]}, {PlaceOf(window, lane)}, {index});"));
            lines.Add("                    }");
            lines.Add("                }");
            lines.Add("            }");
        }

        string PlaceOf(ChoiceWindow window, int lane) => $"ref {window.Name}, {loop.Position}, {lane.ToString(CultureInfo.InvariantCulture)}";
    }
}
