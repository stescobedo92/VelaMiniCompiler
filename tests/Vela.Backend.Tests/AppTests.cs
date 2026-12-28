using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class AppTests
{
    private const string Tasks = """
        include vela.core.app as app;

        enum Filter { All, Open }
        record Item { id: Int; title: Text; done: Bool; }
        record State { items: List<Item>; draft: Text; filter: Filter; note: Text; detail: Int?; }
        enum Action {
            Draft(text: Text), Add, Toggle(id: Int, done: Bool), Choose(index: Int), Open(id: Int), Back,
            Fetch, Fetched(result: Result<AppResponse, Text>), Tick, Saved
        }

        async fn save(title: Text) -> Void {
            app.save("last", title);
        }

        fn update(state: State, action: Action, context: AppContext<Action>) -> State {
            match action {
                case Draft(text) { return state with { draft: text }; }
                case Add {
                    let items = state.items.copy();
                    items.append(Item(items.count + 1, state.draft, false));
                    context.perform(save(state.draft), fn() -> Action { return Action.Saved; });
                    return state with { items: items, draft: "" };
                }
                case Toggle(id, done) {
                    let items = Vector<Item>();
                    for item in state.items { items.append(if item.id == id { item with { done: done } } else { item }); }
                    return state with { items: items };
                }
                case Choose(index) { return state with { filter: if index == 0 { Filter.All } else { Filter.Open } }; }
                case Open(id) { return state with { detail: some<Int>(id) }; }
                case Back { return state with { detail: none<Int>() }; }
                case Fetch {
                    context.perform(app.request_async("GET", "https://example.com/tasks", timeout_ms: 1000), Action.Fetched);
                    context.after(5, Action.Tick);
                    return state with { note: "loading" };
                }
                case Fetched(result) {
                    match result {
                        case Ok(response) { return state with { note: $"{response.status} {response.body}" }; }
                        case Err(message) { return state with { note: message }; }
                    }
                }
                case Tick { return state with { note: state.note + "."}; }
                case Saved { return state with { note: "saved " + app.load("last").value }; }
            }
        }

        fn row(item: Item) -> View<Action> {
            let id = item.id;
            return app.row([
                app.check(item.title, item.done, fn(done: Bool) -> Action { return Action.Toggle(id, done); }),
                app.button("Open " + item.title, Action.Open(id)).muted()
            ]).key($"{id}");
        }

        fn view(state: State) -> View<Action> {
            if state.detail.has_value {
                return app.screen("Task", [app.text($"Number {state.detail.value}")], back: Action.Back);
            }

            let rows = Vector<View<Action>>();
            for item in state.items {
                if state.filter == Filter.All || !item.done { rows.append(row(item)); }
            }

            return app.screen("Tasks", [
                app.heading("Your tasks"),
                app.input("Title", state.draft, Action.Draft).on(Action.Add),
                app.button("Add", Action.Add).primary().enabled(state.draft != ""),
                app.select("Show", ["All", "Open"], if state.filter == Filter.All { 0 } else { 1 }, Action.Choose),
                app.column(rows),
                if state.note == "" { app.empty() } else { app.text(state.note).muted() },
                app.divider(),
                app.link("Help", "https://example.com/help"),
                app.progress(40)
            ]);
        }

        fn initial() -> State {
            return State(Vector<Item>(), "", Filter.All, "", none<Int>());
        }

        """;

    [Fact]
    public async Task AppBuildsOnlyTheRowsInTheSelectedWindow()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            include vela.core.app as app;
            fn update(state: Int, action: Int, ctx: AppContext<Int>) -> Int {
                if action == 0 { ctx.batch([1, 2]); }
                return state + action;
            }
            fn row(index: Int) -> View { return app.text($"row {index}"); }
            fn view(state: Int) -> View {
                return app.memo("list", state, fn() -> View {
                    return app.virtual_list(10000, state, 2, row);
                });
            }
            fn main() -> Void {
                let t = app.test(0, update, view);
                t.send(0);
                print(t.screen());
            }
            """);
        Assert.Equal(["row 3", "row 4"], lines.Select(static line => line.Trim()));
    }

    [Fact]
    public async Task AnApplicationRunsInATest()
    {
        var lines = await LanguageFeatureTests.RunAsync(Tasks + """
            async fn main() -> Int {
                let test = app.test(initial(), update, view);
                print(test.screen());
                test.write("Title", "bread");
                test.click("Add");
                test.write("Title", "milk");
                test.submit("Title");
                await test.settled_async();
                test.check("bread", true);
                print(test.screen());
                test.choose("Show", "Open");
                print(test.screen());
                test.click("Open milk");
                print(test.screen());
                print($"{test.back()} {test.back()} {test.state.items.count}");
                test.respond("GET", "https://example.com/tasks", 200, "two");
                test.send(Action.Fetch);
                print(test.state.note);
                await test.settled_async();
                print(test.state.note);
                print(app.platform());
                print($"{app.is_online()} {app.remove("last")} {app.load("last").has_value}");
                return 0;
            }
            """);

        Assert.Equal(
        [
            "== Tasks ==", "# Your tasks", "Title: []", "(Add) (disabled)", "Show: <All>", "---", "Help -> https://example.com/help", "40%",
            "== Tasks ==", "# Your tasks", "Title: []", "(Add) (disabled)", "Show: <All>", "[x] bread", "(Open bread)", "[ ] milk", "(Open milk)", "saved milk", "---", "Help -> https://example.com/help", "40%",
            "== Tasks ==", "# Your tasks", "Title: []", "(Add) (disabled)", "Show: <Open>", "[ ] milk", "(Open milk)", "saved milk", "---", "Help -> https://example.com/help", "40%",
            "< Task ==", "Number 2",
            "True False 2", "loading", "200 two.", "test", "True True False"
        ], lines.Select(static line => line.Trim()));
    }

    [Fact]
    public async Task AnUpdateFunctionWithoutWorkAndAStartAction()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            include vela.core.app as app;
            fn update(count: Int, step: Int) -> Int { return count + step; }
            fn view(count: Int) -> View<Int> { return app.card([app.text($"{count}"), app.button("+", 1), app.button("-", -1).danger()]); }
            fn quiet(count: Int) -> View { return app.text($"{count}"); }
            fn main() -> Int {
                let test = app.test(view: view, update: update, state: 5, start: 10);
                test.click("+");
                test.click("+");
                test.click("-");
                print(test.screen());
                print(app.test(3, update, quiet).screen());
                return 0;
            }
            """);
        Assert.Equal(["16", "(+)", "(-)", "3"], lines);
    }

    [Theory]
    [InlineData("""app.button("a", fn() -> Void { })""", "VEL3002", "must be a value")]
    [InlineData("""app.column([app.button("a", 1), app.button("b", "two")])""", "VEL3002", "expected View<Int>, found View<Text>")]
    [InlineData("""app.input("a", "b", fn(text: Text) -> Void { })""", "VEL3002", "must be fn(Text) -> Action")]
    [InlineData("""app.input("a", "b", fn(value: Int) -> Int { return value; })""", "VEL3002", "must be fn(Text) -> Action")]
    [InlineData("""app.check("a", "b", fn(value: Bool) -> Int { return 1; })""", "VEL3002", "expected Bool, found Text")]
    [InlineData("""app.select("a", [1], 0, fn(value: Int) -> Int { return value; })""", "VEL3002", "expected List<Text>, found List<Int>")]
    [InlineData("""app.text(5)""", "VEL3002", "expected Text, found Int")]
    [InlineData("""app.text("a").blink()""", "VEL3009", "'blink'")]
    [InlineData("""app.button("a", 1).on("b")""", "VEL3002", "expected Int, found Text")]
    [InlineData("""app.screen("a", [app.button("a", 1)], back: "b")""", "VEL3002", "expected View<Int>, found View<Text>")]
    [InlineData("""app.screen("a", [app.text("a")], exit: 1)""", "VEL3023", "no parameter named 'exit'")]
    [InlineData("""app.column(["a"])""", "VEL3002", "expected List<View>, found List<Text>")]
    [InlineData("""app.window("a")""", "VEL3005", "window")]
    [InlineData("""app.run(1, wrong, screen)""", "VEL3002", "must be fn(Int, Action) -> Int")]
    [InlineData("""app.run(1, update, update)""", "VEL3002", "must be fn(Int) -> View<Int>")]
    [InlineData("""app.run(1, update, other)""", "VEL3002", "must be fn(Int) -> View<Int>")]
    [InlineData("""app.run(1, update, screen, start: "a")""", "VEL3002", "expected Int, found Text")]
    [InlineData("""app.run(1, update)""", "VEL3023", "'view'")]
    [InlineData("""app.run(1, waits, screen)""", "VEL3002", "waits for a Future")]
    public void MistakesHaveOneClearMessage(string expression, string code, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.app as app;
            fn update(count: Int, step: Int) -> Int { return count + step; }
            fn wrong(count: Int) -> Int { return count; }
            fn screen(count: Int) -> View<Int> { return app.button("a", 1); }
            fn other(count: Int) -> View<Text> { return app.button("a", "b"); }
            fn waits(count: Int, step: Int, context: AppContext<Int>) -> Int { {{(expression.Contains("waits", StringComparison.Ordinal) ? "context.perform(5, fn(n: Int) -> Int { return n; });" : "")}} return count; }
            fn main() -> Void { let value = {{expression}}; }
            """, "app.vela"));
        var diagnostic = Assert.Single(compilation.Diagnostics, static item => item.Severity == Vela.Core.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(code, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AVariantWithDataIsAFunction()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            enum Shape { Circle(radius: Int), Box(width: Int, height: Int), Dot }
            fn area(shape: Shape) -> Int {
                return match shape { case Circle(r) => 3 * r * r, case Box(w, h) => w * h, case Dot => 0 };
            }
            fn apply(make: Fn<(Int), Shape>, size: Int) -> Int { return area(make(size)); }
            fn main() -> Int {
                let box = Shape.Box;
                print($"{apply(Shape.Circle, 2)} {area(box(3, 4))} {area(Shape.Dot)}");
                return 0;
            }
            """);
        Assert.Equal(["12 12 0"], lines);
    }
}
