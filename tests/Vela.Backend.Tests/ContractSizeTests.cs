using System.Globalization;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A short program can use many types with many fields, so the code that reads and writes them has a limit.</summary>
public sealed class ContractSizeTests
{
    private const string Modules = """
        include vela.core.graphql as gql;
        include vela.core.grpc as grpc;
        include vela.core.http as http;
        include vela.core.json as json;
        include vela.core.parallel as parallel;
        include vela.core.sqlite as sqlite;
        include vela.core.yaml as yaml;
        record Pair<A, B> { a: A; b: B; }

        """;

    /// <summary>Each use reads or writes a value of the type <c>Root&lt;Int&gt;</c>.</summary>
    public static TheoryData<string> Uses =>
    [
        "fn use(value: Root<Int>) -> Void { print(json.serialize(value)); }",
        "fn use(text: Text) -> Void { let _value = json.deserialize<Root<Int>>(text); }",
        "fn use(schema: GraphqlSchema, find: Fn<(), Root<Int>>) -> Void { gql.query<Root<Int>>(schema, \"find\", find); }",
        "fn use(schema: GraphqlSchema, save: Fn<(Root<Int>), Int>) -> Void { gql.query<Root<Int>, Int>(schema, \"save\", save); }",
        "fn use(server: GrpcServer, find: Fn<(Root<Int>), Root<Int>>) -> Void { grpc.unary<Root<Int>, Root<Int>>(server, \"shop.Orders/Get\", find); }"
    ];

    [Theory]
    [MemberData(nameof(Uses))]
    [InlineData("fn use(text: Text) -> Void { let _value = yaml.deserialize<Root<Int>>(text); }")]
    [InlineData("fn use(server: HttpServer) -> Void { http.contract<Root<Int>>(server, \"GET\", \"/\", 200); }")]
    [InlineData("fn use(texts: List<Text>) -> Int { var total = 0; for i in 0..texts.count { if yaml.deserialize<Root<Int>>(texts[i]).value == i { total += 1; } } return total; }")]
    public void AFieldWithALargerTypeEachTimeIsAnError(string use)
    {
        // The name of the type has twelve times as many characters each time.
        var errors = Errors($"record Many<A, B, C, D, E, F, G, H, I, J, K, L> {{ value: A; }} record Root<T> {{ value: Int; next: Root<Many<T, T, T, T, T, T, T, T, T, T, T, T>>?; }} {use}");

        Assert.Contains("VEL3055", errors);
        Assert.InRange(errors.Length, 1, 2);
    }

    [Theory]
    [MemberData(nameof(Uses))]
    public void TheTypesInsideAnotherOneHaveALimit(string use)
    {
        // Each record has 20 fields, and the type of each field is a new one.
        Assert.Empty(Errors(Nested(levels: 2, "?") + use));
        Assert.Equal(["VEL3055"], Errors(Nested(levels: 6, "?") + use));
        Assert.Equal(["VEL3055"], Errors(Nested(levels: 6, "") + use));
    }

    [Theory]
    [MemberData(nameof(Uses))]
    public void ATypeThatContainsManyLargerOnesHasFewErrors(string use) =>
        Assert.InRange(Errors(Nested(levels: 0, "?", "record Root<T> { value: Int; FIELDS }") + use).Length, 1, 4);

