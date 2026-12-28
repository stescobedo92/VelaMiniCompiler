using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Expands the short functions and methods of several statements, such as one that adds to two fields, in the loops that call
/// them. Their checks make them look large to .NET, so the loop would call them although the call takes longer than the work.
/// </summary>
/// <remarks>
/// .NET expands a function in all of its calls or in none. The loops call a copy that asks for it, and the other calls use the
/// function itself: expanding a call that runs once only makes the program larger, and uses up the variables that .NET follows
/// in one method, so that a later loop would call its own operations.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // The end of the name of a copy. Until the whole program is written, a character that no other code has takes its place.
    private const string ExpandedSuffix = "__velaExpanded";
    private const string ExpandedMark = "\u0001";

    // The size of a function that .NET expands in every call, because it only returns a short expression.
    private const int ExpandedEverywhere = -1;

    // A longer body takes much more time than the call that it saves.
    private const int MaximumBodyNodes = 60;

    // A function without loops saves little when many others call it: with bodies of 35 to 60 nodes, the program was up to
    // 25% slower because of its longer code, and with shorter ones it always was 12 to 28% faster.
    private const int MaximumStraightSize = 30;

    // In a method with 512 variables, .NET stops expanding calls, also the ones that check the operations of its loops. The
    // programs that were measured reached that number with 1,700 nodes or more, counting six for each use of an option.
    private const int MaximumMethodSize = 1500;
    private const int OptionSize = 6;

    private readonly Dictionary<FunctionDeclarationSyntax, int> _bodySizes = new(ReferenceEqualityComparer.Instance);
    private readonly List<WrittenBody> _writtenBodies = [];
    private readonly CallGraph _callGraph = new();
    private WrittenBody? _written;
    private string? _caller;

    // One while the condition of a loop or a lambda is written: both usually run many times.
    private int _hiddenLoops;

    /// <summary>Returns the size of the body of a function that a loop can expand, <see cref="ExpandedEverywhere"/>, or zero to call it.</summary>
    /// <remarks>A text with values and a list fill the frame of the caller. A body with several calls spends its time in them.</remarks>
    private int BodySize(FunctionDeclarationSyntax function)
    {
        if (_bodySizes.TryGetValue(function, out var known))
        {
            return known;
        }

        if (IsShort(function))
        {
            return _bodySizes[function] = ExpandedEverywhere;
        }

        _bodySizes[function] = 0;
        if (!_optimize || _options.Profile || _options.PrefersSize || function.AsyncKeyword is not null || function.FfiKeyword is not null
            || SpecializedParameters(function).Length > 0)
        {
            return 0;
        }

        var nodes = 0;
        var size = 0;
        var calls = 0;
        foreach (var node in OperationTree.Walk(function.Body))
        {
            switch (node)
            {
                case BlockSyntax or ElseClauseSyntax or IfStatementSyntax or ReturnStatementSyntax or ExpressionStatementSyntax:
                case LetStatementSyntax or VarStatementSyntax or ConstStatementSyntax or TupleDestructuringStatementSyntax or RecordDestructuringStatementSyntax:
                    break;
                case StatementSyntax or LambdaExpressionSyntax or AwaitExpressionSyntax or MatchExpressionSyntax or InterpolatedStringExpressionSyntax or ListExpressionSyntax:
                case CallExpressionSyntax call when (!IsOperation(call) && ++calls > 1) || IsSelfCall(call, function):
                    return 0;
            }

            if (++nodes > MaximumBodyNodes)
            {
                return 0;
            }

            size += SizeOf(node);
        }

        return _bodySizes[function] = size;
    }

    /// <summary>Returns how many variables .NET needs for a node, compared to others.</summary>
    private static int SizeOf(SyntaxNode node) => node is MemberAccessExpressionSyntax { Member.Text: "value" or "has_value" } ? OptionSize : 1;

    /// <summary>Whether a call is written as one, but .NET only sees an operation or a new value.</summary>
    private bool IsOperation(CallExpressionSyntax call) => call.Callee switch
    {
        NameExpressionSyntax { Identifier.Text: var name } => name is "some" or "none" || TryGetNumericType(name, out _),
        MemberAccessExpressionSyntax { Member.Text: "length" or "code_at" } => true,
        _ => IsMathFunction(call)
    };

    private static bool IsSelfCall(CallExpressionSyntax call, FunctionDeclarationSyntax function) => call.Callee switch
    {
        NameExpressionSyntax name => name.Identifier.Text == function.Identifier.Text,
        MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax { Identifier.Text: "self" } } member => member.Member.Text == function.Identifier.Text,
        _ => false
    };

    private static string MethodBody(string type, string method) => type + "." + method;

    private static string ConstructorBody(string type) => type + ".new";

    /// <summary>Notes that the code being written can run a body.</summary>
    private void RecordCall(string target)
    {
        if (_caller is not null)
        {
            RecordCall(_caller, target, _loopDepth + _hiddenLoops > 0);
        }
    }

    /// <summary>Notes that the code being written uses a function as a value, which any caller of a value can then run.</summary>
    private void RecordValue(string target)
    {
        RecordCall(target);
        RecordCall(CallGraph.AnyValue, target, isInLoop: true);
    }

    private void RecordCall(string caller, string target, bool isInLoop)
    {
        if (_written is null)
        {
            _callGraph.Add(caller, target, isInLoop);
        }
        else
        {
            _ = _written.Calls.Add((caller, target, isInLoop));
        }
    }

    /// <summary>Returns the end of the name that a call uses: the one of the copy that is expanded, or nothing.</summary>
    /// <param name="body">The name of the function in the call graph.</param>
    private string ExpansionOf(CallExpressionSyntax call, FunctionDeclarationSyntax function, string body)
    {
        RecordCall(body);

        // A body that loops can expand calls the others, so that a chain of them cannot multiply the code.
        if (_written is not { Declaration: null } || BodySize(function) is not (> 0 and var size))
        {
            return string.Empty;
        }

        var depth = _loopDepth + _hiddenLoops;
        if (!_written.Expansions.TryGetValue((body, depth), out var expansion))
        {
            _written.Expansions[(body, depth)] = expansion = new WrittenBody.Expansion(_written.Expansions.Count, size);
        }

        _ = expansion.Sites.Add(call);
        return Placeholder(expansion);
    }

    // The loops of a body are all known when it ends, so the names of the calls are decided then.
    private static string Placeholder(WrittenBody.Expansion expansion) => string.Create(CultureInfo.InvariantCulture, $"\u0002{expansion.Index}\u0002");

    private void BeginBody(string name)
    {
        _caller = name;
        _written = new WrittenBody(name, _writer.Length);
    }

    /// <summary>Starts the code of a lambda, which can run without the function that has it. Returns what to restore later.</summary>
    private (string? Caller, int HiddenLoops) BeginLambda(LambdaExpressionSyntax lambda)
    {
        var outer = (_caller, _hiddenLoops);
        if (_caller is not null)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"{_caller}#{lambda.Span.Start}");
            RecordValue(name);
            _caller = name;
        }

        _hiddenLoops = 1;
        return outer;
    }

    /// <summary>Notes where the declaration of a function is, to write its copy later.</summary>
    /// <param name="header">The code of the declaration up to its name.</param>
    private void MarkDeclaration(FunctionDeclarationSyntax function, string header)
    {
        if (BodySize(function) > 0)
        {
            var start = _writer.Length + _writer.Indentation - _written!.Start;
            _written.Declaration = (start, start + header.Length, 0);
            _written.Function = function;
        }
    }

    private void MarkDeclarationEnd()
    {
        if (_written!.Declaration is { } place)
        {
            _written.Declaration = place with { End = _writer.Length - _written.Start };
        }
    }

    /// <summary>
    /// Keeps the expansions that fit in one method: first the ones in the deepest loops, and there first the shortest bodies,
    /// which save more calls. The other calls of the body use the function itself.
    /// </summary>
    /// <param name="statements">The code of the body.</param>
    private void ChooseExpansions(IEnumerable<SyntaxNode> statements)
    {
        var body = _written!;
        if (body.Expansions.Count == 0)
        {
            return;
        }

        var room = MaximumMethodSize - statements.Sum(static statement => OperationTree.Walk(statement).Sum(SizeOf));
        foreach (var ((target, depth), expansion) in body.Expansions.OrderByDescending(static item => item.Key.Depth).ThenBy(static item => item.Value.Size))
        {
            var size = expansion.Size * expansion.Sites.Count;
            var fits = size <= room && (depth > 0 || (!body.HasLoops && expansion.Size <= MaximumStraightSize));
            if (fits)
            {
                room -= size;
                _ = body.Expanded.Add(target);
            }
            else if (depth > 0)
            {
                Decision(expansion.Sites.First(), false, "Not expanded in the loop: the function that has it is too long");
            }

            _writer.Replace(Placeholder(expansion), fits ? ExpandedMark : string.Empty, body.Start, _writer.Length - body.Start);
        }
    }

    private void FinishBody()
    {
        var body = _written!;
        body.End = _writer.Length;
        foreach (var (caller, target, isInLoop) in body.Calls)
        {
            _callGraph.Add(caller, target, isInLoop);
        }

        if (body.Declaration is not null || body.Expanded.Count > 0)
        {
            _writtenBodies.Add(body);
        }

        _written = null;
        _caller = null;
    }

    /// <summary>
    /// Writes the copies that the loops call. A function that can call itself, also through others, expands nothing: its frame
    /// would be larger, and it would reach the end of the stack with fewer calls.
    /// </summary>
    private void WriteExpandedBodies()
    {
        if (!_writtenBodies.Exists(static body => body.Expanded.Count > 0))
        {
            return;
        }

        var recursive = _callGraph.FindRecursive();
        var repeated = _callGraph.FindRepeated();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var body in _writtenBodies)
        {
            if (body.Callers.Any(recursive.Contains) || (!body.HasLoops && !repeated.Contains(body.Name)))
            {
                body.Expands = false;
            }
            else
            {
                used.UnionWith(body.Expanded);
            }
        }

        // From the last one to the first, so that the places of the others do not change.
        for (var index = _writtenBodies.Count - 1; index >= 0; index--)
        {
            var body = _writtenBodies[index];
            if (!body.Expands && body.Expanded.Count > 0)
            {
                _writer.Replace(ExpandedMark, string.Empty, body.Start, body.End - body.Start);
            }

            if (body.Declaration is { } place && used.Contains(body.Name))
            {
                if (body.Function is { } function)
                {
                    Decision(function, true, "Expanded in the loops that call it");
                }

                var text = _writer.Read(body.Start, place.End);
                _writer.Insert(body.Start + place.End, string.Concat(
                    Environment.NewLine,
                    text.AsSpan(0, place.Start),
                    "[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)] ",
                    string.Concat(text.AsSpan(place.Start, place.Name - place.Start), ExpandedMark, text.AsSpan(place.Name))));
            }
        }

        _writer.Replace(ExpandedMark, ExpandedSuffix, 0, _writer.Length);
    }
}
