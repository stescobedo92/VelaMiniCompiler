using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Vela.Http.Graphql;
using Vela.Runtime;

namespace Vela.Http;

/// <summary>A GraphQL schema: its queries, mutations, subscriptions, and the fields added to record types.</summary>
public sealed class VelaGraphqlSchema
{
    private readonly Lock _lock = new();
    private readonly List<GraphqlField<GraphqlRoot>> _queries = [];
    private readonly List<GraphqlField<GraphqlRoot>> _mutations = [];
    private readonly List<GraphqlField<GraphqlRoot>> _subscriptions = [];
    private readonly Dictionary<GraphqlType, List<GraphqlField>> _fields = [];
    private GraphqlLimits _limits = new();
    private bool _hasIntrospection = true;
    private Action<string, string>? _onError;

    // Built on first use, and again after a change.
    private volatile GraphqlModel? _model;

    // Where the program made its last call, which a mistake in the schema names.
    private string? _location;

    /// <summary>
    /// Remembers where the program configures the schema. The generated code calls it before each operation, so a mistake
    /// names its line.
    /// </summary>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>.</param>
    public VelaGraphqlSchema At(string sourceLocation)
    {
        _location = sourceLocation;
        return this;
    }

    /// <summary>Adds a query that receives its arguments as a JSON object and returns JSON text.</summary>
    public void Query(string name, Func<string, string> handler) => AddJson(_queries, name, true, handler);

    /// <summary>Adds a query without arguments that returns JSON text.</summary>
    public void Query(string name, Func<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        AddJson(_queries, name, false, _ => handler());
    }

    /// <summary>Adds a mutation that receives its arguments as a JSON object and returns JSON text.</summary>
    public void Mutation(string name, Func<string, string> handler) => AddJson(_mutations, name, true, handler);

    /// <summary>Adds a mutation without arguments that returns JSON text.</summary>
    public void Mutation(string name, Func<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        AddJson(_mutations, name, false, _ => handler());
    }

    /// <summary>Adds a typed query.</summary>
    public void AddQuery(GraphqlField<GraphqlRoot> field) => Add(_queries, field);

    /// <summary>Adds a typed mutation.</summary>
    public void AddMutation(GraphqlField<GraphqlRoot> field) => Add(_mutations, field);

    /// <summary>Adds a typed subscription.</summary>
    public void AddSubscription(GraphqlSubscriptionField field) => Add(_subscriptions, field);

