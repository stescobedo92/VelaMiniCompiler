using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Vela.Http;
using Vela.Http.Graphql;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

public sealed class GraphqlTypedTests
{
    private enum Status { Open, Closed }
    private sealed record Customer(int Id, string Name);
    private sealed record Line(string Product, int Quantity);
    private sealed record Order(int Id, int CustomerId, Status Status, Option<string> Note, VelaVector<Line> Lines);
    private sealed record Filter(Option<Status> Status, Option<int> First);
    private sealed record Address(string City, VelaVector<string> Tags);
    private sealed record NewOrder(string Title, Address Address);

    // A union as the compiler describes it: the position of the variant and a value for each.
    private readonly record struct Found(int Case, Customer? Customer, Line? Line);

    private static readonly GraphqlOption<string> OptionalText = new(GraphqlScalars.Text);
    private static readonly GraphqlEnum<Status> StatusType = new("Status", null,
        [new("Open", "Still editable."), new("Closed", null, "Use Open.")], static value => (int)value);
    private static readonly GraphqlObject<Customer> CustomerType = new("Customer", "A buyer.", static () =>
    [
        new GraphqlProperty<Customer, int>("id", GraphqlScalars.Int, static c => c.Id),
        new GraphqlProperty<Customer, string>("name", GraphqlScalars.Text, static c => c.Name)
    ]);
    private static readonly GraphqlObject<Line> LineType = new("Line", null, static () =>
    [
        new GraphqlProperty<Line, string>("product", GraphqlScalars.Text, static l => l.Product),
        new GraphqlProperty<Line, int>("quantity", GraphqlScalars.Int, static l => l.Quantity)
    ]);
    private static readonly GraphqlObject<Order> OrderType = new("Order", null, static () =>
    [
        new GraphqlProperty<Order, int>("id", GraphqlScalars.Int, static o => o.Id),
        new GraphqlProperty<Order, Status>("status", StatusType, static o => o.Status),
        new GraphqlProperty<Order, Option<string>>("note", OptionalText, static o => o.Note, "Free text."),
        new GraphqlProperty<Order, VelaVector<Line>>("lines", new GraphqlList<Line>(LineType), static o => o.Lines)
    ]);
    private static readonly GraphqlUnion<Found> FoundType = new("Found", null, static () =>
    [
        new GraphqlVariant<Found, Customer>(CustomerType, static f => f.Customer!), new GraphqlVariant<Found, Line>(LineType, static f => f.Line!)
    ], static f => f.Case);
    private static readonly GraphqlList<Order> Orders = new(OrderType);
    private static readonly GraphqlOptionInput<Status> StatusInput = new(new GraphqlEnumInput<Status>(StatusType, static index => (Status)index));
    private static readonly GraphqlOptionInput<int> OptionalInt = new(GraphqlScalars.IntInput);
    private static readonly GraphqlInputObject<Filter> FilterInput = new("Filter", null,
        static () => [new("status", StatusInput.Type), new("first", OptionalInt.Type)],
        static r => new Filter(r.Read(0, StatusInput), r.Read(1, OptionalInt)));
    private static readonly GraphqlListInput<string> Tags = new(GraphqlScalars.TextInput);
    private static readonly GraphqlInputObject<Address> AddressInput = new("AddressInput", null,
        static () => [new("city", GraphqlScalars.TextInput.Type), new("tags", Tags.Type)],
        static r => new Address(r.Read(0, GraphqlScalars.TextInput), r.Read(1, Tags)));
    private static readonly GraphqlInputObject<NewOrder> NewOrderInput = new("NewOrder", null,
        static () => [new("title", GraphqlScalars.TextInput.Type, IsRequiredText: true, MaximumLength: 5), new("address", AddressInput.Type)],
        static r => new NewOrder(r.Read(0, GraphqlScalars.TextInput), r.Read(1, AddressInput)));

    private static ValueTask<Result<T, string>> Ok<T>(T value) => new(Result.Ok<T, string>(value));
    private static ValueTask<Result<T, string>> Fail<T>(string error) => new(Result.Fail<T, string>(error));

    private static GraphqlResolver<GraphqlRoot, Func<T>, GraphqlNoArguments, T> Root<T>(string name, GraphqlOutput<T> type, Func<T> get) =>
        new(name, type, null, get, static (get, _, _, _) => Ok(get()));

    private static readonly Order[] Data =
    [
        new Order(1, 10, Status.Open, Option.Some("first"), new VelaVector<Line>([new Line("pen", 2), new Line("ink", 1)])),
        new Order(2, 11, Status.Closed, Option.None<string>(), new VelaVector<Line>()),
        new Order(3, 10, Status.Open, Option.None<string>(), new VelaVector<Line>([new Line("pad", 5)]))
    ];

