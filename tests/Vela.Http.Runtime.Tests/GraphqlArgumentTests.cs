using System.Net;
using System.Text;
using System.Text.Json;
using Vela.Http;
using Vela.Http.Graphql;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>The cost of the arguments depends on what the client sends, not on how many fields read them.</summary>
public sealed class GraphqlArgumentTests
{
    private const int Many = 500;
    private const string Rejection = "The fields read the same arguments too many times. Select fewer fields.";

    private static readonly string Numbers = $"[{Repeat("1", 50_000)}]";
    private static readonly string LongText = new('x', 100_000);
    private static readonly GraphqlListInput<int> NumbersInput = new(GraphqlScalars.IntInput);
    private static readonly GraphqlListInput<VelaVector<int>> GroupsInput = new(NumbersInput);
    private static readonly GraphqlObject<int> ShopType = new("Shop", null, static () => [new GraphqlProperty<int, int>("id", GraphqlScalars.Int, static id => id)]);

    private int _calls;

    [Fact]
    public void FieldsCannotReadALargeVariableManyTimes()
    {
        Reject($$"""query($v: [Int!]!) { {{Aliases("total(ids: $v)")}} }""", $$"""{"v":{{Numbers}}}""");
        Reject($$"""query($v: String!) { {{Aliases("length(text: $v)")}} }""", $$"""{"v":"{{LongText}}"}""");
        Reject($$"""query($v: JSON) { {{Aliases("raw(value: $v)")}} }""", $$"""{"v":{{Numbers}}}""");
        Reject($$"""query($v: JSON) { {{Aliases("raw(value: { inside: [$v] })")}} }""", $$"""{"v":{{Numbers}}}""");
    }

    [Fact]
    public void AFieldCannotReadALargeVariableManyTimes() =>
        Reject($$"""query($v: [Int!]!) { groups(ids: [{{Repeat("$v")}}]) }""", $$"""{"v":{{Numbers}}}""");

    [Fact]
    public void FieldsCannotReadALargeDefaultValueManyTimes() =>
        Reject($$"""query($v: String! = "{{LongText}}") { {{Aliases("length(text: $v)")}} }""");

    [Fact]
    public void FieldsCannotReadALargeArgumentOfAFragmentManyTimes() =>
        Reject($$"""{ {{Aliases("shop { ...Prices }")}} } fragment Prices on Shop { price(factor: 1.{{new string('0', 100_000)}}) }""");

    [Fact]
    public void AMutationOverTheLimitDoesNotRunInPart() =>
        Reject($$"""mutation($v: String!) { {{Aliases("save(text: $v)")}} }""", $$"""{"v":"{{LongText}}"}""");

    [Fact]
    public void FragmentsCannotCompareLargeArgumentsManyTimes() =>
        Reject($$"""
            { {{Aliases("shop { ...First ...Second }")}} }
            fragment First on Shop { price(factor: 1.{{new string('0', 10_000)}}) }
            fragment Second on Shop { price(factor: 1.{{new string('0', 10_000)}}) }
            """);

    [Fact]
    public void AConditionDoesNotAvoidTheLimit() =>
        Reject($$"""query($v: String!, $yes: Boolean!) { {{Aliases("length(text: $v) @include(if: $yes)")}} }""", $$"""{"v":"{{LongText}}","yes":true}""");

    [Fact]
    public void AFieldThatIsSkippedDoesNotReadItsVariables()
    {
        var response = CreateSchema().Execute($$"""query($v: String!, $no: Boolean!) { {{Aliases("length(text: $v) @include(if: $no)")}} __typename }""",
            $$"""{"v":"{{LongText}}","no":false}""");

        Assert.Equal("""{"data":{"__typename":"Query"}}""", response);
    }

