using Microsoft.AspNetCore.Http;

namespace Vela.Http.Graphql;

/// <summary>The limits that protect a server from expensive requests.</summary>
internal sealed record GraphqlLimits(int Depth = 20, int Fields = 2_000, int Items = 100_000)
{
    /// <summary>The number of tokens in a document. Every selected field needs at least one.</summary>
    public int Tokens => Math.Max(1_000, checked(Fields * 5));

    /// <summary>The steps that a check can take. Operations can share fragments, so a short document can need many.</summary>
    public int Steps => Math.Max(20_000, checked(Fields * 20));
}

/// <summary>What is left of the limits of one document. All its operations share it.</summary>
internal sealed class GraphqlBudget(GraphqlLimits limits)
{
    private int _fields = limits.Fields;
    private int _steps = limits.Steps;

    public bool IsExhausted => _fields < 0 || _steps < 0;

    public void UseField(GraphqlLocation location)
    {
        if (--_fields < 0)
        {
            throw new GraphqlRequestException($"The document selects more than {limits.Fields} fields.", location);
        }
    }

    public void UseStep(GraphqlLocation location)
    {
        if (--_steps < 0)
        {
            throw new GraphqlRequestException("The document uses its fragments too many times.", location);
        }
    }
}

/// <summary>A response that exceeds a limit while it is resolved.</summary>
internal sealed class GraphqlLimitException(string message) : Exception(message);

/// <summary>What the handlers of one request share.</summary>
public sealed class GraphqlContext
{
    private readonly HttpContext? _http;
    private readonly Dictionary<string, GraphqlValue>? _variables;
    private readonly VelaGraphqlSchema _schema;
    private VelaHttpRequest? _request;
    private int _items;

    internal GraphqlContext(VelaGraphqlSchema schema, GraphqlModel model, Dictionary<string, GraphqlValue>? variables,
        HttpContext? http, CancellationToken cancellation)
    {
        _schema = schema;
        Model = model;
        _variables = variables;
        _http = http;
        Cancellation = cancellation;
    }

    internal GraphqlModel Model { get; }
    internal CancellationToken Cancellation { get; }

    /// <summary>The HTTP request, for example to read its verified user. It is empty when no server is involved.</summary>
    public VelaHttpRequest Request
    {
        get
        {
            if (_request is null)
            {
                // Handlers of the same request can run at the same time, and HttpContext does not allow that.
                lock (this)
                {
                    _request ??= _http is null ? VelaHttpRequest.Empty : new VelaHttpRequest(_http.Request, "");
                }
            }

            return _request;
        }
    }

    /// <summary>Creates the context of one event of a subscription.</summary>
    internal GraphqlContext ForEvent() => new(_schema, Model, _variables, _http, Cancellation) { _request = _request };

    /// <summary>Returns a value, or the value of a variable. A variable without a value returns null.</summary>
    internal GraphqlValue? Resolve(GraphqlValue value) =>
        value.Kind != GraphqlValueKind.Variable ? value : _variables?.GetValueOrDefault(value.Text);

    internal void CountItems(int count)
    {
        if (Interlocked.Add(ref _items, count) > Model.Limits.Items)
        {
            throw new GraphqlLimitException($"The response has more than {Model.Limits.Items} items. Request fewer.");
        }
    }

    internal void Report(string field, Exception exception) => _schema.Report(field, exception);
}
