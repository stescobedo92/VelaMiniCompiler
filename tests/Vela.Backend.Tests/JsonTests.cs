using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>The code that the compiler writes to read and write JSON.</summary>
public sealed class JsonTests
{
    private const string Types = """
        include vela.core.json as json;
        enum Status { Active, Closed }
        record Address { street: Text; zip: Text?; }
        record Page<T> { items: List<T>; next: Int?; }
        record Tree { name: Text; children: List<Tree>; }
        record Customer {
            id: Int;
            @required
            @max_length(10)
            name: Text;
            email: Text?;
            status: Status;
            address: Address?;
            scores: HashMap<Text, Int>;
            history: List<Status>;
        }

        """;

    [Fact]
    public void ARecordHasOptionalFieldsEnumsAndMaps() => AssertLines("""
        fn main() -> Void {
            let scores = HashMap<Text, Int>();
            scores.set("math", 9);
            let customer = Customer(1, "Ana", some<Text>("a@b.c"), Status.Closed, some<Address>(Address("Main", none<Text>())), scores, [Status.Active]);
            let text = json.serialize(customer);
            print(text);
            print(json.serialize(json.deserialize<Customer>(text).value) == text);
            let short = json.deserialize<Customer>("{\"history\":[],\"scores\":{},\"status\":\"Active\",\"name\":\"Eva\",\"id\":2}").value;
            print($"{short.name} {short.email.has_value} {short.address.has_value}");
            print(json.serialize(scores));
        }
        """,
        """{"id":1,"name":"Ana","email":"a@b.c","status":"Closed","address":{"street":"Main","zip":null},"scores":{"math":9},"history":["Active"]}""",
        "True",
        "Eva False False",
        """{"math":9}""");

    [Fact]
    public void AGenericRecordAndARecordInsideItselfAreWritten() => AssertLines("""
        fn main() -> Void {
            print(json.serialize(Page<Address>([Address("A", some<Text>("1"))], none<Int>())));
            print(json.serialize(Page<Int>([1, 2], some<Int>(3))));
            let tree = json.deserialize<Tree>("{\"name\":\"a\",\"children\":[{\"name\":\"b\",\"children\":[]}]}").value;
            print(tree.children[0].name);
            print(json.serialize(tree));
        }
        """,
        """{"items":[{"street":"A","zip":"1"}],"next":null}""",
        """{"items":[1,2],"next":3}""",
        "b",
        """{"name":"a","children":[{"name":"b","children":[]}]}""");

    [Fact]
    public void AProblemHasItsPlace() => AssertLines("""
        fn show(fields: Text) -> Void {
            match json.read<Customer>("{\"id\":1," + fields + "}") {
                case Ok(value) { print("read " + value.name); }
                case Err(problem) { print(problem); }
            }
        }
        fn main() -> Void {
            let rest = "\"scores\":{},\"history\":[]";
            show("\"name\":\"Ana\",\"status\":\"Active\"," + rest);
            show("\"name\":\"Ana\",\"status\":\"active\"," + rest);
            show("\"name\":\" \",\"status\":\"Active\"," + rest);
            show("\"name\":\"Ana Maria Lopez\",\"status\":\"Active\"," + rest);
            show("\"scores\":{\"a\":1,\"b\":\"x\"}");
            show("\"history\":[\"Active\",7]");
            show("\"address\":{\"street\":7}");
            show("\"address\":{}");
            show("\"id\":2");
            show("\"other\":2");
            show("\"name\":\"Ana\"");
        }
        """,
        "read Ana",
        "status: expected one of Active, Closed",
        "name: it must not be empty",
        "name: it must have at most 10 characters",
        "scores.b: expected an Int",
        "history[1]: expected one of Active, Closed",
        "address.street: expected a Text",
        "address.street: the field is missing",
        "id: the field appears twice",
        "unknown field 'other'",
        "status: the field is missing");

    [Fact]
    public void APartialReadIgnoresOnlyTheFieldsThatTheRecordDoesNotHave() => AssertLines("""
        fn main() -> Void {
            print(json.read_partial<Address>("{\"other\":{\"x\":[1,{}]},\"street\":\"A\",\"more\":null}"));
            print(json.read_partial<Page<Address>>("{\"items\":[{\"street\":\"A\",\"x\":1}]}").is_ok);
            print(json.read_partial<Address>("{\"other\":1}"));
            print(json.read_partial<Address>("{\"street\":1}"));
        }
        """,
        "Ok(Address { street = A, zip = None })",
        "True",
        "Err(street: the field is missing)",
        "Err(street: expected a Text)");

