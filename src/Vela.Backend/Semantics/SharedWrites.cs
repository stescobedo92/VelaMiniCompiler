using System.Globalization;
using System.Numerics;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>What the check needs to know about the declarations of the program.</summary>
internal interface ISharedWritesProgram
{
    /// <summary>Whether nothing that can change is reachable from a value of the type, or several threads can use it at once.</summary>
    bool IsPlain(VelaType type);

    /// <summary>Whether the values of the type are copied when they are assigned.</summary>
    bool IsStruct(VelaType type);

    /// <summary>Whether two variables with the type can have the same object, whose changes both of them see.</summary>
    bool IsObject(VelaType type);

    /// <summary>Returns the methods that a call can run, or null when the type is not declared in the program.</summary>
    IReadOnlyList<FunctionDeclarationSyntax>? MethodsOf(VelaType type, string method);

    /// <summary>Whether a name is the one of a type or of a module, which is not a value.</summary>
    bool IsTypeOrModule(NameExpressionSyntax name);

    /// <summary>Returns the core module that a name includes.</summary>
    string? ModuleOf(string alias);
}

/// <summary>
/// Rejects the functions of <c>vela.core.parallel</c> that change something that the other iterations use. An iteration can
/// change what it creates, and the element of an array that no other iteration uses.
/// </summary>
/// <remarks>
/// Each value has an origin: what it can reach that existed before. The functions that a loop calls are examined once, and
/// their summary says which parameters they change and which ones their result can reach.
/// </remarks>
internal sealed class SharedWrites(VelaIntermediate types, ISharedWritesProgram program, DiagnosticBag diagnostics)
{
    private const string Iteration = "i";
    private const string Owner = ".";
    private const string OwnData = "Give each iteration its own data, or get a result from each one with 'parallel.map'.";
    private const string OwnTotal = "Return a value from each iteration, and join them with 'parallel.sum' or 'parallel.reduce'.";

    // Each parameter has a bit for itself and another one for what it has inside. The last ones are of self.
    private const int MaximumBits = 60;
    private const ulong Self = 1UL << MaximumBits;

    private readonly Dictionary<FunctionDeclarationSyntax, Summary> _summaries = new(ReferenceEqualityComparer.Instance);
    private readonly List<FunctionDeclarationSyntax> _unsolved = [];
    private readonly HashSet<Requirement> _required = [];
    private readonly Queue<Requirement> _requirements = new();
    private readonly HashSet<TextSpan> _reported = [];
    private bool _isSolving;

    // While the program is being emitted, the types inside the functions that come later are not known.
    private bool _isEmitting;

    /// <summary>A parameter that runs on several cores, so the functions that the program gives to it have the same limits as a lambda there.</summary>
    /// <param name="Function">The function that has the parameter.</param>
    /// <param name="Parameter">The position of the parameter.</param>
    /// <param name="OwnsArguments">Whether no other core uses what the function receives.</param>
    private readonly record struct Requirement(FunctionDeclarationSyntax Function, int Parameter, bool OwnsArguments);

    internal void Check(CompilationUnitSyntax root)
    {
        var calls = new List<(CallExpressionSyntax Call, FunctionDeclarationSyntax? Owner)>();
        foreach (var function in OperationTree.Walk(root).OfType<FunctionDeclarationSyntax>())
        {
            calls.AddRange(CallsOf(function.Body).Select(call => (call, (FunctionDeclarationSyntax?)function)));
        }

        calls.AddRange(root.Members.Where(static member => member is not (FunctionDeclarationSyntax or RecordDeclarationSyntax or ObjectDeclarationSyntax or EnumDeclarationSyntax))
            .SelectMany(CallsOf).Select(static call => (call, (FunctionDeclarationSyntax?)null)));
        foreach (var (call, owner) in calls)
        {
            CheckLoop(call, owner);
        }

        while (_requirements.TryDequeue(out var required))
        {
            foreach (var (call, owner) in calls.Where(item => ReferenceEquals(types.CallTarget(item.Call), required.Function)))
            {
                if (ArgumentOf(call, required.Function.Parameters, required.Parameter) is { } argument)
                {
                    _ = CheckFunction(argument, owner, items: null, required.OwnsArguments);
                }
            }
        }
    }

    private static IEnumerable<CallExpressionSyntax> CallsOf(SyntaxNode node) => OperationTree.Walk(node).OfType<CallExpressionSyntax>();

    private void CheckLoop(CallExpressionSyntax call, FunctionDeclarationSyntax? owner)
    {
        if (call.Callee is not MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax alias } member || program.ModuleOf(alias.Identifier.Text) != "vela.core.parallel")
        {
            return;
        }

