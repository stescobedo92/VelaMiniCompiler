using Vela.Runtime;

namespace Vela.Http.Graphql;

internal sealed record GraphqlDirectiveDefinition(
    string Name, string Description, string[] Locations, GraphqlInputField[] Arguments, bool IsExecutable);

/// <summary>
/// The <c>__schema</c> and <c>__type</c> queries that tools use to discover a schema. They are ordinary types described
/// with the same descriptors as the types of a program.
/// </summary>
internal static class GraphqlIntrospection
{
    private static readonly string[] LocationNames =
    [
        "QUERY", "MUTATION", "SUBSCRIPTION", "FIELD", "FRAGMENT_DEFINITION", "FRAGMENT_SPREAD", "INLINE_FRAGMENT", "VARIABLE_DEFINITION",
        "SCHEMA", "SCALAR", "OBJECT", "FIELD_DEFINITION", "ARGUMENT_DEFINITION", "INTERFACE", "UNION", "ENUM", "ENUM_VALUE",
        "INPUT_OBJECT", "INPUT_FIELD_DEFINITION"
    ];

    // In the order of GraphqlKind. Vela schemas have no interfaces, but clients expect the kind to exist.
    private static readonly string[] KindNames = ["SCALAR", "OBJECT", "UNION", "ENUM", "INPUT_OBJECT", "LIST", "NON_NULL", "INTERFACE"];

    public static readonly GraphqlDirectiveDefinition[] Directives =
    [
        new("include", "Includes this field or fragment only when the argument is true.", ["FIELD", "FRAGMENT_SPREAD", "INLINE_FRAGMENT"],
            [new("if", GraphqlScalars.Bool.Type)], IsExecutable: true),
        new("skip", "Skips this field or fragment when the argument is true.", ["FIELD", "FRAGMENT_SPREAD", "INLINE_FRAGMENT"],
            [new("if", GraphqlScalars.Bool.Type)], IsExecutable: true),
        new("deprecated", "Marks a part of the schema that clients should stop using.",
            ["FIELD_DEFINITION", "ARGUMENT_DEFINITION", "INPUT_FIELD_DEFINITION", "ENUM_VALUE"],
            [new("reason", GraphqlScalars.Text.Type.Nullable)], IsExecutable: false)
    ];

    private static readonly GraphqlOption<string> OptionalText = new(GraphqlScalars.Text);

    private static readonly GraphqlEnum<GraphqlKind> Kind = new("__TypeKind", null,
        Array.ConvertAll(KindNames, static name => new GraphqlEnumValue(name)), static kind => (int)kind);

    private static readonly GraphqlEnum<string> Location = new("__DirectiveLocation", null,
        Array.ConvertAll(LocationNames, static name => new GraphqlEnumValue(name)), static name => Array.IndexOf(LocationNames, name));

    // The argument of the fields that hide deprecated members by default.
    private static readonly GraphqlInputObject<bool> WithDeprecated = new("__IncludeDeprecated", null,
        static () => [new("includeDeprecated", GraphqlScalars.Bool.Type.Nullable)],
        static reader => reader.Read(0, OptionalFlag!).GetValueOrDefault(false));

    private static readonly GraphqlOptionInput<bool> OptionalFlag = new(GraphqlScalars.BoolInput);

    private static readonly GraphqlObject<GraphqlEnumValue> EnumValue = new("__EnumValue", null, static () =>
    [
        new GraphqlProperty<GraphqlEnumValue, string>("name", GraphqlScalars.Text, static value => value.Name),
        new GraphqlProperty<GraphqlEnumValue, Option<string>>("description", OptionalText, static value => Optional(value.Description)),
        new GraphqlProperty<GraphqlEnumValue, bool>("isDeprecated", GraphqlScalars.Bool, static value => value.Deprecation is not null),
        new GraphqlProperty<GraphqlEnumValue, Option<string>>("deprecationReason", OptionalText, static value => Optional(value.Deprecation))
    ]);

