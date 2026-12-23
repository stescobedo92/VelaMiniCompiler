using System.Collections.Concurrent;

namespace Vela.Http.Graphql;

/// <summary>The types and fields of a schema at one moment. It never changes, so requests share it without locks.</summary>
internal sealed class GraphqlModel
{
    // Clients repeat a few documents, so a request usually finds its document parsed and checked.
    private const int MaximumDocuments = 256;
    private const int MaximumDocumentLength = 16 * 1024;

    private readonly ConcurrentDictionary<string, GraphqlDocument> _documents = new(StringComparer.Ordinal);
    private readonly Dictionary<GraphqlType, GraphqlField[]> _fields = [];
    private readonly Dictionary<GraphqlType, Dictionary<string, GraphqlField>> _fieldsByName = [];
    private readonly Dictionary<GraphqlType, GraphqlColumn> _typeNames = [];
    private readonly Dictionary<string, GraphqlType> _types = new(StringComparer.Ordinal);

    public GraphqlModel(IReadOnlyList<GraphqlField<GraphqlRoot>> query, IReadOnlyList<GraphqlField<GraphqlRoot>> mutation,
        IReadOnlyList<GraphqlField<GraphqlRoot>> subscription, IReadOnlyDictionary<GraphqlType, List<GraphqlField>> added,
        GraphqlLimits limits, bool hasIntrospection)
    {
        Limits = limits;
        Query = CreateRoot("Query", query)!;
        Mutation = CreateRoot("Mutation", mutation);
        Subscription = CreateRoot("Subscription", subscription);
        foreach (var type in GraphqlScalars.BuiltIn)
        {
            AddType(type, added);
        }

        foreach (var type in new[] { Query, Mutation, Subscription })
        {
            if (type is not null)
            {
                AddType(type, added);
            }
        }

        foreach (var type in added.Keys)
        {
            if (!_fields.ContainsKey(type))
            {
                throw new InvalidOperationException($"The GraphQL type '{type}' has fields, but no query, mutation, or subscription returns it.");
            }
        }

        if (hasIntrospection)
        {
            foreach (var field in GraphqlIntrospection.Fields)
            {
                _fieldsByName[Query].Add(field.Name, field);
                AddType(field.Type.Named, added);
            }
        }
    }

    public GraphqlLimits Limits { get; }
    public GraphqlType Query { get; }
    public GraphqlType? Mutation { get; }
    public GraphqlType? Subscription { get; }
    public IEnumerable<GraphqlType> Types => _types.Values.OrderBy(static type => type.Name, StringComparer.Ordinal);

    public GraphqlType? Root(GraphqlOperationKind kind) => kind switch
    {
        GraphqlOperationKind.Query => Query,
        GraphqlOperationKind.Mutation => Mutation,
        _ => Subscription
    };

    public GraphqlType? FindType(string name) => _types.GetValueOrDefault(name) ?? name switch
    {
        // A variable can have a standard type that no field uses.
        "Int" => GraphqlScalars.Int.Type.Nullable,
        "Float" => GraphqlScalars.Double.Type.Nullable,
        "ID" => GraphqlScalars.Uuid.Type.Nullable,
        _ => null
    };

    public GraphqlType? FindType(GraphqlTypeName name)
    {
        var type = name.Item is null ? FindType(name.Name!) : FindType(name.Item)?.List;
        return name.IsNonNull ? type?.NonNull : type;
    }

    public GraphqlField[] FieldsOf(GraphqlType type) => _fields.GetValueOrDefault(type) ?? [];
    public GraphqlField? FindField(GraphqlType type, string name) => _fieldsByName.GetValueOrDefault(type)?.GetValueOrDefault(name);
    public GraphqlColumn TypeNameColumn(GraphqlType type) => _typeNames[type];

    /// <summary>Returns whether a fragment on the type with this name applies to an object type.</summary>
    public bool Contains(string name, GraphqlType type) =>
        type.Name == name || (FindType(name) is { Kind: GraphqlKind.Union } union && union.Members!.Value.Contains(type));

    /// <summary>Returns a parsed document that passed every check, or throws the first problem with its syntax.</summary>
    public GraphqlDocument Load(string text, out List<GraphqlRequestException> problems)
    {
        if (_documents.TryGetValue(text, out var document))
        {
            problems = [];
            return document;
        }

        document = GraphqlParser.Parse(text, Limits.Tokens);
        problems = GraphqlValidator.Validate(this, document);
        if (problems.Count == 0 && text.Length <= MaximumDocumentLength)
        {
            if (_documents.Count >= MaximumDocuments)
            {
                _documents.Clear();
            }

            _documents.TryAdd(text, document);
        }

        return document;
    }

    private static GraphqlType? CreateRoot(string name, IReadOnlyList<GraphqlField<GraphqlRoot>> fields) =>
        fields.Count == 0 && name != "Query" ? null
        : fields.Count == 0 ? throw new InvalidOperationException("A GraphQL schema needs at least one query.")
        : new GraphqlObject<GraphqlRoot>(name, null, () => [.. fields]).Type.Nullable;

    private void AddType(GraphqlType root, IReadOnlyDictionary<GraphqlType, List<GraphqlField>> added)
    {
        var pending = new Queue<GraphqlType>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var type))
        {
            if (!_types.TryAdd(type.Name!, type))
            {
                if (_types[type.Name!] != type)
                {
                    throw new InvalidOperationException($"Two GraphQL types are named '{type.Name}'.");
                }

                continue;
            }

            if (type.Kind == GraphqlKind.Object)
            {
                GraphqlField[] fields = added.TryGetValue(type, out var extra) ? [.. type.Fields!.Value, .. extra] : type.Fields!.Value;
                var byName = new Dictionary<string, GraphqlField>(StringComparer.Ordinal);
                foreach (var field in fields)
                {
                    CheckName(field.Name, type);
                    if (!byName.TryAdd(field.Name, field))
                    {
                        throw new InvalidOperationException($"The GraphQL type '{type}' has two fields named '{field.Name}'.");
                    }

                    pending.Enqueue(field.Type.Named);
                    foreach (var argument in field.Arguments)
                    {
                        CheckName(argument.Name, type);
                        pending.Enqueue(argument.Type.Named);
                    }
                }

                _fields.Add(type, fields);
                _fieldsByName.Add(type, byName);
                _typeNames.Add(type, new GraphqlTypeNameColumn(type.Name!));
            }

            foreach (var field in type.Inputs?.Value ?? [])
            {
                pending.Enqueue(field.Type.Named);
            }

            foreach (var member in type.Members?.Value ?? [])
            {
                pending.Enqueue(member);
            }
        }
    }

    private static void CheckName(string name, GraphqlType type)
    {
        if (name.Length == 0 || char.IsAsciiDigit(name[0]) || !name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_')
            || (name.StartsWith("__", StringComparison.Ordinal) && !type.Name!.StartsWith("__", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"'{name}' is not a valid GraphQL name. Use letters, digits, and underscores, without a digit or two underscores at the start.");
        }
    }
}