        switch (member.Member.Text, call.Arguments)
        {
            case ("for_each" or "map" or "sum", [var items, var function, ..]):
                _ = CheckFunction(function.Expression, owner, items.Expression, ownsArguments: true);
                break;
            case ("reduce", [var items, _, var function, var join, ..]):
                // The function that joins can change the results only when nothing else has them.
                var areNew = CheckFunction(function.Expression, owner, items.Expression, ownsArguments: true);
                _ = CheckFunction(join.Expression, owner, items: null, areNew);
                break;
            case ("sort_by" or "sort_with", [_, var function, ..]):
                _ = CheckFunction(function.Expression, owner, items: null, ownsArguments: false);
                break;
        }
    }

    /// <summary>
    /// Returns the arrays that the function of a loop can change, together with each one that it uses in another way. They must
    /// be different objects, which only the running program can know.
    /// </summary>
    /// <param name="isComplete">Whether the types of all the program are known. If not, any function can change what it receives.</param>
    internal IReadOnlyList<PossibleAlias> PossibleAliases(LambdaExpressionSyntax lambda, ExpressionSyntax items, bool isComplete)
    {
        _isEmitting = !isComplete;
        var body = new Body(this, null, reports: false);
        body.RunLoop(lambda, items, ownsArguments: true);
        _isEmitting = false;
        return body.PossibleAliases();
    }

    /// <summary>What the program compares before a loop, because the compiler cannot know whether two names mean the same object.</summary>
    internal enum AliasKind
    {
        /// <summary>The loop changes one collection and uses another.</summary>
        Same,

        /// <summary>The loop changes the objects inside a collection, which can have one of them twice.</summary>
        Repeated,

        /// <summary>The loop changes the objects inside a collection and uses one that has a name.</summary>
        Inside,

        /// <summary>The loop changes the objects inside a collection and uses the ones inside another.</summary>
        Common,

        /// <summary>The loop changes a collection and uses the ones inside another.</summary>
        Element
    }

    /// <summary>Something that a loop uses and that also exists outside it.</summary>
    /// <param name="Element">Which elements of the collection each iteration uses, or null for all of them.</param>
    /// <param name="Index">The index of the only element that the loop uses, if it is always the same one.</param>
    internal sealed record AliasPlace(string Name, ExpressionSyntax Place, string? Element, ExpressionSyntax? Index)
    {
        /// <summary>Gets whether each iteration uses the element with its own number.</summary>
        public bool IsOwn => Element == Iteration;
    }

    /// <summary>Two things that a loop uses. It changes the first one.</summary>
    internal sealed record PossibleAlias(AliasKind Kind, AliasPlace Changed, AliasPlace Used)
    {
        public bool IsSameAs(PossibleAlias other) => (Kind, Changed.Name, Changed.Element, Used.Name, Used.Element)
            == (other.Kind, other.Changed.Name, other.Changed.Element, other.Used.Name, other.Used.Element);
    }

    /// <summary>Checks a function that runs on several cores, and returns whether nothing else can reach what it returns.</summary>
    private bool CheckFunction(ExpressionSyntax function, FunctionDeclarationSyntax? owner, ExpressionSyntax? items, bool ownsArguments)
    {
        switch (function)
        {
            case ParenthesizedExpressionSyntax group:
                return CheckFunction(group.Expression, owner, items, ownsArguments);
            case LambdaExpressionSyntax lambda:
                var body = new Body(this, owner, reports: true);
                body.RunLoop(lambda, items, ownsArguments);
                return body.Returned.All is { Shared: null, Own: 0 };
            case var _ when types.FunctionOf(function) is { } declared:
                var summary = SummaryOf(declared);
                if (summary.CallsUnknown)
                {
                    ReportUnknown(function, declared.Identifier.Text);
                }
                else if (summary.Changed != 0 && !ownsArguments)
                {
                    Report(function, $"'{declared.Identifier.Text}' changes its arguments, which several cores use at the same time.", OwnData);
                }

                return summary.Returned.IsNone;
            case NameExpressionSyntax name when ParameterOf(owner, name) is >= 0 and var index:
                Require(owner!, index, ownsArguments);
                return false;
            default:
                ReportUnknown(function, null);
                return false;
        }
    }

    private void Require(FunctionDeclarationSyntax function, int parameter, bool ownsArguments)
    {
        if (_required.Add(new(function, parameter, ownsArguments)))
        {
            _requirements.Enqueue(new(function, parameter, ownsArguments));
        }
    }

    private void ReportUnknown(SyntaxNode node, string? name) => Report(
        node,
        $"The compiler cannot see what {(name is null ? "this function" : $"'{name}'")} changes, and several cores call it at the same time.",
        "Pass a lambda or the name of a function.");

    private static int ParameterOf(FunctionDeclarationSyntax? function, NameExpressionSyntax name)
    {
        for (var index = 0; index < (function?.Parameters.Count ?? 0); index++)
        {
            if (function!.Parameters[index] is { Type: FunctionTypeSyntax } parameter && parameter.Identifier.Text == name.Identifier.Text)
            {
                return index;
            }
        }

        return -1;
    }

    private static ExpressionSyntax? ArgumentOf(CallExpressionSyntax call, IReadOnlyList<ParameterSyntax> parameters, int index)
    {
        var named = call.Arguments.FirstOrDefault(argument => argument.IsNamed && argument.Name!.Text == parameters[index].Identifier.Text);
        return (named ?? (index < call.Arguments.Count && !call.Arguments[index].IsNamed ? call.Arguments[index] : null))?.Expression;
    }

    /// <summary>Returns what a function does. Functions that call each other are examined again until nothing changes.</summary>
    private Summary SummaryOf(FunctionDeclarationSyntax function)
    {
        if (_isEmitting)
        {
            return new Summary(ulong.MaxValue, new Reach(new Origin(null, ulong.MaxValue, 0)), CallsUnknown: false);
        }

        if (_summaries.TryGetValue(function, out var known))
        {
            return known;
        }

        _summaries.Add(function, default);
        _unsolved.Add(function);
        if (_isSolving)
        {
            return default;
        }

        _isSolving = true;
        bool hasChanged;
        do
        {
            hasChanged = false;

            // A function that is found on the way is added at the end.
            for (var index = 0; index < _unsolved.Count; index++)
            {
                var body = new Body(this, _unsolved[index], reports: false);
                body.RunFunction(_unsolved[index]);
                var found = new Summary(body.Changed, body.Returned, body.CallsUnknown);
                hasChanged |= found != _summaries[_unsolved[index]];
                _summaries[_unsolved[index]] = found;
            }
        }
        while (hasChanged);
        _unsolved.Clear();
        _isSolving = false;
        return _summaries[function];
    }

    /// <param name="Changed">The bits of the parameters that the function changes.</param>
    /// <param name="Returned">Which parameters the result can be, or have inside.</param>
    /// <param name="CallsUnknown">Whether it calls a function value that is not one of its parameters.</param>
    private readonly record struct Summary(ulong Changed, Reach Returned, bool CallsUnknown);

    /// <summary>Where an object can come from.</summary>
    /// <param name="Shared">The name of something that all the iterations share, or null.</param>
    /// <param name="Parameters">The bits of the parameters of the function.</param>
    /// <param name="Own">A bit for each element that belongs to the iteration.</param>
    private readonly record struct Origin(string? Shared, ulong Parameters, ulong Own)
    {
        public bool IsNone => Shared is null && Parameters == 0 && Own == 0;

        public Origin Join(Origin other) => new(Shared ?? other.Shared, Parameters | other.Parameters, Own | other.Own);
    }

    /// <summary>
    /// Where a value can come from, and where the objects that it has inside can. A new list with a shared object is not
    /// shared: the iteration can change the list, but not the object.
    /// </summary>
    private readonly record struct Reach(Origin Itself, Origin Inside)
    {
        /// <summary>Something that existed before, as all that it has inside.</summary>
        public Reach(Origin origin)
            : this(origin, origin)
        {
        }

        public bool IsNone => Itself.IsNone && Inside.IsNone;

        public Origin All => Itself.Join(Inside);

        /// <summary>Gets the reach of a field, or of an element.</summary>
        public Reach Part => new(Inside);

        /// <summary>Returns the reach of a new object that has others inside.</summary>
        public static Reach Holding(Origin inside) => new(default, inside);

        public Reach Join(Reach other) => new(Itself.Join(other.Itself), Inside.Join(other.Inside));
    }

    /// <summary>What is known about the value of an expression. The names in the texts are of variables outside the loop.</summary>
    private sealed record Facts
    {
        public static readonly Facts None = new();

        /// <summary>Gets the name of something that existed before the loop.</summary>
        public string? Path { get; init; }

        /// <summary>Gets the expression that means the same thing outside the loop.</summary>
        public ExpressionSyntax? Place { get; init; }

        /// <summary>Gets the text of a whole number that is the same one in every iteration.</summary>
        public string? Fixed { get; init; }

        /// <summary>Gets the value of such a number.</summary>
        public long? Number { get; init; }

        /// <summary>Gets which numbers it can be, when they are different ones in each iteration.</summary>
        public string? Element { get; init; }

        /// <summary>Gets the parts of a product of a number of the iteration and a fixed one.</summary>
        public (string Element, Facts Length)? Block { get; init; }

        /// <summary>Gets the fixed numbers that are larger than it. It is never negative then.</summary>
        public string[] Below { get; init; } = [];
    }

    private sealed class Local
    {
        public Reach Reach { get; set; }

        public Facts Facts { get; init; } = Facts.None;

        /// <summary>Gets whether it is a function whose code is examined: a parameter of a function, or a lambda with a name.</summary>
        public bool IsKnownFunction { get; init; }

        /// <summary>Gets whether it is a lambda with a name.</summary>
        public bool IsLambda { get; init; }
    }

    /// <summary>A use of an array that existed before the loop.</summary>
    /// <param name="Path">The name of the array.</param>
    /// <param name="Element">Which elements it uses, when no other iteration uses the same ones.</param>
    /// <param name="Place">The expression that means the array outside the loop.</param>
    /// <param name="Type">The type of the array.</param>
    /// <param name="Element">Which element, or null for all of them. <see cref="Owner"/> is the object of a field.</param>
    /// <param name="Index">The index of an element that is the same one in every iteration.</param>
    private sealed record Use(string Path, string? Element, ExpressionSyntax? Place, VelaType? Type, ExpressionSyntax? Index)
    {
        public SyntaxNode? Change { get; set; }

        /// <summary>Gets or sets whether the change is in the object of the element, and not only in which object it is.</summary>
        public bool IsChangedInside { get; set; }

        /// <summary>Gets or sets where the objects come from that the iteration stored in the element.</summary>
        public Origin Holds { get; set; }

        public AliasPlace AsPlace() => new(Path, Place!, Element, Index);
    }

    /// <summary>Examines the body of a function, or the one of the function of a loop.</summary>
    private sealed class Body(SharedWrites check, FunctionDeclarationSyntax? owner, bool reports)
    {
        private readonly List<(SyntaxNode Node, Dictionary<string, Local> Names)> _scopes = [];
        private readonly Dictionary<SyntaxNode, Dictionary<string, Local>> _known = new(ReferenceEqualityComparer.Instance);
        private readonly List<Use> _uses = [];
        private bool _isLoop;
        private bool _isReporting;
        private bool _hasChanged;

        public ulong Changed { get; private set; }

        public Reach Returned { get; private set; }

        public bool CallsUnknown { get; private set; }

        // A function with more parameters has the same bits for the last ones.
        private static ulong BitOf(int parameter) => 1UL << (2 * Math.Clamp(parameter, 0, (MaximumBits / 2) - 1));

        public void RunFunction(FunctionDeclarationSyntax function)
        {
            Repeat(function, () =>
            {
                foreach (var (index, parameter) in function.Parameters.Index())
                {
                    Declare(parameter.Identifier.Text, new Local { Reach = new(new(null, BitOf(index), 0), new(null, BitOf(index) << 1, 0)), IsKnownFunction = true });
                }

                Visit(function.Body);
            });
        }

        /// <param name="items">What the loop goes through, or null when the function does not receive its elements.</param>
        /// <param name="ownsArguments">Whether no other core uses what the function receives.</param>
        public void RunLoop(LambdaExpressionSyntax lambda, ExpressionSyntax? items, bool ownsArguments)
        {
            _isLoop = true;
            Repeat(lambda, () =>
            {
                var facts = items is RangeExpressionSyntax ? new Facts { Element = Iteration } : Facts.None;
                var reach = items is null or RangeExpressionSyntax ? default : ItemsOf(items);
                foreach (var parameter in lambda.Parameters)
                {
                    Declare(parameter.Identifier.Text, new Local { Reach = ownsArguments ? reach : new Reach(new Origin(parameter.Identifier.Text, 0, 0)), Facts = facts });
                }

                Visit(lambda.Body);
            });
            _isReporting = reports;
            foreach (var use in _uses.Where(static use => use.Change is not null))
            {
                if (_uses.Exists(other => IsConflict(use, other)))
                {
                    Report(use.Change!, $"The loop changes '{use.Path}', so each iteration can only use its own element of it.", "Write the results in another array, or get them with 'parallel.map'.");
                }
            }
        }

        /// <summary>Returns the origin of the elements that a loop goes through. The program gets them before the loop starts.</summary>
        private Reach ItemsOf(ExpressionSyntax items)
        {
            if (FactsOf(items) is { Path: not null } facts)
            {
                return new Reach(new Origin(null, 0, UseOf(facts, "each element", check.TypeOf(items))));
            }

            var isReporting = _isReporting;
            _isReporting = false;
            var reach = Evaluate(items);
            _isReporting = isReporting;
            return reach.Part;
        }

        public IReadOnlyList<PossibleAlias> PossibleAliases() =>
        [
            .. _uses.Where(static use => use is { Change: not null, Place: not null, Type: { Name: "Array" or "List", TypeArguments.Count: 1 } })
                .SelectMany(use => _uses.Where(static other => other is { Place: not null, Type: not null })
                    .SelectMany(other => KindsOf(use, other).Select(kind => new PossibleAlias(kind, use.AsPlace(), other.AsPlace()))))
                .DistinctBy(static alias => (alias.Kind, alias.Changed.Name, alias.Changed.Element, alias.Used.Name, alias.Used.Element))
        ];

        private IEnumerable<AliasKind> KindsOf(Use change, Use other)
        {
            var element = change.Type!.TypeArguments[0];
            var hasObjects = change.IsChangedInside && check.Program.IsObject(element);
            if (change.Path == other.Path)
            {
                if (hasObjects)
                {
                    yield return AliasKind.Repeated;
                }

                yield break;
            }

            if (hasObjects && other.Type!.IsSameAs(element))
            {
                yield return AliasKind.Inside;
            }

            if (other.Element == Owner)
            {
                yield break;
            }

            if (other.Element != change.Element && other.Type!.IsSameAs(change.Type))
            {
                yield return AliasKind.Same;
            }

            if (other.Type is { Name: "Array" or "List", TypeArguments: [var used] })
            {
                if (hasObjects && used.IsSameAs(element))
                {
                    yield return AliasKind.Common;
                }

                if (used.IsSameAs(change.Type))
                {
                    yield return AliasKind.Element;
                }
            }
        }

        private static bool IsConflict(Use change, Use other) => other.Element != Owner && (change.Path == other.Path
            ? change.Element != other.Element
            : change.Path.StartsWith(other.Path + ".", StringComparison.Ordinal) || other.Path.StartsWith(change.Path + ".", StringComparison.Ordinal));

        /// <summary>Visits a body until the origins of its variables do not grow any more, and then once more to report.</summary>
        private void Repeat(SyntaxNode root, Action visit)
        {
            do
            {
                _hasChanged = false;
                Pass(root, visit);
            }
            while (_hasChanged);
            _isReporting = reports;
            Pass(root, visit);
            _isReporting = false;
        }

        private void Pass(SyntaxNode root, Action visit)
        {
            _scopes.Clear();
            Enter(root);
            visit();
        }

        private void Enter(SyntaxNode node)
        {
            _ = _known.TryAdd(node, new Dictionary<string, Local>(StringComparer.Ordinal));
            _scopes.Add((node, new Dictionary<string, Local>(StringComparer.Ordinal)));
        }

        private void Leave() => _scopes.RemoveAt(_scopes.Count - 1);

        /// <summary>Declares a variable, which keeps its origin from the previous visit. It hides the ones outside from here on.</summary>
        private void Declare(string name, Local local)
        {
            var (node, names) = _scopes[^1];
            if (_known[node].TryGetValue(name, out var known))
            {
                Join(known, local.Reach);
            }
            else
            {
                _known[node].Add(name, known = local);
                _hasChanged = true;
            }

            names[name] = known;
        }

        private void Join(Local local, Reach reach)
        {
            var joined = local.Reach.Join(reach);
            if (joined != local.Reach)
            {
                local.Reach = joined;
                _hasChanged = true;
            }
        }

        private Local? Find(string name)
        {
            for (var index = _scopes.Count - 1; index >= 0; index--)
            {
                if (_scopes[index].Names.TryGetValue(name, out var local))
                {
                    return local;
                }
            }

            return null;
        }

        private void Visit(BlockSyntax block)
        {
            Enter(block);
            foreach (var statement in block.Statements)
            {
                Visit(statement);
            }

            Leave();
        }

        private void Visit(StatementSyntax statement)
        {
            switch (statement)
            {
                case LetStatementSyntax let:
                    DeclareValue(let.Identifier, let.Initializer);
                    break;
                case ConstStatementSyntax constant:
                    DeclareValue(constant.Identifier, constant.Initializer);
                    break;
                case VarStatementSyntax variable:
                    Declare(variable.Identifier.Text, new Local { Reach = Evaluate(variable.Initializer) });
                    break;
                case TupleDestructuringStatementSyntax { Initializer: TupleExpressionSyntax values } tuple when values.Elements.Count == tuple.Bindings.Count:
                    foreach (var (index, value) in values.Elements.Select(Evaluate).ToArray().Index())
                    {
                        Declare(tuple.Bindings[index].Text, new Local { Reach = value });
                    }

                    break;
                case TupleDestructuringStatementSyntax tuple:
                    DeclareAll(tuple.Bindings, Evaluate(tuple.Initializer).Part);
                    break;
                case RecordDestructuringStatementSyntax record:
                    DeclareAll(record.Fields, Evaluate(record.Initializer).Part);
                    break;
                case ReturnStatementSyntax { Expression: { } value }:
                    Returned = Returned.Join(Evaluate(value));
                    break;
                case ForStatementSyntax loop:
                    VisitFor(loop);
                    break;
                case MatchStatementSyntax match:
                    var subject = Evaluate(match.Expression);
                    foreach (var arm in match.Cases)
                    {
                        Enter(arm);
                        DeclarePattern(arm.Pattern, subject);
                        Visit(arm.Body);
                        Leave();
                    }

                    if (match.DefaultClause is { } otherwise)
                    {
                        Visit(otherwise.Body);
                    }

                    break;
                default:
                    VisitChildren(statement);
                    break;
            }
        }

        private void DeclareValue(SyntaxToken name, ExpressionSyntax value)
        {
            var reach = Evaluate(value);
            Declare(name.Text, new Local { Reach = reach, Facts = FactsOf(value), IsLambda = value is LambdaExpressionSyntax, IsKnownFunction = value is LambdaExpressionSyntax });
        }

        private void DeclareAll(IEnumerable<SyntaxToken> names, Reach reach)
        {
            foreach (var name in names)
            {
                Declare(name.Text, new Local { Reach = reach });
            }
        }

        private void VisitChildren(SyntaxNode node)
        {
            foreach (var child in OperationTree.Children(node))
            {
                switch (child)
                {
                    case null or TypeSyntax:
                        break;
                    case BlockSyntax block:
                        Visit(block);
                        break;
                    case StatementSyntax statement:
                        Visit(statement);
                        break;
                    case CatchClauseSyntax { Identifier: { } error } clause:
                        Enter(clause);
                        Declare(error.Text, new Local());
                        Visit(clause.Block);
                        Leave();
                        break;
                    case ExpressionSyntax expression:
                        _ = Evaluate(expression);
                        break;
                    default:
                        VisitChildren(child);
                        break;
                }
            }
        }

        private void VisitFor(ForStatementSyntax loop)
        {
            var reach = default(Reach);
            var facts = Facts.None;
            if (loop.Collection is RangeExpressionSyntax range)
            {
                VisitChildren(range);
                facts = FactsOf(range);
            }
            else
            {
                reach = Evaluate(loop.Collection).Part;
            }

            Enter(loop);
            if (loop.DestructuringBindings is { } bindings)
            {
                DeclareAll(bindings, reach);
            }
            else
            {
                Declare(loop.Identifier.Text, new Local { Reach = reach, Facts = facts });
            }

            Visit(loop.Body);
            Leave();
        }

        /// <summary>Returns what is known about the numbers of a range.</summary>
        private Facts FactsOf(RangeExpressionSyntax range)
        {
            if (FactsOf(range.Start).Number is not >= 0 || (range.Step is { } step && FactsOf(step).Number is not > 0))
            {
                return Facts.None;
            }

            var end = FactsOf(range.End);
            var limits = new List<string>();
            if (!range.IsInclusive && end.Fixed is { } text)
            {
                limits.Add(text);
            }

            // A range until width - 1 also is below the width.
            if (Ungroup(range.End) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } difference
                && FactsOf(difference.Left).Fixed is { } larger && FactsOf(difference.Right).Number is { } distance && distance >= (range.IsInclusive ? 1 : 0))
            {
                limits.Add(larger);
            }

            return new Facts { Below = [.. limits] };
        }

        private static ExpressionSyntax Ungroup(ExpressionSyntax expression) => expression is ParenthesizedExpressionSyntax group ? Ungroup(group.Expression) : expression;

        private void DeclarePattern(SyntaxNode? pattern, Reach subject)
        {
            if (pattern is VariantMatchPatternSyntax variant)
            {
                DeclareAll(variant.Bindings, subject.Part);
            }
        }

        private bool IsPlain(ExpressionSyntax expression) => check.TypeOf(expression) is { } type && check.Program.IsPlain(type);

        /// <summary>Visits an expression and returns where its value can come from.</summary>
        private Reach Evaluate(ExpressionSyntax expression)
        {
            var reach = EvaluateAny(expression);
            return reach.IsNone || !IsPlain(expression) ? reach : default;
        }

        private Reach EvaluateAny(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case LiteralExpressionSyntax:
                    return default;
                case NameExpressionSyntax or MemberAccessExpressionSyntax or IndexExpressionSyntax:
                    return Read(expression);
                case ParenthesizedExpressionSyntax group:
                    return Evaluate(group.Expression);
                case AssignmentExpressionSyntax assignment:
                    return Assign(assignment);
                case CallExpressionSyntax call:
                    return Call(call);
                case LambdaExpressionSyntax lambda:
                    VisitLambda(lambda, default, Facts.None);
                    return default;
                case MatchExpressionSyntax match:
                    var subject = Evaluate(match.Subject);
                    var result = default(Reach);
                    foreach (var arm in match.Arms)
                    {
                        Enter(arm);
                        DeclarePattern(arm.Pattern, subject);
                        result = result.Join(Evaluate(arm.Value));
                        Leave();
                    }

                    return result;
                default:
                    var joined = default(Reach);
                    foreach (var child in Expressions(expression))
                    {
                        joined = joined.Join(Evaluate(child));
                    }

                    return expression is ListExpressionSyntax or TupleExpressionSyntax or WithExpressionSyntax ? Reach.Holding(joined.All) : joined;
            }
        }

        private static IEnumerable<ExpressionSyntax> Expressions(SyntaxNode node) => OperationTree.Children(node).SelectMany(static child => child switch
        {
            null or TypeSyntax => [],
            ExpressionSyntax expression => [expression],
            _ => Expressions(child)
        });

        private void VisitLambda(LambdaExpressionSyntax lambda, Origin arguments, Facts facts)
        {
            Enter(lambda);
            foreach (var parameter in lambda.Parameters)
            {
                Declare(parameter.Identifier.Text, new Local { Reach = new Reach(arguments), Facts = facts, IsKnownFunction = true });
            }

            // What a function inside returns is not what this one returns.
            var returned = Returned;
            Visit(lambda.Body);
            Returned = returned;
            Leave();
        }

        /// <summary>Reads a variable, a field or an element.</summary>
        private Reach Read(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case IndexExpressionSyntax index:
                    _ = Evaluate(index.Index);
                    return FactsOf(index.Receiver).Path is null ? Evaluate(index.Receiver).Part : new Reach(ElementOf(index));
                case MemberAccessExpressionSyntax member when PathOf(member) is not null && IsPlain(member):
                    // A field that all the iterations share does not change, unless its object has another name.
                    NoteOwners(member);
                    return default;
                case MemberAccessExpressionSyntax member when PathOf(member) is not null:
                    return new Reach(Whole(member));
                case MemberAccessExpressionSyntax member:
                    return Evaluate(member.Receiver).Part;
                case NameExpressionSyntax name when Find(name.Identifier.Text) is { } local:
                    return local.Reach;
                case NameExpressionSyntax name when check.TypeOf(name) is { Name: "Fn" } || IsPlain(name) || (check.TypeOf(name) is null && check.Program.IsTypeOrModule(name)):
                    return default;
                case NameExpressionSyntax name when _isLoop:
                    return new Reach(Whole(name));
                case NameExpressionSyntax { Identifier.Text: "self" }:
                    return new Reach(new Origin(null, Self, 0), new Origin(null, Self << 1, 0));
                case NameExpressionSyntax:
                    // A value that the object of the method received when it was created.
                    return new Reach(new Origin(null, Self << 1, 0));
                default:
                    return Evaluate(expression);
            }
        }

        /// <summary>Notes a use of all that something reaches. A name without a type is something that the check does not know, which can be anything.</summary>
        private Origin Whole(ExpressionSyntax node)
        {
            var facts = FactsOf(node);
            var name = facts.Path ?? DescribeUnknown(node);
            _ = UseOf(facts with { Path = name }, null, check.TypeOf(node));
            NoteOwners(node);
            return new Origin(name, 0, 0);
        }

        /// <summary>
        /// Notes that a loop reads a field of some objects, which can change through another name of the object. An array
        /// always has the same length.
        /// </summary>
        private void NoteOwners(ExpressionSyntax node)
        {
            var part = Ungroup(node);
            while (part is MemberAccessExpressionSyntax { Receiver: var owner } && FactsOf(owner) is { Path: not null } known && check.TypeOf(owner) is { Name: not "Array" } type)
            {
                _ = UseOf(known, Owner, type);
                part = Ungroup(owner);
            }
        }

        private static string DescribeUnknown(ExpressionSyntax node) => node is NameExpressionSyntax name ? name.Identifier.Text : "this value";

        /// <summary>Returns the origin of an element of an array that existed before the loop.</summary>
        private Origin ElementOf(IndexExpressionSyntax index)
        {
            var array = FactsOf(index.Receiver);
            var type = check.TypeOf(index.Receiver);
            var place = type is { Name: "Array" or "List" } ? FactsOf(index.Index) : Facts.None;
            var use = place is { Element: null, Fixed: { } always, Place: not null } ? UseOf(array, "=" + always, type, place.Place) : UseOf(array, place.Element, type);
            if (place.Element is null || use == 0)
            {
                return new Origin(array.Path, 0, 0);
            }

            var held = _uses[BitOperations.TrailingZeroCount(use)].Holds;
            return new Origin(held.Shared, 0, use | held.Own);
        }

        /// <summary>Notes a use of something that existed before the loop, and returns its bit.</summary>
        private ulong UseOf(Facts array, string? element, VelaType? type, ExpressionSyntax? always = null)
        {
            var index = _uses.FindIndex(use => use.Path == array.Path && use.Element == element);
            if (index < 0)
            {
                index = _uses.Count;
                _uses.Add(new Use(array.Path!, element, array.Place, type, always));
                _hasChanged = true;
            }

            return index < MaximumBits ? 1UL << index : 0;
        }

        private string? PathOf(ExpressionSyntax expression) => FactsOf(expression).Path;

        /// <summary>
        /// Returns what is known about a value. An index is of one iteration when it is <c>i</c>, <c>i + 1</c>, or
        /// <c>i * width + x</c> where x goes from zero to the width. Two indexes with the same text are of the same iteration.
        /// </summary>
        private Facts FactsOf(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax group:
                    return FactsOf(group.Expression);
                case LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral } token }:
                    return long.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? new Facts { Number = number, Fixed = token.Text, Place = expression } : Facts.None;
                case NameExpressionSyntax name when Find(name.Identifier.Text) is { } local:
                    return local.Facts;
                case NameExpressionSyntax name when _isLoop && check.TypeOf(name) is { Name: not "Fn" } type:
                    return new Facts { Path = name.Identifier.Text, Place = name, Fixed = IsWhole(type) ? name.Identifier.Text : null };
                case MemberAccessExpressionSyntax member when check.TypeOf(member) is { } type && FactsOf(member.Receiver) is { Path: { } path, Place: { } place }:
                    return new Facts { Path = $"{path}.{member.Member.Text}", Place = member with { Receiver = place }, Fixed = IsWhole(type) ? $"{path}.{member.Member.Text}" : null };
                case BinaryExpressionSyntax binary when _isLoop:
                    var (left, right) = (FactsOf(binary.Left), FactsOf(binary.Right));
                    var result = Combine(binary.OperatorToken.Kind, left, right);
                    return result.Fixed is null || left.Place is null || right.Place is null ? result : result with { Place = binary with { Left = left.Place, Right = right.Place } };
                default:
                    return Facts.None;
            }
        }

        private static bool IsWhole(VelaType type) => type.IsSameAs(VelaType.Int) || type.IsSameAs(VelaType.Long);

        private static Facts Combine(TokenKind operation, Facts left, Facts right)
        {
            var sign = operation switch
            {
                TokenKind.Plus => "+",
                TokenKind.Minus => "-",
                TokenKind.Star => "*",
                _ => null
            };
            if (sign is null)
            {
                return Facts.None;
            }

            if (left.Fixed is not null && right.Fixed is not null)
            {
                return new Facts { Fixed = $"({left.Fixed}{sign}{right.Fixed})" };
            }

            switch (operation)
            {
                case TokenKind.Star:
                    var (own, length) = left.Element is null ? (right.Element, left) : (left.Element, right);
                    return own is null || length.Fixed is null ? Facts.None : new Facts
                    {
                        Block = (own, length),

                        // The first element of a block, which is a different one each time unless the blocks are empty.
                        Element = length.Number > 0 ? $"{own}*{length.Fixed}" : null
                    };
                case TokenKind.Plus:
                    return new Facts { Element = InBlock(left, right) ?? InBlock(right, left) ?? Moved(left, right) ?? Moved(right, left) };
                default:
                    return new Facts { Element = Moved(left, right) ?? (left.Fixed is null || right.Element is null ? null : $"({left.Fixed}-{right.Element})") };
            }

            string? Moved(Facts own, Facts distance) => own.Element is null || distance.Fixed is null ? null : $"({own.Element}{sign}{distance.Fixed})";

            static string? InBlock(Facts start, Facts place) => start.Block is { } block
                && (place.Below.Contains(block.Length.Fixed) || (place.Number is >= 0 and var number && number < block.Length.Number)) ? $"{block.Element}*{block.Length.Fixed}" : null;
        }

        private Reach Assign(AssignmentExpressionSyntax assignment)
        {
            var value = Evaluate(assignment.Value);
            if (assignment.Target is NameExpressionSyntax name)
            {
                if (Find(name.Identifier.Text) is { } local)
                {
                    Join(local, value);
                }
                else if (_isLoop)
                {
                    Report(name, $"All the iterations share '{name.Identifier.Text}' and run at the same time, so this function cannot change it.", OwnTotal);
                }
                else
                {
                    Change(new Origin(null, Self, 0), name);
                }

                return value;
            }

            if (assignment.Target is IndexExpressionSyntax index)
            {
                _ = Evaluate(index.Index);
            }

            if (Ungroup(assignment.Target) is IndexExpressionSyntax { Receiver: var list } && check.TypeOf(list) is { Name: "List" } && PathOf(list) is { } path)
            {
                Report(assignment.Target, $"All the iterations share the list '{path}' and run at the same time, so this function cannot change its elements.", "Use an Array, or get the results with 'parallel.map'.");
                return value;
            }

            Change(PlaceOf(assignment.Target), assignment.Target, isElement: Ungroup(assignment.Target) is IndexExpressionSyntax { Receiver: var collection } && PathOf(collection) is not null);
            Store(assignment.Target, value.All);
            return value;
        }

        /// <summary>Returns what an assignment to a field or an element changes.</summary>
        private Origin PlaceOf(ExpressionSyntax target) => target switch
        {
            ParenthesizedExpressionSyntax group => PlaceOf(group.Expression),
            IndexExpressionSyntax index => FactsOf(index.Receiver).Path is null ? Evaluate(index.Receiver).Itself : ElementOf(index),
            MemberAccessExpressionSyntax member when IsStruct(member.Receiver) => PlaceOf(member.Receiver),
            MemberAccessExpressionSyntax member => Evaluate(member.Receiver).Itself,

            // A variable of this function has its own copy of a struct. Any other one belongs to the object of the method.
            NameExpressionSyntax name when Find(name.Identifier.Text) is not null => default,
            NameExpressionSyntax name => _isLoop ? Whole(name) : new Origin(null, Self, 0),
            _ => Evaluate(target).Itself
        };

        private bool IsStruct(ExpressionSyntax expression) => check.TypeOf(expression) is { } type && check.Program.IsStruct(type);

        /// <summary>Notes that something can have a value inside from now on.</summary>
        private void Store(ExpressionSyntax target, Origin value)
        {
            if (value.IsNone)
            {
                return;
            }

            while (true)
            {
                switch (target)
                {
                    case ParenthesizedExpressionSyntax group:
                        target = group.Expression;
                        break;
                    case MemberAccessExpressionSyntax member:
                        target = member.Receiver;
                        break;
                    case IndexExpressionSyntax index when PathOf(index.Receiver) is { } path:
                        var element = FactsOf(index.Index).Element;
                        var use = _uses.Find(use => use.Path == path && use.Element == element);
                        if (use?.Holds.Join(value) is { } joined && joined != use.Holds)
                        {
                            use.Holds = joined;
                            _hasChanged = true;
                        }

                        return;
                    case IndexExpressionSyntax index:
                        target = index.Receiver;
                        break;
                    case NameExpressionSyntax name:
                        if (Find(name.Identifier.Text) is { } local)
                        {
                            Join(local, Reach.Holding(value));
                        }

                        return;
                    default:
                        return;
                }
            }
        }

        /// <param name="isElement">Whether an element becomes another object, which leaves the old one as it was.</param>
        private void Change(Origin origin, SyntaxNode node, string? by = null, bool isElement = false)
        {
            if (origin.Shared is { } shared)
            {
                Report(
                    node,
                    by is null
                        ? $"All the iterations share '{shared}' and run at the same time, so this function cannot change it."
                        : $"All the iterations share '{shared}' and run at the same time, but '{by}' changes it.",
                    OwnData);
            }

            if ((Changed | origin.Parameters) != Changed)
            {
                Changed |= origin.Parameters;
                _hasChanged = true;
            }

            for (var bits = origin.Own; bits != 0; bits &= bits - 1)
            {
                var use = _uses[BitOperations.TrailingZeroCount(bits)];
                _hasChanged |= use.Change is null || (!isElement && !use.IsChangedInside);
                use.Change ??= node;
                use.IsChangedInside |= !isElement;
            }
        }

        private Reach Call(CallExpressionSyntax call)
        {
            if (call.Callee is MemberAccessExpressionSyntax member)
            {
                return member.Receiver is NameExpressionSyntax module && check.Program.ModuleOf(module.Identifier.Text) is { } name
                    ? CallModule(call, name, member.Member.Text)
                    : CallMethod(call, member);
            }

            if (check.TargetOf(call) is { } target)
            {
                return CallDeclared(call, [target], default, null);
            }

            if (call.Callee is not NameExpressionSyntax callee)
            {
                // A function that is in a collection, or that another call returns.
                var function = Evaluate(call.Callee);
                NoteUnknown(call.Callee, null);
                return new Reach(function.All.Join(ArgumentsOf(call)));
            }

            if (check.TypeOf(callee) is { Name: "Fn" })
            {
                var arguments = ArgumentsOf(call);
                NoteValue(callee);
                ChangeByValue(callee, arguments);
                return new Reach(arguments);
            }

            // The construction of an object, which can keep its arguments, or one of the functions of the language, which change none.
            var kept = ArgumentsOf(call);
            return callee.Identifier.Text is "unbox" or "try_unbox" ? new Reach(kept) : Reach.Holding(kept);
        }

        /// <summary>Visits the arguments of a call and returns all that they reach.</summary>
        private Origin ArgumentsOf(CallExpressionSyntax call, Origin others = default) =>
            call.Arguments.Aggregate(default(Origin), (joined, argument) => joined.Join(EvaluateArgument(argument.Expression, others).All));

        /// <param name="others">What the function that receives the argument can give to it, if it is another function.</param>
        private Reach EvaluateArgument(ExpressionSyntax argument, Origin others, Facts? facts = null)
        {
            if (argument is not LambdaExpressionSyntax lambda)
            {
                return Evaluate(argument);
            }

            VisitLambda(lambda, others, facts ?? Facts.None);
            return default;
        }

        /// <summary>Calls a function whose code is known. It can be one of several for the method of an interface.</summary>
        private Reach CallDeclared(CallExpressionSyntax call, IReadOnlyList<FunctionDeclarationSyntax> targets, Reach receiver, ExpressionSyntax? receiverNode)
        {
            var arguments = call.Arguments.Select(argument => argument.Expression is LambdaExpressionSyntax ? default : Evaluate(argument.Expression)).ToArray();
            var all = arguments.Aggregate(receiver.All, static (joined, argument) => joined.Join(argument.All));
            foreach (var argument in call.Arguments)
            {
                if (argument.Expression is LambdaExpressionSyntax lambda)
                {
                    // The function can call it with anything that it receives.
                    VisitLambda(lambda, all, Facts.None);
                }
                else
                {
                    PassFunction(argument.Expression, all);
                }
            }

            var result = default(Reach);
            foreach (var target in targets)
            {
                var summary = check.SummaryOf(target);
                if (summary.CallsUnknown)
                {
                    NoteUnknown(call.Callee, target.Identifier.Text);
                }

                foreach (var (index, argument) in call.Arguments.Index())
                {
                    var bit = BitOf(PositionOf(argument, index, target));
                    ChangeArgument(summary.Changed, bit, arguments[index].Itself, arguments[index].Inside, argument.Expression, target);
                    result = result.Join(new Reach(
                        Given(summary.Returned.Itself.Parameters, bit, arguments[index]),
                        Given(summary.Returned.Inside.Parameters, bit, arguments[index])));
                }

                if (receiverNode is not null)
                {
                    ChangeArgument(summary.Changed, Self, IsStruct(receiverNode) ? PlaceOf(receiverNode) : receiver.Itself, receiver.Inside, receiverNode, target);
                    result = result.Join(new Reach(Given(summary.Returned.Itself.Parameters, Self, receiver), Given(summary.Returned.Inside.Parameters, Self, receiver)));
                }
            }

            return result;

            void ChangeArgument(ulong changed, ulong bit, Origin itself, Origin inside, ExpressionSyntax node, FunctionDeclarationSyntax target)
            {
                if ((changed & (bit | (bit << 1))) != 0)
                {
                    Change(((changed & bit) == 0 ? default : itself).Join((changed & (bit << 1)) == 0 ? default : inside), node, target.Identifier.Text);
                    Store(node, all);
                }
            }

            static Origin Given(ulong bits, ulong bit, Reach argument) =>
                ((bits & bit) == 0 ? default : argument.Itself).Join((bits & (bit << 1)) == 0 ? default : argument.Inside);
        }

        private static int PositionOf(CallArgumentSyntax argument, int index, FunctionDeclarationSyntax function)
        {
            if (!argument.IsNamed)
            {
                return index;
            }

            for (var position = 0; position < function.Parameters.Count; position++)
            {
                if (function.Parameters[position].Identifier.Text == argument.Name!.Text)
                {
                    return position;
                }
            }

            return index;
        }

        /// <summary>Gives a function value to another function, which can call it with anything that it receives.</summary>
        private void PassFunction(ExpressionSyntax function, Origin arguments)
        {
            if (function is LambdaExpressionSyntax || check.TypeOf(function) is not { Name: "Fn" })
            {
                return;
            }

            if (check.FunctionOf(function) is { } declared)
            {
                var summary = check.SummaryOf(declared);
                if (summary.CallsUnknown)
                {
                    NoteUnknown(function, declared.Identifier.Text);
                }

                if (summary.Changed != 0)
                {
                    Change(arguments, function, declared.Identifier.Text);
                }
            }
            else if (function is NameExpressionSyntax name)
            {
                NoteValue(name);
                ChangeByValue(name, arguments);
            }
            else
            {
                NoteUnknown(function, null);
            }
        }

        /// <summary>
        /// Notes that a function value can change its arguments. The ones of a parameter of the function are examined where
        /// somebody calls the function, because the value is written there.
        /// </summary>
        private void ChangeByValue(NameExpressionSyntax function, Origin arguments)
        {
            if (_isLoop || Find(function.Identifier.Text) is { IsLambda: true })
            {
                Change(arguments, function, function.Identifier.Text);
            }
        }

        /// <summary>Notes the call of a function value. Its code is in the body, or in the calls of the function that receives it.</summary>
        private void NoteValue(NameExpressionSyntax name)
        {
            if (Find(name.Identifier.Text) is { } local)
            {
                if (!local.IsKnownFunction)
                {
                    NoteUnknown(name, name.Identifier.Text);
                }
            }
            else if (_isLoop && ParameterOf(owner, name) is >= 0 and var parameter)
            {
                if (_isReporting)
                {
                    check.Require(owner!, parameter, ownsArguments: false);
                }
            }
            else
            {
                NoteUnknown(name, name.Identifier.Text);
            }
        }

        private void NoteUnknown(SyntaxNode node, string? name)
        {
            CallsUnknown = true;
            if (_isReporting && _isLoop)
            {
                check.ReportUnknown(node, name);
            }
        }

        private Reach CallMethod(CallExpressionSyntax call, MemberAccessExpressionSyntax member)
        {
            var type = check.TypeOf(member.Receiver);
            if (type is null)
            {
                // A function of another module, the case of an enum with data, or the construction of an object of a module.
                return check.TargetOf(call) is { } function ? CallDeclared(call, [function], default, null) : Reach.Holding(ArgumentsOf(call));
            }

            var receiver = Evaluate(member.Receiver);
            if (check.Program.MethodsOf(type, member.Member.Text) is { } methods)
            {
                if (methods.Count == 0)
                {
                    // A field with a function, or an interface that no class of the program implements.
                    NoteUnknown(member, member.Member.Text);
                }

                return CallDeclared(call, methods, receiver, member.Receiver);
            }

            var arguments = ArgumentsOf(call, receiver.All);
            foreach (var argument in call.Arguments)
            {
                PassFunction(argument.Expression, receiver.All);
            }

            if (!check.Program.IsPlain(type) && !OnlyReads(type.Name, member.Member.Text))
            {
                Change(receiver.Itself, member.Receiver, member.Member.Text);
                Store(member.Receiver, arguments);
            }

            var parts = receiver.Inside.Join(arguments);
            return IsNewCollection(member.Member.Text) ? Reach.Holding(parts) : new Reach(parts);
        }

        /// <summary>Whether a method of a collection returns another one.</summary>
        private static bool IsNewCollection(string method) => method is "copy" or "slice" or "map" or "filter" or "keys" or "values" or "entries" or "get_all" or "keys_with_prefix";

        /// <summary>
        /// Whether a method of the language leaves its object as it was. A method that is not here counts as a change. The
        /// searches of UnionFind and LruCache are not here, because they reorder what they find.
        /// </summary>
        private static bool OnlyReads(string type, string method) => type is not ("UnionFind" or "LruCache") && method
            is "copy" or "contains" or "contains_key" or "index_of" or "binary_search" or "first" or "last" or "sum" or "min" or "max" or "slice"
            or "map" or "filter" or "any" or "all" or "peek" or "peek_front" or "peek_back" or "first_key" or "last_key" or "try_get" or "get_all"
            or "keys" or "value_count" or "keys_with_prefix" or "longest_prefix" or "value_or" or "or_else" or "build" or "get_or" or "values" or "to_text";

        private Reach CallModule(CallExpressionSyntax call, string module, string operation)
        {
            var all = default(Origin);
            var items = default(Reach);
            var isParallel = module == "vela.core.parallel";
            var facts = isParallel && call.Arguments is [{ Expression: RangeExpressionSyntax range }, ..] ? FactsOf(range) : null;
            foreach (var (index, argument) in call.Arguments.Index())
            {
                if (argument.Expression is RangeExpressionSyntax)
                {
                    VisitChildren(argument.Expression);
                    continue;
                }

                // A loop inside this one gives the elements of its first argument to its functions.
                var reach = EvaluateArgument(argument.Expression, isParallel ? items.All : default, index == (operation == "reduce" ? 2 : 1) ? facts : null);
                items = index == 0 ? reach : items;
                all = all.Join(reach.All);

                // Only simd.write changes a collection. A database or a file is for one thread.
                var isChanged = isParallel ? index == 0 && operation is ("sort" or "sort_by" or "sort_with")
                    : module == "vela.core.simd" ? index == 0 && operation == "write"
                    : check.TypeOf(argument.Expression) is { } type && !IsCollection(type.Name) && check.Program.MethodsOf(type, string.Empty) is null;
                if (isChanged)
                {
                    Change(reach.Itself, argument, operation);
                }

                PassFunction(argument.Expression, items.All);
            }

            return isParallel ? Reach.Holding(all) : new Reach(all);
        }

        private static bool IsCollection(string type) => type is "List" or "Array" or "HashMap" or "HashSet" or "Queue" or "Stack" or "SortedMap" or "SortedSet"
            or "Deque" or "LinkedList" or "OrderedMap" or "MultiMap" or "Fn" or "Option" or "Result";

        private void Report(SyntaxNode node, string message, string help)
        {
            if (_isReporting)
            {
                check.Report(node, message, help);
            }
        }
    }

    private ISharedWritesProgram Program => program;

    private VelaType? TypeOf(ExpressionSyntax expression) => types.TypeOf(expression) is { IsUnknown: false } type ? type : null;

    private FunctionDeclarationSyntax? TargetOf(CallExpressionSyntax call) => types.CallTarget(call);

    private FunctionDeclarationSyntax? FunctionOf(ExpressionSyntax name) => types.FunctionOf(name);

    private void Report(SyntaxNode node, string message, string help)
    {
        if (_reported.Add(node.Span))
        {
            diagnostics.ReportError("VEL3054", node.Span, message, help);
        }
    }
}
