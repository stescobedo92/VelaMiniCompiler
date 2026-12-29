using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Decides which functions with a match .NET should expand in the functions that call them. The code of a match has a part
/// for each case, so it is only worth it when a loop makes the call. The hint belongs to the function and not to the call:
/// a recursion that calls the same function gets its code as well, with a larger frame and fewer levels before the stack ends.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>The most fields of a value that .NET keeps in registers. An enum with data also has a tag.</summary>
    private const int MaximumRegisterFields = 3;

    /// <summary>
    /// What the calls of a program say about its functions and methods. They are known by name, without the type of the
    /// object that has a method, so two of them can share an entry. That only changes how fast a program is.
    /// </summary>
    /// <param name="Repeated">The ones that a loop or a closure calls, itself or through short functions.</param>
    /// <param name="Large">The short ones that create texts or lists, which .NET expands as well.</param>
    /// <param name="Texts">The names of the constants that are texts.</param>
    private sealed record ProgramCalls(HashSet<string> Repeated, HashSet<string> Large, HashSet<string> Texts);

    private Lazy<ProgramCalls> _calls = null!;

    // Whether the function that is being written has to remain a call for .NET.
    private bool _staysCall;

    /// <summary>
    /// Whether a loop, a closure or a program that this compilation does not know calls a function. Tools do not run the
    /// program, so they do not need the hint.
    /// </summary>
    private bool IsCalledOften(FunctionDeclarationSyntax function) =>
        _semantic is null && (_libraryMode || IsHot(function) || _calls.Value.Repeated.Contains(function.Identifier.Text));

    /// <summary>Whether a match creates texts or lists, itself or in a short function, or compares texts. That costs much more than a call.</summary>
    private bool CreatesOrComparesTexts(SyntaxNode result) =>
        OperationTree.Walk(result).Any(node => node switch
        {
            CallExpressionSyntax call => CalledName(call) is { } name && _calls.Value.Large.Contains(name),
            ValueMatchPatternSyntax pattern => OperationTree.Walk(pattern.Value).Any(IsText),
            _ => CreatesTextOrList(node)
        });

    /// <summary>
    /// Whether a function with a match is better as a call. Without the test of the last case it would be so short that .NET
    /// expands it even without the hint.
    /// </summary>
    /// <param name="owner">The type that has the method, or null for a function.</param>
    private bool StaysCall(FunctionDeclarationSyntax function, TypeSymbol? owner) =>
        _optimize && !ReceivesSmallValues(function, owner) && !OperationTree.Walk(function.Body).Where(CountsAsNode).Skip(MaximumShortNodes).Any();

    /// <summary>
    /// Whether .NET can keep all that a function receives in registers, also the object of a method. When it expands a match
    /// over a larger value, it only keeps the fields that the match reads, and writes them back before the next call that takes
    /// the whole value. That call waits for them, which costs more than calling the function with the match.
    /// </summary>
    private bool ReceivesSmallValues(FunctionDeclarationSyntax function, TypeSymbol? owner) =>
        function.Parameters.All(parameter => FitsInRegisters(parameter.Type)) && (owner is null || FitsInRegisters(owner.ToType()));

    private bool FitsInRegisters(TypeSyntax? type)
    {
        if (type is not NamedTypeSyntax named)
        {
            return false;
        }

        if (named.QuestionToken is not null)
        {
            return FitsInRegister(named with { QuestionToken = null });
        }

        if (named is { Qualifier: null, Identifier.Text: "Option" or "Result" } && _modules.ShadowingTypeKey(named.Identifier) is null)
        {
            return named.TypeArguments.All(FitsInRegister);
        }

        return NamedType(named) is { } declared && FitsInRegisters(declared);
    }

    /// <summary>Whether each field of a value fits in a register, and they are few.</summary>
    private bool FitsInRegisters(VelaType type) =>
        EnumOf(type) is { IsAlgebraic: true } symbol ? GetAlgebraicLayout(symbol).FitsInRegisters
        : IsValueRecord(type) ? AreFewAndSmall(_records[type.Name].Parameters)
        : IsStruct(type) ? AreFewAndSmall(_objects[type.Name].Parameters)
        : FitsInRegister(type);

    private bool AreFewAndSmall(IReadOnlyList<ParameterSyntax> fields) =>
        fields.Count <= MaximumRegisterFields && fields.All(field => FitsInRegister(field.Type));

    private bool FitsInRegister(TypeSyntax type) =>
        type is NamedTypeSyntax { QuestionToken: null } named && NamedType(named) is { } declared && FitsInRegister(declared);

    private bool FitsInRegister(VelaType type) => LayoutOf(type) is { Fields: 1, Bytes: <= sizeof(long) };

    /// <summary>
    /// Returns the type that a name seems to have, or null when its module does not declare it. This is only an estimate, before
    /// <see cref="ResolveType"/> checks the name, so it reports nothing: a generic parameter can have the name of a type.
    /// </summary>
    private VelaType? NamedType(NamedTypeSyntax named) =>
        (named.Qualifier is null ? _modules.TypeKeyIfClear(named.Identifier) : DeclaredTypeKey(named)) is { Length: > 0 } key ? new VelaType(key) : null;

    private static bool CreatesTextOrList(SyntaxNode node) => node is InterpolatedStringExpressionSyntax or ListExpressionSyntax;

    /// <summary>Whether an operand of the constant of a case is a text. The case then compares texts.</summary>
    private bool IsText(SyntaxNode operand) => operand switch
    {
        LiteralExpressionSyntax literal => literal.LiteralToken.Kind == TokenKind.StringLiteral,
        NameExpressionSyntax name => _calls.Value.Texts.Contains(name.Identifier.Text),
        MemberAccessExpressionSyntax member => _calls.Value.Texts.Contains(member.Member.Text),
        _ => false
    };

    private static string? CalledName(CallExpressionSyntax call) => call.Callee switch
    {
        NameExpressionSyntax name => name.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Member.Text,
        _ => null
    };

    /// <summary>What a program says about a function that only returns an expression or a match.</summary>
    private sealed class ShortFunction(string name, int maximumNodes)
    {
        public string Name => name;
        public int MaximumNodes => maximumNodes;
        public List<string> Callees { get; } = [];
        public int Nodes { get; set; }
        public bool HasMatch { get; set; }
        public bool CreatesTextOrList { get; set; }
    }

    /// <summary>Visits every node of a program once, and then every call between its short functions at most twice.</summary>
    private ProgramCalls FindCalls(CompilationUnitSyntax root)
    {
        var repeated = new HashSet<string>(StringComparer.Ordinal);
        var functions = new List<ShortFunction>();
        var pending = new Stack<(SyntaxNode Node, bool IsRepeated, ShortFunction? Owner)>();
        pending.Push((root, false, null));
        while (pending.TryPop(out var item))
        {
            var (node, isRepeated, owner) = item;
            if (owner is not null && CountsAsNode(node))
            {
                owner.Nodes++;
                owner.HasMatch |= node is MatchExpressionSyntax or MatchStatementSyntax;
                owner.CreatesTextOrList |= CreatesTextOrList(node);
            }

            switch (node)
            {
                case ForStatementSyntax or WhileStatementSyntax or LambdaExpressionSyntax:
                    isRepeated = true;
                    break;
                case CallExpressionSyntax call when CalledName(call) is { } name:
                    owner?.Callees.Add(name);
                    if (isRepeated)
                    {
                        _ = repeated.Add(name);
                    }

                    break;

                // The function that receives another one can call it many times.
                case CallArgumentSyntax { Expression: NameExpressionSyntax value }:
                    _ = repeated.Add(value.Identifier.Text);
                    break;

                // The result is all that the body has.
                case FunctionDeclarationSyntax function when OnlyValue(function) is not null:
                    owner = new ShortFunction(function.Identifier.Text, ShortNodes(function));
                    functions.Add(owner);
                    break;
            }

            foreach (var child in OperationTree.Children(node))
            {
                if (child is not null)
                {
                    pending.Push((child, isRepeated, node is FunctionDeclarationSyntax && child is not BlockSyntax ? null : owner));
                }
            }
        }

        var large = new HashSet<string>(StringComparer.Ordinal);
        var callees = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var function in functions.Where(static function => function.Nodes <= function.MaximumNodes))
        {
            // A match that creates texts or lists stays a call, so the functions that call it do not grow.
            if (function is { CreatesTextOrList: true, HasMatch: false })
            {
                _ = large.Add(function.Name);
            }

            foreach (var callee in function.Callees)
            {
                Add(callees, function.Name, callee);
                if (!function.HasMatch)
                {
                    Add(callers, callee, function.Name);
                }
            }
        }

        Spread(repeated, callees);
        Spread(large, callers);

        // A case with the name of a member of an enum is that member.
        var texts = _constants.Values.Where(static constant => constant.Value?.Type.IsSameAs(VelaType.Text) == true)
            .Select(static constant => constant.Syntax.Identifier.Text).ToHashSet(StringComparer.Ordinal);
        texts.ExceptWith(_enums.Values.SelectMany(static symbol => symbol.Syntax.Members).Select(static member => member.Identifier.Text));
        return new ProgramCalls(repeated, large, texts);

        static void Add(Dictionary<string, List<string>> calls, string from, string to)
        {
            if (!calls.TryGetValue(from, out var names))
            {
                calls[from] = names = [];
            }

            names.Add(to);
        }

        static void Spread(HashSet<string> names, Dictionary<string, List<string>> calls)
        {
            var added = new Stack<string>(names);
            while (added.TryPop(out var name))
            {
                foreach (var next in calls.GetValueOrDefault(name) ?? [])
                {
                    if (names.Add(next))
                    {
                        added.Push(next);
                    }
                }
            }
        }
    }
}