    [Fact]
    public void ARecordWithManyFieldsKnowsWhichOnesAreMissing()
    {
        // The fields that were read are the bits of a number, which has 64.
        var fields = string.Join(' ', Enumerable.Range(0, 70).Select(static index => $"f{index}: Int;"));
        string Json(int skipped) => "{" + string.Join(',', Enumerable.Range(0, 70).Where(index => index != skipped).Select(static index => $"\\\"f{index}\\\":{index}")) + "}";
        AssertLines($$"""
            record Wide { {{fields}} }
            fn main() -> Void {
                print(json.read<Wide>("{{Json(-1)}}").is_ok);
                print(json.read<Wide>("{{Json(0)}}"));
                print(json.read<Wide>("{{Json(64)}}"));
                print(json.read<Wide>("{{Json(69)}}"));
            }
            """,
            "True", "Err(f0: the field is missing)", "Err(f64: the field is missing)", "Err(f69: the field is missing)");
    }

    [Fact]
    public void TooManyLevelsAreAFailureOfVela() => AssertLines("""
        fn main() -> Void {
            var tree = Tree("x", []);
            var text = "{\"name\":\"x\",\"children\":[]}";
            for level in 0..40 {
                tree = Tree("x", [tree]);
                text = "{\"name\":\"x\",\"children\":[" + text + "]}";
            }
            print(json.deserialize<Tree>(text).has_value);
            try {
                print(json.serialize(tree));
            }
            catch VelaFormatException error {
                print("too many levels");
            }
        }
        """,
        "False", "too many levels");

    [Fact]
    public void NamesOfTheProgramDoNotCollideWithTheGeneratedCode() => AssertLines("""
        enum Names { Read, Write }
        record Input { value: Int; reader: Text; writer: Names; index: Int; next: Int?; names: List<Names>; input: Bool; class_: Int; }
        fn main() -> Void {
            let text = json.serialize(Input(1, "r", Names.Write, 2, none<Int>(), [Names.Read], true, 3));
            print(text);
            print(json.serialize(json.deserialize<Input>(text).value) == text);
        }
        """,
        """{"value":1,"reader":"r","writer":"Write","index":2,"next":null,"names":["Read"],"input":true,"class_":3}""",
        "True");

    [Theory]
    [InlineData("print(json.serialize(Shape.Circle(1.0)));", "Expected a record, a list or a map, received Shape.")]
    [InlineData("print(json.serialize([Shape.Circle(1.0)]));", "JSON cannot have a value of type Shape.")]
    [InlineData("let map = HashMap<Int, Int>(); print(json.serialize(map));", "JSON cannot have a value of type HashMap<Int, Int>.")]
    [InlineData("json.read<Hidden>(\"{}\");", "A public data contract cannot expose 'Hidden.password'.")]
    [InlineData("json.read(\"{}\");", "Expected json.read<Type>(text).")]
    [InlineData("print(json.is_valid<Int>(\"{}\"));", "does not accept type arguments")]
    public void ATypeWithoutJsonIsRefused(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($$"""
            {{Types}}
            enum Shape { Circle(radius: Double), Empty }
            record Hidden { private password: Text; }
            fn main() -> Void { {{statement}} }
            """, "program.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void TheSchemaOfARouteSaysWhatIsOptional()
    {
        var code = Compile("""
            include vela.core.http as http;
            fn describe(server: HttpServer) -> Void { http.contract<Customer>(server, "GET", "/customer", 200); }
            fn main() -> Void { }
            """).Replace("\\\"", "\"", StringComparison.Ordinal);

        Assert.Contains("\"email\":{\"type\":\"string\",\"nullable\":true}", code, StringComparison.Ordinal);
        Assert.Contains("\"status\":{\"type\":\"string\",\"enum\":[\"Active\",\"Closed\"]}", code, StringComparison.Ordinal);
        Assert.Contains("\"scores\":{\"type\":\"object\",\"additionalProperties\":{\"type\":\"integer\",\"format\":\"int32\"}}", code, StringComparison.Ordinal);
        Assert.Contains("\"required\":[\"id\",\"name\",\"status\",\"scores\",\"history\"]", code, StringComparison.Ordinal);
        Assert.Contains("\"required\":[\"street\"]", code, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCodeOfATypeIsWrittenOnce()
    {
        var code = Compile("""
            fn first(value: Customer) -> Text { return json.serialize(value); }
            fn second(text: Text) -> Bool { return json.deserialize<List<Customer>>(text).has_value; }
            fn main() -> Void { }
            """);

        Assert.Equal(2, code.Split("struct __VelaJson_Customer ").Length);
        Assert.DoesNotContain("JsonSerializerContext", code, StringComparison.Ordinal);
    }

    private static string Compile(string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText(Types + code, "program.vela"));
        Assert.False(compilation.HasErrors, string.Join('\n', compilation.Diagnostics.Select(static item => item.Message)));
        return compilation.GeneratedSource!;
    }

    private static void AssertLines(string code, params string[] lines) =>
        Assert.Equal(lines, GeneratedProgram.RunBothWays(Types + code).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
}
