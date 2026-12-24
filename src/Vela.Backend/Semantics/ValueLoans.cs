using Vela.Core.Diagnostics;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>
/// Opt-in affine bindings. Only fresh aggregates can enter the checked region, and only
/// copies of scalar projections can leave it. Calls propagate permissions to a fixed point.
/// </summary>
internal sealed class ValueLoans(VelaIntermediate program, Dictionary<string, string> modules, VelaModuleIndex names, DiagnosticBag diagnostics)
{
    private enum Access { Owner, Shared, Exclusive, Moved }
    private readonly record struct Binding(Access Mode, string Root, int Loop);
    private readonly Dictionary<ParameterSyntax, Access> _parameters = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<CallExpressionSyntax> _pending = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<FunctionDeclarationSyntax> _queued = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<FunctionDeclarationSyntax> _work = new();
    private readonly HashSet<string> _constructors = new(StringComparer.Ordinal);

    private string? Operation(CallExpressionSyntax call) =>
        call.Callee is MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax module } member &&
        modules.GetValueOrDefault(module.Identifier.Text) == "vela.core.ownership" ? member.Member.Text : null;

    private void Schedule(FunctionDeclarationSyntax function)
    {
        if (_queued.Add(function))
        {
            _work.Enqueue(function);
        }
    }

    internal void Check(CompilationUnitSyntax root)
    {
        if (!modules.ContainsValue("vela.core.ownership"))
        {
            return;
        }

        foreach (var member in root.Members)
        {
            if (member is RecordDeclarationSyntax record)
            {
                _constructors.Add(names.TypeKey(record.Identifier));
            }
            else if (member is ObjectDeclarationSyntax { Kind: not ObjectDeclarationKind.Interface } obj)
            {
                _constructors.Add(names.TypeKey(obj.Identifier));
            }
        }

        foreach (var call in OperationTree.Walk(root).OfType<CallExpressionSyntax>().Where(c => Operation(c) != null))
        {
            _pending.Add(call);
        }

        foreach (var function in OperationTree.Walk(root).OfType<FunctionDeclarationSyntax>())
        {
            if (OperationTree.Walk(function.Body).OfType<CallExpressionSyntax>().Any(_pending.Contains))
            {
                Schedule(function);
            }
        }

        while (_work.TryDequeue(out var function))
        {
            _queued.Remove(function);
            var scope = new Dictionary<string, Binding>(StringComparer.Ordinal);
            foreach (var parameter in function.Parameters)
            {
                if (_parameters.TryGetValue(parameter, out var access))
                {
                    scope[parameter.Identifier.Text] = new(access, parameter.Identifier.Text, 0);
                }
            }

            Analyze(program.Region(function.Body), scope, 0);
        }

        foreach (var call in _pending)
        {
            Reject(call, "Use an immutable, direct let binding inside a function.");
        }
    }

    private void Reject(SyntaxNode node, string message) => diagnostics.ReportError("VEL3049", node.Span, message);

    private static bool Copy(VelaType? type) => type is { IsNumeric: true } or { Name: "Bool" or "Text" or "Date" or "Instant" or "Uuid" or "Double4" or "Mask4" };

    // Existing aliases cannot be 'upgraded' to owners, even inside a nested constructor.
    private bool Fresh(ExpressionSyntax value) => value switch
    {
        ListExpressionSyntax list => list.Elements.All(FreshInput),
        TupleExpressionSyntax tuple => tuple.Elements.All(FreshInput),
        CallExpressionSyntax call when program.CallTarget(call) is null && names.ConstructorKey(call.Callee) is { } type =>
            program.TypeOf(call)?.Name == type &&
            (_constructors.Contains(type) || type is "Vector" or "HashMap" or "HashSet" or "Array") &&
            call.Arguments.All(a => FreshInput(a.Expression)),
        _ => false
    };

    private bool FreshInput(ExpressionSyntax value) => Copy(program.TypeOf(value)) || Fresh(value);

    private static bool Conflicts(Binding owner, Dictionary<string, Binding> scope, bool write) =>
        scope.Values.Any(b => b.Root == owner.Root && (b.Mode == Access.Exclusive || write && b.Mode == Access.Shared));

    private void Bind(HirBinding local, CallExpressionSyntax call, string operation, Dictionary<string, Binding> scope, int loop)
    {
        _pending.Remove(call);
        var target = local.Name.Text;
        if (scope.ContainsKey(target) || call.Arguments is not [{ Expression: var value, IsNamed: false }])
        {
            Reject(call, "Use a new binding and exactly one positional argument.");
            return;
        }

        // Portable lowering may erase a transfer only after this pass has certified it.
        var instruction = program.Instruction(call);
        if (operation == "own")
        {
            if (!Fresh(value) || OperationTree.Walk(value).OfType<NameExpressionSyntax>().Any(n => scope.ContainsKey(n.Identifier.Text)))
            {
                Reject(value, "Ownership requires a fresh aggregate with fresh or scalar inputs.");
                return;
            }

            instruction.Transfer = MirTransfer.Own;
            scope[target] = new(Access.Owner, target, loop);
            return;
        }

        if (value is not NameExpressionSyntax source || !scope.TryGetValue(source.Identifier.Text, out var owner) ||
            owner.Mode != Access.Owner || Conflicts(owner, scope, operation != "borrow"))
        {
            Reject(call, "Expected a live owner with no conflicting loan.");
            return;
        }

        if (operation == "move")
        {
            if (owner.Loop != loop)
            {
                Reject(call, "A loop may consume an outer owner more than once.");
                return;
            }

            instruction.Transfer = MirTransfer.Move;
            scope[owner.Root] = owner with { Mode = Access.Moved };
            scope[target] = new(Access.Owner, target, loop);
            return;
        }

        instruction.Transfer = operation == "borrow" ? MirTransfer.Borrow : MirTransfer.BorrowMut;
        scope[target] = new(operation == "borrow" ? Access.Shared : Access.Exclusive, owner.Root, loop);
    }

    private void CheckCall(CallExpressionSyntax call, Dictionary<string, Binding> scope, HashSet<NameExpressionSyntax> allowed)
    {
        if (program.CallTarget(call) is not { AsyncKeyword: null, FfiKeyword: null, GenericParameters.Count: 0 } target ||
            target.Parameters.Count != call.Arguments.Count || call.Arguments.Any(static a => a.IsNamed))
        {
            return;
        }

        var arguments = new Dictionary<string, Access>(StringComparer.Ordinal);
        for (var i = 0; i < call.Arguments.Count; ++i)
        {
            if (call.Arguments[i].Expression is not NameExpressionSyntax name ||
                !scope.TryGetValue(name.Identifier.Text, out var binding) || binding.Mode is not (Access.Shared or Access.Exclusive))
            {
                continue;
            }

            if (arguments.TryGetValue(binding.Root, out var prior) && (binding.Mode == Access.Exclusive || prior == Access.Exclusive))
            {
                Reject(name, "An exclusive argument cannot alias another argument.");
                continue;
            }

            arguments[binding.Root] = binding.Mode;
            allowed.Add(name);
            var parameter = target.Parameters[i];
            if (!_parameters.TryGetValue(parameter, out var previous) || previous == Access.Exclusive && binding.Mode == Access.Shared)
            {
                _parameters[parameter] = binding.Mode;
                Schedule(target);
            }
        }
    }

    private void CheckUses(HirStatement statement, Dictionary<string, Binding> scope)
    {
        var nodes = OperationTree.Walk(statement.Source, enterBlocks: false).ToArray();
        var allowed = new HashSet<NameExpressionSyntax>(ReferenceEqualityComparer.Instance);
        var writes = new Dictionary<ExpressionSyntax, ExpressionSyntax>(ReferenceEqualityComparer.Instance);
        foreach (var assignment in nodes.OfType<AssignmentExpressionSyntax>())
        {
            writes[assignment.Target] = assignment.Value;
        }

        if (statement is not HirDefer)
        {
            foreach (var call in nodes.OfType<CallExpressionSyntax>())
            {
                CheckCall(call, scope, allowed);
            }

            foreach (var projection in nodes.OfType<ExpressionSyntax>())
            {
                var receiver = projection switch
                {
                    MemberAccessExpressionSyntax member => member.Receiver,
                    IndexExpressionSyntax index => index.Receiver,
                    _ => null
                };
                if (receiver is not NameExpressionSyntax name || !scope.TryGetValue(name.Identifier.Text, out var binding))
                {
                    continue;
                }

                var write = writes.TryGetValue(projection, out var value);
                if (binding.Mode == Access.Moved || binding.Mode == Access.Shared && write ||
                    binding.Mode == Access.Owner && Conflicts(binding, scope, write) ||
                    !Copy(program.TypeOf(value ?? projection)))
                {
                    Reject(projection, "Access requires a live, compatible loan and a scalar field or element.");
                }

                allowed.Add(name);
            }
        }

        foreach (var node in nodes)
        {
            if (node is NameExpressionSyntax name && scope.ContainsKey(name.Identifier.Text) && !allowed.Contains(name))
            {
                Reject(name, "Cannot store, return, alias or pass this binding to an unchecked operation.");
            }
            else if (node is LambdaExpressionSyntax lambda &&
                OperationTree.Walk(lambda.Body).OfType<NameExpressionSyntax>().Any(n => scope.ContainsKey(n.Identifier.Text)))
            {
                Reject(lambda, "A closure cannot capture an owner or loan.");
            }
            else if (node is AwaitExpressionSyntax && scope.Values.Any(b => b.Mode is Access.Shared or Access.Exclusive))
            {
                Reject(node, "A live loan cannot cross a suspension point.");
            }
        }
    }

    private void Analyze(MirRegion region, Dictionary<string, Binding> scope, int loop)
    {
        // The containing operation is the last use for references in nested branches or loops.
        // Only loans created here can expire here. A parent loan must survive loop back-edges.
        var last = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < region.Operations.Length; i++)
        {
            foreach (var name in OperationTree.Walk(region.Operations[i].Source).OfType<NameExpressionSyntax>())
            {
                last[name.Identifier.Text] = i;
            }
        }

        var expires = new Dictionary<int, List<string>>();
        for (var i = 0; i < region.Operations.Length; ++i)
        {
            var item = region.Operations[i];
            if (item is HirBinding { Mutable: false, Initializer: CallExpressionSyntax call } local && Operation(call) is { } operation)
            {
                Bind(local, call, operation, scope, loop);
                if (operation is "borrow" or "borrow_mut")
                {
                    var end = Math.Max(i, last.GetValueOrDefault(local.Name.Text));
                    if (!expires.TryGetValue(end, out var names))
                    {
                        expires[end] = names = [];
                    }

                    names.Add(local.Name.Text);
                }
            }
            else
            {
                CheckUses(item, scope);
            }

            var moved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in item.Children)
            {
                var path = new Dictionary<string, Binding>(scope, StringComparer.Ordinal);
                Analyze(program.Region(child), path, item.Exit == FlowExit.Loop ? loop + 1 : loop);
                foreach (var key in scope.Keys)
                {
                    if (path[key].Mode == Access.Moved)
                    {
                        moved.Add(key);
                    }
                }

                if (item.Exit == FlowExit.Protect)
                {
                    Join();
                }
            }

            Join();
            void Join()
            {
                foreach (var key in moved)
                {
                    scope[key] = scope[key] with { Mode = Access.Moved };
                }
            }

            if (expires.TryGetValue(i, out var expired))
            {
                foreach (var key in expired)
                {
                    scope.Remove(key);
                }
            }
        }
    }
}