    /// <summary>Adds a computed field to a type that a query returns.</summary>
    public void AddField<TParent>(GraphqlObject<TParent> type, GraphqlField<TParent> field)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(field);
        Change(() =>
        {
            if (!_fields.TryGetValue(type.Type.Nullable, out var fields))
            {
                _fields[type.Type.Nullable] = fields = [];
            }

            fields.Add(field);
        });
    }

    /// <summary>Changes how deep a query can be, how many fields it can select, and how many list items it can return.</summary>
    public void Limit(int depth, int fields, int items)
    {
        if (depth <= 0 || fields is <= 0 or > 1_000_000 || items <= 0)
        {
            throw new VelaNetworkException("The limits of a schema are positive, and it accepts up to 1000000 fields.", _location);
        }

        Change(() => _limits = new GraphqlLimits(depth, fields, items));
    }

    /// <summary>Allows or forbids the queries that describe the schema.</summary>
    public void Introspection(bool isEnabled) => Change(() => _hasIntrospection = isEnabled);

    /// <summary>Calls <paramref name="handler"/> with the field and the message of an error that clients do not see.</summary>
    public void OnError(Action<string, string> handler) => _onError = handler;

    /// <summary>Returns the schema in the schema definition language.</summary>
    public string Sdl()
    {
        var location = _location;
        try
        {
            return GraphqlSdl.Write(Model);
        }
        catch (VelaNetworkException error) when (VelaNetworkFailure.Translate(error, location) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Runs a query or mutation without a server and returns the JSON response.</summary>
    public string Execute(string document) => Execute(document, "");

    /// <summary>Runs a query or mutation with a JSON object of variables, without a server.</summary>
    public string Execute(string document, string variables)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var response = new GraphqlResponse(document);
        if (TryParse(variables, out var json))
        {
            using (json)
            {
                ExecuteAsync(new GraphqlRequest(document, null, json?.RootElement), response, null, default).AsTask().GetAwaiter().GetResult();
            }
        }
        else
        {
            WriteFailure(response, "The variables are not valid JSON.", null);
        }

        return Encoding.UTF8.GetString(response.Content.Span);
    }

    private static bool TryParse(string variables, out JsonDocument? json)
    {
        json = null;
        try
        {
            json = string.IsNullOrWhiteSpace(variables) ? null : JsonDocument.Parse(variables);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            // .NET reports a text with an incomplete Unicode character as a wrong argument.
            return false;
        }
    }

    internal GraphqlModel Model
    {
        get
        {
            if (_model is { } current)
            {
                return current;
            }

            lock (_lock)
            {
                try
                {
                    return _model ??= new GraphqlModel([.. _queries], [.. _mutations], [.. _subscriptions], _fields, _limits, _hasIntrospection);
                }
                catch (InvalidOperationException error)
                {
                    // The operation that needs the schema adds its own line. The last change is often not the mistake.
                    throw new VelaNetworkException(error.Message, null, error);
                }
            }
        }
    }

    internal void Report(string field, Exception exception)
    {
        try
        {
            _onError?.Invoke(field, exception.Message);
        }
        catch (Exception)
        {
            // A failing error handler must not replace the response.
        }
    }

    /// <summary>
    /// Parses, checks, and runs a request, and writes the response. A subscription is returned for the caller to run.
    /// </summary>
    internal async ValueTask<GraphqlOutcome> ExecuteAsync(
        GraphqlRequest request, GraphqlResponse response, HttpContext? http, CancellationToken cancellation)
    {
        GraphqlOperation operation;
        GraphqlContext context;
        GraphqlPlan plan;
        try
        {
            var model = Model;
            var document = model.Load(request.Query, out var problems);
            if (problems.Count == 0)
            {
                operation = Select(document, request.Operation);
                if (request.IsReadOnly && operation.Kind == GraphqlOperationKind.Mutation)
                {
                    WriteFailure(response, "Send this operation with POST.", operation.Location);
                    return new GraphqlOutcome(GraphqlStatus.WrongMethod);
                }

                var variables = ReadVariables(model, operation, request.Variables, problems);
                context = new GraphqlContext(this, model, variables, http, cancellation);
                plan = problems.Count == 0 ? Plan(model, document, operation, context, SizeOf(request.Variables)) : null!;
            }
            else
            {
                (operation, context, plan) = (null!, null!, null!);
            }

            if (problems.Count != 0)
            {
                WriteProblems(response, problems);
                return new GraphqlOutcome(GraphqlStatus.Invalid);
            }
        }
        catch (GraphqlRequestException problem)
        {
            WriteFailure(response, problem.Message, problem.Location);
            return new GraphqlOutcome(GraphqlStatus.Invalid);
        }

        if (operation.Kind == GraphqlOperationKind.Subscription)
        {
            return new GraphqlOutcome(GraphqlStatus.Subscription, context, plan.Fields[0]);
        }

        await WriteDataAsync(response, context, () =>
            GraphqlObject<GraphqlRoot>.ExecuteAsync(context, plan, [default], operation.Kind == GraphqlOperationKind.Mutation));
        return new GraphqlOutcome(GraphqlStatus.Completed);
    }

    /// <summary>Writes <c>{"data":...}</c> and the errors found on the way.</summary>
    internal async ValueTask WriteDataAsync(GraphqlResponse response, GraphqlContext context, Func<ValueTask<GraphqlColumn>> resolve)
    {
        response.Raw("{\"data\":"u8);
        var start = response.Length;
        response.Context = context;
        response.Limit(context.Model.Limits.Size);
        try
        {
            if (!(await resolve()).Write(response))
            {
                response.Truncate(start);
                response.Raw("null"u8);
            }
        }
        catch (GraphqlLimitException exception)
        {
            response.Truncate(start);
            response.Raw("null"u8);
            response.AddError(exception.Message, null);
        }
        catch (Exception exception) when (!context.Cancellation.IsCancellationRequested)
        {
            Report("", exception);
            response.Truncate(start);
            response.Raw("null"u8);
            response.AddError("The request could not be completed.", null);
        }

        response.Limit(int.MaxValue);
        if (response.HasErrors)
        {
            response.Byte((byte)',');
            response.WriteErrors();
        }

        response.Byte((byte)'}');
        context.Cancellation.ThrowIfCancellationRequested();
    }

    internal static void WriteFailure(GraphqlResponse response, string message, GraphqlLocation? location) =>
        WriteProblems(response, [new GraphqlRequestException(message, location)]);

    private static void WriteProblems(GraphqlResponse response, List<GraphqlRequestException> problems)
    {
        response.Truncate(0);
        foreach (var problem in problems)
        {
            response.AddError(problem.Message, problem.Location);
        }

        response.Byte((byte)'{');
        response.WriteErrors();
        response.Byte((byte)'}');
    }

    private static GraphqlOperation Select(GraphqlDocument document, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return document.Operations.Count switch
            {
                0 => throw new GraphqlRequestException("The document contains no operation."),
                1 => document.Operations[0],
                _ => throw new GraphqlRequestException("The document has several operations. Send 'operationName' to choose one.")
            };
        }

        return document.Operations.Find(operation => operation.Name == name)
            ?? throw new GraphqlRequestException($"The document has no operation '{GraphqlInputChecker.Shorten(name)}'.");
    }

    private static int SizeOf(JsonElement? json) => json is { } element ? JsonMarshal.GetRawUtf8Value(element).Length : 0;

    /// <summary>Returns the fields to resolve, once it is sure that reading their arguments does not cost too much.</summary>
    private static GraphqlOperationPlan Plan(
        GraphqlModel model, GraphqlDocument document, GraphqlOperation operation, GraphqlContext context, long variablesSize)
    {
        var budget = new GraphqlBudget(model.Limits, document.Text.Length + variablesSize);
        if (operation.Plan is { } plan)
        {
            budget.UseArguments(plan.ArgumentsSize, operation.Location);
        }
        else
        {
            plan = GraphqlPlanner.Plan(model, document, operation, context, budget);
        }

        budget.UseVariables(plan, context, operation.Location);
        return plan;
    }

    private static Dictionary<string, GraphqlVariableValue>? ReadVariables(
        GraphqlModel model, GraphqlOperation operation, JsonElement? json, List<GraphqlRequestException> problems)
    {
        if (json is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null) })
        {
            throw new GraphqlRequestException("The variables must be a JSON object.");
        }

        if (operation.Variables.Count == 0)
        {
            return null;
        }

        var values = new Dictionary<string, GraphqlVariableValue>(StringComparer.Ordinal);
        var given = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (json is { ValueKind: JsonValueKind.Object } members)
        {
            // Reads the object once, because each search in a JsonElement starts from the beginning.
            var names = operation.Variables.Select(static variable => variable.Name).ToHashSet(StringComparer.Ordinal);
            try
            {
                foreach (var member in members.EnumerateObject())
                {
                    if (names.Contains(member.Name))
                    {
                        given[member.Name] = member.Value;
                    }
                }
            }
            catch (InvalidOperationException)
            {
                throw new GraphqlRequestException("The name of a variable has an incomplete Unicode character.");
            }
        }

        foreach (var variable in operation.Variables)
        {
            if (problems.Count >= GraphqlValidator.MaximumProblems)
            {
                break;
            }

            var type = model.FindType(variable.Type)!;
            if (given.TryGetValue(variable.Name, out var element))
            {
                GraphqlValue value;
                try
                {
                    value = GraphqlJson.Read(element);
                }
                catch (InvalidOperationException)
                {
                    throw new GraphqlRequestException($"The variable '${variable.Name}' has an incomplete Unicode character.", variable.Location);
                }

                GraphqlInputChecker.Check(type, value, isJson: true, (message, _) =>
                {
                    problems.Add(new GraphqlRequestException($"The variable '${variable.Name}' is not valid. {message}", variable.Location));
                    return problems.Count < GraphqlValidator.MaximumProblems;
                });
                values[variable.Name] = new GraphqlVariableValue(value, SizeOf(element));
            }
            else if (variable.Default.Value is not null)
            {
                values[variable.Name] = variable.Default;
            }
            else if (type.Kind == GraphqlKind.NonNull)
            {
                problems.Add(new GraphqlRequestException($"The variable '${variable.Name}' of type {type} needs a value.", variable.Location));
            }
        }

        return values;
    }

    private void AddJson(List<GraphqlField<GraphqlRoot>> fields, string name, bool hasArguments, Func<string, string> handler)
    {
        VelaNetworkFailure.RequireText(name, "name of the field", _location);
        ArgumentNullException.ThrowIfNull(handler);
        Change(() =>
        {
            // Untyped fields have always replaced an earlier one with the same name.
            fields.RemoveAll(field => field.Name == name);
            fields.Add(new GraphqlJsonField(name, hasArguments, handler));
        });
    }

    private void Add(List<GraphqlField<GraphqlRoot>> fields, GraphqlField<GraphqlRoot> field)
    {
        ArgumentNullException.ThrowIfNull(field);
        Change(() => fields.Add(field));
    }

    private void Change(Action change)
    {
        lock (_lock)
        {
            change();
            _model = null;
        }
    }
}

