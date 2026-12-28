using System.Diagnostics;
using System.Text;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>What a program does with a failure that it catches, and with one that it does not.</summary>
public sealed class RuntimeFailureTests
{
    [Theory]
    [InlineData("fn main() -> Void { let values = [1, 2]; print(values[check(2)]); }")]
    [InlineData("async fn main() -> Int { let values = [1, 2]; await later(); return values[check(2)]; } async fn later() -> Int { return 1; }")]
    [InlineData("let values = [1, 2]; print(values[check(2)]);")]
    public async Task AnUncaughtFailureEndsWithOneLineAndExitCodeOne(string code)
    {
        code = "fn check(value: Int) -> Int {\n    assert value < 2, \"ñandú\";\n    return value;\n}\n" + code;

        var plain = await RunAsync(code);
        Assert.Equal(1, plain.ExitCode);
        Assert.Equal("", plain.Output);
        Assert.Equal("error: ñandú (failure.vela:2:5)", plain.Error.TrimEnd());

        var traced = await RunAsync(code, ("VELA_BACKTRACE", "1"));
        Assert.Equal(1, traced.ExitCode);
        Assert.StartsWith("error: ñandú (failure.vela:2:5)", traced.Error, StringComparison.Ordinal);
        Assert.Contains("VelaAssertionException", traced.Error, StringComparison.Ordinal);
        Assert.Contains("   at Vela.Generated.Program.check", traced.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailureRunsFinallyAndDeferBeforeTheProgramEnds()
    {
        var result = await RunAsync("""
            fn main() -> Void {
                defer print("después");
                try { assert false; }
                finally { print("finally"); }
            }
            """);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(["finally", "después"], result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("error: assertion failed: false (failure.vela:3:11)", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AnApplicationLeavesTheFailureToItsScreen()
    {
        Assert.Contains("when (VelaFailure.CanReport(isApp: false))", Compile("fn main() -> Void { }").GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("when (VelaFailure.CanReport(isApp: true))", Compile("""
            include vela.core.app as app;
            fn update(count: Int, step: Int) -> Int { return count + step; }
            fn view(count: Int) -> View<Int> { return app.button("+", 1); }
            fn main() -> Int { return app.run(0, update, view); }
            """).GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTestRunnerReceivesEachFailure()
    {
        var compilation = VelaCompiler.Compile(new SourceText("@test fn one() -> Void { assert false; }", "failure.vela"), new VelaCompileOptions(TestMode: true));

        Assert.Contains("VelaTestRunner.Run(args, tests)", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaFailure", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sqlite", "1555", "1299", "275", "1", "787")]
    [InlineData("duckdb", "Constraint", "Constraint", "Constraint", "Parser", "Constraint")]
    public async Task AProgramCatchesEachFailureOfADatabase(string engine, string unique, string notNull, string check, string syntax, string foreignKey)
    {
        var result = await RunAsync($$"""
            include vela.core.{{engine}} as db;
            include vela.concurrent as concurrent;
            include vela.core.text as text;
            @table("entry") record Entry { id: Int; }
            fn tell(error: VelaDatabaseException) -> Void { print(error.kind + " " + error.code); }
            async fn main() -> Void {
                let conn = db.open(":memory:");
                db.execute(conn, "CREATE TABLE entry(id INTEGER PRIMARY KEY CHECK(id > 0))");
                db.execute(conn, "CREATE TABLE child(id INTEGER REFERENCES entry(id), name TEXT NOT NULL)");
                db.execute(conn, "{{(engine == "sqlite" ? "PRAGMA foreign_keys = ON" : "SELECT 1")}}");
                db.execute(conn, "INSERT INTO entry VALUES (1)");
                try { db.execute(conn, "INSERT INTO entry VALUES (1)"); }
                catch VelaRuntimeException error { print(text.contains(error.message, "(failure.vela:12:11)")); }
                try { db.execute_typed(conn, "INSERT INTO entry VALUES ($1)", Entry(1)); }
                catch VelaDatabaseException error { tell(error); }
                try { await db.execute_typed_async(conn, "INSERT INTO entry VALUES ($1)", Entry(-1), concurrent.create()); }
                catch VelaDatabaseException error { tell(error); }
                try { db.execute(conn, "INSERT INTO child VALUES (1, NULL)"); }
                catch VelaDatabaseException error { tell(error); }
                try { db.execute(conn, "INSERT INTO child VALUES (9, 'a')"); }
                catch VelaDatabaseException error { tell(error); }
                try { print(db.query_many<Entry>(conn, "SELEC id FROM entry WHERE id = $1", Entry(1)).count); }
                catch VelaDatabaseException error { tell(error); }
                try { db.commit(conn); }
                catch VelaDatabaseException error { tell(error); }
                db.close(conn);
                try { print(db.matches_table<Entry>(conn)); }
                catch VelaDatabaseException error { tell(error); }
                try { db.open("missing/folder/file.db"); }
                catch VelaDatabaseException error { print(error.kind); }
            }
            """);

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal([
            "True", $"unique {unique}", $"check {check}", $"not_null {notNull}", $"foreign_key {foreignKey}",
            $"syntax {syntax}", "other ", "unavailable ", "unavailable"
        ], result.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public async Task AMiddlewareProtectsTheRoutesThatOnlyReceiveTexts()
    {
        var result = await RunAsync("""
            include vela.core.http as http;
            fn main() -> Void {
                let server = http.create_server("127.0.0.1", 0);
                http.get(server, "/admin", fn() -> Text { return "secret"; });
                http.get_with_headers(server, "/echo", fn(body: Text, headers: Text) -> Text { return headers; });
                http.middleware(server, fn(request: HttpRequest) -> Option<HttpResponse> {
                    if http.header(request, "X-Key") == "k" { return none<HttpResponse>(); }
                    return some<HttpResponse>(http.response(401, "no"));
                });
                let port = http.start(server);
                let url = $"http://127.0.0.1:{port}";
                let headers = http.add_header(http.add_header("", "X-Key", "k"), "X-User", "ana");
                for path in ["/admin", "/admin/", "/echo", "/other"] {
                    print(http.request_send("GET", url + path, "", "", 9000, 0).status);
                }
                print(http.request_send("GET", url + "/admin/", "", headers, 9000, 0).body);
                print(http.request_send("GET", url + "/echo", "", headers, 9000, 0).body);
                http.stop(server);
                try { http.add_header("", "X-User", "ana\nX-Admin: true"); }
                catch VelaNetworkException error { print(error.message); }
            }
            """);

        Assert.True(result.ExitCode == 0, result.Error);
        var lines = result.Output.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal(["401", "401", "401", "401", "secret"], lines[..5]);
        Assert.Contains("X-User: ana", lines);
        Assert.Contains("The value of the header 'X-User' can only have visible ASCII characters and spaces. (failure.vela:19:11)", lines);
    }

    [Fact]
    public async Task AProgramCatchesEachFailureOfTheNetwork()
    {
        var result = await RunAsync("""
            include vela.core.http as http;
            include vela.core.graphql as graphql;
            record Item { id: Int; }
            fn answer(request: HttpRequest) -> HttpResponse {
                let page = http.with_header(http.response(200, "<p>ñ</p>"), "Content-Type", "text/html");
                return http.with_header(page, "X-Request", http.query(request, "id"));
            }
            fn main() -> Void {
                let server = http.create_server("127.0.0.1", 0);
                http.route(server, "GET", "/page", answer);
                http.use_swagger(server, "Items", "v1", "");
                http.contract<Item>(server, "GET", "/page", 200);
                http.describe_query<Uuid>(server, "GET", "/page", "id", "The item.", true);
                try { http.route(server, "GET", "/page", answer); }
                catch VelaNetworkException error { print(error.message); }
                let port = http.start(server);
                try { http.start(http.create_server("127.0.0.1", port)); }
                catch VelaRuntimeException error { print(error.message); }
                try { http.request_get("http://127.0.0.1:1/", 9000); }
                catch VelaNetworkException error { print("refused"); }
                try { http.with_header(http.response(200, ""), "X-Test", "a\r\nSet-Cookie: a=1"); }
                catch VelaNetworkException error { print(error.message); }
                try { graphql.sdl(graphql.create_schema()); }
                catch VelaNetworkException error { print(error.message); }
                let page = http.request_send("GET", $"http://127.0.0.1:{port}/page?id=7", "", "", 9000, 0);
                print(page.body);
                print(page.headers);
                print(http.request_get($"http://127.0.0.1:{port}/swagger/v1/swagger.json", 9000));
                http.stop(server);
                http.start(http.create_server("not-an-address", 0));
            }
            """);

        Assert.Equal("error: An invalid IP address was specified. (failure.vela:30:5)", result.Error.TrimEnd());
        Assert.Equal(1, result.ExitCode);
        var lines = result.Output.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("The route pattern 'GET /page' is already registered. (failure.vela:14:11)", lines[0]);
        Assert.Matches(@"^Failed to bind to address http://127\.0\.0\.1:\d+: address already in use\. \(failure\.vela:17:11\)$", lines[1]);
        Assert.Equal("refused", lines[2]);
        Assert.Equal("The value of the header 'X-Test' can only have visible ASCII characters and spaces. (failure.vela:21:11)", lines[3]);
        Assert.Equal("A GraphQL schema needs at least one query. (failure.vela:23:11)", lines[4]);
        Assert.Equal("<p>ñ</p>", lines[5]);
        Assert.Contains("X-Request: 7", lines);
        Assert.Contains("Content-Type: text/html; charset=utf-8", lines);
        Assert.Contains("""{"name":"id","in":"query","required":true,"schema":{"type":"string","format":"uuid"},"description":"The item."}""", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProgramCatchesEachFailureOfTheCoreModules()
    {
        var result = await RunAsync("""
            include vela.core.json as json;
            include vela.core.io as io;
            include vela.core.bytes as bytes;
            include vela.core.stream as stream;
            include vela.core.date as date;
            include vela.core.math as math;
            include vela.core.di as di;
            include vela.concurrent as concurrent;
            record Año { año: Int; nombre: Text; size: Double; }
            class Service() { var settings: Text = io.read_text("missing.txt"); }
            fn attempt(name: Text, work: Fn<(), Void>) -> Void {
                try { work(); }
                catch VelaRuntimeException error { print($"{name}: {error.message}"); }
            }
            fn main() -> Void {
                print(json.serialize(Año(2027, "Íñigo <b>", 0.5)));
                print(json.quote("ñ"));
                let zero = 0.0;
                attempt("json", fn() -> Void { print(json.serialize(Año(1, "", 1.0 / zero))); });
                attempt("io", fn() -> Void { io.write_text("missing/folder/a.txt", "a"); });
                attempt("bytes", fn() -> Void { print(bytes.get(bytes.encode("a"), 1)); });
                attempt("slice", fn() -> Void { bytes.slice(bytes.encode("a"), 1, 1); });
                attempt("stream", fn() -> Void { stream.close(stream.open_read("missing.bin")); });
                attempt("date", fn() -> Void { print(date.to_text(date.add_days(date.parse("9999-12-31").value, 1))); });
                attempt("clamp", fn() -> Void { print(math.clamp(1, 3, 2)); });
                attempt("lock", fn() -> Void { let guard = concurrent.rwlock_create(); concurrent.rwlock_read_lock(guard); concurrent.rwlock_write_lock(guard); });
                let less = 0 - 1;
                attempt("capacity", fn() -> Void { let list = List<Int>(less); print(list.count); });
                attempt("ring", fn() -> Void { let ring = RingBuffer<Int>(less + 1); print(ring.count); });
                attempt("channel", fn() -> Void { let values = Channel<Int>(less); print(values.count); });
                attempt("bits", fn() -> Void { let bits = BitSet(less); print(bits.capacity); });
                let services = di.create_collection();
                di.add_singleton<Service>(services);
                let provider = di.build_provider(services);
                attempt("service", fn() -> Void { di.get_required<Service>(provider); });
                try { di.get_required<Text>(provider); }
                catch VelaDependencyInjectionException error { print(error.message); }
            }
            """);

        Assert.Equal("", result.Error);
        Assert.Equal(0, result.ExitCode);
        Assert.Collection(result.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'),
            static line => Assert.Equal("""{"año":2027,"nombre":"Íñigo \u003Cb\u003E","size":0.5}""", line),
            static line => Assert.Equal("\"ñ\"", line),
            static line => Assert.Equal("json: Invalid arithmetic operation 'Double division by zero'. (failure.vela:19:72)", line),
            static line => Assert.Matches(@"^io: Could not find a part of the path '.*a\.txt'\. \(failure\.vela:20:34\)$", line),
            static line => Assert.Equal("bytes: Index 1 is outside the valid range [0, 0] for length 1. (failure.vela:21:43)", line),
            static line => Assert.Equal("slice: Index 1 is outside the valid range [0, 0] for length 1. (failure.vela:22:37)", line),
            static line => Assert.Matches(@"^stream: Could not find file '.*missing\.bin'\. \(failure\.vela:23:51\)$", line),
            static line => Assert.Equal("date: Arithmetic overflow during 'Date addition'. (failure.vela:24:55)", line),
            static line => Assert.Equal("clamp: Invalid arithmetic operation 'clamp with a minimum greater than the maximum'. (failure.vela:25:43)", line),
            static line => Assert.Equal("lock: This thread already holds the lock. (failure.vela:26:112)", line),
            static line => Assert.Equal("capacity: A capacity cannot be less than 0, but received -1. (failure.vela:28:51)", line),
            static line => Assert.Equal("ring: A capacity cannot be less than 1, but received 0. (failure.vela:29:47)", line),
            static line => Assert.Equal("channel: A capacity cannot be less than 0, but received -1. (failure.vela:30:52)", line),
            static line => Assert.Equal("bits: A capacity cannot be less than 0, but received -1. (failure.vela:31:47)", line),
            static line => Assert.Matches(@"^service: Could not find file '.*missing\.txt'\. \(failure\.vela:10:40\)$", line),
            static line => Assert.Equal("No service for type 'System.String' has been registered. (failure.vela:36:11)", line));
    }

    [Fact]
    public void APackageMethodIsCalledInsideAHandlerAndKeepsItsLiterals()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            include vela.core.nuget as nuget;
            fn main() -> Void {
                let text = "a";
                print(nuget.call<Text>("Hashes", "Hashes.Api.Hash", text, 4, -1));
                print(nuget.call<Text>("Hashes", "Hashes.Api.Hash", text, 4, -1));
                print(nuget.call<Text>("Hashes", "Hashes.Api.Hash", text, 5, -1));
            }
            """, "failure.vela"), new VelaCompileOptions { NuGet = [new VelaNuGetReference("Hashes", "1.0.0")] });

        Assert.False(compilation.HasErrors, string.Join('\n', compilation.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("Call0(string value0, string sourceLocation) { try { return VelaData.ManagedResult<string>(VelaPackage0::@Hashes.@Api.@Hash(value0, 4, ", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__VelaManagedCalls.Call0(text, \"failure.vela:5:11\")", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__VelaManagedCalls.Call1(text, \"failure.vela:6:11\")", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Call2", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AQueryParameterIsAScalar()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            include vela.core.http as http;
            record Item { id: Int; }
            fn main() -> Void { http.describe_query<Item>(http.create_server("127.0.0.1", 0), "GET", "/", "id", "", true); }
            """, "failure.vela"));

        Assert.Equal("VEL3045", Assert.Single(compilation.Diagnostics).Code);
    }

    [Fact]
    public void ACatchReadsTheKindAndTheCodeOfADatabaseFailure()
    {
        var generated = Compile("""
            fn main() -> Void {
                try { print("work"); }
                catch VelaDatabaseException error { print(error.kind + error.code + error.message); }
                catch VelaAssertionException error { print(error.message); }
                catch VelaConcurrencyException error { print(error.message); }
            }
            """).GeneratedSource;

        Assert.Contains("error.Kind", generated, StringComparison.Ordinal);
        Assert.Contains("error.Code", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyADatabaseFailureHasAKind()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn main() -> Void {
                try { print("work"); }
                catch VelaIoException error { print(error.kind); }
            }
            """, "failure.vela"));

        Assert.Contains(compilation.Diagnostics, static item => item.Code == "VEL3009" && item.Message.Contains("'kind'", StringComparison.Ordinal));
    }

    internal static VelaCompilation Compile(string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "failure.vela"));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        return compilation;
    }

    /// <summary>Runs a program as <c>vela run</c> does, and reads its output as UTF-8.</summary>
    internal static Task<(int ExitCode, string Output, string Error)> RunAsync(string code, params (string Name, string Value)[] variables) =>
        RunWithInputAsync(code, null, variables);

    /// <summary>Runs a program that reads <paramref name="input"/> as UTF-8.</summary>
    internal static async Task<(int ExitCode, string Output, string Error)> RunWithInputAsync(string code, string? input, params (string Name, string Value)[] variables)
    {
        var compilation = Compile(code);
        var service = new VelaBuildService(RuntimeProject("Vela.Runtime"), httpRuntimeProjectPath: RuntimeProject("Vela.Http.Runtime"),
            sqliteRuntimeProjectPath: RuntimeProject("Vela.Sqlite.Runtime"), duckDbRuntimeProjectPath: RuntimeProject("Vela.DuckDb.Runtime"),
            yamlRuntimeProjectPath: RuntimeProject("Vela.Yaml.Runtime"));
        using var prepared = await service.PrepareRunAsync(compilation, "Failure", "runtime-failure-tests-" + code.GetHashCode(StringComparison.Ordinal));
        Assert.True(prepared.Succeeded, prepared.BuildOutput.StandardOutput + prepared.BuildOutput.StandardError);

        var start = new ProcessStartInfo("dotnet", ["exec", prepared.EntryAssemblyPath!])
        {
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false
        };
        start.Environment.Remove("VELA_BACKTRACE");
        foreach (var (name, value) in variables)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null)
        {
            await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(input));
            process.StandardInput.Close();
        }

        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }

    internal static string RuntimeProject(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", name, name + ".csproj");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Unable to locate the Vela runtime project.");
    }
}
