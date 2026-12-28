using System.Runtime.InteropServices;
using System.Text;

namespace Vela.Http.Graphql;

/// <summary>The fields to resolve on an object type, after merging every fragment that applies to it.</summary>
internal class GraphqlPlan(GraphqlPlanField[] fields)
{
    public GraphqlPlanField[] Fields { get; } = fields;
}

/// <summary>The fields of an operation and what they read.</summary>
internal sealed class GraphqlOperationPlan(GraphqlPlanField[] fields, long argumentsSize, Dictionary<string, long> variables) : GraphqlPlan(fields)
{
    /// <summary>The size of the arguments that the document has for these fields.</summary>
    public long ArgumentsSize { get; } = argumentsSize;

    /// <summary>How many times the fields read each variable.</summary>
    public Dictionary<string, long> Variables { get; } = variables;
}

internal sealed class GraphqlPlanField(string name, GraphqlLocation location)
{
    /// <summary>The alias or name in the response.</summary>
    public string Name { get; } = name;

    /// <summary>The name as it appears in the response: <c>"name":</c>.</summary>
    public byte[] Key { get; } = Encoding.UTF8.GetBytes($"\"{name}\":");
    public GraphqlLocation Location { get; } = location;

    /// <summary>The field, or null for <c>__typename</c>.</summary>
    public GraphqlField? Field { get; init; }
    public GraphqlColumn? TypeName { get; init; }
    public List<GraphqlArgument> Arguments { get; init; } = [];

    /// <summary>The fields below an object type.</summary>
    public GraphqlPlan? Plan { get; init; }

    /// <summary>The fields below each member of a union.</summary>
    public GraphqlPlan[]? Variants { get; init; }
}

internal sealed class GraphqlTypeNameColumn(string name) : GraphqlColumn
{
    private readonly byte[] _value = Encoding.UTF8.GetBytes($"\"{name}\"");

    internal override bool Write(GraphqlResponse response)
    {
        response.Raw(_value);
        return true;
    }
}

/// <summary>
/// Merges the selections of an operation. It counts every field that it visits, because nested fragments can make a
/// short document select a very large number of them.
/// </summary>
internal sealed class GraphqlPlanner
{
    private sealed class Group(GraphqlFieldNode node, GraphqlField? field)
    {
        public GraphqlFieldNode Node { get; set; } = node;
        public GraphqlField? Field { get; } = field;
        public List<List<GraphqlSelection>> Selections { get; } = [];
    }

    private readonly GraphqlModel _model;
    private readonly GraphqlDocument _document;
    private readonly GraphqlContext? _context;
    private readonly GraphqlBudget _budget;
    private readonly Dictionary<string, long> _variables = new(StringComparer.Ordinal);
    private long _argumentsSize;

    private GraphqlPlanner(GraphqlModel model, GraphqlDocument document, GraphqlContext? context, GraphqlBudget budget)
    {
        _model = model;
        _document = document;
        _context = context;
        _budget = budget;
    }

    /// <summary>
    /// Plans an operation. Without a <paramref name="context"/> the plan contains every field, whatever its
    /// <c>@skip</c> and <c>@include</c> say, which is what validation has to check.
    /// </summary>
    public static GraphqlOperationPlan Plan(
        GraphqlModel model, GraphqlDocument document, GraphqlOperation operation, GraphqlContext? context, GraphqlBudget budget)
    {
        var planner = new GraphqlPlanner(model, document, context, budget);
        var plan = planner.Merge(model.Root(operation.Kind)!, [operation.Selections], 1);
        return new GraphqlOperationPlan(plan.Fields, planner._argumentsSize, planner._variables);
    }

    private GraphqlPlan Merge(GraphqlType type, List<List<GraphqlSelection>> selections, int depth)
    {
        if (depth > _model.Limits.Depth)
        {
            throw new GraphqlRequestException($"The document selects more than {_model.Limits.Depth} levels of fields.", selections[0][0].Location);
        }

        // The response follows the order in which the included fields first appear.
        var groups = new List<Group>();
        var byName = new Dictionary<string, Group>(StringComparer.Ordinal);
        var included = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? visited = null;
        foreach (var set in selections)
        {
            Collect(set, isIncluded: true);
        }

        var fields = new List<GraphqlPlanField>(groups.Count);
        foreach (var group in groups)
        {
            fields.Add(CreateField(type, group, depth));
        }

        return new GraphqlPlan([.. fields]);

        void Collect(List<GraphqlSelection> set, bool isIncluded)
        {
            foreach (var selection in set)
            {
                _budget.UseStep(selection.Location);
                var isSelected = isIncluded && IsIncluded(selection);
                switch (selection)
                {
                    case GraphqlFieldNode node:
                        Add(node, isSelected);
                        break;
                    case GraphqlInlineFragment inline when inline.On is null || _model.Contains(inline.On, type):
                        Collect(inline.Selections, isSelected);
                        break;

                    // A fragment that is skipped here can still be included by another spread.
                    case GraphqlSpread spread when isSelected && _document.Fragments[spread.Name] is var fragment
                        && _model.Contains(fragment.On, type) && (visited ??= new(StringComparer.Ordinal)).Add(spread.Name):
                        Collect(fragment.Selections, isIncluded: true);
                        break;
                }
            }
        }

        void Add(GraphqlFieldNode node, bool isIncluded)
        {
            _budget.UseField(node.Location);
            _budget.UseArguments(node.ArgumentsSize, node.Location);
            _argumentsSize += node.ArgumentsSize;
            if (!byName.TryGetValue(node.Key, out var group))
            {
                group = new Group(node, _model.FindField(type, node.Name));
                byName.Add(node.Key, group);
            }
            else if (group.Node.Name != node.Name || !HaveSameArguments(group.Node.Arguments, node.Arguments))
            {
                throw Conflict(node.Key, node.Location);
            }

            if (!isIncluded)
            {
                return;
            }

            if (included.Add(node.Key))
            {
                // Errors point to a field that was included.
                group.Node = node;
                groups.Add(group);
                foreach (var variable in node.Variables)
                {
                    CollectionsMarshal.GetValueRefOrAddDefault(_variables, variable, out _)++;
                }
            }

            if (node.Selections is not null)
            {
                group.Selections.Add(node.Selections);
            }
        }
    }

