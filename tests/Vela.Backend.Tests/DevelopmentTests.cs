using Vela.Backend.Portable;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class DevelopmentTests
{
    private static VelaSourceDocument Unit(string path, string text, string? package = null) =>
        new(new SourceText(text, path), package);

    [Theory]
    [InlineData("record Item { private value: Int; }", "Item(3).value")]
    [InlineData("record Item { private fn cost() -> Int { return 3; } }", "Item().cost()")]
    [InlineData("class Item() { private fn cost() -> Int { return 3; } }", "Item().cost()")]
    [InlineData("class Item() { private value: Int = 3; }", "Item().value")]
    public void PrivateMembersAreLimitedToTheDeclaringType(string declaration, string use)
    {
        var result = VelaCompiler.Compile(new SourceText(declaration + " fn main() -> Int { return " + use + "; }"));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3043");
    }

    [Fact]
    public void InternalMethodIsNotExportedWithPublicType()
    {
        var result = VelaCompiler.Compile([
            Unit("price.vela", "module pricing; public record Item { internal fn cost() -> Int { return 5; } }", "pricing"),
            Unit("main.vela", "include pricing; fn main() -> Int { return Item().cost(); }")]);
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3043");
    }

    [Fact]
    public void OnlyChangedInterfacesInvalidateTheirUsers()
    {
        var cache = new VelaSyntaxCache();
        var options = new VelaCompileOptions { SyntaxCache = cache };
        VelaSourceDocument[] inputs =
        [
            Unit("f.vela", "fn f() -> Int { let value = 1; return value; }"),
            Unit("g.vela", "fn g() -> Int { return f(); }"),
            Unit("unrelated.vela", "fn unrelated() -> Int { return 8; }"),
            Unit("main.vela", "fn main() -> Int { return g(); }")
        ];
        Assert.False(VelaCompiler.Compile(inputs, options: options).HasErrors);

        // A new body leaves every caller as it was. A new signature affects the function that names it, but not main.
        inputs[0] = Unit("f.vela", "fn f() -> Int { let value = 2; return value; }");
        AssertReused(3);
        inputs[0] = Unit("f.vela", "fn f(extra: Int = 1) -> Int { let value = extra; return value; }");
        AssertReused(2);
        inputs[0] = Unit("f.vela", "fn z() -> Int { return 2; }");
        Assert.True(VelaCompiler.Compile(inputs, options: options).HasErrors);

        void AssertReused(int expected)
        {
            var changed = VelaCompiler.Compile(inputs, options: options);
            Assert.Equal(expected, cache.ReusedFunctions);
            Assert.Equal(VelaCompiler.Compile(inputs).GeneratedSource, changed.GeneratedSource);
        }
    }

    [Theory]
    [InlineData("include vela.core.http as h; record Cycle { children: List<Cycle>; } fn main() -> Void { h.contract<Cycle>(h.create_server(\"127.0.0.1\", 0), \"GET\", \"/\", 200); }")]
    [InlineData("include vela.core.json as j; record Private { private id: Int; } fn main() -> Void { print(j.serialize(Private(3))); }")]
    [InlineData("include vela.core.sqlite as db; record Key { id: Int; } fn main() -> Void { let c = db.open(\":memory:\"); print(db.select_where<Key>(c, \"bad; name\", Key(1)).count); }")]
    public void InvalidContractsFailBeforeCodeGeneration(string source)
    {
        var result = VelaCompiler.Compile(new SourceText(source));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3045");
        Assert.Null(result.GeneratedSource);
    }

    [Theory]
    [InlineData("@role(\"\")")]
    [InlineData("@role(\"admin\") @role(\"reader\")")]
    [InlineData("@route(\"GET\", \"/other\")")]
    [InlineData("@policy")]
    [InlineData("@policy()")]
    [InlineData("@policy(\"allowed\")")]
    [InlineData("@policy(missing)")]
    [InlineData("@policy(index)")]
    [InlineData("@policy(hidden)")]
    [InlineData("@policy(optional)")]
    [InlineData("@policy(allowed, missing)")]
    [InlineData("@policy(allowed) @policy(allowed)")]
    [InlineData("@anonymous(allowed)")]
    [InlineData("@anonymous @role(\"admin\")")]
    [InlineData("@anonymous @policy(allowed)")]
    public void ControllerMetadataCannotSilentlyWeakenAuthorization(string metadata)
    {
        var result = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.http as http;
            @controller("/api")
            class Api() {
                {{metadata}}
                @route("GET", "/items")
                fn index(req: HttpRequest) -> HttpResponse { return http.response(200, "{}"); }
                fn allowed(req: HttpRequest) -> Bool { return true; }
                private fn hidden(req: HttpRequest) -> Bool { return true; }
                fn optional(req: HttpRequest) -> Bool? { return none<Bool>(); }
            }
            fn main() -> Void { http.controller(http.create_server("127.0.0.1", 0), Api()); }
            """));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3026");
        Assert.Null(result.GeneratedSource);
    }

    [Theory]
    [InlineData("/api/items", "", "/api/items")]
    [InlineData("/api/items/", "", "/api/items")]
    [InlineData("/api/items", "/{id}", "/api/items/{id}")]
    [InlineData("", "", "/")]
    [InlineData("/", "", "/")]
    public void AnEmptyRouteIsThePathOfTheController(string prefix, string path, string expected)
    {
        var result = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.http as http;
            @controller("{{prefix}}")
            class Items() {
                @route("GET", "{{path}}")
                fn index(req: HttpRequest) -> HttpResponse { return http.response(200, "[]"); }
            }
            fn main() -> Void { http.controller(http.create_server("127.0.0.1", 0), Items()); }
            """));
        Assert.Empty(result.Diagnostics);
        Assert.Contains($"s.Route(\"GET\", \"{expected}\", c.index);", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@policy(lock)", ", VelaRouteAccess.For(null, VelaRouteAccess.Policy(c.@lock)));")]
    [InlineData("@role(\"admin\") @policy(lock, later)", ", VelaRouteAccess.For(\"admin\", VelaRouteAccess.Policy(c.@lock), VelaRouteAccess.PolicyAsync(c.later)));")]
    [InlineData("@anonymous", ", VelaRouteAccess.Anonymous);")]
    [InlineData("@since(\"0.8.0\")", ", c.index);")]
    public void ARouteSaysWhoCanCallIt(string metadata, string expected)
    {
        var result = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.http as http;
            @controller("/api")
            class Api() {
                {{metadata}}
                @route("GET", "/items")
                fn index(req: HttpRequest) -> HttpResponse { return http.response(200, http.claim(req, "company")); }
                fn lock(req: HttpRequest) -> Bool { return http.has_role(req, "reader"); }
                async fn later(req: HttpRequest) -> Bool { return req.subject == "ada"; }
            }
            fn main() -> Void {
                let server = http.create_server("127.0.0.1", 0);
                http.use_jwt_keys(server, "issuer", "api", fn() -> Text { return "keys"; });
                http.use_jwt_public_keys(server, "issuer", "api", fn() -> Text { return "keys"; });
                http.controller(server, Api());
                print(http.issue_token(server, "ada", Vector<Text>(), 5));
                print(http.issue_token(server, "ada", Vector<Text>(), 5, HashMap<Text, Text>()));
            }
            """));
        Assert.False(result.HasErrors, string.Join('\n', result.Diagnostics.Select(static item => item.Message)));
        Assert.Contains(expected, result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains(".UseJwtPublicKeys(\"issuer\", \"api\", ", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Humanizer.Core = { version = \"2.*\" }")]
    [InlineData("Humanizer.Core = { version = \"[2,3)\" }")]
    [InlineData("Humanizer.Core = { version = \"2.14.1\", source = \"https://example.invalid\" }")]
    [InlineData("Humanizer.Core = { version = \"2.14.1\" }\nhumanizer.core = { version = \"2.14.1\" }")]
    public void NuGetRequiresAnUnambiguousPinnedIdentity(string reference)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            File.WriteAllText(Path.Combine(directory.FullName, "src", "main.vela"), "fn main() -> Void {}");
            File.WriteAllText(Path.Combine(directory.FullName, "vela.toml"),
                "[package]\nname = \"app\"\nversion = \"1.0.0\"\nkind = \"application\"\n[nuget]\n" + reference);
            var error = Assert.Throws<VelaPackageException>(() => VelaPackageResolver.LoadManifest(directory.FullName));
            Assert.Contains("NuGet", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("demo = { path = \"../de\0mo\" }", "a null character in its path")]
    [InlineData("demo = { path = \"../de\\u0000mo\" }", "a null character in its path")]
    [InlineData("demo = { version = \"1.0.0\", source = \"../fe\\u0000ed\" }", "a source that is empty or has a null character")]
    [InlineData("demo = { version = \"1.0.0\", source = \"file:///tmp/a%00b\" }", "a source that is empty or has a null character")]
    [InlineData("demo = { version = \"1.0.0\", source = \" \" }", "a source that is empty or has a null character")]
    [InlineData("demo = { version = \"1.0.0\", source = \"https://someone:hidden@feed.example/\" }", "a user name or a password in its source")]
    public void ADependencyWithAnAddressThatCannotBeUsedNamesTheLine(string dependency, string problem)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            File.WriteAllText(Path.Combine(directory.FullName, "src", "main.vela"), "fn main() -> Void {}");
            File.WriteAllText(Path.Combine(directory.FullName, "vela.toml"),
                "[package]\nname = \"app\"\nversion = \"1.0.0\"\nkind = \"application\"\n[dependencies]\n" + dependency);
            var error = Assert.Throws<VelaPackageException>(() => VelaPackageResolver.LoadManifest(directory.FullName));
            Assert.Contains($"vela.toml:6: dependency 'demo' has {problem}.", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void PortableLoweringFoldsConstantsAndRetainsCheckedOperations()
    {
        var result = VelaCompiler.Compile(new SourceText("public fn scale(n: Int) -> Int { return n * (4 + 2); } fn main() -> Int { return scale(7); }"));
        var module = VelaPortable.Emit(result);
        Assert.Contains("@llvm.smul.with.overflow.i32(i32 %v0, i32 6)", module.Ir, StringComparison.Ordinal);
        Assert.Contains("call void @llvm.trap()", module.Ir, StringComparison.Ordinal);
        Assert.Contains("int32_t vela_scale(int32_t);", module.Header, StringComparison.Ordinal);
        var unsupported = VelaCompiler.Compile(new SourceText("fn main() -> Int { print(7); return 0; }"));
        Assert.Throws<NotSupportedException>(() => VelaPortable.Emit(unsupported));
    }
}