    private static readonly GraphqlObject<GraphqlInputField> InputValue = new("__InputValue", null, static () =>
    [
        new GraphqlProperty<GraphqlInputField, string>("name", GraphqlScalars.Text, static value => value.Name),
        new GraphqlProperty<GraphqlInputField, Option<string>>("description", OptionalText, static value => Optional(value.Description)),
        new GraphqlProperty<GraphqlInputField, GraphqlType>("type", Type!, static value => value.Type),
        new GraphqlProperty<GraphqlInputField, Option<string>>("defaultValue", OptionalText, static _ => Option.None<string>()),
        new GraphqlProperty<GraphqlInputField, bool>("isDeprecated", GraphqlScalars.Bool, static value => value.Deprecation is not null),
        new GraphqlProperty<GraphqlInputField, Option<string>>("deprecationReason", OptionalText, static value => Optional(value.Deprecation))
    ]);

    private static readonly GraphqlList<GraphqlInputField> InputValues = new(InputValue);

    private static readonly GraphqlObject<GraphqlField> Field = new("__Field", null, static () =>
    [
        new GraphqlProperty<GraphqlField, string>("name", GraphqlScalars.Text, static field => field.Name),
        new GraphqlProperty<GraphqlField, Option<string>>("description", OptionalText, static field => Optional(field.Description)),
        Filtered("args", InputValues, static (GraphqlField field, bool all) => Inputs(field.Arguments, all)),
        new GraphqlProperty<GraphqlField, GraphqlType>("type", Type!, static field => field.Type),
        new GraphqlProperty<GraphqlField, bool>("isDeprecated", GraphqlScalars.Bool, static field => field.Deprecation is not null),
        new GraphqlProperty<GraphqlField, Option<string>>("deprecationReason", OptionalText, static field => Optional(field.Deprecation))
    ]);

    private static readonly GraphqlObject<GraphqlType> Type = new("__Type", null, static () =>
    [
        new GraphqlProperty<GraphqlType, GraphqlKind>("kind", Kind, static type => type.Kind),
        new GraphqlProperty<GraphqlType, Option<string>>("name", OptionalText, static type => Optional(type.Name)),
        new GraphqlProperty<GraphqlType, Option<string>>("description", OptionalText, static type => Optional(type.Description)),
        new GraphqlProperty<GraphqlType, Option<string>>("specifiedByURL", OptionalText, static type => Optional(type.SpecifiedBy)),
        new GraphqlResolver<GraphqlType, bool, bool, Option<VelaVector<GraphqlField>>>("fields", OptionalFields!, WithDeprecated, false,
            static (_, type, all, context) => Ok(Members(type, GraphqlKind.Object,
                () => context.Model.FieldsOf(type).Where(field => all || field.Deprecation is null)))),
        new GraphqlProperty<GraphqlType, Option<VelaVector<GraphqlType>>>("interfaces", OptionalTypes!,
            static type => Members(type, GraphqlKind.Object, static () => Array.Empty<GraphqlType>())),
        new GraphqlProperty<GraphqlType, Option<VelaVector<GraphqlType>>>("possibleTypes", OptionalTypes!,
            static type => Members(type, GraphqlKind.Union, () => type.Members!.Value)),
        Filtered("enumValues", new GraphqlOption<VelaVector<GraphqlEnumValue>>(new GraphqlList<GraphqlEnumValue>(EnumValue)),
            static (GraphqlType type, bool all) => Members(type, GraphqlKind.Enum, () => type.Values.Where(value => all || value.Deprecation is null))),
        Filtered("inputFields", new GraphqlOption<VelaVector<GraphqlInputField>>(InputValues),
            static (GraphqlType type, bool all) => Members(type, GraphqlKind.InputObject, () => Inputs(type.Inputs!.Value, all))),
        new GraphqlProperty<GraphqlType, Option<GraphqlType>>("ofType", OptionalType!, static type => Optional(type.Item)),
        new GraphqlProperty<GraphqlType, Option<bool>>("isOneOf", new GraphqlOption<bool>(GraphqlScalars.Bool),
            static type => type.Kind == GraphqlKind.InputObject ? Option.Some(false) : Option.None<bool>())
    ]);