    [Fact]
    public void AVariableThatSeveralFieldsReadHasALimitInEachRequest()
    {
        // The document is kept between requests, but not what each one sends.
        var schema = CreateSchema();
        var document = $$"""query($v: String!) { {{Aliases("length(text: $v)", 100)}} }""";

        Assert.DoesNotContain("errors", schema.Execute(document, """{"v":"x"}"""), StringComparison.Ordinal);
        Assert.Contains(Rejection, schema.Execute(document, $$"""{"v":"{{LongText}}"}"""), StringComparison.Ordinal);
        Assert.DoesNotContain("errors", schema.Execute(document, """{"v":"x"}"""), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("raw(a: 1, b: { c: 2, d: [3] })", "raw(b: { d: [3], c: 2 }, a: 1)", true)]
    [InlineData("raw(a: 1, b: { c: 2, d: [3] })", "raw(b: { d: [4], c: 2 }, a: 1)", false)]
    [InlineData("raw(a: 1, b: 2)", "raw(c: 2, a: 1)", false)]
    [InlineData("raw(a: 1)", "raw(a: 1, b: 2)", false)]
    public void TheSameFieldCanHaveItsArgumentsInAnotherOrder(string first, string second, bool areSame)
    {
        var response = CreateSchema().Execute($$"""{ {{first}} {{second}} }""");

        Assert.Equal(!areSame, response.Contains("'raw' selects different fields or arguments.", StringComparison.Ordinal));
        Assert.Equal(areSame ? 1 : 0, _calls);
    }

    [Theory]
    [InlineData("raw(a: 1, a: 1)")]
    [InlineData("raw(x: { a: 1, a: 1 })")]
    [InlineData("raw(x: [{ b: { a: 1, a: 2 } }])")]
    public void ANameAppearsOnceInTheArgumentsOfAnUntypedField(string field)
    {
        using var response = JsonDocument.Parse(CreateSchema().Execute($$"""{ {{field}} }"""));

        Assert.Equal("'a' appears more than once.", Assert.Single(response.RootElement.GetProperty("errors").EnumerateArray()).GetProperty("message").GetString());
        Assert.Equal(0, _calls);
    }

    [Fact]
    public void TheNameOfAVariableWithHalfOfACharacterIsAnError()
    {
        var schema = CreateSchema();

        Assert.Contains("The name of a variable has an incomplete Unicode character.",
            schema.Execute("query($v: JSON) { raw(value: $v) }", """{"\ud800":1}"""), StringComparison.Ordinal);
        Assert.Contains("The variables are not valid JSON.", schema.Execute("query($v: JSON) { raw(value: $v) }", "{\"v\":\"\ud800\"}"), StringComparison.Ordinal);
        Assert.Equal(0, _calls);
    }

    [Fact]
    public async Task AServerAnswersThatTheNameOfAVariableHasHalfOfACharacter()
    {
        await using var server = VelaHttp.CreateServer("127.0.0.1", 0);
        server.MountGraphql("/graphql", CreateSchema());
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        using var body = new StringContent("""{"query":"query($v: JSON) { raw(value: $v) }","variables":{"\ud800":1}}""", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(new Uri("/graphql", UriKind.Relative), body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The name of a variable has an incomplete Unicode character.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASubscriptionCannotReadALargeVariableManyTimes()
    {
        var schema = CreateSchema();
        schema.AddSubscription(new GraphqlSubscription<int, VelaVector<VelaVector<int>>, int>("changes", GraphqlScalars.Int,
            Argument("Changes", "ids", GroupsInput), 0, (_, _, _, _) =>
            {
                _calls++;
                return new(Result.Ok<VelaChannel<int>, string>(new VelaChannel<int>()));
            }));
        await using var server = VelaHttp.CreateServer("127.0.0.1", 0);
        server.MountGraphql("/graphql", schema);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}"), Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql")
        {
            Content = new StringContent($$$"""{"query":"subscription($v: [Int!]!) { changes(ids: [{{{Repeat("$v")}}}]) }","variables":{"v":{{{Numbers}}}}}""",
                Encoding.UTF8, "application/json"),
            Headers = { { "Accept", "text/event-stream" } }
        };

        using var response = await client.SendAsync(request);

        Assert.Contains(Rejection, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, _calls);
    }

    [Fact]
    public void ALargeRequestCanReadItsArgumentsSeveralTimes()
    {
        var values = $"[{Repeat("1", 1_000_000)}]";
        var schema = CreateSchema();

        Assert.Equal("""{"data":{"total":1000000}}""", schema.Execute("query($v: [Int!]!) { total(ids: $v) }", $$"""{"v":{{values}}}"""));
        Assert.Equal("""{"data":{"a":1000000,"b":1000000,"c":1000000}}""",
            schema.Execute("query($v: [Int!]!) { a: total(ids: $v) b: total(ids: $v) c: total(ids: $v) }", $$"""{"v":{{values}}}"""));
    }

    [Fact]
    public void EveryFieldCanReadASmallVariable()
    {
        // The fragment makes a short document select as many fields as the limit accepts.
        var document = $$"""query($v: Decimal!) { {{Aliases("shop { ...Prices }", 40)}} } fragment Prices on Shop { {{Aliases("price(factor: $v)", 49)}} }""";

        var response = CreateSchema().Execute(document, $$"""{"v":1.{{new string('0', 500)}}}""");

        Assert.DoesNotContain("errors", response, StringComparison.Ordinal);
        Assert.Equal(40 * 49, _calls);
    }

    [Theory]
    [InlineData("{ NAME: __typename }")]
    [InlineData("query NAME { __typename }")]
    [InlineData("{ ...NAME } fragment NAME on Query { __typename }")]
    [InlineData("query($NAME: String!) { length(text: $NAME) }")]
    public void ANameHasALimit(string document)
    {
        var schema = CreateSchema();
        var name = new string('n', 256);

        Assert.StartsWith("""{"data":""", schema.Execute(document.Replace("NAME", name, StringComparison.Ordinal), $$"""{"{{name}}":"x"}"""), StringComparison.Ordinal);
        Assert.Contains(
            "A name has more than 256 characters.",
            schema.Execute(document.Replace("NAME", name + "n", StringComparison.Ordinal), $$"""{"{{name}}n":"x"}"""),
            StringComparison.Ordinal);
    }

    private static string Repeat(string value, int count = Many) => string.Join(',', Enumerable.Repeat(value, count));

    private static string Aliases(string field, int count = Many) => string.Join(' ', Enumerable.Range(0, count).Select(index => $"f{index}: {field}"));

    private void Reject(string document, string variables = "")
    {
        _calls = 0;

        using var response = JsonDocument.Parse(CreateSchema().Execute(document, variables));

        Assert.False(response.RootElement.TryGetProperty("data", out _));
        Assert.Equal(Rejection, Assert.Single(response.RootElement.GetProperty("errors").EnumerateArray()).GetProperty("message").GetString());
        Assert.Equal(0, _calls);
    }

    private VelaGraphqlSchema CreateSchema()
    {
        var schema = new VelaGraphqlSchema();
        schema.AddQuery(Field("total", GraphqlScalars.Int, "ids", NumbersInput, static ids => ids.Count));
        schema.AddQuery(Field("groups", GraphqlScalars.Int, "ids", GroupsInput, static ids => ids.Count));
        schema.AddQuery(Field("length", GraphqlScalars.Int, "text", GraphqlScalars.TextInput, static text => text.Length));
        schema.AddQuery(new GraphqlResolver<GraphqlRoot, int, GraphqlNoArguments, int>("shop", ShopType, null, 0, static (_, _, _, _) => new(Result.Ok<int, string>(1))));
        schema.AddMutation(Field("save", GraphqlScalars.Int, "text", GraphqlScalars.TextInput, static text => text.Length));
        schema.Query("raw", arguments =>
        {
            _calls++;
            return $"{arguments.Length}";
        });
        schema.AddField(ShopType, new GraphqlResolver<int, int, decimal, decimal>("price", GraphqlScalars.Decimal, Argument("Price", "factor", GraphqlScalars.DecimalInput), 0,
            (_, _, factor, _) =>
            {
                _calls++;
                return new(Result.Ok<decimal, string>(factor));
            }));
        return schema;
    }

    private GraphqlResolver<GraphqlRoot, int, TArgument, T> Field<TArgument, T>(
        string name, GraphqlOutput<T> type, string argument, GraphqlInput<TArgument> input, Func<TArgument, T> get) =>
        new(name, type, Argument(name, argument, input), 0, (_, _, value, _) =>
        {
            _calls++;
            return new(Result.Ok<T, string>(get(value)));
        });

    private static GraphqlInputObject<T> Argument<T>(string field, string name, GraphqlInput<T> input) =>
        new(field + "Arguments", null, () => [new(name, input.Type)], reader => reader.Read(0, input));
}
