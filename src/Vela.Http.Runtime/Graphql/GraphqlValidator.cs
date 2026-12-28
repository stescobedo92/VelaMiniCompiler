namespace Vela.Http.Graphql;

/// <summary>Checks a document against a schema, so that resolvers only run for valid requests.</summary>
internal sealed class GraphqlValidator
{
    internal const int MaximumProblems = 20;

    /// <summary>What an operation or a fragment uses by itself, without the fragments that it spreads.</summary>
    private sealed class Uses
    {
        // The type is null for a field that accepts any argument.
        public List<(GraphqlValue Variable, GraphqlType? Type)> Variables { get; } = [];
        public List<GraphqlSpread> Spreads { get; } = [];
    }

    private readonly GraphqlModel _model;
    private readonly GraphqlDocument _document;
    private readonly List<GraphqlRequestException> _problems = [];
    private readonly Dictionary<string, Uses> _fragments = new(StringComparer.Ordinal);
    private readonly GraphqlBudget _budget;

    private GraphqlValidator(GraphqlModel model, GraphqlDocument document)
    {
        _model = model;
        _document = document;
        _budget = new GraphqlBudget(model.Limits, document.Text.Length);
    }

    public static List<GraphqlRequestException> Validate(GraphqlModel model, GraphqlDocument document)
    {
        var validator = new GraphqlValidator(model, document);
        try
        {
            validator.Validate();
        }
        catch (GraphqlRequestException limit)
        {
            validator._problems.Clear();
            validator._problems.Add(limit);
        }

        return validator._problems;
    }

    private void Validate()
    {
        foreach (var fragment in _document.Fragments.Values)
        {
            var uses = new Uses();
            _fragments.Add(fragment.Name, uses);
            CheckMisplaced(fragment.Directives, "a fragment");
            if (FindComposite(fragment.On, fragment.Location) is { } type)
            {
                Visit(fragment.Selections, type, uses);
            }
        }

        // The plans below follow every spread, so they need fragments that exist and do not contain themselves.
        var hasValidSpreads = CheckSpreads();
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in _document.Operations)
        {
            if (operation.Name is null ? _document.Operations.Count > 1 : !names.Add(operation.Name))
            {
                Report(operation.Name is null ? "An operation without a name must be the only one."
                    : $"The operation '{Shorten(operation.Name)}' is defined more than once.", operation.Location);
            }

            var uses = new Uses();
            CheckMisplaced(operation.Directives, "an operation");
            if (_model.Root(operation.Kind) is not { } root)
            {
                Report($"The schema has no {operation.Kind.ToString().ToLowerInvariant()}s.", operation.Location);
                continue;
            }

            Visit(operation.Selections, root, uses);
            if (hasValidSpreads)
            {
                CheckVariables(operation, uses, reached);
            }
        }

        foreach (var fragment in _document.Fragments.Values)
        {
            if (hasValidSpreads && !reached.Contains(fragment.Name))
            {
                Report($"The fragment '{Shorten(fragment.Name)}' is never used.", fragment.Location);
            }
        }

        if (_problems.Count != 0)
        {
            return;
        }