    private static readonly GraphqlOption<GraphqlType> OptionalType = new(Type);
    private static readonly GraphqlList<GraphqlType> TypeList = new(Type);
    private static readonly GraphqlOption<VelaVector<GraphqlType>> OptionalTypes = new(TypeList);
    private static readonly GraphqlOption<VelaVector<GraphqlField>> OptionalFields = new(new GraphqlList<GraphqlField>(Field));

    private static readonly GraphqlObject<GraphqlDirectiveDefinition> Directive = new("__Directive", null, static () =>
    [
        new GraphqlProperty<GraphqlDirectiveDefinition, string>("name", GraphqlScalars.Text, static directive => directive.Name),
        new GraphqlProperty<GraphqlDirectiveDefinition, Option<string>>("description", OptionalText, static directive => Optional(directive.Description)),
        new GraphqlProperty<GraphqlDirectiveDefinition, bool>("isRepeatable", GraphqlScalars.Bool, static _ => false),
        new GraphqlProperty<GraphqlDirectiveDefinition, VelaVector<string>>("locations", new GraphqlList<string>(Location),
            static directive => new VelaVector<string>(directive.Locations)),
        Filtered("args", InputValues, static (GraphqlDirectiveDefinition directive, bool all) => Inputs(directive.Arguments, all))
    ]);

    private static readonly GraphqlObject<GraphqlModel> Schema = new("__Schema", null, static () =>
    [
        new GraphqlProperty<GraphqlModel, Option<string>>("description", OptionalText, static _ => Option.None<string>()),
        new GraphqlProperty<GraphqlModel, VelaVector<GraphqlType>>("types", TypeList, static model => new VelaVector<GraphqlType>(model.Types)),
        new GraphqlProperty<GraphqlModel, GraphqlType>("queryType", Type, static model => model.Query),
        new GraphqlProperty<GraphqlModel, Option<GraphqlType>>("mutationType", OptionalType, static model => Optional(model.Mutation)),
        new GraphqlProperty<GraphqlModel, Option<GraphqlType>>("subscriptionType", OptionalType, static model => Optional(model.Subscription)),
        new GraphqlProperty<GraphqlModel, VelaVector<GraphqlDirectiveDefinition>>("directives", new GraphqlList<GraphqlDirectiveDefinition>(Directive),
            static _ => new VelaVector<GraphqlDirectiveDefinition>(Directives))
    ]);

    private static readonly GraphqlInputObject<string> TypeName = new("__TypeName", null,
        static () => [new("name", GraphqlScalars.Text.Type)], static reader => reader.Read(0, GraphqlScalars.TextInput));

    /// <summary>The fields that every query type has. They are not part of its list of fields.</summary>
    public static readonly GraphqlField<GraphqlRoot>[] Fields =
    [
        new GraphqlResolver<GraphqlRoot, bool, GraphqlNoArguments, GraphqlModel>("__schema", Schema, null, false,
            static (_, _, _, context) => Ok(context.Model)),
        new GraphqlResolver<GraphqlRoot, bool, string, Option<GraphqlType>>("__type", OptionalType, TypeName, false,
            static (_, _, name, context) => Ok(Optional(context.Model.FindType(name))))
    ];

    private static ValueTask<Result<T, string>> Ok<T>(T value) => new(Result.Ok<T, string>(value));

    private static Option<T> Optional<T>(T? value) where T : class => value is null ? Option.None<T>() : Option.Some(value);

    private static VelaVector<GraphqlInputField> Inputs(GraphqlInputField[] inputs, bool all) =>
        new(inputs.Where(input => all || input.Deprecation is null));

    private static Option<VelaVector<T>> Members<T>(GraphqlType type, GraphqlKind kind, Func<IEnumerable<T>> members) =>
        type.Kind == kind ? Option.Some(new VelaVector<T>(members())) : Option.None<VelaVector<T>>();

    private static GraphqlField<TParent> Filtered<TParent, T>(string name, GraphqlOutput<T> type, Func<TParent, bool, T> get) =>
        new GraphqlResolver<TParent, Func<TParent, bool, T>, bool, T>(name, type, WithDeprecated, get,
            static (get, parent, all, _) => Ok(get(parent, all)));
}
