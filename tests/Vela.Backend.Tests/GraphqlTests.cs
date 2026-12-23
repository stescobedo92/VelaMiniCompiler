using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class GraphqlTests
{
    private const string Types = """
        include vela.core.graphql as gql;
        /// The state of an order.
        enum Status { Open, @deprecated("Use Open.") Closed }
        /// A person who buys.
        record Customer { id: Int; name: Text; orders: List<Order>; }
        record Order {
            /// Never changes.
            id: Int;
            status: Status;
            note: Text?;
            @deprecated("Use id.") code: Long;
        }
        record Line { product: Text; }
        enum Found { Person(customer: Customer), Item(line: Line) }
        record Page<T> { items: List<T>; total: Int; }
        record Filter { status: Status?; first: Int?; near: Place?; }
        record Place { city: Text; next: Place?; }
        record NewOrder { @required @max_length(5) title: Text; places: List<Place>; }

        """;

    [Fact]
    public async Task TypedFieldsServeRecordsEnumsUnionsAndLists()
    {
        var lines = await RunAsync(Types + """
            include vela.concurrent as concurrent;
            include vela.core.http as http;
            include vela.core.text as text;

            fn order(id: Int) -> Order { return Order(id, Status.Open, none<Text>(), 7L); }

            fn find(filter: Filter, request: HttpRequest) -> Result<List<Order>, Text> {
                if http.header(request, "X-User") == "" { return err<List<Order>, Text>("Sign in first."); }
                let first = match filter.first { case Some(id) => id, case None => 1 };
                return ok<List<Order>, Text>([order(first), Order(2, Status.Closed, some<Text>("late"), 8L)]);
            }

            async fn customer(place: Place) -> Customer {
                return Customer(5, place.city, [order(9)]);
            }

            fn main() -> Void {
                let schema = gql.create_schema();
                let prefix = "order ";
                gql.query<Filter, List<Order>>(schema, "orders", find, "Finds " + "orders.");
                gql.query<Page<Order>>(schema, "page", fn() -> Page<Order> { return Page<Order>([order(3)], 1); });
                gql.query<Place, Customer>(schema, "customer", customer);
                gql.query<List<Found>>(schema, "found", fn() -> List<Found> {
                    return [Found.Person(Customer(1, "Ada", [order(4)])), Found.Item(Line("pen"))];
                });
                gql.mutation<NewOrder, Text>(schema, "create", fn(input: NewOrder) -> Text {
                    return prefix + input.title + " " + input.places[0].next.value.city;
                });
                gql.field<Order, Place, Text>(schema, "label", fn(order: Order, place: Place) -> Text {
                    return prefix + text.from_int(order.id) + place.city;
                });
                gql.batch<Order, Int>(schema, "position", fn(orders: List<Order>) -> List<Int> {
                    let positions = Vector<Int>(orders.count);
                    for index in 0..orders.count { positions.append(orders.count * 10 + index); }
                    return positions;
                });
                gql.subscription<Order>(schema, "placed", fn() -> Channel<Order> {
                    let orders = Channel<Order>(2);
                    orders.try_send(order(1));
                    orders.try_send(order(2));
                    orders.close();
                    return orders;
                });
                gql.query<Int>(schema, "broken", fn() -> Int { return [1][3]; });
                gql.on_error(schema, fn(field: Text, message: Text) -> Void { print(field); });

                print(gql.execute(schema, "{ orders { id } }"));
                print(gql.execute(schema, "{ page { total items { id status note code position label(city: \"!\") } } broken }"));
                print(gql.execute(schema, "query($c: String!) { customer(city: $c) { id name orders { id } } }", "{\"c\":\"Lugo\"}"));
                print(gql.execute(schema, "{ found { __typename ... on Customer { name } ... on Line { product } } }"));
                print(gql.execute(schema, "mutation { create(title: \"pens\", places: { city: \"a\", next: { city: \"b\" } }) }"));
                print(gql.execute(schema, "mutation { create(title: \"pencil\", places: []) }"));

                let server = http.create_server("127.0.0.1", 0);
                gql.mount(server, "/graphql", schema);
                let url = "http://127.0.0.1:" + text.from_int(http.start(server)) + "/graphql";
                let kind = "Content-Type: application/json\n";
                print(http.request_send("POST", url, "{\"query\":\"{ orders(first: 6, status: Open) { id status } }\"}", kind + "X-User: ada", 5000, 0).body);
                let events = http.request_stream(url + "?query=subscription%7Bplaced%7Bid%7D%7D", "Accept: text/event-stream", 5000);
                var received = "";
                var part = http.stream_read(events, 1000);
                while part != "" {
                    received = received + part;
                    part = http.stream_read(events, 1000);
                }
                http.stream_close(events);
                http.stop(server);
                print(received);

                gql.limits(schema, 1, 50, 100);
                gql.introspection(schema, false);
                print(gql.execute(schema, "{ page { items { id } } }"));
                print(gql.sdl(schema));
            }
            """);

        Assert.Equal(
        [
            """{"data":null,"errors":[{"message":"Sign in first.","locations":[{"line":1,"column":3}],"path":["orders"]}]}""",
            "broken",
            """{"data":null,"errors":[{"message":"The field could not be resolved.","locations":[{"line":1,"column":74}],"path":["broken"]}]}""",
            """{"data":{"customer":{"id":5,"name":"Lugo","orders":[{"id":9}]}}}""",
            """{"data":{"found":[{"__typename":"Customer","name":"Ada"},{"__typename":"Line","product":"pen"}]}}""",
            """{"data":{"create":"order pens b"}}""",
            """{"data":null,"errors":[{"message":"'title' accepts at most 5 characters.","locations":[{"line":1,"column":12}],"path":["create"]}]}""",
            """{"data":{"orders":[{"id":6,"status":"Open"},{"id":2,"status":"Closed"}]}}""",
            "event: next", """data: {"data":{"placed":{"id":1}}}""",
            "event: next", """data: {"data":{"placed":{"id":2}}}""",
            "event: complete", "data: ",
            """{"errors":[{"message":"The document selects more than 1 levels of fields.","locations":[{"line":1,"column":10}]}]}"""
        ], lines.Take(15));
        var sdl = string.Join('\n', lines.Skip(15));
        Assert.Contains("  \"\"\"\n  Finds orders.\n  \"\"\"\n  orders(status: Status, first: Int, near: PlaceInput): [Order!]!\n  page: PageOfOrder!\n", sdl, StringComparison.Ordinal);
        Assert.Contains("  create(title: String!, places: [PlaceInput!]!): String!\n", sdl, StringComparison.Ordinal);
        Assert.Contains("  placed: Order!\n", sdl, StringComparison.Ordinal);
        Assert.Contains("input PlaceInput {\n  city: String!\n  next: PlaceInput\n}\n", sdl, StringComparison.Ordinal);
        Assert.Contains("\"\"\"\nA person who buys.\n\"\"\"\ntype Customer {\n", sdl, StringComparison.Ordinal);
        Assert.Contains("  \"\"\"\n  Never changes.\n  \"\"\"\n  id: Int!\n  status: Status!\n  note: String\n  code: Long! @deprecated(reason: \"Use id.\")\n  label(city: String!, next: PlaceInput): String!\n  position: Int!\n", sdl, StringComparison.Ordinal);
        Assert.Contains("union Found = Customer | Line\n", sdl, StringComparison.Ordinal);
        Assert.Contains("  Closed @deprecated(reason: \"Use Open.\")\n", sdl, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gql.query<Int, Int, Int>(schema, \"x\", fn() -> Int { return 1; });", "VEL3006", "Expected graphql.query<Result> or graphql.query<Arguments, Result>.")]
    [InlineData("gql.field<Order>(schema, \"x\", fn() -> Int { return 1; });", "VEL3006", "Expected graphql.field<Parent, Result> or graphql.field<Parent, Arguments, Result>.")]
    [InlineData("gql.sdl<Int>(schema);", "VEL3006", "Core module function 'sdl' does not accept type arguments.")]
    [InlineData("gql.query<Int>(schema, \"x\");", "VEL3006", "Core function 'query' expects 3 argument(s), but received 2.")]
    [InlineData("gql.query<Int>(schema, \"x\", fn() -> Text { return \"\"; });", "VEL3002", "The handler of 'graphql.query' must be fn() -> Int, but received 'Fn<Text>'.")]
    [InlineData("gql.query<Int>(schema, \"x\", fn(id: Int) -> Int { return id; });", "VEL3002", "The handler of 'graphql.query' must be fn() -> Int, but received 'Fn<Int, Int>'.")]
    [InlineData("gql.query<Int>(schema, \"x\", fn() -> Result<Int, Int> { return ok<Int, Int>(1); });", "VEL3002", "The handler of 'graphql.query' must be fn() -> Int, but received 'Fn<Result<Int, Int>>'.")]
    [InlineData("gql.batch<Order, Filter, Int>(schema, \"x\", fn(order: Order) -> Int { return 1; });", "VEL3002", "The handler of 'graphql.batch' must be fn(List<Order>, Filter) -> List<Int>, but received 'Fn<Order, Int>'.")]
    [InlineData("gql.subscription<Int>(schema, \"x\", fn() -> Int { return 1; });", "VEL3002", "The handler of 'graphql.subscription' must be fn() -> Channel<Int>, but received 'Fn<Int>'.")]
    [InlineData("gql.query<Int, Text>(schema, \"x\", fn(id: Int) -> Text { return \"\"; });", "VEL3051", "The arguments of a GraphQL field are the fields of a record, not 'Int'.")]
    [InlineData("gql.field<Int, Text>(schema, \"x\", fn(id: Int) -> Text { return \"\"; });", "VEL3051", "Fields can be added only to a record, not to 'Int'.")]
    [InlineData("gql.query<HashMap<Text, Int>>(schema, \"x\", fn() -> HashMap<Text, Int> { return HashMap<Text, Int>(); });", "VEL3051", "GraphQL has no type for 'HashMap<Text, Int>'.")]
    [InlineData("gql.query<Int>(schema, \"get-x\", fn() -> Int { return 1; });", "VEL3051", "'get-x' is not a valid GraphQL name.")]
    [InlineData("gql.query<Shape>(schema, \"x\", fn() -> Shape { return Shape.Empty; });", "VEL3051", "'Shape' cannot be a GraphQL union.")]
    [InlineData("gql.query<Twice>(schema, \"x\", fn() -> Twice { return Twice.One(Line(\"\")); });", "VEL3051", "'Twice' cannot be a GraphQL union.")]
    [InlineData("gql.query<Secret>(schema, \"x\", fn() -> Secret { return Secret(\"\"); });", "VEL3045", "A public data contract cannot expose 'Secret.password'.")]
    [InlineData("gql.query<Nothing>(schema, \"x\", fn() -> Nothing { return Nothing(); });", "VEL3051", "The record 'Nothing' has no fields, and a GraphQL type needs at least one.")]
    [InlineData("gql.query<Endless, Int>(schema, \"x\", fn(e: Endless) -> Int { return 1; });", "VEL3051", "No value of 'Endless' can be written, because it always contains another one.")]
    [InlineData("gql.query<Query>(schema, \"x\", fn() -> Query { return Query(1); });", "VEL3051", "The GraphQL schema already has a type named 'Query'.")]
    [InlineData("gql.query<Año>(schema, \"x\", fn() -> Año { return Año(1); });", "VEL3051", "'Año' is not a valid GraphQL name.")]
    [InlineData("gql.query<Growing<Int>>(schema, \"x\", fn() -> Growing<Int> { return Growing<Int>(1, none<Growing<Page<Int>>>()); });", "VEL3051", "The generic type 'Growing' contains itself with a larger type each time, so its schema never ends.")]
    [InlineData("gql.query<Missing>(schema, \"x\", fn() -> Int { return 1; });", "VEL3001", "Unknown type 'Missing'.")]
    public void InvalidFieldsReportOneProblem(string statement, string code, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(Types + $$"""
            enum Shape { Circle(line: Line), Empty }
            enum Twice { One(line: Line), Two(line: Line) }
            record Secret { private password: Text; }
            record Nothing { }
            record Endless { inner: Endless2; }
            record Endless2 { back: Endless; }
            record Growing<T> { value: T; next: Growing<Page<T>>?; }
            record Query { id: Int; }
            record Año { id: Int; }
            fn main() -> Void {
                let schema = gql.create_schema();
                {{statement}}
            }
            """, "invalid.vela"));

        var error = Assert.Single(compilation.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal((code, message), (error.Code, error.Message));
    }

    [Fact]
    public void TypesOfTwoModulesCannotShareAGraphqlName()
    {
        const string program = """
            include vela.core.graphql as gql;
            include sales as sales;
            include stock as stock;
            fn main() -> Void {
                let schema = gql.create_schema();
                gql.query<sales.Item>(schema, "sold", fn() -> sales.Item { return sales.Item(1); });
                gql.query<stock.Item>(schema, "stored", fn() -> stock.Item { return stock.Item(1); });
            }
            """;
        static VelaSourceDocument Unit(string path, string text) => new(new SourceText(text, path));

        var compilation = VelaCompiler.Compile(
        [
            Unit("sales.vela", "module sales;\npublic record Item { id: Int; }"),
            Unit("stock.vela", "module stock;\npublic record Item { id: Int; }"),
            Unit("main.vela", program)
        ]);

        var error = Assert.Single(compilation.Diagnostics);
        Assert.Equal(("VEL3051", "The GraphQL schema already has a type named 'Item'."), (error.Code, error.Message));
    }

    private static Task<string[]> RunAsync(string program) =>
        LanguageFeatureTests.RunAsync(VelaCompiler.Compile(new SourceText(program, "graphql.vela")));
}
