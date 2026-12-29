using System.Text;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class DeclarationCacheTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vela-bodies-").FullName;

    private string CachePath => Path.Combine(_directory, "cache", "bodies.bin");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("record Item { value: Int; }", "record Item { value: Long; }", 3)]
    [InlineData("record Item { value: Int; }", "record Item { value: Int; note: Text; }", 3)]
    [InlineData("const Base: Int = 2;", "const Base: Int = 3;", 3)]
    [InlineData("const Limit: Int = Base * 2;", "const Limit: Int = Base * 3;", 3)]
    [InlineData("enum Mode { Fast, Slow }", "enum Mode { Slow, Fast }", 3)]
    [InlineData("fn plain() -> Int { return 1; }", "fn plain() -> Int { return 2; }", 3)]
    public void AnEditEmitsOnlyTheBodiesThatDependOnIt(string before, string after, int reused)
    {
        const string program = """
            record Item { value: Int; }
            enum Mode { Fast, Slow }
            const Base: Int = 2;
            const Limit: Int = Base * 2;
            fn plain() -> Int { return 1; }
            fn make() -> Item { return Item(1); }
            fn limited() -> Text { let mode = Mode.Fast; return $"{Limit} {mode}"; }
            fn main() -> Int { return 0; }
            """;
        Assert.Contains(before, program, StringComparison.Ordinal);

        // Every declaration has its own file and keeps its position, so only its dependents can change.
        VelaSourceDocument[] Split(string text) =>
            text.ReplaceLineEndings("\n").Split('\n').Select((line, index) => Unit($"{index}.vela", line)).ToArray();

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Split(program), cache, 0);
        AssertSameAsClean(Split(program), cache, 4);
        AssertSameAsClean(Split(program.Replace(before, after, StringComparison.Ordinal)), cache, reused, allowErrors: true);
    }

    [Theory]
    [InlineData("enum Mode { Fast, Slow }", "enum Mode { Fast, Slow(delay: Int) }", 4)]
    [InlineData("fn key_of(value: Int) -> Int { return -value; }", "fn key_of(value: Int) -> Text { return \"a\"; }", 3)]
    [InlineData("fn key_of(value: Int) -> Int { return -value; }", "fn key_of(value: Int) -> Item { return Item(value); }", 3)]
    public void AListIsSortedAgainWhenTheOrderOfItsElementsChanges(string before, string after, int reused)
    {
        const string program = """
            enum Mode { Fast, Slow }
            record Item { value: Int; }
            fn modes() -> List<Mode> { return [Mode.Fast]; }
            fn best() -> Bool { let all = modes(); all.sort(); return all.first().has_value; }
            fn key_of(value: Int) -> Int { return -value; }
            fn sorted() -> List<Int> { let all = [1, 2]; all.sort_by(key_of); return all; }
            fn mapped() -> Int { return sorted().map(key_of).count; }
            fn main() -> Int { return 0; }
            """;
        Assert.Contains(before, program, StringComparison.Ordinal);
        VelaSourceDocument[] Split(string text) =>
            text.ReplaceLineEndings("\n").Split('\n').Select((line, index) => Unit($"{index}.vela", line)).ToArray();

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Split(program), cache, 0);
        AssertSameAsClean(Split(program), cache, 6);
        AssertSameAsClean(Split(program.Replace(before, after, StringComparison.Ordinal)), cache, reused, allowErrors: true);
    }

    [Theory]
    [InlineData("var after = at + 5;", "var after = at + 5 + 1;", 7)]
    [InlineData("var after = at + 5;", "var after = at * 7;", 7)]
    [InlineData("return at; }", "return count(at); }", 7)]
    [InlineData("print(count(1));", "for i in 0..3 { print(last(i)); }", 7)]
    public void ALoopExpandsTheSameCallsWhenTheCodeAroundItComesFromTheCache(string before, string after, int reused)
    {
        // The functions around an edit keep their code, but the first one leaves less room for `next`, the second changes only its
        // code, the third makes `count` call itself, and the last one runs `last` in a loop.
        const string program = """
            fn next(at: Int) -> Int { var after = at + 5; after = after % 9; return after; }
            fn count(size: Int) -> Int { var at = 1; for i in 0..size { at = next(at); } return tail(at); }
            fn tail(at: Int) -> Int { while at < 0 { print(at); } return at; }
            fn once(size: Int) -> Int { let first = next(size); return first * 2; }
            class Counter(start: Int) { var at: Int = start; fn add(value: Int) -> Void { self.at += value; self.at -= 1; } fn fill() -> Void { for i in 0..9 { self.add(i); } } }
            fn last(at: Int) -> Int { let after = once(at); let more = once(after); return after + more; }
            fn main() -> Int { print(count(1)); return last(2) + Counter(1).at; }
            """;
        Assert.Contains(before, program, StringComparison.Ordinal);
        VelaSourceDocument[] Split(string text) =>
            text.ReplaceLineEndings("\n").Split('\n').Select((line, index) => Unit($"{index}.vela", line)).ToArray();

        var cache = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean(Split(program), cache, 0);
        AssertSameAsClean(Split(program), cache, 8);
        cache.Persist();
        AssertSameAsClean(Split(program), VelaSyntaxCache.Open(CachePath), 8);
        AssertSameAsClean(Split(program.Replace(before, after, StringComparison.Ordinal)), VelaSyntaxCache.Open(CachePath), reused);
        AssertSameAsClean(Split(program.Replace(before, after, StringComparison.Ordinal)), cache, reused);
        AssertSameAsClean(Split(program.Replace(before, after, StringComparison.Ordinal)), cache, 8);
        Assert.Contains("next__velaExpanded(", VelaCompiler.Compile(Split(program)).GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStoredNamesOfNestedLambdasDoNotGrowWithTheirDepth()
    {
        const int depth = 60;
        var starts = string.Concat(Enumerable.Range(0, depth).Select(static level => $"let f{level} = fn(a{level}: Int) -> Int {{ "));
        var ends = string.Concat(Enumerable.Range(0, depth).Reverse().Select(static level => $"return {(level == depth - 1 ? "0 + " : $"f{level + 1}")}(a{level}); }}; "));
        VelaSourceDocument[] program =
        [
            Unit("a_function_with_a_long_name.vela", $"fn a_function_with_a_long_name(at: Int) -> Int {{ {starts}{ends}return f0(at); }}"),
            Unit("main.vela", "fn main() -> Int { return a_function_with_a_long_name(1); }")
        ];
        var cache = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean(program, cache, 0);
        cache.Persist();

        // With the names of all the outer lambdas in each one, the summary has more than 60,000 characters.
        var code = VelaCompiler.Compile(program).GeneratedSource!;
        Assert.InRange(new FileInfo(CachePath).Length, 1, code.Length + 20_000);
        AssertSameAsClean(program, VelaSyntaxCache.Open(CachePath), 2);
    }

    [Fact]
    public void AProgramThatPrefersSizeDoesNotReuseTheCodeOfAFasterOne()
    {
        VelaSourceDocument[] program =
        [
            Unit("next.vela", "fn next(at: Int) -> Int { var after = at + 5; after = after % 9; return after; }"),
            Unit("main.vela", "fn main() -> Int { var at = 1; for i in 0..9 { at = next(at); } return at; }")
        ];
        var cache = new VelaSyntaxCache();
        AssertSameAsClean(program, cache, 0);

        var small = VelaCompiler.Compile(program, options: new VelaCompileOptions { SyntaxCache = cache, PrefersSize = true });
        Assert.Equal(0, cache.ReusedFunctions);
        Assert.DoesNotContain("__velaExpanded", small.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AReusedBodyKeepsTheFunctionsOfItsProducts()
    {
        static VelaSourceDocument[] Program(int factor) =>
        [
            Unit("hours.vela", "fn hours(n: Int) -> Int { return n * 3600; }"),
            Unit("scaled.vela", $"fn scaled(n: Long) -> Long {{ return n * -{factor}L; }}"),
            Unit("main.vela", "fn main() -> Int { return hours(1); }")
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program(7), cache, 0);
        AssertSameAsClean(Program(8), cache, 2);
        AssertSameAsClean(Program(8), cache, 3);
    }

    [Fact]
    public void GraphqlTypesAreSharedByTheFunctionsThatUseThem()
    {
        static VelaSourceDocument[] Program(string field, string body) =>
        [
            Unit("types.vela", $"record Book {{ id: Int; {field} }}\nrecord Author {{ name: Text; }}\nenum Match {{ Title(book: Book), Writer(author: Author) }}"),
            Unit("books.vela", "include vela.core.graphql as gql;\nfn books(schema: GraphqlSchema) { gql.query<List<Book>>(schema, \"books\", fn() -> List<Book> { return Vector<Book>(); }); }"),
            Unit("search.vela", "include vela.core.graphql as gql;\nfn search(schema: GraphqlSchema) { gql.query<Match>(schema, \"search\", fn() -> Match { return Match.Writer(Author(\"Ada\")); }); }"),
            Unit("main.vela", $$"""fn one() -> Int { let value = {{body}}; return value; } fn main() -> Int { return one(); }""")
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("title: Text;", "1"), cache, 0);

        // The functions that register shared descriptors are emitted again, so the table stays complete.
        AssertSameAsClean(Program("title: Text;", "2"), cache, 1);
        AssertSameAsClean(Program("title: Text; stock: Int?;", "2"), cache, 2);
    }

    [Fact]
    public void GrpcMessagesAreSharedByTheFunctionsThatUseThem()
    {
        static VelaSourceDocument[] Program(string field, string body) =>
        [
            Unit("types.vela", $"record Book {{ id: Int; {field} }}\nrecord BookId {{ id: Int; }}\nenum State {{ New, Used }}"),
            Unit("server.vela", "include vela.core.grpc as grpc;\nfn serve(server: GrpcServer) { grpc.unary<BookId, Book>(server, \"shop.Books/Get\", get); }"),
            Unit("client.vela", "include vela.core.grpc as grpc;\nfn ask(client: GrpcClient) -> Future<Result<Book, GrpcError>> { return grpc.call_async<BookId, Book>(client, \"shop.Books/Get\", BookId(1)); }"),
            Unit("get.vela", "fn get(id: BookId) -> Result<Book, GrpcError> { return err<Book, GrpcError>(missing()); }"),
            Unit("error.vela", "include vela.core.grpc as grpc;\nfn missing() -> GrpcError { return grpc.error(\"NOT_FOUND\", \"\"); }"),
            Unit("main.vela", $$"""fn one() -> Int { let value = {{body}}; return value; } fn main() -> Int { return one(); }""")
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("title: Text;", "1"), cache, 0);
        AssertSameAsClean(Program("title: Text;", "2"), cache, 3);
        AssertSameAsClean(Program("title: Text; state: State;", "2"), cache, 3);
    }

    [Fact]
    public void MethodsDependOnTheirOwnerButNotOnOtherBodies()
    {
        static VelaSourceDocument[] Program(string field, string body) =>
        [
            Unit("counter.vela", $$"""
                class Counter() {
                    private var count: {{field}} = 0;
                    fn add() { self.count += 1; }
                    fn read() -> Text { return $"{self.count}"; }
                    fn other() -> Int { return {{body}}; }
                }
                """),
            Unit("main.vela", "fn main() -> Int { let c = Counter(); c.add(); print(c.read()); return 0; }")
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("Int", "1"), cache, 0);
        AssertSameAsClean(Program("Int", "2"), cache, 3);
        AssertSameAsClean(Program("Long", "2"), cache, 0);
    }

    [Fact]
    public void ACallDependsOnTheDefaultsTypeParametersAndMembersThatItReaches()
    {
        static VelaSourceDocument[] Program(string parameter, string member, string body) =>
        [
            Unit("box.vela", $$"""
                record Token { {{member}}: Int; }
                class Box<T>(value: T) {
                    fn map<R>(change: Fn<(T), R>{{parameter}}) -> R { return change(value); }
                    fn token() -> Token { return Token(1); }
                }
                """),
            Unit("other.vela", $$"""fn other() -> Int { let value = {{body}}; return value; }"""),
            Unit("main.vela", """
                fn text(x: Int) -> Text { return $"{x}"; }
                fn main() -> Void { let box = Box(2); print(box.map(text)); let token = box.token(); print(token); print(other()); }
                """)
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("", "size", "1"), cache, 0);
        AssertSameAsClean(Program("", "size", "2"), cache, 4);
        AssertSameAsClean(Program(", extra: Int? = nil", "size", "2"), cache, 2);
        AssertSameAsClean(Program(", extra: Int? = nil", "Token", "2"), cache, 2);
    }

    [Fact]
    public void ACallDependsOnTheBodyAndThePlaceOfAShortFunction()
    {
        static VelaSourceDocument[] Program(string space, string factor, string divisor) =>
        [
            Unit("scale.vela", $"{space}fn scale(a: Int) -> Int {{ return a * {factor} + 1; }}"),
            Unit("ratio.vela", $"{space}fn ratio(a: Int, b: Int = 6 / {divisor}) -> Int {{ let c = a - b; return c; }}"),
            Unit("grow.vela", "fn grow(a: Int) -> Int { return scale(a) - 2; }"),
            Unit("other.vela", "fn other() -> Int { let a = 1; return a; }"),
            Unit("main.vela", "fn main() -> Int { let n = other(); return grow(n) + ratio(n); }")
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("", "3", "2"), cache, 0);
        AssertSameAsClean(Program("", "3", "2"), cache, 5);
        AssertSameAsClean(Program("", "5", "2"), cache, 2);
        AssertSameAsClean(Program("", "5", "a"), cache, 3);
        AssertSameAsClean(Program("\n\n", "5", "a"), cache, 1);
    }

    [Fact]
    public void ACallDependsOnTheFunctionsThatItsTargetReceivesAsStructs()
    {
        static VelaSourceDocument[] Program(string body, string step) =>
        [
            Unit("each.vela", $"fn each(count: Int, work: Fn<(Int), Int>) -> Int {{ var sum = 0; for i in 0..count {{ sum += work(i); }} {body} return sum; }}"),
            Unit("total.vela", "fn total(count: Int, work: Fn<(Int), Int>) -> Int { let sum = each(count, work); return sum; }"),
            Unit("use.vela", $"fn use(factor: Int) -> Int {{ let sum = total(3, fn(i: Int) -> Int {{ return i * factor + {step}; }}); return sum; }}"),
            Unit("other.vela", "fn other() -> Int { let a = 1; return a; }"),
            Unit("main.vela", "fn main() -> Int { let n = other(); return use(n); }")
        ];

        const string AsValue = "let same = work; sum += same(1);";
        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("", "1"), cache, 0);
        AssertSameAsClean(Program("", "1"), cache, 5);
        AssertSameAsClean(Program("sum += 1;", "1"), cache, 4);
        AssertSameAsClean(Program(AsValue, "1"), cache, 2);
        AssertSameAsClean(Program(AsValue, "2"), cache, 4);
        AssertSameAsClean(Program("sum += 1;", "2"), cache, 2);
    }

    [Fact]
    public void TheRegistrationOfAControllerDependsOnItsPolicies()
    {
        static VelaSourceDocument[] Program(string attributes, string policy, string body) =>
        [
            Unit("api.vela", $$"""
                include vela.core.http as http;
                @controller("/api")
                class Api() {
                    {{attributes}} @route("GET", "/items") fn index(req: HttpRequest) -> HttpResponse { return http.response(200, "{}"); }
                    {{policy}} allowed(req: HttpRequest) -> Bool { return {{body}}; }
                }
                """),
            Unit("main.vela", "include vela.core.http as http;\nfn main() -> Void { http.controller(http.create_server(\"127.0.0.1\", 0), Api()); }")
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("", "fn", "true"), cache, 0);
        AssertSameAsClean(Program("@policy(allowed)", "fn", "true"), cache, 0);
        AssertSameAsClean(Program("@policy(allowed)", "fn", "false"), cache, 2);
        AssertSameAsClean(Program("@policy(allowed)", "async fn", "false"), cache, 0);
    }

    [Fact]
    public void AnImportAliasIsPartOfEveryBodyInItsFile()
    {
        static VelaSourceDocument[] Program(string module) =>
        [
            Unit("a.vela", "module a; public fn value() -> Int { return 1; }"),
            Unit("b.vela", "module b; public fn value() -> Int { return 1; }"),
            Unit("main.vela", $"include {module} as m; fn main() -> Int {{ return m.value(); }}")
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(Program("a"), cache, 0);
        AssertSameAsClean(Program("b"), cache, 2);
    }

    [Fact]
    public void ABodyThatRegistersAJsonContractIsAlwaysEmitted()
    {
        VelaSourceDocument[] program =
        [
            Unit("item.vela", "record Item { id: Int; }"),
            Unit("main.vela", """
                include vela.core.json as json;
                fn plain() -> Int { return 1; }
                fn main() -> Int { print(json.serialize(Item(plain()))); return 0; }
                """)
        ];

        var cache = new VelaSyntaxCache();
        AssertSameAsClean(program, cache, 0);
        AssertSameAsClean(program, cache, 1);
    }

    [Fact]
    public void AStoredCacheIsReusedByAnotherCompiler()
    {
        var program = LargeProgram();
        var first = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean(program, first, 0);
        first.Persist();
        Assert.True(File.Exists(CachePath));

        var second = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean(program, second, program.Length);
        var written = File.GetLastWriteTimeUtc(CachePath);
        second.Persist();
        Assert.Equal(written, File.GetLastWriteTimeUtc(CachePath));

        // One edit rewrites the file with stored and new bodies together.
        program[3] = Unit(program[3].Source.FilePath, program[3].Source.Text.Replace("total += 3;", "total += 4;", StringComparison.Ordinal));
        AssertSameAsClean(program, second, program.Length - 1);
        second.Persist();
        AssertSameAsClean(program, VelaSyntaxCache.Open(CachePath), program.Length);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(CachePath)!));
    }

    [Fact]
    public void ADamagedCacheIsIgnoredAndReplaced()
    {
        var program = LargeProgram();
        var cache = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean(program, cache, 0);
        cache.Persist();
        var valid = File.ReadAllBytes(CachePath);

        // The header, the compiler identity, the index, the code and the checksum, then files cut short.
        foreach (var position in new[] { 0, 10, 24, 40, valid.Length / 2, valid.Length - 1 })
        {
            var damaged = valid.ToArray();
            damaged[position] ^= 0x55;
            File.WriteAllBytes(CachePath, damaged);
            AssertSameAsClean(program, VelaSyntaxCache.Open(CachePath), 0);
        }

        foreach (var length in new[] { 0, 5, 31, valid.Length / 2, valid.Length - 1 })
        {
            File.WriteAllBytes(CachePath, valid[..length]);
            var damaged = VelaSyntaxCache.Open(CachePath);
            AssertSameAsClean(program, damaged, 0);
            damaged.Persist();
            AssertSameAsClean(program, VelaSyntaxCache.Open(CachePath), program.Length);
        }
    }

    [Fact]
    public void ASyntaxErrorKeepsTheStoredBodies()
    {
        var program = LargeProgram();
        var cache = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean(program, cache, 0);
        cache.Persist();

        var broken = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean([Unit("main.vela", "fn main( {")], broken, 0, allowErrors: true);
        broken.Persist();
        AssertSameAsClean(program, VelaSyntaxCache.Open(CachePath), program.Length);
    }

    [Fact]
    public void ALockedCacheNeverStopsACompilation()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
        File.WriteAllBytes(CachePath, []);
        using var locked = new FileStream(CachePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var program = LargeProgram();
        var blocked = VelaSyntaxCache.Open(CachePath);
        AssertSameAsClean(program, blocked, 0);
        if (OperatingSystem.IsWindows())
        {
            blocked.Persist();
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(CachePath)!));
        }
    }

    [Fact]
    public void AnErrorIsReportedAgainFromACachedProgram()
    {
        VelaSourceDocument[] program =
        [
            Unit("good.vela", "fn good() -> Int { return 1; }"),
            Unit("main.vela", "fn main() -> Int { let x: Text = good(); return 0; }")
        ];
        var cache = new VelaSyntaxCache();
        AssertSameAsClean(program, cache, 0, allowErrors: true);
        AssertSameAsClean(program, cache, 1, allowErrors: true);
    }

    [Fact]
    public void ABodyWithATupleAsAKeyIsEmittedAgain()
    {
        VelaSourceDocument[] program =
        [
            Unit("keys.vela", "fn keys() -> Int { return HashSet<(Int, Text)>().count; }"),
            Unit("same.vela", "fn same<T: Equatable>(value: T) -> Bool { return value == value; }"),
            Unit("used.vela", "fn used() -> Bool { return same((1L, 2)); }"),
            Unit("main.vela", "fn main() -> Int { return keys(); }")
        ];
        var cache = new VelaSyntaxCache();
        AssertSameAsClean(program, cache, 0);
        AssertSameAsClean(program, cache, 2);
    }

    [Fact]
    public void OnlyCompilationsWithoutReuseKeepTheIntermediateModel()
    {
        VelaSourceDocument[] program = [Unit("main.vela", "fn main() -> Int { return 0; }")];
        Assert.NotNull(VelaCompiler.Compile(program).Intermediate);
        Assert.Null(VelaCompiler.Compile(program, options: new VelaCompileOptions { SyntaxCache = new VelaSyntaxCache() }).Intermediate);
        Assert.NotNull(VelaCompiler.Compile(program, options: new VelaCompileOptions(CollectSemanticModel: true) { SyntaxCache = new VelaSyntaxCache() }).Intermediate);
    }

    [Theory]
    [InlineData("fn main() -> Int { return 0; } // end")]
    [InlineData("/// doc\nfn main() { print($\"a {1 + 2} b\"); }")]
    [InlineData("let a = \"open")]
    [InlineData("let a = $\"open {1")]
    [InlineData("let a = 1_")]
    [InlineData("let a = 0x")]
    [InlineData("/* open")]
    [InlineData("a /")]
    [InlineData("é_1 .. 2.")]
    [InlineData("\"\\")]
    [InlineData("")]
    public void ASegmentIsLexedAsIfItWereAlone(string text)
    {
        const string before = "// 9 \"\n1";
        var combined = new SourceText(before + text + "9\"} */ x", "all.vela");
        var alone = VelaParser.Parse(new SourceText(text, "one.vela"));
        var segment = VelaParser.ParseDocument(combined, new SourceText(text, "one.vela"), before.Length);

        Assert.Equal(alone.Lex!.Tokens.Select(token => (token.Kind, token.Text, token.Value, token.Span.Start, token.Span.Length)),
            segment.Lex!.Tokens.Select(token => (token.Kind, token.Text, token.Value, token.Span.Start - before.Length, token.Span.Length)));
        Assert.Equal(alone.Lex.Trivia.Select(trivia => (trivia.Kind, trivia.Text, trivia.Span.Start)),
            segment.Lex.Trivia.Select(trivia => (trivia.Kind, trivia.Text, trivia.Span.Start - before.Length)));
        Assert.Equal(alone.Diagnostics.Select(error => (error.Code, error.Message, error.Span.Start, error.Span.Length)),
            segment.Diagnostics.Select(error => (error.Code, error.Message, error.Span.Start - before.Length, error.Span.Length)));
    }

    [Fact]
    public void OnlyTheCurrentUserCanWriteToTheBuildCache()
    {
        var directory = VelaBuildService.CacheDirectory;
        Assert.StartsWith(directory, VelaBuildService.GetDeclarationCachePath("vela.toml", testMode: false)!, StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
        {
            Assert.StartsWith(Path.GetTempPath(), directory, StringComparison.OrdinalIgnoreCase);
            return;
        }

        Assert.EndsWith("/build", directory, StringComparison.Ordinal);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(Path.GetDirectoryName(directory)!) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
    }

    private static VelaSourceDocument Unit(string path, string text) => new(new SourceText(text, path));

    /// <summary>One function per file, long enough to damage the stored code in several places.</summary>
    private static VelaSourceDocument[] LargeProgram()
    {
        var program = new VelaSourceDocument[24];
        for (var file = 0; file < program.Length - 1; file++)
        {
            var text = new StringBuilder($"fn part{file}() -> Int {{\n    var total = 0;\n");
            for (var line = 0; line < 60; line++)
            {
                text.Append("    total += 3;\n");
            }

            program[file] = Unit($"part{file}.vela", text.Append("    return total;\n}\n").ToString());
        }

        program[^1] = Unit("main.vela", "fn main() -> Int { print(\"é\"); return part0(); }");
        return program;
    }

    private static void AssertSameAsClean(VelaSourceDocument[] program, VelaSyntaxCache cache, int reused, bool allowErrors = false)
    {
        var clean = VelaCompiler.Compile(program);
        var cached = VelaCompiler.Compile(program, options: new VelaCompileOptions { SyntaxCache = cache });
        Assert.True(allowErrors || !clean.HasErrors, string.Join("\n", clean.Diagnostics));
        Assert.Equal(clean.Diagnostics, cached.Diagnostics);
        Assert.Equal(clean.GeneratedSource, cached.GeneratedSource);
        Assert.Equal(reused, cache.ReusedFunctions);
    }
}
