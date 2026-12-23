using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Literals and branches take their type from the place where the program writes them.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class ExpectedTypeTests
{
    [Fact]
    public async Task AnEmptyListTakesTheTypeOfItsPlace()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            record Order { lines: List<Int>; notes: List<Text>; }
            class Cart(items: List<Int>) { var items: List<Int> = items; fn clear() -> Void { self.items = []; } }
            enum Event { Batch(ids: List<Int>), Quiet }
            fn none_yet() -> List<Text> { return []; }
            fn tail() -> List<Int> { []; }
            fn count<T>(items: List<T>, more: List<T>) -> Int { return items.count + more.count; }
            fn pick(flag: Bool) -> List<Int> { return if flag { [1] } else { [] }; }
            async fn pause() -> Void { return; }
            async fn run() -> Int {
                let jobs: List<Future<Void>> = [];
                jobs.append(pause());
                for job in jobs { await job; }
                return jobs.count;
            }
            async fn main() -> Int {
                var numbers: List<Int> = [];
                numbers.append(4);
                print(numbers.count);
                numbers = [];
                print(numbers.count + none_yet().count + tail().count + pick(false).count + pick(true).count);
                let order = Order([], ["a"]);
                print(order.lines.count + (order with { notes: [] }).notes.count);
                let cart = Cart([1, 2]);
                cart.clear();
                print(cart.items.count);
                let groups = HashMap<Text, List<Int>>();
                groups.set("a", []);
                groups["b"] = [];
                groups["a"].append(1);
                print(groups["a"].count + groups["b"].count);
                let rows: List<List<Int>> = [[], [1, 2]];
                rows.append([]);
                print(rows.count);
                let inferred = [[1], []];
                print(inferred[1].count);
                print(count([1], []) + count([], ["a", "b"]));
                print(match Event.Batch([]) { case Batch(ids) => ids.count, case Quiet => 9 });
                let pair: (List<Int>, Int?) = ([], nil);
                let (list, number) = pair;
                print(list.count);
                print(number.has_value);
                print(await run());
                return 0;
            }
            """);
        Assert.Equal(["1", "1", "0", "0", "1", "3", "0", "3", "0", "0", "False", "1"], lines);
    }

    [Fact]
    public async Task ElementsAndBranchesConvertToTheExpectedType()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            interface Shape { fn area() -> Double; }
            class Circle(radius: Double) implements Shape { radius: Double = radius; fn area() -> Double { return self.radius * self.radius * 3.0; } }
            struct Square implements Shape { side: Double; fn area() -> Double { return self.side * self.side; } }
            fn total(shapes: List<Shape>) -> Double { var sum = 0.0; for shape in shapes { sum += shape.area(); } return sum; }
            fn make(round: Bool) -> Shape { return if round { Circle(1.0) } else { Square(2.0) }; }
            fn tail(round: Bool) -> Shape { if round { Circle(2.0); } else { Square(1.0); } }
            fn find(id: Int) -> Text? { if id == 1 { return some<Text>("one"); } nil; }
            fn nothing(flag: Bool) -> Int? { return if flag { nil } else { nil }; }
            fn wide() -> Long { 5; }
            fn main() -> Void {
                let shapes: List<Shape> = [Circle(1.0), Square(2.0)];
                shapes.append(if shapes.count > 1 { Square(1.0) } else { Circle(9.0) });
                print(total(shapes));
                print(total([Square(3.0), make(true)]));
                print(tail(true).area());
                print(find(1).value);
                print(find(2).has_value);
                print(nothing(true).has_value);
                let steps: List<Fn<(Int), Int>?> = [nil, some<Fn<(Int), Int>>(fn(x: Int) -> Int { return x + 1; })];
                print(steps[1].value(1));
                let mixed = [nil, some<Int>(4)];
                print(mixed[1].value);
                let numbers: List<Long> = [1, 2L, 3];
                print(numbers[2] + wide());
                let anything: List<Any> = [1, "a", nil];
                print(anything.count);
            }
            """);
        Assert.Equal(["8", "12", "12", "one", "False", "False", "2", "4", "8", "3"], lines);
    }

    [Theory]
    [InlineData("let items = []; print(items.count);", "VEL3006", "Cannot infer the type of '[]' here.")]
    [InlineData("let item = nil; print(item);", "VEL3006", "Cannot infer the type of 'nil' here.")]
    [InlineData("print(nil);", "VEL3006", "Cannot infer the type of 'nil' here.")]
    [InlineData("print([]);", "VEL3006", "Cannot infer the type of '[]' here.")]
    [InlineData("let items = [nil, nil]; print(items.count);", "VEL3006", "Cannot infer the type of 'nil' here.")]
    [InlineData("print(show());", "VEL3020", "This call returns Void, so it has no value.")]
    [InlineData("let item = show(); print(item);", "VEL3020", "This call returns Void, so it has no value.")]
    [InlineData("print([show()].count);", "VEL3020", "This call returns Void, so it has no value.")]
    [InlineData("print(same(show()));", "VEL3006", "Cannot infer generic type parameter 'T' for function 'same'.")]
    [InlineData("print(same([]).count);", "VEL3006", "Cannot infer generic type parameter 'T' for function 'same'.")]
    [InlineData("let item: Any = show(); print(item);", "VEL3002", "expected Any, found Unit")]
    [InlineData("let items: List<Int> = [1, \"a\"]; print(items.count);", "VEL3002", "expected Int, found Text")]
    [InlineData("let item: Text = []; print(item);", "VEL3002", "expected Text, found an empty list")]
    [InlineData("let items: List<Void> = []; print(items.count);", "VEL3020", "Void is return-only")]
    public void AValueWithoutATypeIsReported(string statement, string code, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($$"""
            fn show() -> Void { print("x"); }
            fn same<T>(value: T) -> T { return value; }
            fn main() -> Void { print(same(1)); {{statement}} }
            """, "expected.vela"));
        var diagnostic = Assert.Single(compilation.Diagnostics, static item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }
}
