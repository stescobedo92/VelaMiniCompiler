using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Calls: generic methods, default values and functions that are values.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class CallTests
{
    [Fact]
    public async Task AMethodCanHaveTypeParameters()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            interface Mapper {
                fn change<T, R>(items: List<T>, step: Fn<(T), R>) -> List<R>;
                fn largest<T: Comparable>(first: T, second: T) -> T;
            }
            class Box<T>(value: T) implements Mapper {
                var value: T = value;
                fn change<A, B>(items: List<A>, step: Fn<(A), B>) -> List<B> {
                    let result: List<B> = [];
                    for item in items { result.append(step(item)); }
                    return result;
                }
                fn largest<V: Comparable>(first: V, second: V) -> V { if first > second { return first; } return second; }
                fn map<R>(step: Fn<(T), R>) -> Box<R> { return Box<R>(step(self.value)); }
                async fn later<R>(result: R) -> R { return result; }
            }
            record Pair { left: Int; fn wrap<T>(item: T, times: Int = 2) -> List<T> { let all: List<T> = []; for i in 0..times { all.append(item); } return all; } }
            struct Point { x: Int; fn sum<N: Numeric>(first: N, second: N) -> N { return first + second; } }
            fn use_mapper<M: Mapper>(mapper: M) -> Int { return mapper.largest(4, 9); }

            async fn main() -> Int {
                let box = Box("vela");
                let mapper: Mapper = box;
                print(mapper.change([1, 2], fn(n: Int) -> Text { return $"n{n}"; })[1]);
                print(mapper.largest<Text>("a", "b"));
                print(use_mapper(box));
                print(box.map(fn(text: Text) -> Int { return 4; }).map(fn(n: Int) -> Long { return Long(n) * 2L; }).value);
                print(await box.later(1.5));
                print(Pair(1).wrap("x").count + Pair(1).wrap(item: 1, times: 3).count);
                print(Point(1).sum(2L, 3));
                box.value = "changed";
                print(box.value);
                return 0;
            }
            """);
        Assert.Equal(["n2", "b", "9", "8", "1.5", "5", "5", "changed"], lines);
    }

    [Theory]
    [InlineData("print(box.pick<Int, Int>(1));", "VEL3006", "Method 'pick' expects 1 type argument(s), but received 2.")]
    [InlineData("print(box.pick(nil));", "VEL3006", "Cannot infer generic type parameter 'T' for method 'pick'.")]
    [InlineData("print(box.order(box, box) == box);", "VEL3037", "'Comparable'")]
    [InlineData("let f = same; print(f(1));", "VEL3006", "Cannot infer the type arguments of the generic function 'same'")]
    [InlineData("let f = Box; print(f);", "VEL3001", "'Box' is a type, not a value.")]
    [InlineData("print(5(1));", "VEL3005", "A value of type 'Int' cannot be called.")]
    [InlineData("let n = 5; print(n(1));", "VEL3005", "'n' is a value of type 'Int', which cannot be called.")]
    [InlineData("let f: Fn<(Int), Int>? = nil; print(f(1));", "VEL3005", "cannot be called.")]
    [InlineData("let f = double; print(f(x: 1));", "VEL3023", "does not name its parameters")]
    [InlineData("let f = box.pick; print(f(1));", "VEL3009", "'pick' is a method of 'Box', not a value.")]
    [InlineData("print(self_default());", "VEL3001", "Unknown name 'hidden'")]
    public void MistakesHaveOneClearMessage(string statement, string code, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($$"""
            class Box(size: Int) {
                size: Int = size;
                fn pick<T>(value: T) -> T { return value; }
                fn order<T: Comparable>(first: T, second: T) -> T { return first; }
            }
            fn same<T>(value: T) -> T { return value; }
            fn double(x: Int) -> Int { return x * 2; }
            {{(statement.Contains("self_default", StringComparison.Ordinal) ? "fn self_default(value: Int = hidden) -> Int { return value; }" : "")}}
            fn main() -> Void { let box = Box(1); let hidden = 1; print(box.size + hidden); {{statement}} }
            """, "calls.vela"));
        var diagnostics = compilation.Diagnostics.Where(static item => item.Severity == DiagnosticSeverity.Error).DistinctBy(static item => (item.Span, item.Message));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(code, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("class Box<T>(value: T) { fn change<T>(value: T) -> T { return value; } }")]
    [InlineData("record Box<T> { value: T; fn change<T>(value: T) -> T { return value; } }")]
    [InlineData("interface Box<T> { fn change<T>(value: T) -> T; }")]
    [InlineData("fn change<T, T>(value: T) -> T { return value; }")]
    public void ATypeParameterIsDeclaredOnce(string declaration)
    {
        var compilation = VelaCompiler.Compile(new SourceText(declaration + " fn main() -> Void { }", "names.vela"));
        var diagnostic = Assert.Single(compilation.Diagnostics);
        Assert.Equal("VEL3000", diagnostic.Code);
        Assert.Equal("The type parameter 'T' is already declared.", diagnostic.Message);
    }

    [Fact]
    public void AnImplementationHasTheConstraintsOfTheInterface()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            interface Sorter { fn first<T: Comparable>(a: T, b: T) -> T; }
            class Simple() implements Sorter { fn first<T>(a: T, b: T) -> T { return a; } }
            fn main() -> Void { print(Simple().first(1, 2)); }
            """, "constraints.vela"));
        var diagnostic = Assert.Single(compilation.Diagnostics);
        Assert.Equal("VEL3022", diagnostic.Code);
        Assert.Contains("does not have the constraint", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADefaultValueCanBeNilOrAFunction()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            record Step { name: Text; }
            class Node(name: Text, next: Node? = nil, tags: List<Text> = []) {
                name: Text = name;
                next: Node? = next;
                tags: List<Text> = tags;
                last: Step? = nil;
            }
            fn greet(name: Text, title: Text? = nil) -> Text { return match title { case Some(t) => $"{t} {name}", case None => name }; }
            fn double(x: Int) -> Int { return x * 2; }
            fn same<T>(value: T) -> T { return value; }
            fn apply(x: Int, step: Fn<(Int), Int> = double) -> Int { return step(x); }
            fn convert<T>(value: T, step: Fn<(T), T> = same) -> T { return step(value); }
            fn collect<T>(value: T, step: Fn<(T), List<T>> = fn(item: T) -> List<T> { return [item, item]; }) -> Int { return step(value).count; }
            fn choose(value: Int, step: Fn<(Int), Int>? = nil) -> Int { if step.has_value { return step.value(value); } return value; }
            fn main() -> Void {
                let item = 3;
                let value = "outer";
                print(greet("Ana") + greet("Ana", some<Text>("Dr")));
                let node = Node("a");
                print(node.next.has_value);
                print(node.last.has_value);
                print(node.tags.count);
                print(apply(4) + apply(4, fn(x: Int) -> Int { return x; }));
                print(convert(value) + convert($"{item}"));
                print(collect(item) + collect(value));
                print(choose(5) + choose(5, some<Fn<(Int), Int>>(double)));
            }
            """);
        Assert.Equal(["AnaDr Ana", "False", "False", "0", "12", "outer3", "4", "15"], lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADefaultValueReadsTheParametersBeforeIt(bool debugHooks)
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn log(text: Text, value: Int) -> Int { print(text); return value; }
            async fn wait(value: Int) -> Int { return value; }
            fn area(width: Int, height: Long = width, scale: Int = log("scale", width) + 1) -> Long { return Long(width) * height * Long(scale); }
            fn twice<T>(first: T, second: T = first, all: List<T> = [first, second]) -> List<T> { return all; }
            fn later(base: Int, step: Fn<(Int), Int> = fn(x: Int) -> Int { return x + base; }) -> Int { return step(1); }
            class Room(width: Int, height: Int = width) { width: Int = width; height: Int = height; fn grow(by: Int, times: Int = by) -> Int { return self.width * by * times; } }
            async fn main() -> Int {
                print(area(log("width", 2)));
                print(area(height: Long(log("height", 5)), width: log("width", 3)));
                print(area(await wait(2), scale: 1));
                print(twice(log("once", 7))[1]);
                print(later(await wait(10)));
                print(Room(log("room", 4)).grow(log("grow", 3)));
                return 0;
            }
            """, "defaults.vela"), new VelaCompileOptions(DebugHooks: debugHooks));
        Assert.Empty(compilation.Diagnostics);
        Assert.DoesNotContain("((Func<", compilation.GeneratedSource!.Split("area(")[^1].Split('\n')[0], StringComparison.Ordinal);
        Assert.Equal(
            ["width", "scale", "12", "height", "width", "scale", "60", "4", "once", "7", "11", "room", "grow", "36"],
            await LanguageFeatureTests.RunAsync(compilation));
    }

    /// <summary>The debugger shows the variables that a function value can use, but the arguments of the call have no name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADefaultFunctionValueReadsSomeOfTheParametersBeforeIt(bool debugHooks)
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn run(first: Int, second: Int, show: Fn<(), Void> = fn() -> Void { print(second); }) -> Void { show(); }
            fn main() -> Void { let items = [1, 2]; run(items.count, items.count + 1); }
            """, "defaults.vela"), new VelaCompileOptions(DebugHooks: debugHooks));
        Assert.Empty(compilation.Diagnostics);
        Assert.Equal(["3"], await LanguageFeatureTests.RunAsync(compilation));
    }

    /// <summary>The loop makes the function value a struct, which has a copy of each argument that it reads.</summary>
    [Fact]
    public void ADefaultFunctionValueInALoopReadsEveryParameterBeforeIt() => Assert.Equal("3 3 17 18 19", GeneratedProgram.RunBothWays("""
        fn main() -> Void { let items = [1, 2]; run(items.count, items.count + 1); pick(items.count, 5, items.count + 5); }
        fn run(first: Int, second: Int, show: Fn<(), Void> = fn() -> Void { print(second); }) -> Void { for i in 0..first { show(); } }
        fn pick(a: Int, b: Int, c: Int, change: Fn<(Int), Int> = fn(x: Int) -> Int { return x + a * b + c; }) -> Void { for i in 0..3 { print(change(i)); } }
        """).ReplaceLineEndings(" ").Trim());

    [Fact]
    public async Task AnyExpressionWithAFunctionTypeCanBeCalled()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            record Route { path: Text; handler: Fn<(Text), Text>; }
            class Bus(first: Fn<(Int), Void>) {
                first: Fn<(Int), Void> = first;
                var handlers: List<Fn<(Int), Void>> = [first];
                fn send(value: Int) -> Void { self.first(value); for handler in self.handlers { handler(value); } self.handlers[0](value + 1); }
            }
            fn adder(base: Int) -> Fn<(Int), Int> { return fn(x: Int) -> Int { return x + base; }; }
            fn nested() -> Fn<(), Fn<(), Int>> { return fn() -> Fn<(), Int> { return fn() -> Int { return 42; }; }; }
            fn report(value: Int) -> Void { print($"got {value}"); }
            fn cleanup() -> Void { defer adder(1)(2); defer [report][0](9); print("body"); }
            fn main() -> Void {
                let table = HashMap<Text, Fn<(Int), Int>>();
                table.set("add", adder(10));
                print(table["add"](1));
                print([adder(1), adder(2)][1](5));
                print(adder(3)(4));
                print(nested()()());
                let route = Route("/", fn(text: Text) -> Text { return $"<{text}>"; });
                print(route.handler("a"));
                print((fn(x: Int) -> Int { return x * x; })(5));
                Bus(report).send(1);
                cleanup();
                let maybe: Fn<(Int), Int>? = some<Fn<(Int), Int>>(adder(1));
                print(maybe.value(1));
            }
            """);
        Assert.Equal(["11", "7", "7", "42", "<a>", "25", "got 1", "got 1", "got 2", "body", "got 9", "2"], lines);
    }

    [Fact]
    public async Task ATypeArgumentComesFromTheInterfaceOfAnArgument()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            interface Visitor<R> { fn number(value: Int) -> R; }
            interface Source<K, V> { fn read(key: K) -> V; }
            class Name() implements Visitor<Text> { fn number(value: Int) -> Text { return $"n{value}"; } }
            class Lookup<T>(value: T) implements Source<Text, T> { fn read(key: Text) -> T { return value; } }
            class Number(value: Int) { fn accept<R>(visitor: Visitor<R>) -> R { return visitor.number(value); } }
            fn read<K, V>(source: Source<K, V>, key: K) -> V { return source.read(key); }
            fn forward<S: Visitor<Text>>(visitor: S) -> Text { return Number(3).accept(visitor); }
            fn main() -> Void {
                print(Number(2).accept(Name()));
                print(read(Lookup(5), "five") + 1);
                print(forward(Name()));
            }
            """);
        Assert.Equal(["n2", "6", "n3"], lines);
    }

    [Fact]
    public async Task SelfHasTheTypeArgumentsOfItsClass()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            interface Stack<T> { fn push(value: T) -> Stack<T>; fn size() -> Int; }
            class Chain<T>() implements Stack<T> {
                var items: List<T> = [];
                fn add(value: T) -> Chain<T> { self.items.append(value); return self; }
                fn push(value: T) -> Stack<T> { return self.add(value); }
                fn size() -> Int { return self.items.count; }
                fn copies() -> List<Chain<T>> { return [self, self]; }
            }
            fn main() -> Void {
                let chain = Chain<Int>().add(1).add(2);
                print(chain.push(3).push(4).size());
                print(chain.copies()[1].items[3]);
            }
            """);
        Assert.Equal(["4", "4"], lines);
    }

    /// <summary>The value of a parameter determines a type argument that the default values before it do not use.</summary>
    [Theory]
    [InlineData("fn next<T: Numeric>(items: List<T> = [], size: Int = 2 * 5, start: T = 1, more: Int = count(items)) -> Int { return size + more; }", "10")]
    [InlineData("fn next<T: Numeric>(items: List<T> = [], size: Int = 2 * 5, start: T = 1, first: T = total(items, start)) -> T { return first; }", "1")]
    [InlineData("fn next<T: Numeric, U: Numeric>(items: List<T> = [], others: List<U> = [], size: Int = count([1, 2]), start: T = 1, first: T = total(items, start), other: U = 4, last: U = total(others, other)) -> U { return last; }", "4")]
    public async Task ADefaultValueCanUseATypeThatTheLastOneDetermines(string declaration, string expected)
    {
        var lines = await LanguageFeatureTests.RunAsync($$"""
            fn count<T>(items: List<T>) -> Int { return items.count; }
            fn total<T: Numeric>(items: List<T>, start: T) -> T { var sum = start; for item in items { sum += item; } return sum; }
            {{declaration}}
            fn main() -> Void { print(next()); }
            """);
        Assert.Equal([expected], lines);
    }

    [Fact]
    public async Task ATypeParameterWithEqualityCanBeAHashKey()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            class Cache<K: Equatable, V>(load: Fn<(K), V>) {
                private values: HashMap<K, V> = HashMap<K, V>();
                var loads: Int = 0;
                fn get(key: K) -> V {
                    if !self.values.contains(key) { self.values.set(key, load(key)); self.loads += 1; }
                    return self.values[key];
                }
            }
            fn distinct<T: Comparable>(items: List<T>) -> Int {
                let seen = HashSet<T>();
                for item in items { seen.add(item); }
                return seen.count;
            }
            fn main() -> Void {
                let cache = Cache<Text, Int>(fn(text: Text) -> Int { return 7; });
                print(cache.get("a") + cache.get("a") + cache.loads);
                print(distinct([1, 2, 1]));
                let cells = HashMap<(Int, Int), Text>();
                cells.set((1, 2), "cell");
                print(cells[(1, 2)]);
            }
            """);
        Assert.Equal(["15", "2", "cell"], lines);
        var rejected = VelaCompiler.Compile(new SourceText("fn f<K>() -> Void { let map = HashMap<K, Int>(); map.clear(); }", "key.vela"));
        Assert.NotEmpty(rejected.Diagnostics);
        Assert.All(rejected.Diagnostics, static item => Assert.Contains("'K: Equatable'", item.Help, StringComparison.Ordinal));
    }
}