internal readonly record struct GraphqlRequest(string Query, string? Operation, JsonElement? Variables, bool IsReadOnly = false);

internal enum GraphqlStatus : byte { Completed, Invalid, WrongMethod, Subscription }

internal readonly record struct GraphqlOutcome(GraphqlStatus Status, GraphqlContext? Context = null, GraphqlPlanField? Subscription = null);

/// <summary>Static helpers emitted by the Vela GraphQL core module.</summary>
public static class VelaGraphql
{
    /// <summary>Creates an empty GraphQL schema.</summary>
    public static VelaGraphqlSchema CreateSchema() => new();

    /// <summary>Registers a query field.</summary>
    public static void Query(VelaGraphqlSchema schema, string name, Func<string> handler)
    {
        ArgumentNullException.ThrowIfNull(schema);
        schema.Query(name, handler);
    }

    /// <summary>Registers a query field that receives JSON arguments.</summary>
    public static void QueryArgs(VelaGraphqlSchema schema, string name, Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(schema);
        schema.Query(name, handler);
    }

    /// <summary>Registers a mutation field.</summary>
    public static void Mutation(VelaGraphqlSchema schema, string name, Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(schema);
        schema.Mutation(name, handler);
    }

    /// <summary>Mounts the schema on an HTTP server path.</summary>
    public static void Mount(HttpServer server, string path, VelaGraphqlSchema schema)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.MountGraphql(path, schema);
    }
}