    private GraphqlPlanField CreateField(GraphqlType parent, Group group, int depth)
    {
        var node = group.Node;
        if (group.Field is null)
        {
            return new GraphqlPlanField(node.Key, node.Location) { TypeName = _model.TypeNameColumn(parent) };
        }

        var type = group.Field.Type.Named;
        GraphqlPlan[]? variants = null;
        if (type.Kind == GraphqlKind.Union)
        {
            variants = Array.ConvertAll(type.Members!.Value, member => Merge(member, group.Selections, depth + 1));
            CheckShapes(variants, node.Location);
        }

        return new GraphqlPlanField(node.Key, node.Location)
        {
            Field = group.Field, Arguments = node.Arguments, Variants = variants,
            Plan = type.Kind == GraphqlKind.Object ? Merge(type, group.Selections, depth + 1) : null
        };
    }

    private bool IsIncluded(GraphqlSelection selection)
    {
        if (_context is not null)
        {
            foreach (var directive in selection.Directives)
            {
                // A nullable variable with a default value can still be null.
                if (_context.Resolve(directive.Arguments[0].Value) is not { Kind: GraphqlValueKind.Boolean } condition)
                {
                    throw new GraphqlRequestException($"The argument 'if' of '@{directive.Name}' cannot be null.", directive.Location);
                }

                if (condition.Text == (directive.Name == "skip" ? "true" : "false"))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // The members of a union can select different fields under one name, but clients must receive the same kind of value.
    private static void CheckShapes(IEnumerable<GraphqlPlan> plans, GraphqlLocation location)
    {
        foreach (var group in plans.SelectMany(static plan => plan.Fields).GroupBy(static field => field.Name, StringComparer.Ordinal))
        {
            var fields = group.ToArray();
            for (var index = 1; index < fields.Length; index++)
            {
                if (!HaveSameShape(fields[0].Field?.Type ?? GraphqlScalars.Text.Type, fields[index].Field?.Type ?? GraphqlScalars.Text.Type))
                {
                    throw Conflict(group.Key, fields[index].Location);
                }
            }

            var below = fields.SelectMany(static field => field.Variants ?? (field.Plan is null ? [] : [field.Plan])).ToArray();
            if (below.Length > 1)
            {
                CheckShapes(below, location);
            }
        }
    }

    private static bool HaveSameShape(GraphqlType first, GraphqlType second)
    {
        while (first.Item is not null || second.Item is not null)
        {
            if (first.Kind != second.Kind)
            {
                return false;
            }

            first = first.Item!;
            second = second.Item!;
        }

        return first == second || (first.IsComposite && second.IsComposite);
    }

    private static GraphqlRequestException Conflict(string name, GraphqlLocation location) =>
        new($"'{GraphqlInputChecker.Shorten(name)}' selects different fields or arguments. Give one of them an alias.", location);

    private static bool HaveSameArguments(List<GraphqlArgument> first, List<GraphqlArgument> second)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        // Clients usually write the arguments in the same order. A search for each one would take too long with many of them.
        Dictionary<string, GraphqlValue>? values = null;
        for (var index = 0; index < first.Count; index++)
        {
            var (name, value, _) = first[index];
            var other = second[index].Value;
            if (second[index].Name != name)
            {
                values ??= second.DistinctBy(static argument => argument.Name, StringComparer.Ordinal)
                    .ToDictionary(static argument => argument.Name, static argument => argument.Value, StringComparer.Ordinal);
                if (!values.TryGetValue(name, out other))
                {
                    return false;
                }
            }

            if (!AreSame(value, other))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreSame(GraphqlValue first, GraphqlValue second) =>
        first.Kind == second.Kind && first.Text == second.Text && HaveSameArguments(first.Fields, second.Fields)
        && first.Items.Count == second.Items.Count && first.Items.Zip(second.Items).All(static pair => AreSame(pair.First, pair.Second));
}