    private static VelaGraphqlSchema CreateSchema(List<int>? batches = null)
    {
        var schema = new VelaGraphqlSchema();
        schema.AddQuery(new GraphqlResolver<GraphqlRoot, int, Filter, VelaVector<Order>>("orders", Orders, FilterInput, 0, static (_, _, filter, _) =>
            Ok(new VelaVector<Order>(Data.Where(o => !filter.Status.HasValue || o.Status == filter.Status.Value).Take(filter.First.GetValueOrDefault(100))))));
        schema.AddQuery(Root("customer", new GraphqlOption<Customer>(CustomerType), static () => Option.Some(new Customer(10, "Ada"))));
        schema.AddQuery(Root("found", new GraphqlList<Found>(FoundType), static () =>
            new VelaVector<Found>([new(0, new Customer(1, "Ada"), null), new(1, null, new Line("pen", 2)), new(0, new Customer(2, "Eva"), null)])));
        schema.AddMutation(new GraphqlResolver<GraphqlRoot, int, NewOrder, string>("create", GraphqlScalars.Text, NewOrderInput, 0,
            static (_, _, order, _) => Ok($"{order.Title}@{order.Address.City}:{string.Join('+', order.Address.Tags)}")));
        schema.AddField(OrderType, new GraphqlBatch<Order, int, GraphqlNoArguments, Customer>("customer", CustomerType, null, 0, (_, orders, _, _) =>
        {
            batches?.Add(orders.Count);
            return Ok(new VelaVector<Customer>(orders.Select(static o => new Customer(o.CustomerId, "c" + o.CustomerId))));
        }));
        schema.AddField(LineType, new GraphqlBatch<Line, int, GraphqlNoArguments, int>("stock", GraphqlScalars.Int, null, 0, (_, lines, _, _) =>
        {
            batches?.Add(lines.Count);
            return Ok(new VelaVector<int>(lines.Select(static l => l.Quantity * 100)));
        }));
        return schema;
    }

