using Vela.Core.Diagnostics;
using Vela.Core.Syntax;

namespace Vela.Core.Analysis;

/// <summary>Alias-aware, path-sensitive checks for ByteStream handles. A possible close is distinct from a proven one.</summary>
internal sealed class StreamLifetimes(HashSet<string> modules, List<Diagnostic> warnings)
{
    private enum Status { Open, Closed, MaybeClosed }

    private sealed class Flow
    {
        public Dictionary<string, int> Names { get; } = new(StringComparer.Ordinal);
        public Dictionary<int, Status> Handles { get; } = [];
        public HashSet<int> Deferred { get; } = [];

        public Flow Fork()
        {
            var copy = new Flow();
            foreach (var (name, id) in Names)
            {
                copy.Names[name] = id;
                copy.Handles[id] = Handles[id];
            }

            copy.Deferred.UnionWith(Deferred);
            return copy;
        }

        public void Join(Flow? left, Flow? right)
        {
            if (left is null && right is null)
            {
                return;
            }

            foreach (var key in Names.Values)
            {
                var a = (left ?? right!).Handles[key];
                var b = (right ?? left!).Handles[key];
                Handles[key] = a == b ? a : Status.MaybeClosed;
            }
        }
    }

    private readonly HashSet<(string Function, int Position)> _consumes = [];

    internal static void Analyze(CompilationUnitSyntax root, List<Diagnostic> findings)
    {
        var modules = root.Members.OfType<IncludeDirectiveSyntax>().Where(i => !i.IsModule && i.PackageName == "vela.core.stream")
            .Select(i => i.Alias?.Text ?? "stream").ToHashSet(StringComparer.Ordinal);
        if (modules.Count == 0)
        {
            return;
        }

        var analysis = new StreamLifetimes(modules, findings);
        var functions = root.Members.OfType<FunctionDeclarationSyntax>().ToArray();
        analysis.Summarize(functions);
        foreach (var function in functions
            .Concat(root.Members.OfType<RecordDeclarationSyntax>().SelectMany(r => r.Members.OfType<RecordMethodSyntax>().Select(m => m.Function)))
            .Concat(root.Members.OfType<ObjectDeclarationSyntax>().SelectMany(r => r.Members.OfType<ObjectMethodSyntax>().Select(m => m.Function))))
        {
            var state = new Flow();
            foreach (var parameter in function.Parameters.Where(IsStream))
            {
                state.Names[parameter.Identifier.Text] = parameter.Span.Start;
                state.Handles[parameter.Span.Start] = Status.Open;
            }

            analysis.Block(function.Body, state);
        }
    }

    private static bool IsStream(ParameterSyntax parameter) => parameter.Type is NamedTypeSyntax { Qualifier: null, Identifier.Text: "ByteStream" };

    // Resolve unconditional transfers through wrappers to a fixed point, including forward declarations.
    private void Summarize(FunctionDeclarationSyntax[] functions)
    {
        var unique = functions.GroupBy(f => f.Identifier.Text, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        var callers = new Dictionary<(string, int), List<(string, int)>>();
        var pending = new Queue<(string, int)>();
        foreach (var (name, function) in unique)
        {
            var parameters = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < function.Parameters.Count; i++)
            {
                if (IsStream(function.Parameters[i]))
                {
                    parameters[function.Parameters[i].Identifier.Text] = i;
                }
            }

            foreach (var statement in function.Body.Statements)
            {
                if (statement is LetStatementSyntax { Initializer: NameExpressionSyntax alias } binding &&
                    parameters.TryGetValue(alias.Identifier.Text, out var original))
                {
                    parameters[binding.Identifier.Text] = original;
                }

                if (statement is ReturnStatementSyntax or IfStatementSyntax or WhileStatementSyntax or TryStatementSyntax
                    or MatchStatementSyntax or SwitchStatementSyntax or ForStatementSyntax)
                {
                    break;
                }

                var invocation = statement switch
                {
                    ExpressionStatementSyntax e => e.Expression,
                    DeferStatementSyntax d => d.Invocation,
                    _ => null
                };

                if (invocation is not CallExpressionSyntax call)
                {
                    continue;
                }

                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    if (call.Arguments[i] is not { IsNamed: false, Expression: NameExpressionSyntax arg } ||
                        !parameters.TryGetValue(arg.Identifier.Text, out var position))
                    {
                        continue;
                    }

                    if (StreamCall(call, "close"))
                    {
                        pending.Enqueue((name, position));
                    }
                    else if (call.Callee is NameExpressionSyntax callee && unique.ContainsKey(callee.Identifier.Text))
                    {
                        var key = (callee.Identifier.Text, i);
                        if (!callers.TryGetValue(key, out var list))
                        {
                            callers[key] = list = [];
                        }

                        list.Add((name, position));
                    }
                }
            }
        }

