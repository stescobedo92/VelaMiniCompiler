using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Compiler and generated-program coverage for collections, DI, Swagger, and advanced GUI calls.</summary>
[Collection("GeneratedBuildGroup")]
public sealed class ExpansionFeaturesTests
{
    [Fact]
    public async Task AdvancedCollectionsRunWithLanguageSemantics()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            include vela.core;
            fn main() -> Int {
                var ordered = OrderedMap<Text, Int>();
                ordered["second"] = 2;
                ordered.set("first", 1);
                ordered["second"] = 22;
                for (key, value) in ordered { print(key); print(value); }

                var groups = MultiMap<Text, Text>();
                groups.add("admins", "Ada");
                groups.add("admins", "Mira");
                print(groups.value_count());
                print(groups.get_all("admins").count);

                var cache = LruCache<Text, Int>(2);
                cache.set("a", 1);
                cache.set("b", 2);
                print(cache.try_get("a").value);
                cache.set("c", 3);
                print(cache.contains("b"));
                print(cache.capacity);

                var trie = Trie<Int>();
                trie.set("car", 3);
                trie.set("card", 4);
                print(trie.keys_with_prefix("car").count);
                print(trie.longest_prefix("cardinal").value);

                var sets = UnionFind<Text>();
                sets.union("a", "b");
                sets.union("b", "c");
                print(sets.connected("a", "c"));
                print(sets.set_count());
                return 0;
            }
            """);

        Assert.Equal(["second", "22", "first", "1", "2", "2", "1", "False", "2", "2", "card", "True", "1"], lines);
    }

    [Fact]
    public async Task DependencyInjectionRunsCompositionRootScopesKeyedServicesAndConstructorInjection()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            include vela.core;
            include vela.core.di as di;

            interface IClock { fn label() -> Text; }
            class FakeClock() implements IClock { fn label() -> Text { return "fake"; } }
            interface IGreeter { fn greet(name: Text) -> Text; }
            class FriendlyGreeter(clock: IClock, suffix: Text = "!") implements IGreeter {
                fn greet(name: Text) -> Text { return clock.label() + " " + name + suffix; }
            }
            class ScopedToken() { fn marker() -> Int { return 7; } }

            fn main() -> Int {
                let services = di.create_collection();
                di.add_singleton<IClock, FakeClock>(services);
                di.add_transient<IGreeter, FriendlyGreeter>(services);
                di.add_scoped_factory<ScopedToken>(services, fn(provider: ServiceProvider) -> ScopedToken { return ScopedToken(); });
                di.add_keyed_singleton_instance<Text>(services, "label", "primary");
                let provider = di.build_provider(services, true);
                let scope = di.create_scope(provider);
                let scoped = di.scope_provider(scope);
                let greeter = di.get_required<IGreeter>(scoped);
                print(greeter.greet("Ada"));
                let first = di.get_required<ScopedToken>(scoped);
                let second = di.get_required<ScopedToken>(scoped);
                print(first == second);
                print(first.marker());
                print(di.get_required_keyed<Text>(scoped, "label"));
                di.dispose_scope(scope);
                di.dispose(provider);
                return 0;
            }
            """);

        Assert.Equal(["fake Ada!", "True", "7", "primary"], lines);
    }

    [Fact]
    public void DependencyInjectionRejectsAutomaticRegistrationForNonClass()
    {
        var compilation = Compile("""
            include vela.core.di as di;
            fn main() -> Int {
                let services = di.create_collection();
                di.add_singleton<Text>(services);
                return 0;
            }
            """);

        Assert.Contains(compilation.Diagnostics, static item => item.Code == "VEL3006" && item.Message.Contains("declared Vela class", StringComparison.Ordinal));
    }

    [Fact]
    public void SwaggerAndAdvancedGuiOperationsCompileToRuntimeCalls()
    {
        var compilation = Compile("""
            include vela.core.http as http;
            include vela.core.gui as gui;
            fn main() -> Int {
                let server = http.create_server("127.0.0.1", 0);
                http.use_swagger(server, "Demo", "v1", "Demo API");
                http.describe(server, "GET", "/health", "Health", "Checks health.", "System", "", "{}", false);
                http.get(server, "/health", fn() -> Text { return "{}"; });

                let form = gui.create_form("Demo", 640, 420);
                let tabs = gui.add_tabs(form, 0, 0, 600, 320);
                let panel = gui.add_panel(form, "column", 8, 0, 0, 560, 240);
                let label = gui.add_label(form, "Hello", 0, 0);
                gui.panel_add(panel, label);
                gui.tabs_add(tabs, "Main", panel);
                let tree = gui.add_tree(form, 0, 0, 220, 240);
                gui.tree_add(tree, "src/main.vela");
                let timer = gui.add_timer(form, 500);
                gui.timer_start(timer);
                gui.clipboard_set(form, gui.tree_selected(tree));
                return gui.tabs_selected(tabs);
            }
            """);

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("VelaHttp.UseSwagger(", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaHttp.DescribeRoute(", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaGuiComponents.AddTabs(", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaGuiComponents.TreeAdd(", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaGuiComponents.ClipboardSet(", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiTemplateEnablesSwaggerByDefault()
    {
        var root = Path.Combine(Path.GetTempPath(), "vela-expansion-template-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = VelaProjectTemplate.Create("api", "SwaggerDemo", root);
            var source = File.ReadAllText(Path.Combine(project, "src", "main.vela"));
            Assert.Contains("http.use_swagger", source, StringComparison.Ordinal);
            Assert.Contains("http.describe", source, StringComparison.Ordinal);
            Assert.Contains("/swagger", source, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static VelaCompilation Compile(string code) => VelaCompiler.Compile(new SourceText(code, "expansion.vela"));
}