        foreach (var operation in _document.Operations)
        {
            try
            {
                var plan = GraphqlPlanner.Plan(_model, _document, operation, context: null, _budget);
                if (operation.Kind == GraphqlOperationKind.Subscription && (plan.Fields.Length != 1 || plan.Fields[0].Field is null))
                {
                    Report("A subscription must select exactly one field.", operation.Location);
                }

                operation.Plan = _document.HasConditions ? null : plan;
            }
            catch (GraphqlRequestException problem) when (!_budget.IsExhausted)
            {
                if (!Report(problem.Message, problem.Location!.Value))
                {
                    return;
                }
            }
        }
    }

    /// <summary>Records a problem, and returns whether to look for more.</summary>
    private bool Report(string message, GraphqlLocation location)
    {
        if (_problems.Count < MaximumProblems)
        {
            _problems.Add(new GraphqlRequestException(message, location));
        }

        return _problems.Count < MaximumProblems;
    }

    private static string Shorten(string name) => GraphqlInputChecker.Shorten(name);

    private GraphqlType? FindComposite(string name, GraphqlLocation location)
    {
        var type = _model.FindType(name);
        if (type is { IsComposite: true })
        {
            return type;
        }

        Report(type is null ? $"The schema has no type '{Shorten(name)}'." : $"A fragment cannot select fields of '{name}'.", location);
        return null;
    }

    private void Visit(List<GraphqlSelection> selections, GraphqlType type, Uses uses)
    {
        foreach (var selection in selections)
        {
            if (_problems.Count >= MaximumProblems)
            {
                return;
            }

            CheckConditions(selection.Directives, uses);
            switch (selection)
            {
                case GraphqlFieldNode node:
                    VisitField(node, type, uses);
                    break;
                case GraphqlInlineFragment inline:
                    if (inline.On is null)
                    {
                        Visit(inline.Selections, type, uses);
                    }
                    else if (FindComposite(inline.On, inline.Location) is { } on)
                    {
                        CheckOverlap(on, type, inline.Location);
                        Visit(inline.Selections, on, uses);
                    }

                    break;
                case GraphqlSpread spread:
                    uses.Spreads.Add(spread);
                    if (!_document.Fragments.TryGetValue(spread.Name, out var fragment))
                    {
                        Report($"The document has no fragment '{Shorten(spread.Name)}'.", spread.Location);
                    }
                    else if (_model.FindType(fragment.On) is { IsComposite: true } target)
                    {
                        CheckOverlap(target, type, spread.Location);
                    }

                    break;
            }
        }
    }

    private void VisitField(GraphqlFieldNode node, GraphqlType type, Uses uses)
    {
        if (node.Name == "__typename")
        {
            if (node.Arguments.Count != 0 || node.Selections is not null)
            {
                Report("'__typename' has no arguments or fields.", node.Location);
            }

            return;
        }

        if (_model.FindField(type, node.Name) is not { } field)
        {
            Report($"The type '{type}' has no field '{Shorten(node.Name)}'.", node.Location);
            return;
        }

        if (field.AcceptsAnyArgument)
        {
            VisitAny(node.Arguments, uses);
        }
        else
        {
            var owner = new GraphqlValue(GraphqlValueKind.Object, "", node.Location);
            GraphqlInputChecker.CheckFields(field.Arguments, node.Arguments, $"The field '{field.Name}'", owner, isJson: false,
                (message, value) => Report(message, value.Location), (variable, expected) => uses.Variables.Add((variable, expected)));
        }

        var result = field.Type.Named;
        if (!result.IsComposite)
        {
            if (node.Selections is not null)
            {
                Report($"The field '{field.Name}' returns {field.Type}, which has no fields.", node.Location);
            }
        }
        else if (node.Selections is null)
        {
            Report($"Select the fields of '{field.Name}', which returns {field.Type}.", node.Location);
        }
        else
        {
            Visit(node.Selections, result, uses);
        }
    }

    private void VisitAny(List<GraphqlArgument> values, Uses uses)
    {
        var names = values.Count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
        foreach (var value in values)
        {
            if (names?.Add(value.Name) == false)
            {
                Report($"'{Shorten(value.Name)}' appears more than once.", value.Location);
            }

            VisitAny(value.Value, uses);
        }
    }

    private void VisitAny(GraphqlValue value, Uses uses)
    {
        switch (value.Kind)
        {
            case GraphqlValueKind.Variable:
                uses.Variables.Add((value, null));
                break;
            case GraphqlValueKind.Enum:
                Report($"Unexpected name '{Shorten(value.Text)}'. Write text between quotes.", value.Location);
                break;
        }

        value.Items.ForEach(item => VisitAny(item, uses));
        VisitAny(value.Fields, uses);
    }

    private void CheckOverlap(GraphqlType fragment, GraphqlType type, GraphqlLocation location)
    {
        static GraphqlType[] Objects(GraphqlType type) => type.Members?.Value ?? [type];
        if (fragment != type && !Objects(fragment).Intersect(Objects(type)).Any())
        {
            Report($"A value of type '{type}' is never a '{fragment}'.", location);
        }
    }

    private void CheckConditions(List<GraphqlDirective> directives, Uses uses)
    {
        for (var index = 0; index < directives.Count; index++)
        {
            var directive = directives[index];
            if (GraphqlIntrospection.Directives.FirstOrDefault(known => known.Name == directive.Name) is not { IsExecutable: true } known)
            {
                Report($"The directive '@{Shorten(directive.Name)}' cannot be used here.", directive.Location);
                continue;
            }

            if (directives.FindIndex(other => other.Name == directive.Name) != index)
            {
                Report($"The directive '@{directive.Name}' appears more than once.", directive.Location);
            }

            GraphqlInputChecker.CheckFields(known.Arguments, directive.Arguments, $"The directive '@{directive.Name}'",
                new GraphqlValue(GraphqlValueKind.Object, "", directive.Location), isJson: false,
                (message, value) => Report(message, value.Location), (variable, expected) => uses.Variables.Add((variable, expected)));
        }
    }

    private void CheckMisplaced(List<GraphqlDirective> directives, string place)
    {
        foreach (var directive in directives)
        {
            Report($"The directive '@{Shorten(directive.Name)}' cannot be used on {place}.", directive.Location);
        }
    }

    private bool CheckSpreads()
    {
        var isValid = true;
        var finished = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in _fragments.Keys)
        {
            Follow(name);
        }

        return isValid && _document.Operations.TrueForAll(HasFragments);

        void Follow(string name)
        {
            if (!active.Add(name))
            {
                return;
            }

            foreach (var spread in _fragments[name].Spreads)
            {
                if (!_fragments.ContainsKey(spread.Name))
                {
                    isValid = false;
                }
                else if (active.Contains(spread.Name))
                {
                    isValid = false;
                    Report($"The fragment '{Shorten(spread.Name)}' contains itself.", spread.Location);
                }
                else if (!finished.Contains(spread.Name))
                {
                    Follow(spread.Name);
                }
            }

            active.Remove(name);
            finished.Add(name);
        }

        bool HasFragments(GraphqlOperation operation) => Spreads(operation.Selections).All(_fragments.ContainsKey);

        static IEnumerable<string> Spreads(List<GraphqlSelection> selections) => selections.SelectMany(static selection => selection switch
        {
            GraphqlSpread spread => [spread.Name],
            GraphqlInlineFragment inline => Spreads(inline.Selections),
            GraphqlFieldNode { Selections: { } below } => Spreads(below),
            _ => []
        });
    }

    private void CheckVariables(GraphqlOperation operation, Uses own, HashSet<string> reached)
    {
        var variables = new Dictionary<string, (GraphqlVariable Variable, GraphqlType? Type)>(StringComparer.Ordinal);
        foreach (var variable in operation.Variables)
        {
            CheckMisplaced(variable.Directives, "a variable");
            var type = _model.FindType(variable.Type);
            if (type is not { Named.IsInput: true })
            {
                Report(type is null ? $"The schema has no type '{Shorten(variable.Type.ToString())}'."
                    : $"A variable cannot have the type '{type}'.", variable.Location);
                type = null;
            }
            else if (variable.Default.Value is { } initial)
            {
                GraphqlInputChecker.Check(type, initial, isJson: false, (message, value) => Report(message, value.Location));
            }

            if (!variables.TryAdd(variable.Name, (variable, type)))
            {
                Report($"The variable '${Shorten(variable.Name)}' is defined more than once.", variable.Location);
            }
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<Uses>([own]);
        while (pending.TryPop(out var uses))
        {
            foreach (var (value, expected) in uses.Variables)
            {
                _budget.UseStep(value.Location);
                used.Add(value.Text);
                if (!variables.TryGetValue(value.Text, out var defined))
                {
                    Report($"The variable '${Shorten(value.Text)}' is not defined.", value.Location);
                }
                else if (defined.Type is not null && expected is not null && !IsAllowed(defined.Variable, defined.Type, expected))
                {
                    Report($"The variable '${Shorten(value.Text)}' of type {defined.Type} cannot be used where {expected} is expected.", value.Location);
                }
            }

            foreach (var spread in uses.Spreads)
            {
                _budget.UseStep(spread.Location);
                if (visited.Add(spread.Name))
                {
                    reached.Add(spread.Name);
                    pending.Push(_fragments[spread.Name]);
                }
            }
        }

        foreach (var variable in operation.Variables)
        {
            if (!used.Contains(variable.Name))
            {
                Report($"The variable '${Shorten(variable.Name)}' is never used.", variable.Location);
            }
        }
    }

    private static bool IsAllowed(GraphqlVariable variable, GraphqlType type, GraphqlType expected)
    {
        // A nullable variable can fill a required position if it has a default value.
        if (expected.Kind == GraphqlKind.NonNull && type.Kind != GraphqlKind.NonNull)
        {
            return variable.Default.Value is { Kind: not GraphqlValueKind.Null } && IsCompatible(type, expected.Item!);
        }

        return IsCompatible(type, expected);
    }

    private static bool IsCompatible(GraphqlType type, GraphqlType expected)
    {
        if (expected.Kind == GraphqlKind.NonNull)
        {
            return type.Kind == GraphqlKind.NonNull && IsCompatible(type.Item!, expected.Item!);
        }

        type = type.Nullable;
        return expected.Kind == GraphqlKind.List
            ? type.Kind == GraphqlKind.List && IsCompatible(type.Item!, expected.Item!)
            : type == expected;
    }
}