    /// <summary>The arguments of each type are the ones of another one in a different order, which gives thousands of types with many fields.</summary>
    [Theory]
    [MemberData(nameof(Uses))]
    public void TheFieldsOfTheTypesHaveALimit(string use)
    {
        foreach (var optional in new[] { string.Empty, "?" })
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var errors = Errors($"{Permuted(fields: 400, optional)} record Root<T> {{ value: T; first: {FirstPermuted}; }} {use}");
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 1024 * 1024, 1024L * 1024 * 1024);
            Assert.InRange(errors.Length, 1, 3);
            Assert.Equal("VEL3055", errors[^1]);
        }
    }

    /// <summary>The compiler writes the types of the fields after the one that has them, but in the order of the source.</summary>
    [Theory]
    [InlineData("fn use(schema: GraphqlSchema, find: Fn<(), Root>) -> Void { gql.query<Root>(schema, \"find\", find); }")]
    [InlineData("fn use(schema: GraphqlSchema, save: Fn<(Root), Int>) -> Void { gql.query<Root, Int>(schema, \"save\", save); }")]
    [InlineData("fn use(server: GrpcServer, find: Fn<(Root), Root>) -> Void { grpc.unary<Root, Root>(server, \"shop.Orders/Get\", find); }")]
    public void TheErrorsOfTheFieldsAreInOrder(string use)
    {
        var records = string.Join(' ', Enumerable.Range(0, 4).Select(static index => $"record Part{index} {{ inner: Inner{index}; wrong: Fn<(), Int>; }} record Inner{index} {{ wrong: Fn<(), Int>; }}"));
        var fields = string.Join(' ', Enumerable.Range(0, 4).Select(static index => $"part{index}: Part{index};"));
        var diagnostics = VelaCompiler.Compile(new SourceText($"{Modules} {records} record Root {{ {fields} }} {use} fn main() -> Void {{ }}", "program.vela")).Diagnostics;

        Assert.Equal(8, diagnostics.Count);
        Assert.Equal(diagnostics.OrderBy(static item => item.Span.Start), diagnostics);
    }

    /// <summary>Each type of the chain needs the next one, and the compiler looks once for one that always contains itself.</summary>
    [Theory]
    [InlineData("fn use(schema: GraphqlSchema, find: Fn<(), Link0>) -> Void { gql.query<Link0>(schema, \"find\", find); }")]
    [InlineData("fn use(schema: GraphqlSchema, save: Fn<(Link0), Int>) -> Void { gql.query<Link0, Int>(schema, \"save\", save); }")]
    [InlineData("fn use(server: GrpcServer, find: Fn<(Link0), Link0>) -> Void { grpc.unary<Link0, Link0>(server, \"shop.Orders/Get\", find); }")]
    public void ATypeCanStartALongChain(string use)
    {
        Assert.Empty(Errors(Chain("") + use));
        Assert.Empty(Errors(Chain("?") + use));

        static string Chain(string optional) =>
            string.Join(' ', Enumerable.Range(0, 5000).Select(index => $"record Link{index} {{ value: Int; next: Link{index + 1}{optional}; }}")) + " record Link5000 { value: Int; } ";
    }

    /// <summary>The search for a type that always contains itself starts again from each type that leads to it.</summary>
    [Theory]
    [InlineData("fn use(schema: GraphqlSchema, save: Fn<(Link0), Int>) -> Void { gql.query<Link0, Int>(schema, \"save\", save); }")]
    [InlineData("fn use(server: GrpcServer, find: Fn<(Link0), Link0>) -> Void { grpc.unary<Link0, Link0>(server, \"shop.Orders/Get\", find); }")]
    public void ALongChainThatLeadsToATypeWithItselfHasALimit(string use)
    {
        var chain = string.Join(' ', Enumerable.Range(0, 5000).Select(static index => $"record Link{index} {{ value: Int; next: Link{index + 1}; }}"));

        Assert.Equal(["VEL3055"], Errors($"{chain} record Link5000 {{ value: Int; next: Link5000; }} {use}"));
    }

    /// <summary>Each field with an enum has all its members in the contract, and one type can have many of them.</summary>
    [Fact]
    public void AContractWithManyEnumsHasALimit()
    {
        const string Use = "fn use(server: HttpServer) -> Void { http.contract<Wide>(server, \"GET\", \"/\", 200); }";
        Assert.Empty(Errors(Program(100) + Use));
        Assert.Equal(["VEL3055"], Errors(Program(4000) + Use));

        static string Program(int members) =>
            $"enum Kind {{ {string.Join(", ", Enumerable.Range(0, members).Select(static index => $"Member{index}"))} }} record Row {{ {Fields("Kind")} }} record Wide {{ {Fields("Row")} }} ";

        static string Fields(string type) => string.Join(' ', Enumerable.Range(0, 40).Select(index => $"field{index}: {type};"));
    }

    [Fact]
    public void AFieldThatAPatternReadsHasALimit()
    {
        var type = "T";
        for (var level = 0; level < 4; level++)
        {
            type = $"({string.Join(", ", Enumerable.Repeat(type, 8))})";
        }

        Assert.Equal(["VEL3055"], Errors($"record Large<T> {{ value: {type}?; }} fn use(large: Large<Int>) -> Void {{ let Large {{ value }} = large; }}"));
    }

    [Theory]
    [InlineData("let _value# = yaml.deserialize<Wide>(text);", 100)]
    [InlineData("http.contract<Wide>(server, \"GET\", \"/#\", 200);", 100)]
    [InlineData("let _value# = sqlite.query_many<Row>(database, \"select 1\", row);", 100)]
    [InlineData("print(sqlite.matches_table<Row>(database));", 100)]
    [InlineData("print(json.serialize(lists));", 1000)]
    public void TheCallsThatReadAndWriteTypesHaveALimit(string call, int calls)
    {
        var lists = $"{string.Concat(Enumerable.Repeat("List<", 30))}Int{new string('>', 30)}";
        var program = $$"""
            record Wide { {{Fields("Middle")}} }
            record Middle { {{Fields("Small")}} }
            record Small { {{string.Join(' ', Enumerable.Range(0, 4).Select(static index => $"field{index}: Int;"))}} }
            @table("rows") record Row { {{string.Join(' ', Enumerable.Range(0, 1000).Select(static index => $"field{index}: Int;"))}} }
            fn use(text: Text, server: HttpServer, database: SqliteDatabase, row: Row, lists: {{lists}}) -> Void { CALLS }
            """;

        Assert.Empty(Errors(Program(10)));
        Assert.Equal(["VEL3055"], Errors(Program(calls * 10)));

        string Program(int count) => program.Replace(
            "CALLS",
            string.Concat(Enumerable.Range(0, count).Select(index => call.Replace("#", index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))),
            StringComparison.Ordinal);

        static string Fields(string type) => string.Join(' ', Enumerable.Range(0, 18).Select(index => $"field{index}: {type};"));
    }

    /// <summary>Two types with long names have the same short name in the messages, but they are not the same type.</summary>
    [Theory]
    [InlineData("fn use(text: Text) -> Void { let _value = yaml.deserialize<TYPE>(text); }")]
    [InlineData("fn use(server: HttpServer) -> Void { http.contract<TYPE>(server, \"GET\", \"/\", 200); }")]
    public void ALongTypeInsideAnotherOneIsNotRecursive(string use)
    {
        var name = new string('N', 600);

        Assert.Empty(Errors($"record {name} {{ value: Int; }} record Box<T> {{ value: T; }} {use.Replace("TYPE", $"Box<Pair<Box<{name}>, Int>>", StringComparison.Ordinal)}"));
    }

    /// <summary>The compiler looks for values that can change in the fields of every value that a parallel loop shares.</summary>
    [Theory]
    [InlineData("record Root<T> { value: Int; next: Root<Pair<T, T>>?; }")]
    [InlineData("record Root<T> { value: Int; next: Root<(T, Int)>?; }")]
    [InlineData(null)]
    public void ParallelLoopsCanShareATypeThatContainsLargerOnes(string? declaration)
    {
        var loops = string.Join('\n', Enumerable.Range(0, 40).Select(static index =>
            $"fn use{index}(root: Root<Int>, result: Array<Int>) -> Void {{ parallel.for_each(0..result.length, fn(index: Int) -> Void {{ let shared = root; result[index] = shared.value; }}); }}"));

        Assert.Empty(Errors($"{declaration ?? Nested(levels: 6, "?")}\n{loops}"));
    }

    /// <summary>Each search for a type in a set reads all its name, and the fields of a short record can have very long ones.</summary>
    [Theory]
    [InlineData(500, 8, false)]
    [InlineData(200, 64, true)]
    public void TheLongTypesThatParallelLoopsShareNeedMoreOfTheLimit(int parts, int values, bool isError)
    {
        string[] types = ["Bool", "Text", "Int", "Long", "Double", "Float", "Date", "Uuid"];
        var arguments = types.SelectMany(first => types.Select(second => $"Root<{first}, {second}>?")).Take(values).ToArray();
        var parameters = string.Join(", ", arguments.Select(static (type, index) => $"value{index}: {type}"));
        var names = string.Concat(Enumerable.Range(0, values).Select(static index => $"let copy{index} = value{index}; "));

        var errors = Errors($"record Root<T, U> {{ first: Root<U, (T, U)>?; second: Root<(U, T), T>?; third: Fn<({string.Join(", ", Enumerable.Repeat("T", parts))}), T>?; }} fn use({parameters}) -> Void {{ parallel.for_each(0..4, fn(index: Int) -> Void {{ {names}}}); }}");
        Assert.Equal(isError ? ["VEL3055"] : [], errors);
    }

    /// <summary>The compiler does not need to follow the types of a record until their names are too long to know that they do not end.</summary>
    [Fact]
    public void ManyTypesOfParallelLoopsCanContainLargerOnes()
    {
        const int Types = 100;
        var marks = string.Concat(Enumerable.Range(0, Types).Select(static index => $"record Mark{index} {{ value: Int; }} "));
        var parameters = string.Join(", ", Enumerable.Range(0, Types).Select(static index => $"value{index}: Root<Mark{index}>"));
        var names = string.Concat(Enumerable.Range(0, Types).Select(static index => $"let copy{index} = value{index}; "));

        Assert.Empty(Errors($"{marks}record Root<T> {{ value: Int; next: Root<(T, Int)>?; }} fn use({parameters}) -> Void {{ parallel.for_each(0..4, fn(index: Int) -> Void {{ {names}}}); }}"));
    }

    /// <summary>Each value that a parallel loop shares starts another search in the same types.</summary>
    [Fact]
    public void TheTypesThatAParallelLoopSharesHaveALimit()
    {
        const int Values = 60;
        var parameters = string.Join(", ", Enumerable.Range(0, Values).Select(static index => $"value{index}: Box<{Permutation(index * 331, static item => $"Mark{item}")}>"));
        var names = string.Join(' ', Enumerable.Range(0, Values).Select(static index => $"let shared{index} = value{index};"));
        var start = string.Join(", ", Enumerable.Range(0, 8).Select(static index => $"(T{index}, T{index})"));

        // The answer about the types is not complete, so there is no error about the array that the loop writes.
        var before = GC.GetAllocatedBytesForCurrentThread();
        var errors = Errors($"{Permuted(fields: 400, "?")} record Box<{TypeParameters}> {{ value: Int; first: Permuted<{start}>?; }} fn use(result: Array<Box<{Permutation(0, static item => $"Mark{item}")}>>, {parameters}) -> Void {{ parallel.for_each(0..result.length, fn(index: Int) -> Void {{ {names} result[index] = shared0; }}); }}");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 1024 * 1024, 1024L * 1024 * 1024);
        Assert.Equal(["VEL3055"], errors);
    }

    /// <summary>A program can use a record with many fields in many places, because the compiler remembers the answer about its type.</summary>
    [Theory]
    [InlineData("Int")]
    [InlineData("List<Int>")]
    public void ManyParallelLoopsCanReadALargeRecord(string first)
    {
        var fields = string.Join(' ', Enumerable.Range(0, 400).Select(static index => $"field{index}: Int;"));
        var loops = string.Join(' ', Enumerable.Range(0, 50).Select(static index =>
            $"fn use{index}(item: Wide, result: Array<Int>) -> Void {{ {Loop(string.Concat(Enumerable.Range(0, 30).Select(static copy => $"let copy{copy} = item; total += copy{copy}.last; ")), "total")} }}"));

        // Only a value that cannot change can be in several elements of the array.
        Assert.Empty(Errors($"record Wide {{ first: {first}; {fields} last: Int; }} {loops} record Small {{ value: Int; }} fn last(item: Small, result: Array<Small>) -> Void {{ {Loop("let copy = item;", "copy")} }}"));

        static string Loop(string statements, string value) =>
            $"parallel.for_each(0..result.length, fn(index: Int) -> Void {{ var total = index; {statements} result[index] = {value}; }});";
    }

    /// <summary>The answer about a record inside a type that can change is also the answer for the next types.</summary>
    [Fact]
    public void ManyTypesOfParallelLoopsCanContainTheSameLargeRecord()
    {
        const int Types = 50;
        var parts = string.Concat(Enumerable.Range(0, 180).Select(static part =>
            $"record Part{part} {{ {string.Concat(Enumerable.Range(0, 30).Select(static index => $"f{index}: Int; "))}}} "));
        var app = $"enum App {{ Names(names: List<Text>), {string.Join(", ", Enumerable.Range(0, 180).Select(static part => $"Case{part}(part: Part{part}, {string.Join(", ", Enumerable.Range(0, 16).Select(static index => $"n{index}: Int"))})"))} }} ";
        var uses = string.Concat(Enumerable.Range(0, Types).Select(static index =>
            $"record Request{index} {{ id: Int; app: App; }} fn use{index}(request: Request{index}, result: Array<Int>) -> Void {{ parallel.for_each(0..result.length, fn(index: Int) -> Void {{ let copy = request; result[index] = copy.id; }}); }} "));

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Empty(Errors($"{parts}{app}{uses}record Small {{ value: Int; }} fn last(item: Small, result: Array<Small>) -> Void {{ parallel.for_each(0..result.length, fn(index: Int) -> Void {{ let copy = item; result[index] = copy; }}); }}"));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 1024 * 1024, 48L * 1024 * 1024);
    }

    /// <summary>The first record contains the second one, which has no list of its own but can contain the first one.</summary>
    [Theory]
    [InlineData("record First { list: List<Int>; next: Second?; } record Second { back: First?; }")]
    [InlineData("record First { next: Second?; list: List<Int>; } record Second { back: First?; }")]
    [InlineData("record First { next: Second?; } record Second { back: First?; last: Third?; } record Third { list: List<Int>; back: Second?; }")]
    [InlineData("record First { list: List<Int>; next: Third?; } record Third { back: Second?; } record Second { next: Third?; back: First?; }")]
    [InlineData("record First { list: List<Text>; second: Second?; block: Block?; } record Block { first: First?; span: Span?; } record Span { block: Block?; } record Second { span: Span?; }")]
    [InlineData("record First { list: List<Text>; block: Block?; second: Second?; } record Block { span: Span?; first: First?; } record Span { block: Block?; } record Second { span: Span?; }")]
    public void ARecordThatCanContainAListThroughAnotherOneCanChange(string records)
    {
        // The search in one of them must not answer too early about the other one.
        var first = Share("First");
        var second = Share("Second");

        Assert.Equal(["VEL3054", "VEL3054"], Errors($"{records} {first} {second}"));
        Assert.Equal(["VEL3054", "VEL3054"], Errors($"{records} {second} {first}"));

        static string Share(string type) =>
            $"fn share{type}(item: {type}, result: Array<{type}>) -> Void {{ parallel.for_each(0..result.length, fn(index: Int) -> Void {{ let copy = item; result[index] = copy; }}); }}";
    }

    private static readonly string TypeParameters = string.Join(", ", Enumerable.Range(0, 8).Select(static index => $"T{index}"));

    private static readonly string FirstPermuted = $"Permuted<{Permutation(0, static item => $"Mark{item}")}>";

    /// <summary>Declares <c>Permuted</c>, whose fields have the same type with its arguments in different orders.</summary>
    private static string Permuted(int fields, string optional)
    {
        var marks = string.Concat(Enumerable.Range(0, 8).Select(static index => $"record Mark{index} {{ value: Int; }} "));
        return $"{marks}record Permuted<{TypeParameters}> {{ value: Int; {string.Join(' ', Enumerable.Range(1, fields).Select(index => $"field{index}: Permuted<{Permutation(index * 97, static item => $"T{item}")}>{optional};"))} }}";
    }

    /// <summary>Returns one of the 40,320 orders of eight names.</summary>
    private static string Permutation(int number, Func<int, string> name)
    {
        var items = Enumerable.Range(0, 8).ToList();
        var order = new string[items.Count];
        for (var index = 0; index < order.Length; index++)
        {
            var next = number % items.Count;
            number /= items.Count;
            order[index] = name(items[next]);
            items.RemoveAt(next);
        }

        return string.Join(", ", order);
    }

    /// <summary>Declares <c>Root</c>, whose fields have records with 20 fields each, and so on.</summary>
    private static string Nested(int levels, string optional, string last = "record Root<T> { value: Int; }")
    {
        var marks = string.Concat(Enumerable.Range(0, 20).Select(static index => $"record Mark{index} {{ value: Int; }} "));
        var records = Enumerable.Range(0, levels + 1).Select(level =>
        {
            var name = level == 0 ? "Root" : $"Level{level}";
            var next = level == levels ? name : $"Level{level + 1}";
            var fields = string.Join(' ', Enumerable.Range(0, 20).Select(index => $"field{index}: {next}<Pair<T, Mark{index}>>{optional};"));
            return level == levels
                ? last.Replace("Root", name, StringComparison.Ordinal).Replace("FIELDS", fields, StringComparison.Ordinal)
                : $"record {name}<T> {{ value: Int; {fields} }}";
        });
        return marks + string.Join(' ', records) + " ";
    }

    private static string[] Errors(string source) =>
    [
        .. VelaCompiler.Compile(new SourceText($"{Modules}{source}\nfn main() -> Void {{ }}", "program.vela")).Diagnostics
            .Where(static item => !item.Code.StartsWith("VELW", StringComparison.Ordinal)).Select(static item => item.Code)
    ];
}
