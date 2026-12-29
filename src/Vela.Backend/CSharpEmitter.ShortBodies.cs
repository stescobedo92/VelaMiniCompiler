using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Expands the short functions and methods of several statements, such as one that adds to two fields, in the loops that call
/// them. Their checks make them look large to .NET, so the loop would call them although the call takes longer than the work.
/// </summary>
/// <remarks>
/// .NET expands a function in all of its calls or in none, so the chosen calls use a copy that asks for it. An expansion also
/// has a cost for the rest of its method, because .NET follows a limited number of variables and of facts in each one. The
/// loops that expand nothing would then keep checks that they lose otherwise, or even call their own operations.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // The end of the name of a copy. Until the whole program is written, the calls have a number between two characters that
    // no other code has: the copies of a recursive function use the two before it, and a text has it only as an escape.
    private const string ExpandedSuffix = "__velaExpanded";
    private const char SiteMark = '\u0003';

    // The end of the operations of a list that .NET expands in every method. A body has two marks there, without a number.
    private const string ExpandedOperation = "Expanded";

    // A longer body takes much more time than the call that it saves.
    private const int MaximumBodyNodes = 60;

    // A function without loops saves little when many others call it: with bodies of 35 to 60 nodes, the program was up to
    // 25% slower because of its longer code. With shorter ones it was never slower.
    private const int MaximumStraightSize = 30;

    // In a method with 512 variables, .NET stops expanding calls, also the ones that check the operations of its loops. The
    // programs that were measured reached that number with 1,700 nodes or more.
    private const int MaximumMethodSize = 1500;

    private readonly Dictionary<FunctionDeclarationSyntax, BodyKind> _bodyKinds = new(ReferenceEqualityComparer.Instance);
    private readonly List<WrittenBody> _writtenBodies = [];
    private readonly CallGraph _callGraph = new();
    private WrittenBody? _written;
    private string? _caller;

    // One while the condition of a loop is written.
    private int _hiddenLoops;

    /// <summary>How the callers of a function treat its body.</summary>
    private enum BodyKind
    {
        /// <summary>Everybody calls it.</summary>
        Called,

        /// <summary>
        /// Everybody calls it, but .NET can expand it by itself, and it chooses between two values. .NET only does it without a
        /// jump outside loops: the step of a hash or of a random generator took up to three times as long in one, because the
        /// processor cannot guess the jump.
        /// </summary>
        Choosing,

        /// <summary>A loop can call the copy that .NET expands.</summary>
        Expandable,

        /// <summary>It only returns a short expression or the one that a match picks, so .NET expands it in every call.</summary>
        AlwaysExpanded
    }

    /// <summary>Returns what the functions that call another one do with its body.</summary>
    /// <remarks>A text with values and a list fill the frame of the caller. A body with several calls spends its time in them.</remarks>
    /// <param name="owner">The type that has the method, or null for a function.</param>
    private BodyKind KindOf(FunctionDeclarationSyntax function, TypeSymbol? owner)
    {
        if (_bodyKinds.TryGetValue(function, out var known))
        {
            return known;
        }

        if (IsShort(function, owner))
        {
            return _bodyKinds[function] = BodyKind.AlwaysExpanded;
        }

        _bodyKinds[function] = BodyKind.Called;
        if (!_optimize || _options.Profile || _options.PrefersSize || function.AsyncKeyword is not null || function.FfiKeyword is not null
            || SpecializedParameters(function).Length > 0)
        {
            return BodyKind.Called;
        }

        var nodes = 0;
        var calls = 0;
        var chooses = false;
        var isExpandable = true;
        foreach (var node in OperationTree.Walk(function.Body))
        {
            if (++nodes > MaximumBodyNodes)
            {
                return BodyKind.Called;
            }

            chooses |= BodySurvey.Chooses(node);
            switch (node)
            {
                case BlockSyntax or ElseClauseSyntax or IfStatementSyntax or ReturnStatementSyntax or ExpressionStatementSyntax:
                case LetStatementSyntax or VarStatementSyntax or ConstStatementSyntax or TupleDestructuringStatementSyntax or RecordDestructuringStatementSyntax:
                    break;
                case MatchStatementSyntax or SwitchStatementSyntax or MatchExpressionSyntax or LambdaExpressionSyntax or AwaitExpressionSyntax or InterpolatedStringExpressionSyntax or ListExpressionSyntax:
                case CallExpressionSyntax call when (!IsOperation(call) && ++calls > 1) || IsSelfCall(call, function):
                    isExpandable = false;
                    break;
                case StatementSyntax:
                    return BodyKind.Called;
            }
        }

        return _bodyKinds[function] = chooses ? BodyKind.Choosing : isExpandable ? BodyKind.Expandable : BodyKind.Called;
    }

    /// <summary>Returns the kind of a body since its code starts, or <see cref="BodyKind.Called"/> for what is not a function.</summary>
    private BodyKind KindOf(WrittenBody body) => body.Function is { } function ? _bodyKinds[function] : BodyKind.Called;

    /// <summary>Whether a call is written as one, but .NET only sees an operation or a new record.</summary>
    private bool IsOperation(CallExpressionSyntax call) => call.Callee switch
    {
        NameExpressionSyntax { Identifier: var name } => name.Text is "some" or "none" || TryGetNumericType(name.Text, out _)
            || (_records.ContainsKey(_modules.TypeKey(name)) && !_functions.ContainsKey(_modules.FunctionKey(name))),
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

    /// <summary>Notes that the code being written uses a function as a value, which any caller of a value of its type can then run.</summary>
    private void RecordValue(string target, VelaType type)
    {
        RecordCall(target);
        RecordCall(AllValues(type), target, isInLoop: true);
        RecordCall(HasTypeParameter(type) ? GenericValues(type) : ValuesOf(type), target, isInLoop: true);
    }

    /// <summary>Notes that the code being written can call a function that is a value.</summary>
    private void RecordValueCall(VelaType type)
    {
        if (_caller is not null)
        {
            RecordValueCall(_caller, type, _loopDepth + _hiddenLoops > 0);
        }
    }

    private void RecordValueCall(string caller, VelaType type, bool isInLoop)
    {
        if (HasTypeParameter(type))
        {
            RecordCall(caller, AllValues(type), isInLoop);
        }
        else
        {
            RecordCall(caller, ValuesOf(type), isInLoop);
            RecordCall(caller, GenericValues(type), isInLoop);
        }
    }

    // A function value never changes its type, except that a type parameter can stand for any other type. The number of parameters
    // is always the same. These names stand for the functions that a value can have.
    private static string ValuesOf(VelaType type) => $"({type})";

    private static string GenericValues(VelaType type) => string.Create(CultureInfo.InvariantCulture, $"({type.TypeArguments.Count} generic)");

    private static string AllValues(VelaType type) => string.Create(CultureInfo.InvariantCulture, $"({type.TypeArguments.Count})");

    private bool HasTypeParameter(VelaType type) => IsGenericParameter(type) || type.TypeArguments.Any(HasTypeParameter);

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

    /// <summary>Notes a call to a function and returns the end of its name: a number that <see cref="WriteChoices"/> replaces, or nothing.</summary>
    /// <param name="body">The name of the function in the call graph.</param>
    /// <param name="owner">The type that has the method, or null for a function.</param>
    private string ExpansionOf(CallExpressionSyntax call, FunctionDeclarationSyntax function, string body, TypeSymbol? owner = null)
    {
        RecordCall(body);
        if (_written is null)
        {
            return string.Empty;
        }

        switch (KindOf(function, owner))
        {
            case BodyKind.AlwaysExpanded:
                _written.AlwaysExpanded[call] = body;
                return string.Empty;
            case BodyKind.Expandable:
                if (!_written.Sites.TryGetValue(call, out var site))
                {
                    _written.Sites[call] = site = (_written.Sites.Count, body);
                }

                return string.Create(CultureInfo.InvariantCulture, $"{SiteMark}{site.Index}{SiteMark}");
            case BodyKind.Choosing:
                // Whoever calls it chooses too.
                RecordOperation(call, LoopWork.Chooses);
                return string.Empty;
            default:
                return string.Empty;
        }
    }

    /// <summary>Notes what a call does that is not to a function with a copy.</summary>
    private void RecordOperation(CallExpressionSyntax call, LoopWork work)
    {
        if (_written is not null && work != LoopWork.None)
        {
            _written.Operations[call] = work;
        }
    }

    /// <summary>Returns the end of the name of an operation of a list, which <see cref="WriteChoices"/> writes in the methods with expansions.</summary>
    /// <remarks>
    /// .NET expands the operation by itself in a method with few variables. Asking for it everywhere would make the frame of a
    /// function that calls itself larger.
    /// </remarks>
    private string ListOperationEnd() => _written is null ? string.Empty : $"{SiteMark}{SiteMark}";

    /// <param name="owner">The type that has the method, or null for anything else.</param>
    private void BeginBody(string name, FunctionDeclarationSyntax? function = null, TypeSymbol? owner = null)
    {
        _caller = name;
        _written = new WrittenBody(name, function, _writer.Length);
        if (function is not null)
        {
            _ = KindOf(function, owner);
        }
    }

    /// <summary>Starts the code of a lambda, which can run without the function that has it. Returns the caller to restore later.</summary>
    private string? BeginLambda(LambdaExpressionSyntax lambda, VelaType type)
    {
        var outer = _caller;
        if (outer is not null)
        {
            var name = BodySurvey.NameOf(outer, lambda);
            RecordValue(name, type);
            _caller = name;
        }

        return outer;
    }

    /// <summary>Notes where the declaration of a function is, to change it or to write its copy later. Its text must not change.</summary>
    /// <param name="header">The code of the declaration up to its name.</param>
    private void MarkDeclaration(string header)
    {
        var start = _writer.Length + _writer.Indentation - _written!.Start;
        _written.Declaration = (start, start + header.Length, 0);
    }

    private void MarkDeclarationEnd()
    {
        if (_written!.Declaration is { } place)
        {
            _written.Declaration = place with { End = _writer.Length - _written.Start };
        }
    }

    /// <summary>Summarises the body that was written for the choice of its expansions, which needs the whole program.</summary>
    /// <param name="code">The syntax of the body.</param>
    private void SummarizeBody(IEnumerable<SyntaxNode> code)
    {
        var body = _written!;
        var isExpandable = KindOf(body) is BodyKind.Expandable or BodyKind.AlwaysExpanded;
        var counts = body.Sites.Count == 0 ? [] : CountSites(_writer.Since(body.Start).AsMemory(), body.Sites.Count);
        body.Summary = new BodySummary(
            body.Declaration,
            [.. body.Calls],
            body.Sites.Count > 0 || isExpandable ? BodySurvey.Of(body, code, counts, isExpandable) : []);
    }

    /// <summary>Returns how many times a code has the number of each site.</summary>
    private static int[] CountSites(ReadOnlyMemory<char> code, int sites)
    {
        var counts = new int[sites];
        while (TryReadSite(ref code, out _, out var site))
        {
            if (site is { } index)
            {
                counts[index]++;
            }
        }

        return counts;
    }

    /// <summary>Finds the next place of a choice, and moves after it.</summary>
    /// <param name="before">The code before the place.</param>
    /// <param name="site">The number of the site, or null for an operation of a list.</param>
    private static bool TryReadSite(ref ReadOnlyMemory<char> code, out ReadOnlyMemory<char> before, out int? site)
    {
        site = null;
        var start = code.Span.IndexOf(SiteMark);
        if (start < 0)
        {
            before = code;
            return false;
        }

        before = code[..start];
        code = code[(start + 1)..];
        var length = code.Span.IndexOf(SiteMark);
        if (length > 0)
        {
            site = int.Parse(code.Span[..length], NumberStyles.None, CultureInfo.InvariantCulture);
        }

        code = code[(length + 1)..];
        return true;
    }

    /// <summary>Returns how many characters a piece of code has in the program, without the marks of the choices.</summary>
    private static int LengthOf(string code)
    {
        var rest = code.AsMemory();
        var length = 0;
        while (TryReadSite(ref rest, out var before, out _))
        {
            length += before.Length;
        }

        return length + rest.Length;
    }

    private void FinishBody()
    {
        var body = _written!;
        body.End = _writer.Length;
        foreach (var (caller, target, isInLoop) in body.Summary.Calls)
        {
            _callGraph.Add(caller, target, isInLoop);
        }

        _writtenBodies.Add(body);
        _written = null;
        _caller = null;
    }

    /// <summary>Returns the program, where the chosen calls use copies of the functions.</summary>
    /// <param name="end">The code that goes after the program.</param>
    private string WriteChoices(string program, string end)
    {
        if (!program.Contains(SiteMark, StringComparison.Ordinal))
        {
            return program + end;
        }

        HashSet<string> recursive = [];
        HashSet<string> runByRecursion = [];
        Dictionary<WrittenBody, Dictionary<int, string>> chosen = [];
        if (_writtenBodies.Exists(static body => body.Summary.Methods.Any(static method => method.HasSites)))
        {
            recursive = _callGraph.FindRecursive();
            runByRecursion.UnionWith(recursive);
            _callGraph.AddTargets(runByRecursion);
            chosen = ChooseExpansions(recursive, runByRecursion);
        }

        var copied = new HashSet<string>(chosen.Values.SelectMany(static sites => sites.Values), StringComparer.Ordinal);
        var suffix = ExpandedSuffix;
        while (copied.Count > 0 && program.Contains(suffix, StringComparison.Ordinal))
        {
            suffix += "_";
        }

        // The bodies are in the order of the code, so one pass finds the parts of the program.
        var parts = new List<ReadOnlyMemory<char>>();
        var position = 0;
        foreach (var body in _writtenBodies)
        {
            parts.Add(program.AsMemory(position, body.Start - position));
            var code = program.AsMemory(body.Start..body.End);
            var choices = chosen.GetValueOrDefault(body);
            var expandsLists = ExpandsLists(body);
            if (body.Summary.Declaration is { } place)
            {
                var function = code[..place.End];
                if (copied.Contains(body.Name))
                {
                    AddCode(function, choices, expandsLists);
                    parts.AddRange([
                        Environment.NewLine.AsMemory(), function[..place.Start],
                        "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)] ".AsMemory(),
                        function[place.Start..place.Name], suffix.AsMemory()]);

                    // A copy calls the others, so that a chain of them cannot multiply the code.
                    AddCode(function[place.Name..], choices: null, expandsLists: true);
                    code = code[place.End..];
                    if (body.Function is { } syntax)
                    {
                        Decision(syntax, true, "Expanded in the loops that call it");
                    }
                }
                else if (choices is not null && runByRecursion.Contains(body.Name))
                {
                    parts.AddRange([
                        function[..place.Start],
                        "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] ".AsMemory()]);
                    code = code[place.Start..];
                }
            }

            AddCode(code, choices, expandsLists);
            position = body.End;
        }

        parts.Add(program.AsMemory(position));
        parts.Add(end.AsMemory());
        return string.Create(parts.Sum(static part => part.Length), parts, static (result, parts) =>
        {
            foreach (var part in parts)
            {
                part.Span.CopyTo(result);
                result = result[part.Length..];
            }
        });

        // A function that .NET always expands is part of the frame of the ones that call it. So is a lambda, for a function that
        // has a version for each one.
        bool ExpandsLists(WrittenBody body) => KindOf(body) == BodyKind.AlwaysExpanded
            ? chosen.Count > 0 && !runByRecursion.Contains(body.Name)
            : chosen.ContainsKey(body) && !body.Summary.Calls.Any(call => BodySurvey.IsLambdaOf(body.Name, call.Target) && runByRecursion.Contains(call.Target));

        void AddCode(ReadOnlyMemory<char> code, Dictionary<int, string>? choices, bool expandsLists)
        {
            while (TryReadSite(ref code, out var before, out var site))
            {
                parts.Add(before);
                if (site is not { } index)
                {
                    parts.Add(expandsLists ? ExpandedOperation.AsMemory() : default);
                }
                else if (choices?.ContainsKey(index) == true)
                {
                    parts.Add(suffix.AsMemory());
                }
            }

            parts.Add(code);
        }
    }

    /// <summary>Returns the functions that each body expands, by the number of the call.</summary>
    /// <remarks>
    /// A function that can call itself, also through others, expands nothing: its frame would be larger, and it would reach the
    /// end of the stack with fewer calls. .NET can expand the functions that it calls, so the ones with loops ask it not to when
    /// they have expansions, and the other ones have none.
    /// </remarks>
    /// <param name="runByRecursion">The bodies that the ones in <paramref name="recursive"/> run, and these ones.</param>
    private Dictionary<WrittenBody, Dictionary<int, string>> ChooseExpansions(HashSet<string> recursive, HashSet<string> runByRecursion)
    {
        var repeated = _callGraph.FindRepeated();
        var functions = new ExpandedFunctions();
        foreach (var body in _writtenBodies)
        {
            if (body.Summary.Methods is [var method, ..] && method.Name == body.Name)
            {
                functions.Add(method);
            }
        }

        var result = new Dictionary<WrittenBody, Dictionary<int, string>>();
        foreach (var body in _writtenBodies)
        {
            // The loops use the copy of such a function, which calls the others.
            if (KindOf(body) == BodyKind.Expandable)
            {
                continue;
            }

            var chosen = new Dictionary<int, string>();
            var calls = _options.OptimizationReport is null ? null : body.Sites.ToDictionary(static site => site.Value.Index, static site => site.Key);
            foreach (var method in body.Summary.Methods)
            {
                if (method.HasSites && !recursive.Contains(method.Name)
                    && (!runByRecursion.Contains(method.Name) || (method.HasLoops && method.Name == body.Name && body.Summary.Declaration is not null)))
                {
                    ChooseExpansions(method, repeated.Contains(method.Name), functions, chosen, calls);
                }
            }

            if (chosen.Count > 0)
            {
                result[body] = chosen;
            }
        }

        return result;
    }

    /// <summary>
    /// Keeps the expansions that fit in a method: first the ones in the deepest loops, and there first the shortest bodies,
    /// which save more calls. The other calls use the function itself.
    /// </summary>
    /// <param name="calls">The calls by their number, for the report of the optimizations.</param>
    private void ChooseExpansions(
        MethodSummary method, bool isRepeated, ExpandedFunctions functions, Dictionary<int, string> chosen, Dictionary<int, CallExpressionSyntax>? calls)
    {
        var room = MaximumMethodSize - method.Size - method.Loops.SelectMany(static loop => loop.AlwaysExpanded).Sum(call => (long)call.Count * functions.Find(call.Target).Size);
        var depthToKeep = functions.DepthToKeep(method.Loops);
        var groups = method.Loops.SelectMany(static loop => loop.Sites.Select(site => (loop.Depth, Site: site)))
            .GroupBy(static item => (item.Depth, item.Site.Target), static item => item.Site)
            .Select(group => (group.Key.Depth, Body: functions.Find(group.Key.Target), Sites: group.ToArray()))
            .OrderByDescending(static group => group.Depth).ThenBy(static group => group.Body.Size);
        foreach (var (depth, body, sites) in groups)
        {
            var size = (long)body.Size * sites.Sum(static site => site.Count);
            var reason = depth switch
            {
                _ when body.Work.HasFlag(LoopWork.Chooses) => "it chooses between two values, which takes longer in a loop",
                0 when method.HasLoops || !isRepeated || body.Size > MaximumStraightSize => "it is not in a loop",
                _ when depth <= depthToKeep => "another loop of the function would be slower",
                _ => size > room ? "the function that has it is too long" : null
            };
            if (reason is null)
            {
                room -= size;
                foreach (var site in sites)
                {
                    chosen[site.Index] = site.Target;
                }
            }
            else if (depth > 0 && calls is not null)
            {
                Decision(calls[sites[0].Index], false, "Not expanded: " + reason);
            }
        }
    }
}
