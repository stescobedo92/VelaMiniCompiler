using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class HttpJsonPerformanceTests
{
    private const string Program = """
        include vela.core.http as web;
        include vela.core.json as codec;
        include vela.concurrent as concurrent;
        record Item { @required name: Text; }
        fn echo(request: HttpRequest) -> HttpResponse {
            match codec.read<Item>(request.body) {
                case Ok(item) { return web.with_header(web.created("/items/1", codec.serialize(item)), "X-Mode", "json"); }
                case Err(problem) { return web.response(400, problem); }
            }
        }
        fn get(request: HttpRequest) -> HttpResponse {
            return web.response(200, codec.serialize(Item("día")));
        }
        async fn main() -> Void {
            let server = web.create_server("127.0.0.1", 0);
            web.route(server, "POST", "/items", echo);
            web.route(server, "GET", "/items", get);
            let port = web.start(server);
            defer web.stop(server);
            let url = $"http://127.0.0.1:{port}/items";
            let token = concurrent.create();
            let text = await web.request_get_async(url, 9000, token);
            print(await web.request_post_async(url, text, "application/json", 9000, token));
            let page = await web.request_get_detailed_async(url, "", 9000, token);
            print(codec.deserialize<Item>(page.body).value.name);
            let made = await web.request_post_detailed_async(url, text, "", 9000, token);
            print(made.status);
            print(codec.read_partial<Item>(made.body).is_ok);
            for bad in ["{\"name\":\" \"}", "{\"name\":\"a\",\"name\":\"b\"}", "{\"extra\":2}", "{}"] {
                let rejected = await web.request_send_async("POST", url, bad, "", 9000, 0, token);
                print(rejected.body);
            }
            let stream = await web.request_stream_async(url, "", 9000, token);
            print(await web.stream_read_async(stream, 1, token));
            web.stream_close(stream);
            concurrent.cancel(token);
            try { print(await web.request_get_async(url, 9000, token)); }
            catch VelaCancellationException error { print(error.source_location.has_value); }
        }
        """;

    [Fact]
    public async Task GeneratedRoutesAndAsyncClientUseTheTypedCodecsAndKeepValidation()
    {
        var generated = GeneratedProgram.Generate(Program, optimize: true);
        Assert.Contains(".ReadJson<Item,", generated, StringComparison.Ordinal);
        Assert.Contains(".DeserializeJson<Item,", generated, StringComparison.Ordinal);
        Assert.Contains("VelaHttpResults.CreatedJson<Item,", generated, StringComparison.Ordinal);
        Assert.Contains("VelaHttpResults.ResponseJson<Item,", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaJson.Serialize<", generated, StringComparison.Ordinal);
        // The SDK may embed the source referenced by #line, so give the generated program a real source path.
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "items.vela");
            await File.WriteAllTextAsync(path, Program);
            var output = await LanguageFeatureTests.RunAsync(VelaCompiler.Compile(new SourceText(Program, path)));
            Assert.Equal([
                """{"name":"día"}""", "día", "201", "True", "name: it must not be empty",
                "name: the field appears twice", "unknown field 'extra'", "name: the field is missing", "{", "True"
            ], output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void TextVariablesAndUnrelatedBodyFieldsKeepTheirTextPath()
    {
        var generated = GeneratedProgram.Generate("""
            include vela.core.http as web;
            include vela.core.json as codec;
            record Item { body: Text; }
            fn reply(item: Item) -> HttpResponse {
                let text = codec.serialize(codec.deserialize<Item>(item.body).value);
                return web.response(200, text);
            }
            fn main() -> Void { }
            """, optimize: true);
        Assert.Contains("VelaJson.Deserialize<Item,", generated, StringComparison.Ordinal);
        Assert.Contains("VelaJson.Serialize<Item,", generated, StringComparison.Ordinal);
        Assert.Contains("VelaHttpResults.Response(", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("web.response(200, codec.serialize(1))", "VEL3045")]
    [InlineData("web.response(200, codec.serialize<Item>(Item(1)))", "VEL3006")]
    [InlineData("web.response(200, codec.serialize(value: Item(1)))", "VEL3023")]
    [InlineData("web.response(200, codec.read<Item>(request))", "VEL3002")]
    [InlineData("web.request_get_async(\"url\", 10, 1)", "VEL3002")]
    public void FusionDoesNotBypassCallChecks(string call, string diagnostic)
    {
        var compilation = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.http as web;
            include vela.core.json as codec;
            record Item { id: Int; }
            fn check(request: HttpRequest) -> Void { {{call}}; }
            fn main() -> Void { }
            """, "checks.vela"));
        Assert.Contains(compilation.Diagnostics, error => error.Code == diagnostic);
    }
}