    private static string Data_(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.TryGetProperty("errors", out var errors), errors.ToString());
        return document.RootElement.GetProperty("data").GetRawText();
    }

    private static string[] Errors(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("errors").EnumerateArray().Select(static error => error.GetProperty("message").GetString()!)];
    }

    [Fact]
    public void SelectsNestedFieldsWithAliasesFragmentsAndVariables()
    {
        const string query = """
            query Find($status: Status!, $lines: Boolean = false) {
              open: orders(status: $status) { ...Summary lines @include(if: $lines) { product } }
              closed: orders(status: Closed, first: 1) { __typename ... on Order { id } }
            }
            fragment Summary on Order { id status note }
            """;
        var schema = CreateSchema();

        Assert.Equal("""{"open":[{"id":1,"status":"Open","note":"first"},{"id":3,"status":"Open","note":null}],"closed":[{"__typename":"Order","id":2}]}""",
            Data_(schema.Execute(query, """{"status":"Open"}""")));
        Assert.Equal("""{"open":[{"id":1,"status":"Open","note":"first","lines":[{"product":"pen"},{"product":"ink"}]},{"id":3,"status":"Open","note":null,"lines":[{"product":"pad"}]}],"closed":[{"__typename":"Order","id":2}]}""",
            Data_(schema.Execute(query, """{"status":"Open","lines":true}""")));
    }

    [Fact]
    public void ExcludedFieldsDoNotAffectTheResponse()
    {
        var schema = CreateSchema();

        // The first appearance that is included decides the order.
        Assert.Equal("""{"customer":{"name":"Ada","id":10}}""", Data_(schema.Execute("{ customer { id @skip(if: true) name id } }")));
        Assert.Equal("""{"customer":{"id":10,"name":"Ada"}}""", Data_(schema.Execute("{ customer { id @include(if: true) name id } }")));
        Assert.Equal("""{"customer":{}}""", Data_(schema.Execute("{ customer { id @skip(if: true) } }")));
        Assert.Equal(["The argument 'if' of '@skip' cannot be null."],
            Errors(schema.Execute("query($skip: Boolean = true) { customer { id @skip(if: $skip) } }", """{"skip":null}""")));

        // An error points to an appearance that is included.
        schema.AddQuery(Root<int>("broken", GraphqlScalars.Int, static () => throw new InvalidOperationException()));
        Assert.Contains("\"locations\":[{\"line\":1,\"column\":26}]", schema.Execute("{ broken @skip(if: true) broken }"), StringComparison.Ordinal);
    }

    [Fact]
    public void BatchesRunOnceForEveryParentOfALevel()
    {
        var batches = new List<int>();
        var result = Data_(CreateSchema(batches).Execute("{ orders { customer { name } lines { product stock } } }"));

        Assert.Equal("""{"orders":[{"customer":{"name":"c10"},"lines":[{"product":"pen","stock":200},{"product":"ink","stock":100}]},{"customer":{"name":"c11"},"lines":[]},{"customer":{"name":"c10"},"lines":[{"product":"pad","stock":500}]}]}""", result);
        Assert.Equal([3, 3], batches);
    }

    [Fact]
    public void UnionsSelectFieldsByVariant() =>
        Assert.Equal("""{"found":[{"__typename":"Customer","name":"Ada"},{"__typename":"Line","product":"pen"},{"__typename":"Customer","name":"Eva"}]}""",
            Data_(CreateSchema().Execute("{ found { __typename ... on Customer { name } ... on Line { product } } }")));

    [Fact]
    public void ArgumentsBecomeNestedRecordsAndCheckTheirLimits()
    {
        var schema = CreateSchema();
        const string query = "mutation($city: String!) { create(title: \"pens\", address: { city: $city, tags: \"one\" }) }";

        Assert.Equal("""{"create":"pens@León:one"}""", Data_(schema.Execute(query, """{"city":"León"}""")));
        Assert.Equal(["'title' cannot be blank."], Errors(schema.Execute("mutation { create(title: \" \", address: { city: \"a\", tags: [] }) }")));
        Assert.Equal(["'title' accepts at most 5 characters."], Errors(schema.Execute("mutation { create(title: \"123456\", address: { city: \"a\", tags: [] }) }")));
        Assert.Equal(["The variable '$city' of type String! needs a value."], Errors(schema.Execute(query)));
        Assert.Equal(["The variable '$city' is not valid. Expected a value of type String."], Errors(schema.Execute(query, """{"city":5}""")));
    }

    [Fact]
    public void AnErrorBecomesNullAtTheNearestNullableField()
    {
        var schema = CreateSchema();
        schema.AddField(CustomerType, new GraphqlResolver<Customer, int, GraphqlNoArguments, string>("secret", GraphqlScalars.Text, null, 0,
            static (_, customer, _, _) => customer.Id == 11 ? Fail<string>("Not yours.") : Ok("s" + customer.Id)));
        schema.AddField(OrderType, new GraphqlResolver<Order, int, GraphqlNoArguments, Option<Customer>>("buyer", new GraphqlOption<Customer>(CustomerType), null, 0,
            static (_, order, _, _) => Ok(Option.Some(new Customer(order.CustomerId, "x")))));

        var json = schema.Execute("{ orders { id buyer { id secret } } }");

        Assert.Equal("""{"data":{"orders":[{"id":1,"buyer":{"id":10,"secret":"s10"}},{"id":2,"buyer":null},{"id":3,"buyer":{"id":10,"secret":"s10"}}]},"errors":[{"message":"Not yours.","locations":[{"line":1,"column":26}],"path":["orders",1,"buyer","secret"]}]}""", json);

        // Without a nullable field on the way, the whole response is null.
        Assert.StartsWith("""{"data":null,"errors":""", schema.Execute("{ orders { customer { secret } } }"), StringComparison.Ordinal);
    }

    [Fact]
    public void OtherExceptionsStayOnTheServer()
    {
        var schema = CreateSchema();
        var reported = new List<string>();
        schema.OnError((field, message) => reported.Add($"{field}: {message}"));
        schema.AddQuery(Root<int>("broken", GraphqlScalars.Int, static () => throw new InvalidOperationException("password=1")));
        schema.AddField(OrderType, new GraphqlBatch<Order, int, GraphqlNoArguments, int>("short", GraphqlScalars.Int, null, 0, static (_, _, _, _) => Ok(new VelaVector<int>([1]))));

        Assert.Equal(["The field could not be resolved."], Errors(schema.Execute("{ broken }")));
        Assert.Equal(3, Errors(schema.Execute("{ orders { short } }")).Length);
        Assert.Equal(["broken: password=1", "short: The batch returned 1 values for 3 parents."], reported);
    }

    [Fact]
    public async Task MutationsRunInOrderAndQueriesTogether()
    {
        var log = new List<string>();
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var schema = new VelaGraphqlSchema();
        GraphqlResolver<GraphqlRoot, string, GraphqlNoArguments, string> Slow(string name, Func<Task> wait) => new(name, GraphqlScalars.Text, null, name, async (value, _, _, _) =>
        {
            lock (log)
            {
                log.Add("+" + value);
                if (log is ["+a", "+b"] or ["+b", "+a"])
                {
                    bothStarted.SetResult();
                }
            }

            await wait();
            lock (log) { log.Add("-" + value); }
            return Result.Ok<string, string>(value);
        });

        // Each query ends only after the other one starts, so they cannot run one after the other.
        schema.AddQuery(Slow("a", () => bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(30))));
        schema.AddQuery(Slow("b", () => bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(30))));
        schema.AddMutation(Slow("c", static () => Task.Delay(20)));
        schema.AddMutation(Slow("d", static () => Task.Delay(20)));

        Assert.Equal("""{"a":"a","b":"b"}""", Data_(await Task.Run(() => schema.Execute("{ a b }"))));
        log.Clear();
        Assert.Equal("""{"c":"c","d":"d"}""", Data_(await Task.Run(() => schema.Execute("mutation { c d }"))));
        Assert.Equal(["+c", "-c", "+d", "-d"], log);
    }

    [Fact]
    public void HandlersThatWaitKeepTheOrderOfTheirParents()
    {
        var schema = new VelaGraphqlSchema();
        var running = 0;
        var most = 0;
        schema.AddQuery(Root("customers", new GraphqlList<Customer>(CustomerType), static () =>
            new VelaVector<Customer>(Enumerable.Range(0, 300).Select(static id => new Customer(id, "n")))));
        schema.AddField(CustomerType, new GraphqlResolver<Customer, int, GraphqlNoArguments, int>("later", GraphqlScalars.Int, null, 0, async (_, customer, _, _) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            await Task.Delay(customer.Id % 3);
            Interlocked.Decrement(ref running);
            return customer.Id == 7 ? throw new InvalidOperationException() : Result.Ok<int, string>(customer.Id);
        }));
        schema.AddField(CustomerType, new GraphqlResolver<Customer, int, GraphqlNoArguments, int>("id2", GraphqlScalars.Int, null, 0,
            static (_, customer, _, _) => Ok(customer.Id * 2)));

        Assert.Single(Errors(schema.Execute("{ customers { later } }")));
        using var json = JsonDocument.Parse(schema.Execute("{ customers { id id2 } }"));
        Assert.All(json.RootElement.GetProperty("data").GetProperty("customers").EnumerateArray(),
            static c => Assert.Equal(c.GetProperty("id").GetInt32() * 2, c.GetProperty("id2").GetInt32()));
        Assert.InRange(most, 2, 64);
    }

    [Theory]
    [InlineData("{ orders { id }", "Expected a name, but the document ends.")]
    [InlineData("{ orders }", "Select the fields of 'orders', which returns [Order!]!.")]
    [InlineData("{ orders { nope } }", "The type 'Order' has no field 'nope'.")]
    [InlineData("{ customer { id { x } } }", "The field 'id' returns Int!, which has no fields.")]
    [InlineData("{ orders(size: 1) { id } }", "The field 'orders' has no argument or field 'size'.")]
    [InlineData("{ orders(first: \"1\") { id } }", "Expected a value of type Int.")]
    [InlineData("{ orders(first: 3000000000) { id } }", "Expected a value of type Int.")]
    [InlineData("{ orders(status: Lost) { id } }", "The type Status has no value 'Lost'.")]
    [InlineData("mutation { create(title: \"a\") }", "The field 'create' requires 'address' of type AddressInput!.")]
    [InlineData("mutation { create(title: null, address: { city: \"a\", tags: [] }) }", "Expected a value of type String!, but found null.")]
    [InlineData("query($a: Int) { orders(status: $a) { id } }", "The variable '$a' of type Int cannot be used where Status is expected.")]
    [InlineData("query($a: Int) { customer { id } }", "The variable '$a' is never used.")]
    [InlineData("{ orders(first: $a) { id } }", "The variable '$a' is not defined.")]
    [InlineData("query($a: Order) { orders(first: $a) { id } }", "A variable cannot have the type 'Order'.")]
    [InlineData("{ customer { ...A } } fragment A on Customer { ...B } fragment B on Customer { ...A }", "The fragment 'A' contains itself.")]
    [InlineData("{ customer { ...A } }", "The document has no fragment 'A'.")]
    [InlineData("{ customer { id } } fragment A on Customer { id }", "The fragment 'A' is never used.")]
    [InlineData("{ customer { ... on Order { id } } }", "A value of type 'Customer' is never a 'Order'.")]
    [InlineData("{ customer { id: name id } }", "'id' selects different fields or arguments. Give one of them an alias.")]
    [InlineData("{ found { ... on Customer { a: id } ... on Line { a: product } } }", "'a' selects different fields or arguments. Give one of them an alias.")]
    [InlineData("{ found { name } }", "The type 'Found' has no field 'name'.")]
    [InlineData("{ customer @include { id } }", "The directive '@include' requires 'if' of type Boolean!.")]
    [InlineData("{ customer @other { id } }", "The directive '@other' cannot be used here.")]
    [InlineData("subscription { x }", "The schema has no subscriptions.")]
    [InlineData("query A { customer { id } } query A { customer { id } }", "The operation 'A' is defined more than once.")]
    [InlineData("type A { b: Int }", "Expected an operation or a fragment, but found 'type'.")]
    public void InvalidDocumentsExplainTheProblem(string document, string expected) =>
        Assert.Equal([expected], Errors(CreateSchema().Execute(document)));

    [Fact]
    public void LimitsStopExpensiveDocuments()
    {
        var schema = CreateSchema();
        schema.AddField(CustomerType, new GraphqlResolver<Customer, int, GraphqlNoArguments, VelaVector<Customer>>("friends", new GraphqlList<Customer>(CustomerType), null, 0,
            static (_, _, _, _) => Ok(new VelaVector<Customer>(Enumerable.Range(0, 10).Select(static id => new Customer(id, "n"))))));
        static string Nest(int levels) => $"{{ customer {string.Concat(Enumerable.Repeat("{ friends ", levels))} {{ id }} {new string('}', levels)} }}";

        Assert.Equal(["The document selects more than 20 levels of fields."], Errors(schema.Execute(Nest(25))));
        Assert.Equal(["The response has more than 100000 items. Request fewer."], Errors(schema.Execute(Nest(6))));
        Assert.Equal(["The document is nested more than 64 levels."], Errors(schema.Execute(Nest(100))));

        // Each fragment selects the next one twice, which doubles the fields at every step.
        var fragments = string.Concat(Enumerable.Range(0, 15).Select(static i => $"fragment F{i} on Customer {{ a: friends {{ ...F{i + 1} }} b: friends {{ ...F{i + 1} }} }} "));
        Assert.Equal(["The document selects more than 2000 fields."], Errors(schema.Execute($"{{ customer {{ ...F0 }} }} {fragments} fragment F15 on Customer {{ id }}")));

        schema.Limit(depth: 2, fields: 3, items: 2);
        Assert.Equal(["The document selects more than 2 levels of fields."], Errors(schema.Execute("{ orders { lines { product } } }")));
        Assert.Equal(["The document selects more than 3 fields."], Errors(schema.Execute("{ customer { id name a: id } }")));
        Assert.Equal(["The response has more than 2 items. Request fewer."], Errors(schema.Execute("{ orders { id } }")));
    }

    [Fact]
    public void WritesTheSchemaDefinition()
    {
        var sdl = CreateSchema().Sdl();

        Assert.StartsWith("""
            type Query {
              orders(status: Status, first: Int): [Order!]!
              customer: Customer
              found: [Found!]!
            }

            type Mutation {
              create(title: String!, address: AddressInput!): String!
            }

            input AddressInput {
              city: String!
              tags: [String!]!
            }

            """.ReplaceLineEndings("\n"), sdl, StringComparison.Ordinal);
        Assert.Contains("union Found = Customer | Line\n", sdl, StringComparison.Ordinal);
        Assert.Contains("  \"\"\"\n  Still editable.\n  \"\"\"\n  Open\n  Closed @deprecated(reason: \"Use Open.\")\n", sdl, StringComparison.Ordinal);
        Assert.DoesNotContain("__", sdl, StringComparison.Ordinal);
    }

    [Fact]
    public void IntrospectionDescribesTheSchemaAndCanBeDisabled()
    {
        var schema = CreateSchema();
        const string query = "{ __type(name: \"Status\") { kind name enumValues { name } all: enumValues(includeDeprecated: true) { name deprecationReason } } __schema { queryType { name } subscriptionType { name } } }";

        Assert.Equal("""{"__type":{"kind":"ENUM","name":"Status","enumValues":[{"name":"Open"}],"all":[{"name":"Open","deprecationReason":null},{"name":"Closed","deprecationReason":"Use Open."}]},"__schema":{"queryType":{"name":"Query"},"subscriptionType":null}}""",
            Data_(schema.Execute(query)));
        schema.Introspection(false);
        Assert.Equal("The type 'Query' has no field '__type'.", Errors(schema.Execute(query))[0]);
        Assert.Equal("""{"__typename":"Query"}""", Data_(schema.Execute("{ __typename }")));
    }

    [Fact]
    public void WritesEveryScalar()
    {
        var schema = new VelaGraphqlSchema();
        schema.AddQuery(Root("long", GraphqlScalars.Long, static () => long.MinValue));
        schema.AddQuery(Root("uint", GraphqlScalars.UInt, static () => uint.MaxValue));
        schema.AddQuery(Root("decimal", GraphqlScalars.Decimal, static () => 1.10m));
        schema.AddQuery(Root("double", GraphqlScalars.Double, static () => 0.1));
        schema.AddQuery(Root("date", GraphqlScalars.Date, static () => new DateOnly(2026, 1, 31)));
        schema.AddQuery(Root("id", GraphqlScalars.Uuid, static () => Guid.Empty));
        schema.AddQuery(Root("bytes", GraphqlScalars.Bytes, static () => new ReadOnlyMemory<byte>([1, 2, 3])));
        schema.AddQuery(Root("text", GraphqlScalars.Text, static () => "a\"b\\c\n\u0001ñ😀" + new string('x', 5000)));
        schema.AddQuery(Root("bad", new GraphqlOption<double>(GraphqlScalars.Double), static () => Option.Some(double.NaN)));

        Assert.Equal("""{"long":-9223372036854775808,"uint":4294967295,"decimal":1.10,"double":0.1,"date":"2026-01-31","id":"00000000-0000-0000-0000-000000000000","bytes":"AQID"}""",
            Data_(schema.Execute("{ long uint decimal double date id bytes }")));
        using var text = JsonDocument.Parse(schema.Execute("{ text }"));
        Assert.Equal("a\"b\\c\n\u0001ñ😀" + new string('x', 5000), text.RootElement.GetProperty("data").GetProperty("text").GetString());
        Assert.Equal("""{"data":{"bad":null},"errors":[{"message":"The number is not finite.","locations":[{"line":2,"column":2}],"path":["bad"]}]}""", schema.Execute("{\n bad }"));
    }

    [Fact]
    public async Task ServesTheHttpProtocol()
    {
        await using var server = VelaHttp.CreateServer("127.0.0.1", 0);
        server.MountGraphql("/graphql", CreateSchema());
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        async Task<(int Status, string Type, string Body)> Post(string body, string type = "application/json", string? accept = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql") { Content = new StringContent(body, Encoding.UTF8, type) };
            if (accept is not null) { request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(accept)); }
            using var response = await client.SendAsync(request);
            return ((int)response.StatusCode, response.Content.Headers.ContentType!.MediaType!, await response.Content.ReadAsStringAsync());
        }

        const string modern = "application/graphql-response+json";
        const string valid = """{"query":"query A($n: Int) { orders(first: $n) { id } } query B { customer { \u0069d } }","operationName":"A","variables":{"n":1}}""";
        Assert.Equal((200, "application/json", """{"data":{"orders":[{"id":1}]}}"""), await Post(valid));
        Assert.Equal((200, modern, """{"data":{"orders":[{"id":1}]}}"""), await Post(valid, accept: modern));
        Assert.Equal(200, (await Post("""{"query":"{ nope }"}""")).Status);
        Assert.Equal(400, (await Post("""{"query":"{ nope }"}""", accept: modern)).Status);
        Assert.Equal(400, (await Post("{ orders { id } }")).Status);
        Assert.Equal(400, (await Post("{}")).Status);
        Assert.Equal(400, (await Post("""[{"query":"{ customer { id } }"}]""")).Status);
        Assert.Equal(400, (await Post("""{"query":"\ud800"}""")).Status);
        Assert.Equal(415, (await Post(valid, "text/plain")).Status);

        Assert.Equal("""{"data":{"orders":[{"id":1},{"id":2}]}}""", await client.GetStringAsync(
            new Uri("/graphql?query=" + Uri.EscapeDataString("query($n: Int) { orders(first: $n) { id } }") + "&variables=" + Uri.EscapeDataString("""{"n":2}"""), UriKind.Relative)));
        using var forged = await client.GetAsync(new Uri("/graphql?query=" + Uri.EscapeDataString("mutation { create(title: \"a\", address: { city: \"b\", tags: [] }) }"), UriKind.Relative));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, forged.StatusCode);
        Assert.Equal(["POST"], forged.Content.Headers.Allow);
    }

    [Fact]
    public async Task SubscriptionsStreamEventsUntilTheChannelCloses()
    {
        var channel = new VelaChannel<Order>();
        var schema = CreateSchema();
        schema.AddSubscription(new GraphqlSubscription<int, GraphqlNoArguments, Order>("placed", OrderType, null, 0, (_, _, _, _) => Ok(channel)));
        await using var server = VelaHttp.CreateServer("127.0.0.1", 0);
        server.MountGraphql("/graphql", schema);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        HttpRequestMessage Subscribe(string accept) => new(HttpMethod.Post, "/graphql")
        {
            Content = new StringContent("""{"query":"subscription { placed { id customer { name } } }"}""", Encoding.UTF8, "application/json"),
            Headers = { Accept = { new MediaTypeWithQualityHeaderValue(accept) } }
        };

        using (var refused = await client.SendAsync(Subscribe("application/json")))
        {
            Assert.Equal(HttpStatusCode.NotAcceptable, refused.StatusCode);
        }

        using (var response = await client.SendAsync(Subscribe("text/event-stream"), HttpCompletionOption.ResponseHeadersRead))
        {
            channel.TrySend(Data[0]);
            channel.TrySend(Data[1]);
            channel.Close();
            Assert.Equal("event: next\ndata: {\"data\":{\"placed\":{\"id\":1,\"customer\":{\"name\":\"c10\"}}}}\n\nevent: next\ndata: {\"data\":{\"placed\":{\"id\":2,\"customer\":{\"name\":\"c11\"}}}}\n\nevent: complete\ndata: \n\n",
                await response.Content.ReadAsStringAsync());
        }

        // A client that leaves closes the channel, which tells the program to stop sending.
        channel = new VelaChannel<Order>();
        using (await client.SendAsync(Subscribe("text/event-stream"), HttpCompletionOption.ResponseHeadersRead))
        {
            Assert.True(channel.TrySend(Data[0]));
        }

        for (var attempt = 0; attempt < 100 && channel.TrySend(Data[0]); attempt++)
        {
            await Task.Delay(50);
        }

        Assert.False(channel.TrySend(Data[0]));
    }

    [Fact]
    public async Task StoppingTheServerEndsItsSubscriptions()
    {
        var schema = CreateSchema();
        schema.AddSubscription(new GraphqlSubscription<int, GraphqlNoArguments, Order>("placed", OrderType, null, 0, static (_, _, _, _) => Ok(new VelaChannel<Order>())));
        await using var server = VelaHttp.CreateServer("127.0.0.1", 0);
        server.MountGraphql("/graphql", schema);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/graphql?query=subscription%7Bplaced%7Bid%7D%7D") { Headers = { { "Accept", "text/event-stream" } } };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        var stop = Task.Run(server.Stop);

        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(10))));
    }

    [Fact]
    public void EveryOperationOfADocumentSharesTheLimits()
    {
        var schema = CreateSchema();
        var fields = string.Join(' ', Enumerable.Range(0, 500).Select(static i => $"a{i}: id"));
        var operations = string.Concat(Enumerable.Range(0, 5).Select(static i => $"query Q{i} {{ customer {{ ...F }} }} "));

        Assert.Equal(["The document selects more than 2000 fields."], Errors(schema.Execute($"{operations} fragment F on Customer {{ {fields} }}")));

        // Undefined variables in a shared fragment are not reported once for every operation.
        var many = string.Concat(Enumerable.Range(0, 700).Select(static i => $"query Q{i} {{ customer {{ ...F }} }} "));
        Assert.InRange(Errors(schema.Execute($"{many} fragment F on Customer {{ id @skip(if: $a) name @skip(if: $b) }}")).Length, 1, 20);
    }

    [Fact]
    public void InvalidVariablesStopAtAFewProblems()
    {
        var schema = CreateSchema();
        const string query = "mutation($address: AddressInput!) { create(title: \"a\", address: $address) }";
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(20, Errors(schema.Execute(query, $"{{\"address\":{{\"city\":\"a\",\"tags\":[{string.Join(',', Enumerable.Repeat("1", 200_000))}]}}}}")).Length);
        Assert.Equal(20, Errors(schema.Execute(query, $"{{\"address\":{{{string.Join(',', Enumerable.Range(0, 200_000).Select(static i => $"\"x{i}\":1"))}}}}}")).Length);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 5_000);
    }

    [Fact]
    public void ScalarListsCountTowardsTheLimitOfItems()
    {
        var schema = CreateSchema();
        schema.AddQuery(Root("numbers", new GraphqlOption<VelaVector<int>>(new GraphqlList<int>(GraphqlScalars.Int)), static () => Option.Some(new VelaVector<int>([1, 2, 3]))));
        schema.Limit(depth: 5, fields: 10, items: 5);

        Assert.Equal("""{"numbers":[1,2,3]}""", Data_(schema.Execute("{ numbers }")));
        Assert.Equal(["The response has more than 5 items. Request fewer."], Errors(schema.Execute("{ numbers more: numbers }")));
    }

    [Fact]
    public void AResponseHasALimitOfSize()
    {
        const int Limit = 16_384 * 1_024;
        const string Rejection = "The response has more than 16777216 bytes. Request fewer fields or items.";
        var schema = CreateSchema();
        var text = new string('t', Limit - """{"data":{"secret":null,"text":""}""".Length);
        schema.AddQuery(Root("text", GraphqlScalars.Text, () => text));
        schema.AddQuery(new GraphqlResolver<GraphqlRoot, int, GraphqlNoArguments, Option<string>>("secret", OptionalText, null, 0, static (_, _, _, _) => Fail<Option<string>>("Not yours.")));
        schema.AddQuery(Root("customers", new GraphqlList<Customer>(CustomerType), static () => new VelaVector<Customer>(Enumerable.Repeat(new Customer(1, "n"), 10_000))));
        schema.Limit(depth: 5, fields: 100, items: 16_384);

        // Every item repeats the names that the client chooses.
        static string Customers(int names) => $"{{ customers {{ {string.Join(' ', Enumerable.Range(0, names).Select(static index => $"{new string('n', 255)}{index}: id"))} }} }}";
        Assert.InRange(schema.Execute(Customers(4)).Length, 10_000 * 4 * 256, Limit);
        var rejected = schema.Execute(Customers(8));
        Assert.Equal([Rejection], Errors(rejected));
        Assert.InRange(rejected.Length, 0, 200);

        // The errors do not count, because they have their own limit.
        var complete = schema.Execute("{ secret text }");
        Assert.Equal(["Not yours."], Errors(complete));
        Assert.InRange(complete.Length, Limit + 1, Limit + 200);
        Assert.Equal(["Not yours.", Rejection], Errors(schema.Execute("{ secret texts: text }")));

        // The limit grows with the one of the items.
        schema.Limit(depth: 5, fields: 100, items: 40_000);
        Assert.InRange(schema.Execute(Customers(8)).Length, Limit, 40_000 * 1_024);
    }

    [Fact]
    public async Task FiltersRunBeforeGraphql()
    {
        var bodies = new List<string>();
        await using var server = VelaHttp.CreateServer("127.0.0.1", 0);
        server.SetMaxBodyBytes(200);
        server.Middleware(request =>
        {
            bodies.Add(request.Body);
            return request.Header("X-Key") == "secret" ? Option.None<VelaHttpDetailedResponse>() : Option.Some(VelaHttpResults.Response(403, "{\"error\":\"key\"}"));
        });
        server.MountGraphql("/graphql", CreateSchema());
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        const string body = """{"query":"{ customer { id } }"}""";

        async Task<(int, string)> Send(string? key, string text)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql") { Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json") };
            if (key is not null)
            {
                request.Headers.Add("X-Key", key);
            }

            using var response = await client.SendAsync(request);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal((403, """{"error":"key"}"""), await Send(null, body));
        Assert.Equal((200, """{"data":{"customer":{"id":10}}}"""), await Send("secret", body));
        Assert.Equal([body, body], bodies);
        Assert.Equal(413, (await Send("secret", new string('a', 300))).Item1);
        Assert.Equal(400, (await Send("secret", "{")).Item1);
    }

    [Fact]
    public void NoHandlerIsRunningWhenTheResponseIsReady()
    {
        var schema = CreateSchema();
        var running = 0;
        schema.AddQuery(new GraphqlResolver<GraphqlRoot, int, GraphqlNoArguments, VelaVector<Customer>>("late", new GraphqlList<Customer>(CustomerType), null, 0, static async (_, _, _, _) =>
        {
            await Task.Delay(10);
            return Result.Ok<VelaVector<Customer>, string>(new VelaVector<Customer>([new Customer(1, "a"), new Customer(2, "b")]));
        }));
        schema.AddQuery(new GraphqlResolver<GraphqlRoot, int, GraphqlNoArguments, int>("slow", GraphqlScalars.Int, null, 0, async (_, _, _, context) =>
        {
            Interlocked.Increment(ref running);
            await Task.Delay(300);
            Interlocked.Decrement(ref running);
            return Result.Ok<int, string>(context.Request.Path.Length);
        }));
        schema.Limit(depth: 5, fields: 10, items: 1);

        Assert.Equal(["The response has more than 1 items. Request fewer."], Errors(schema.Execute("{ late { id } slow }")));
        Assert.Equal(0, Volatile.Read(ref running));
    }
}
