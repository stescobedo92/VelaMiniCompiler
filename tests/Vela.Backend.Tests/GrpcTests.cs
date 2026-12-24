using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class GrpcTests
{
    private const string Types = """
        include vela.core.grpc as grpc;
        /// Where an order is.
        enum Status { Open, InProgress, @deprecated("Use Open.") HTTPLost }
        record Card { number: Text; months: Int; }
        enum Payment { Card(card: Card), Cash(amount: Decimal), State(status: Status), None }
        /// An order of a customer.
        record Order {
            /// Never changes.
            id: Int;
            @required @max_length(5) customer: Text;
            status: Status;
            payment: Payment;
            lines: List<Line>;
            stock: HashMap<Text, Line>;
            seen: List<Status>;
            @max_length(4) note: Text?;
            parent: Order?;
            place: Place;
            key: Uuid;
            day: Date;
            data: Bytes;
            small: UInt; large: Long; half: Float; exact: Double; paid: Bool;
        }
        record Line { @number(3) product: Text; @deprecated("Use product.") @number(1) units: Int; }
        record Place { city: Text; floors: List<Int>; }
        record Page<T> { items: List<T>; next: Int?; }
        record Id { value: Int; }

        """;

    [Fact]
    public async Task EveryTypeAndEveryKindOfMethodWork()
    {
        var lines = await RunAsync(Types + """
            include vela.core.bytes as bytes;
            include vela.core.date as date;
            include vela.core.uuid as uuid;

            fn order(id: Int, payment: Payment, parent: Order?) -> Order {
                let lines = Vector<Line>();
                lines.append(Line("coffee", 2));
                lines.append(Line("", 0));
                let stock = HashMap<Text, Line>();
                stock.set("tea", Line("tea", -7));
                return Order(id, "Nandu", Status.InProgress, payment, lines, stock, [Status.Open, Status.HTTPLost], some<Text>(""), parent, Place("Lima", [1, 0, 300]),
                    uuid.parse("6f9619ff-8b86-d011-b42d-00c04fc964ff").value, date.parse("2026-12-22").value, bytes.encode("raw"), 4000000000u, -5000000000L, 1.5f, 0.1, true);
            }

            fn pay(payment: Payment) -> Text {
                return match payment {
                    case Card(card) => $"card {card.number} {card.months}",
                    case Cash(amount) => $"cash {amount}",
                    case State(status) => $"state {status}",
                    case None => "none"
                };
            }

            fn describe(order: Order) -> Text {
                let start = $"{order.id} {order.customer} {order.status} {pay(order.payment)} {order.lines.count} {order.lines[0].product} {order.stock["tea"].units} {order.seen[1]}";
                let end = $"{order.place.city} {order.place.floors[2]} {uuid.to_text(order.key)} {date.to_text(order.day)} {bytes.hex(order.data)} {order.small} {order.large} {order.half} {order.exact} {order.paid}";
                return start + " | " + end;
            }

            fn get(id: Id) -> Result<Order, GrpcError> {
                return match id.value {
                    case 1 => ok<Order, GrpcError>(order(1, Payment.Card(Card("42", 3)), some<Order>(order(2, Payment.None, none<Order>())))),
                    case 2 => ok<Order, GrpcError>(order(2, Payment.Cash(-12.50m), none<Order>())),
                    case 3 => ok<Order, GrpcError>(order(3, Payment.State(Status.HTTPLost), none<Order>())),
                    default => err<Order, GrpcError>(grpc.error("NOT_FOUND", $"No order {id.value}."))
                };
            }

            async fn list(id: Id, replies: Channel<Id>, call: GrpcCall) -> Void {
                for value in 0..id.value { await replies.send_async(Id(value), call.cancellation); }
            }

            async fn add(orders: Channel<Order>, call: GrpcCall) -> Page<Order> {
                let items = Vector<Order>();
                var next = await orders.next_async(call.cancellation);
                while next.has_value {
                    items.append(next.value);
                    next = await orders.next_async(call.cancellation);
                }
                return Page<Order>(items, some<Int>(0));
            }

            async fn double(ids: Channel<Id>, replies: Channel<Id>, call: GrpcCall) -> GrpcError? {
                var next = await ids.next_async(call.cancellation);
                while next.has_value {
                    if next.value.value < 0 { return some<GrpcError>(grpc.error("OUT_OF_RANGE", call.method)); }
                    await replies.send_async(Id(next.value.value * 2), call.cancellation);
                    next = await ids.next_async(call.cancellation);
                }
                return none<GrpcError>();
            }

            fn check(call: GrpcCall) -> GrpcError? {
                if grpc.header(call, "X-Key") == "secret" { return none<GrpcError>(); }
                return some<GrpcError>(grpc.error("UNAUTHENTICATED", "Send x-key."));
            }

            async fn allow(call: GrpcCall) -> GrpcError? { return none<GrpcError>(); }

            async fn ask(client: GrpcClient, id: Int, headers: HashMap<Text, Text>) -> Text {
                return match await grpc.call_async<Id, Order>(client, "shop.Orders/Get", Id(id), headers: headers) {
                    case Ok(order) => describe(order),
                    case Err(error) => error.code + " " + error.message
                };
            }

            async fn read_all(stream: GrpcStream<Id, Id>) -> Text {
                var result = "";
                while true {
                    match await stream.next_async() {
                        case Ok(next) {
                            if !next.has_value { return result + "end"; }
                            result = result + $"{next.value.value} ";
                        }
                        case Err(error) { return result + error.code + " " + error.message; }
                    }
                }
                return result;
            }

            async fn main() -> Void {
                let server = grpc.create_server("127.0.0.1", 0);
                let suffix = "!";
                grpc.before(server, check);
                grpc.before_async(server, allow);
                grpc.on_error(server, fn(method: Text, message: Text) -> Void { print("failed " + method); });
                grpc.set_max_message(server, 1048576);
                grpc.health(server);
                grpc.set_health(server, "shop.Orders", true);
                grpc.unary<Id, Order>(server, "shop.Orders/Get", get);
                grpc.unary<Card, Card>(server, "shop.Orders/Mark", fn(card: Card, call: GrpcCall) -> Card { return Card(card.number + suffix, card.months); });
                grpc.unary<Id, Id>(server, "shop.Orders/Fail", fn(id: Id) -> Id { return Id(10 / id.value); });
                grpc.server_stream<Id, Id>(server, "shop.Orders/List", list);
                grpc.client_stream<Order, Page<Order>>(server, "shop.Orders/Add", add);
                grpc.duplex<Id, Id>(server, "shop.Orders/Double", double);
                let client = grpc.connect($"http://127.0.0.1:{grpc.start(server)}");
                let headers = HashMap<Text, Text>();
                print(await ask(client, 1, headers));
                headers.set("X-Key", "secret");
                for id in 1..5 { print(await ask(client, id, headers)); }

                let fail = await grpc.call_async<Id, Id>(client, "shop.Orders/Fail", Id(0), 5000, headers);
                let mark = await grpc.call_async<Card, Card>(client, "shop.Orders/Mark", Card("7", 1), headers: headers, timeout_ms: 5000);
                match fail { case Ok(id) { print("?"); } case Err(error) { print(error.code); } }
                match mark { case Ok(card) { print(card.number); } case Err(error) { print(error.code); } }

                print(await read_all(grpc.read<Id, Id>(client, "shop.Orders/List", Id(4), headers: headers)));
                let doubled = grpc.open<Id, Id>(client, "shop.Orders/Double", 5000, headers);
                print($"{await doubled.send_async(Id(21))} {await doubled.send_async(Id(4))}");
                await doubled.finish_async();
                print(await read_all(doubled));
                let refused = grpc.open<Id, Id>(client, "shop.Orders/Double", headers: headers);
                await refused.send_async(Id(-1));
                print(await read_all(refused));

                let added = grpc.open<Order, Page<Order>>(client, "shop.Orders/Add", headers: headers);
                await added.send_async(order(8, Payment.None, none<Order>()));
                await added.send_async(order(9, Payment.None, none<Order>()));
                await added.finish_async();
                match await added.next_async() {
                    case Ok(page) { print($"{page.value.items.count} {page.value.items[1].id} {page.value.next.value}"); }
                    case Err(error) { print(error.code); }
                }
                added.cancel();
                print(grpc.proto(server, "shop"));
                grpc.close(client);
                grpc.stop(server);
            }
            """);

        const string end = " Nandu InProgress {0} 2 coffee -7 HTTPLost | Lima 300 6f9619ff-8b86-d011-b42d-00c04fc964ff 2026-12-22 726177 4000000000 -5000000000 1.5 0.1 True";
        static string Order(int id, string payment) => id + end.Replace("{0}", payment, StringComparison.Ordinal);
        Assert.Equal(
        [
            "UNAUTHENTICATED Send x-key.",
            Order(1, "card 42 3"), Order(2, "cash -12.50"), Order(3, "state HTTPLost"), "NOT_FOUND No order 4.",
            "failed shop.Orders/Fail", "INTERNAL", "7!", "0 1 2 3 end", "True True", "42 8 end", "OUT_OF_RANGE shop.Orders/Double", "2 9 0",
            .. """
            syntax = "proto3";
            package shop;
            import "google/protobuf/empty.proto";
            service Orders {
              rpc Get(Id) returns (Order);
              rpc Mark(Card) returns (Card);
              rpc Fail(Id) returns (Id);
              rpc List(Id) returns (stream Id);
              rpc Add(stream Order) returns (PageOfOrder);
              rpc Double(stream Id) returns (stream Id);
            }
            message Id {
              int32 value = 1;
            }
            // An order of a customer.
            message Order {
              // Never changes.
              int32 id = 1;
              string customer = 2; // Not blank. At most 5 characters.
              Status status = 3;
              Payment payment = 4;
              repeated Line lines = 5;
              map<string, Line> stock = 6;
              repeated Status seen = 7;
              optional string note = 8; // At most 4 characters.
              optional Order parent = 9;
              Place place = 10;
              string key = 11; // UUID.
              string day = 12; // Date, such as 2026-01-31.
              bytes data = 13;
              uint32 small = 14;
              int64 large = 15;
              float half = 16;
              double exact = 17;
              bool paid = 18;
            }
            message Card {
              string number = 1;
              int32 months = 2;
            }
            message PageOfOrder {
              repeated Order items = 1;
              optional int32 next = 2;
            }
            // Where an order is.
            enum Status {
              STATUS_OPEN = 0;
              STATUS_IN_PROGRESS = 1;
              STATUS_HTTP_LOST = 2 [deprecated = true];
            }
            message Payment {
              oneof value {
                Card card = 1;
                string cash = 2;
                Status state = 3;
                .google.protobuf.Empty none = 4;
              }
            }
            message Line {
              string product = 3;
              int32 units = 1 [deprecated = true];
            }
            message Place {
              string city = 1;
              repeated int32 floors = 2;
            }
            """.ReplaceLineEndings("\n").Split('\n')
        ], lines);
    }

    [Theory]
    [InlineData("grpc.unary<Id>(server, \"shop.Orders/Get\", fn(id: Id) -> Id { return id; });", "VEL3006", "Expected grpc.unary<Request, Response>.")]
    [InlineData("grpc.health<Id>(server);", "VEL3006", "Core module function 'health' does not accept type arguments.")]
    [InlineData("grpc.unary<Id, Id>(server);", "VEL3006", "Core function 'grpc.unary' needs the name of the method as its second argument.")]
    [InlineData("grpc.unary<Id, Id>(server, \"shop.Orders/Get\");", "VEL3006", "Core function 'unary' expects 3 argument(s), but received 2.")]
    [InlineData("grpc.unary<Id, Int>(server, \"shop.Orders/Get\", fn(id: Id) -> Int { return 1; });", "VEL3052", "A gRPC message must be a record, not 'Int'.")]
    [InlineData("grpc.unary<Id, Id>(server, \"Get\", fn(id: Id) -> Id { return id; });", "VEL3052", "The method must be a literal text such as \"shop.Orders/Get\".")]
    [InlineData("grpc.unary<Id, Id>(server, name, fn(id: Id) -> Id { return id; });", "VEL3052", "The method must be a literal text such as \"shop.Orders/Get\".")]
    [InlineData("grpc.unary<Id, Id>(server, \"shop.Orders/Get\", fn(id: Id) -> Text { return \"\"; });", "VEL3002", "The handler of 'grpc.unary' must be fn(Id) -> Id, but received 'Fn<Id, Text>'.")]
    [InlineData("grpc.unary<Id, Id>(server, \"shop.Orders/Get\", fn(id: Id) -> Result<Id, Text> { return ok<Id, Text>(id); });", "VEL3002", "The handler of 'grpc.unary' must be fn(Id) -> Id, but received 'Fn<Id, Result<Id, Text>>'.")]
    [InlineData("grpc.server_stream<Id, Id>(server, \"shop.Orders/List\", fn(id: Id, replies: Channel<Id>) -> Void { });", "VEL3002", "The handler of 'grpc.server_stream' must be fn(Id, Channel<Id>) -> Future<Void>, but received 'Fn<Id, Channel<Id>, Unit>'.")]
    [InlineData("grpc.unary<Lists, Id>(server, \"shop.Orders/Get\", fn(value: Lists) -> Id { return Id(1); });", "VEL3052", "Protobuf cannot repeat, name, or leave out a 'List<Int>' inside another value.")]
    [InlineData("grpc.unary<Prices, Id>(server, \"shop.Orders/Get\", fn(value: Prices) -> Id { return Id(1); });", "VEL3052", "The key of a map cannot be 'Decimal' in Protobuf.")]
    [InlineData("grpc.unary<Callback, Id>(server, \"shop.Orders/Get\", fn(value: Callback) -> Id { return Id(1); });", "VEL3052", "Protobuf has no type for 'Channel<Int>'.")]
    [InlineData("grpc.unary<Endless, Id>(server, \"shop.Orders/Get\", fn(value: Endless) -> Id { return Id(1); });", "VEL3052", "No value of 'Endless' can be written, because it always contains another one.")]
    [InlineData("grpc.unary<Secret, Id>(server, \"shop.Orders/Get\", fn(value: Secret) -> Id { return Id(1); });", "VEL3045", "A public data contract cannot expose 'Secret.password'.")]
    [InlineData("grpc.unary<Some, Id>(server, \"shop.Orders/Get\", fn(value: Some) -> Id { return Id(1); });", "VEL3052", "Only some fields of 'Some' have @number.")]
    [InlineData("grpc.unary<Twice, Id>(server, \"shop.Orders/Get\", fn(value: Twice) -> Id { return Id(1); });", "VEL3052", "Two fields of 'Twice' have the number 2.")]
    [InlineData("grpc.unary<Year, Id>(server, \"shop.Orders/Get\", fn(value: Year) -> Id { return Id(1); });", "VEL3052", "'año' is not a valid name in Protobuf.")]
    [InlineData("grpc.unary<Shapes, Id>(server, \"shop.Orders/Get\", fn(value: Shapes) -> Id { return Id(1); });", "VEL3052", "The variant 'Shape.Box' has more than one value.")]
    [InlineData("grpc.unary<Words, Id>(server, \"shop.Orders/Get\", fn(value: Words) -> Id { return Id(1); });", "VEL3052", "Two names become 'WORD_BIG_ONE' in Protobuf.")]
    [InlineData("grpc.unary<Mixed, Id>(server, \"shop.Orders/Get\", fn(value: Mixed) -> Id { return Id(1); });", "VEL3052", "Two names become 'WORLD_BIG_OPEN' in Protobuf.")]
    [InlineData("grpc.unary<Digits, Id>(server, \"shop.Orders/Get\", fn(value: Digits) -> Id { return Id(1); });", "VEL3052", "Two names become 'big1' in Protobuf.")]
    [InlineData("grpc.unary<Loud, Id>(server, \"shop.Orders/Get\", fn(value: Loud) -> Id { return Id(1); });", "VEL3052", "The gRPC messages already have a type or a value named 'TONE_HIGH'.")]
    [InlineData("grpc.unary<Similar, Id>(server, \"shop.Orders/Get\", fn(value: Similar) -> Id { return Id(1); });", "VEL3052", "Two names become 'userId' in Protobuf.")]
    [InlineData("grpc.unary<Growing<Int>, Id>(server, \"shop.Orders/Get\", fn(value: Growing<Int>) -> Id { return Id(1); });", "VEL3052", "The generic type 'Growing' contains itself with a larger type each time, so its messages never end.")]
    [InlineData("grpc.unary<Id, Id>(server, \"shop.Id/Get\", fn(id: Id) -> Id { return id; });", "VEL3052", "The service 'Id' has the same name as a message.")]
    [InlineData("grpc.error(\"MISSING\", \"\");", "VEL3052", "'MISSING' is not an error code of gRPC.")]
    [InlineData("grpc.connect(\"\").send();", "VEL3009", "Type 'GrpcClient' does not contain method 'send'.")]
    public void InvalidMethodsReportOneProblem(string statement, string code, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(Types + $$"""
            record Lists { values: List<List<Int>>; }
            record Prices { values: HashMap<Decimal, Int>; }
            record Callback { values: Channel<Int>; }
            record Endless { inner: Endless2; }
            record Endless2 { back: Endless; }
            record Secret { private password: Text; }
            record Some { @number(2) a: Int; b: Int; }
            record Twice { @number(2) a: Int; @number(2) b: Int; }
            record Year { año: Int; }
            enum Shape { Box(width: Int, height: Int), Empty }
            record Shapes { shape: Shape; }
            enum Word { BigOne, bigOne }
            record Words { word: Word; }
            enum World { BigOpen }
            enum WorldBig { Open }
            record Mixed { one: World; two: WorldBig; }
            enum Digit { Big1, Big_1 }
            record Digits { digit: Digit; }
            enum Tone { High }
            record TONE_HIGH { value: Int; }
            record Loud { tone: Tone; other: TONE_HIGH; }
            record Similar { userId: Int; user_id: Int; }
            record Growing<T> { value: T; next: Growing<Page<T>>?; }
            fn main() -> Void {
                let server = grpc.create_server("127.0.0.1", 0);
                let name = "shop.Orders/Get";
                {{statement}}
            }
            """, "invalid.vela"));

        var error = Assert.Single(compilation.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal((code, message), (error.Code, error.Message));
    }

    [Theory]
    [InlineData("record Bad { @number(0) id: Int; }")]
    [InlineData("record Bad { @number(19500) id: Int; }")]
    [InlineData("record Bad { @number(536870912) id: Int; }")]
    [InlineData("record Bad { @number(\"1\") id: Int; }")]
    public void InvalidNumbersAreReported(string declaration)
    {
        var error = Assert.Single(VelaCompiler.Compile(new SourceText(declaration + " fn main() -> Void { }", "number.vela")).Diagnostics);
        Assert.Equal(("VEL3026", "@number requires an integer literal from 1 to 536870911, except from 19000 to 19999."), (error.Code, error.Message));
    }

    [Theory]
    [InlineData("GrpcError", "vela.core.grpc")]
    [InlineData("GrpcStream<Int, Int>", "vela.core.grpc")]
    [InlineData("HttpServer", "vela.core.http")]
    [InlineData("SqliteDatabase", "vela.core.sqlite")]
    public void ATypeNeedsItsModule(string type, string module)
    {
        var error = Assert.Single(VelaCompiler.Compile(new SourceText($"fn use(value: {type}) -> Void {{ }} fn main() -> Void {{ }}", "module.vela")).Diagnostics);
        Assert.Equal(("VEL3001", $"The type '{type.Split('<')[0]}' belongs to '{module}', which the program does not include."), (error.Code, error.Message));
    }

    [Fact]
    public void AnEndlessGenericTypeIsReportedEvenIfItsFieldIsRequired()
    {
        var error = Assert.Single(VelaCompiler.Compile(new SourceText(Types + """
            record Growing<T> { value: T; next: Growing<Page<T>>; }
            fn main() -> Void {
                grpc.unary<Growing<Int>, Id>(grpc.create_server("127.0.0.1", 0), "shop.Orders/Get", fn(value: Growing<Int>) -> Id { return Id(1); });
            }
            """, "endless.vela")).Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("VEL3052", "No value of 'Growing<Int>' can be written, because it always contains another one."), (error.Code, error.Message));
    }

    [Fact]
    public void TheMapOfAMessageHashesItsKeysWithASecret()
    {
        var source = VelaCompiler.Compile(new SourceText("""
            include vela.core.grpc as grpc;
            record Stock { units: HashMap<Long, Int>; }
            fn main() -> Void {
                grpc.unary<Stock, Stock>(grpc.create_server("127.0.0.1", 0), "shop.Orders/Get", fn(stock: Stock) -> Stock { return stock; });
            }
            """, "map.vela")).GeneratedSource;
        Assert.Contains("VelaHashMap.ForInput<long, int>()", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheGroupOfTheVariantsHasAFreeName()
    {
        var lines = await RunAsync("""
            include vela.core.grpc as grpc;
            enum Choice { Value(value: Int), ValueCase(value: Text), Nothing }
            record Id { choice: Choice; }
            fn main() -> Void {
                let server = grpc.create_server("127.0.0.1", 0);
                grpc.unary<Id, Id>(server, "shop.google.Orders/Get", fn(id: Id) -> Id { return id; });
                print(grpc.proto(server, "shop.google"));
            }
            """);
        Assert.Contains("  oneof value_case_case {", lines);

        // Without the first point, this would be the package shop.google.
        Assert.Contains("    .google.protobuf.Empty nothing = 3;", lines);
        Assert.Contains("import \"google/protobuf/empty.proto\";", lines);
    }

    [Fact]
    public async Task AnyArgumentOfACoreFunctionCanBeAwaited()
    {
        var lines = await RunAsync("""
            include vela.core.di as di;
            include vela.core.graphql as gql;
            include vela.core.grpc as grpc;
            include vela.core.http as http;
            include vela.core.text as text;
            record Id { value: Int; }
            async fn later<T>(value: T) -> T { return value; }
            fn hello() -> Text { return "hello"; }
            async fn main() -> Void {
                let server = grpc.create_server("127.0.0.1", 0);
                grpc.health(await later<GrpcServer>(server));
                grpc.unary<Id, Id>(await later<GrpcServer>(server), "shop.Orders/Get", fn(id: Id) -> Id { return Id(id.value + 1); });
                grpc.set_max_message(await later<GrpcServer>(server), await later<Int>(4096));
                let port = grpc.start(await later<GrpcServer>(server));
                let client = grpc.connect($"http://127.0.0.1:{port}");
                match await grpc.call_async<Id, Id>(await later<GrpcClient>(client), "shop.Orders/Get", Id(await later<Int>(4))) {
                    case Ok(id) { print($"{id.value}"); }
                    case Err(error) { print(error.message); }
                }
                grpc.close(await later<GrpcClient>(client));
                grpc.stop(await later<GrpcServer>(server));

                let web = http.create_server("127.0.0.1", 0);
                http.get(await later<HttpServer>(web), "/", hello);

                let schema = gql.create_schema();
                gql.query<Text>(await later<GraphqlSchema>(schema), "hello", hello);
                print(text.to_upper_invariant(await later<Text>("text")));
                print(gql.sdl(await later<GraphqlSchema>(schema)));
            }
            """);
        Assert.Equal(["5", "TEXT"], lines[..2]);
        Assert.Contains("type Query {", lines);
    }

    private static Task<string[]> RunAsync(string program) =>
        LanguageFeatureTests.RunAsync(VelaCompiler.Compile(new SourceText(program, "grpc.vela")));
}
