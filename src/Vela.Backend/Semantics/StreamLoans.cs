using Vela.Core.Diagnostics;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>Lexical, non-escaping ByteStream loans. Analyze the entire function once it opts into transfers.</summary>
internal sealed class StreamLoans(VelaIntermediate program, Dictionary<string, string> modules, DiagnosticBag diagnostics)
{
    private enum Access { Owner, Shared, Exclusive, Invalid }

    private readonly record struct Binding(Access Access, string Owner, int Loop, bool Deferred = false);

    private readonly HashSet<FunctionDeclarationSyntax> _scheduled = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ParameterSyntax> _shared = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<FunctionDeclarationSyntax> _work = new();

    internal static bool IsStream(TypeSyntax type) =>
        type is NamedTypeSyntax { Qualifier: null, Identifier.Text: "ByteStream", TypeArguments.Count: 0, QuestionToken: null };

    private string? Operation(CallExpressionSyntax call) =>
        call.Callee is MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax module } member &&
        modules.GetValueOrDefault(module.Identifier.Text) == "vela.core.stream" ? member.Member.Text : null;

    private static bool Transfer(string? op) => op is "move" or "borrow" or "borrow_mut";

    internal void Check(CompilationUnitSyntax root)
    {
        if (!modules.ContainsValue("vela.core.stream"))
        {
            return;
        }

        var pending = OperationTree.Walk(root).OfType<CallExpressionSyntax>().Where(c => Transfer(Operation(c)))
            .ToHashSet<CallExpressionSyntax>(ReferenceEqualityComparer.Instance);
        if (pending.Count == 0)
        {
            return;
        }

        foreach (var fn in OperationTree.Walk(root).OfType<FunctionDeclarationSyntax>())
        {
            if (!OperationTree.Walk(fn.Body).OfType<CallExpressionSyntax>().Any(pending.Contains))
            {
                continue;
            }

            if (_scheduled.Add(fn))
            {
                _work.Enqueue(fn);
            }
        }

        // Each function is visited once and at most once more per parameter narrowed to shared.
        // Recursive calls therefore reach a fixed point without recursing on the compiler stack.
        while (_work.TryDequeue(out var fn))
        {
            var names = new Dictionary<string, Binding>(StringComparer.Ordinal);
            foreach (var p in fn.Parameters.Where(static p => IsStream(p.Type)))
            {
                names[p.Identifier.Text] = new(_shared.Contains(p) ? Access.Shared : Access.Exclusive, p.Identifier.Text, 0);
            }

            Analyze(program.Region(fn.Body), names, pending, 0);
        }

        foreach (var call in pending)
        {
            Reject(call, "Use a direct let binding inside a function for a stream move or loan.");
        }
    }

    private void Reject(SyntaxNode node, string reason) => diagnostics.ReportError("VEL3048", node.Span, reason);

    private void CheckCall(CallExpressionSyntax call, Dictionary<string, Binding> scope, HashSet<NameExpressionSyntax> allowed)
    {
        if (program.CallTarget(call) is not { AsyncKeyword: null, FfiKeyword: null, GenericParameters.Count: 0 } target ||
            target.Parameters.Count != call.Arguments.Count || call.Arguments.Any(static argument => argument.IsNamed))
        {
            return;
        }

        var inputs = new List<(ParameterSyntax Parameter, NameExpressionSyntax Value, Binding Binding)>();
        for (var i = 0; i < target.Parameters.Count; i++)
        {
            var parameter = target.Parameters[i];
            if (!IsStream(parameter.Type))
            {
                continue;
            }

            if (call.Arguments[i].Expression is not NameExpressionSyntax value ||
                !scope.TryGetValue(value.Identifier.Text, out var binding) ||
                binding.Access is not (Access.Shared or Access.Exclusive))
            {
                return;
            }

            if (inputs.Any(previous => previous.Binding.Owner == binding.Owner &&
                (binding.Access == Access.Exclusive || previous.Binding.Access == Access.Exclusive)))
            {
                Reject(value, "An exclusive loan cannot alias another argument of the same call.");
                return;
            }

            inputs.Add((parameter, value, binding));
        }

        if (inputs.Count == 0)
        {
            return;
        }

        var changed = _scheduled.Add(target);
        foreach (var (parameter, value, binding) in inputs)
        {
            allowed.Add(value);
            if (binding.Access == Access.Shared)
            {
                changed |= _shared.Add(parameter);
            }
        }

        if (changed)
        {
            _work.Enqueue(target);
        }
    }

    private void Analyze(MirRegion region, Dictionary<string, Binding> names, HashSet<CallExpressionSyntax> pending, int loop)
    {
        var cleanup = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in region.Operations)
        {
            var statement = item.Source;
            if (item is HirBinding { Mutable: false, Initializer: CallExpressionSyntax initializer } local)
            {
                var op = Operation(initializer);
                if (op is "open_read" or "create" or "memory")
                {
                    var name = local.Name.Text;
                    names[name] = new(Access.Owner, name, loop);
                }
                else if (Transfer(op))
                {
                    pending.Remove(initializer);
                    if (initializer.Arguments is not [{ Expression: NameExpressionSyntax from }] ||
                        !names.TryGetValue(from.Identifier.Text, out var owner) || owner.Access != Access.Owner)
                    {
                        Reject(initializer, "Expected a live, locally owned ByteStream.");
                        continue;
                    }

                    var target = local.Name.Text;
                    if (op == "move")
                    {
                        if (!CanConsume(owner, names, loop))
                        {
                            Reject(initializer, "Cannot move a borrowed, deferred or loop-external owner.");
                        }

                        names[owner.Owner] = owner with { Access = Access.Invalid };
                        names[target] = new(Access.Owner, target, loop);
                    }
                    else
                    {
                        var exclusive = op == "borrow_mut";
                        if (Conflicts(owner, names, exclusive))
                        {
                            Reject(initializer, "Conflicting stream loans. End the earlier loan's scope first.");
                        }

                        names[target] = new(exclusive ? Access.Exclusive : Access.Shared, owner.Owner, loop);
                    }

                    continue;
                }
            }

            var nodes = OperationTree.Walk(statement, enterBlocks: false).ToArray();
            var allowed = new HashSet<NameExpressionSyntax>(ReferenceEqualityComparer.Instance);
            foreach (var call in nodes.OfType<CallExpressionSyntax>())
            {
                if (item is not HirDefer && program.CallTarget(call) is not null)
                {
                    CheckCall(call, names, allowed);
                    continue;
                }

                if (Operation(call) is not ("read" or "write" or "read_async" or "write_async" or "rewind" or "close" or "length") ||
                    call.Arguments.Count == 0 || call.Arguments[0].Expression is not NameExpressionSyntax argument ||
                    !names.TryGetValue(argument.Identifier.Text, out var binding))
                {
                    continue;
                }

                allowed.Add(argument);
                var op = Operation(call);
                if (binding.Access == Access.Invalid)
                {
                    Reject(argument, "This stream was moved or closed on at least one incoming path.");
                }
                else if (op == "close")
                {
                    if (!CanConsume(binding, names, loop))
                    {
                        Reject(argument, "Only an unborrowed, live owner can close a stream once.");
                    }
                    else if (statement is DeferStatementSyntax)
                    {
                        cleanup.Add(binding.Owner);
                        names[binding.Owner] = binding with { Deferred = true };
                    }
                    else
                    {
                        names[binding.Owner] = binding with { Access = Access.Invalid };
                    }
                }
                else if ((binding.Access == Access.Shared && op != "length") ||
                    (binding.Access == Access.Owner && Conflicts(binding, names, op != "length")))
                {
                    Reject(argument, "This operation conflicts with an active loan. Reading also advances the stream cursor.");
                }
                else if (statement is DeferStatementSyntax ||
                    (op is "read_async" or "write_async" && !nodes.OfType<AwaitExpressionSyntax>().Any(a => ReferenceEquals(a.Expression, call))))
                {
                    Reject(argument, "A stream operation cannot outlive its loan. Await it directly.");
                }
            }

            if (statement is ReturnStatementSyntax { Expression: NameExpressionSyntax result } &&
                names.TryGetValue(result.Identifier.Text, out var returned) && CanConsume(returned, names, loop))
            {
                allowed.Add(result);
                // Finally blocks run before the returned owner reaches its caller.
                names[returned.Owner] = returned with { Access = Access.Invalid };
            }

            foreach (var name in nodes.OfType<NameExpressionSyntax>())
            {
                if (names.ContainsKey(name.Identifier.Text) && !allowed.Contains(name))
                {
                    Reject(name, "An owner or loan cannot be aliased, stored, captured or passed to an unchecked function.");
                }
            }

            foreach (var lambda in nodes.OfType<LambdaExpressionSyntax>())
            {
                if (OperationTree.Walk(lambda.Body).OfType<NameExpressionSyntax>().Any(n => names.ContainsKey(n.Identifier.Text)))
                {
                    Reject(lambda, "A closure cannot capture a stream owner or a loan.");
                }
            }

            // Branches start independently. A possible move invalidates the owner at the join.
            // Handlers and finally blocks must also account for earlier partial execution.
            var killed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in item.Children)
            {
                var path = new Dictionary<string, Binding>(names, StringComparer.Ordinal);
                Analyze(program.Region(child), path, pending, item.Exit == FlowExit.Loop ? loop + 1 : loop);
                foreach (var key in names.Keys)
                {
                    if (path[key].Access == Access.Invalid)
                    {
                        killed.Add(key);
                    }
                }

                if (item.Exit == FlowExit.Protect)
                {
                    Invalidate();
                }
            }

            Invalidate();
            void Invalidate()
            {
                foreach (var key in killed)
                {
                    names[key] = names[key] with { Access = Access.Invalid };
                }
            }
        }

        foreach (var key in cleanup)
        {
            names[key] = names[key] with { Access = Access.Invalid };
        }
    }

    private static bool CanConsume(Binding value, Dictionary<string, Binding> scope, int loop) =>
        value.Access == Access.Owner && !value.Deferred && value.Loop == loop && !Conflicts(value, scope, true);

    private static bool Conflicts(Binding owner, Dictionary<string, Binding> scope, bool exclusive) =>
        scope.Values.Any(b => b.Owner == owner.Owner && (b.Access == Access.Exclusive || exclusive && b.Access == Access.Shared));
}