        while (pending.TryDequeue(out var key))
        {
            if (_consumes.Add(key) && callers.TryGetValue(key, out var list))
            {
                foreach (var caller in list)
                {
                    pending.Enqueue(caller);
                }
            }
        }
    }

    private bool StreamCall(CallExpressionSyntax call, string operation) =>
        call.Callee is MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax module } member &&
        modules.Contains(module.Identifier.Text) && member.Member.Text == operation;

    private Flow? Block(BlockSyntax block, Flow state)
    {
        var onExit = new HashSet<int>();
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case LetStatementSyntax local:
                    Visit(local.Initializer, state);
                    var name = local.Identifier.Text;
                    if (local.Initializer is CallExpressionSyntax call &&
                        (StreamCall(call, "open_read") || StreamCall(call, "memory") || StreamCall(call, "create")))
                    {
                        state.Names[name] = local.Span.Start;
                        state.Handles[local.Span.Start] = Status.Open;
                    }
                    else if (local.Initializer is NameExpressionSyntax source && state.Names.TryGetValue(source.Identifier.Text, out var alias))
                    {
                        state.Names[name] = alias;
                    }
                    else
                    {
                        state.Names.Remove(name);
                    }

                    break;
                case ExpressionStatementSyntax expression:
                    Visit(expression.Expression, state);
                    break;
                case DeferStatementSyntax defer:
                    Visit(defer.Invocation, state, onExit);
                    break;
                case ReturnStatementSyntax returned:
                    if (returned.Expression is NameExpressionSyntax value && state.Names.TryGetValue(value.Identifier.Text, out var id)
                        && state.Deferred.Contains(id))
                    {
                        warnings.Add(new Diagnostic("VET1005", DiagnosticSeverity.Warning, value.Span,
                            "The returned stream will be closed by a deferred call.", "Transfer the live stream or return its bytes."));
                    }
                    else if (returned.Expression is not null)
                    {
                        Visit(returned.Expression, state);
                    }

                    return null;
                case IfStatementSyntax branch:
                    Visit(branch.Condition, state);
                    var left = Block(branch.ThenBlock, state.Fork());
                    var right = branch.ElseClause is null ? state.Fork() : Block(branch.ElseClause.Block, state.Fork());
                    if (left is null && right is null)
                    {
                        return null;
                    }

                    state.Join(left, right);
                    break;
                case WhileStatementSyntax loop:
                    Visit(loop.Condition, state);
                    state.Join(state, Block(loop.Body, state.Fork()));
                    break;
                case ForStatementSyntax loop:
                    Visit(loop.Collection, state);
                    state.Join(state, Block(loop.Body, state.Fork()));
                    break;
                case AssertStatementSyntax assertion:
                    Visit(assertion.Condition, state);
                    break;
            }
        }

        foreach (var handle in onExit)
        {
            state.Handles[handle] = Status.Closed;
        }

        return state;
    }

    private void Visit(ExpressionSyntax expression, Flow state, HashSet<int>? deferred = null)
    {
        switch (expression)
        {
            case NameExpressionSyntax name when state.Names.TryGetValue(name.Identifier.Text, out var handle):
                var status = state.Handles[handle];
                if (status != Status.Open)
                {
                    var possible = status == Status.MaybeClosed;
                    warnings.Add(new Diagnostic(possible ? "VET1006" : "VET1004", DiagnosticSeverity.Warning, name.Span,
                        possible ? $"Stream '{name.Identifier.Text}' may be closed on this path." : $"Stream '{name.Identifier.Text}' was already closed.",
                        "Keep the stream open through its final use and close it once."));
                }

                break;
            case CallExpressionSyntax call:
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var arg = call.Arguments[i];
                    Visit(arg.Expression, state);
                    if (arg.Expression is NameExpressionSyntax n && state.Names.TryGetValue(n.Identifier.Text, out var id) &&
                        (StreamCall(call, "close") || (!arg.IsNamed && call.Callee is NameExpressionSyntax target &&
                            _consumes.Contains((target.Identifier.Text, i)))))
                    {
                        if (deferred is null)
                        {
                            state.Handles[id] = Status.Closed;
                        }
                        else
                        {
                            state.Deferred.Add(id);
                            deferred.Add(id);
                        }
                    }
                }

                break;
            case AwaitExpressionSyntax awaiting:
                Visit(awaiting.Expression, state);
                break;
            case ParenthesizedExpressionSyntax grouped:
                Visit(grouped.Expression, state);
                break;
            case BinaryExpressionSyntax binary:
                Visit(binary.Left, state);
                Visit(binary.Right, state);
                break;
            case MemberAccessExpressionSyntax member:
                Visit(member.Receiver, state);
                break;
            case AssignmentExpressionSyntax assignment:
                Visit(assignment.Value, state);
                break;
            case UnaryExpressionSyntax unary:
                Visit(unary.Operand, state);
                break;
        }
    }
}
