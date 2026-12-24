using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Small records, whose fields are in the lists and variables themselves and not in an object.</summary>
public sealed class ValueRecordTests
{
    private const string Header = """
        include vela.core.json;
        include vela.concurrent as concurrent;

        enum Kind { Small, Large }
        record Pair { x: Int; y: Int; }
        record Named { name: Text; pair: Pair; }
        record Measure { at: Double; kind: Kind; exact: Bool; }
        record Wide { a: Int; b: Int; c: Int; d: Int; e: Int; }
        record Tree { value: Int; children: List<Tree>; }
        record Link { value: Int; next: Link?; }
        record Left { value: Int; right: Right?; }
        record Right { left: List<Left>; }
        record Loop { self_list: List<Loop>; other: Turn; }
        record Turn { loops: List<Loop>; }
        enum Shape { Empty, Of(pair: Pair), Line(start: Pair, end: Pair) }
        struct Place { var pair: Pair; var label: Int; }
        class Holder(start: Pair) {
            var last: Pair = start;
            first: Pair = start;
            var maybe: Pair? = nil;
            fn put(pair: Pair) -> Void { self.last = pair; self.maybe = some<Pair>(pair); }
        }
        class Cell<T>(start: T) { var value: T = start; }
        record Force {
            x: Double;
            y: Double;
            fn plus(other: Force) -> Force { return Force(self.x + other.x, self.y + other.y); }
            fn scaled(values: List<Double>) -> List<Double> { return values.map(fn(value: Double) -> Double { return value * self.x + self.y; }); }
            fn later() -> Fn<(), Double> { return fn() -> Double { return self.x - self.y; }; }
            fn norm() -> Double { return self.x * self.x + self.y * self.y; }
        }
        fn identity<T>(value: T) -> T { return value; }
        fn attempt(work: Fn<(), Void>) -> Void {
            try { work(); } catch VelaRuntimeException error { print(error.message); }
        }

        """;

    [Fact]
    public void RandomProgramsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 7, options, seed =>
        {
            var source = RandomRecords.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            Assert.True(expected == GeneratedProgram.Run(source, optimize: true), $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            Assert.InRange(expected.Split('\n').Length, 100, int.MaxValue);
        });
    }

    [Theory]
    [InlineData("Pair", true)]
    [InlineData("Named", true)]
    [InlineData("Measure", true)]
    [InlineData("Force", true)]
    [InlineData("Tree", true)]
    [InlineData("Turn", true)]
    [InlineData("Wide", false)]
    [InlineData("Link", false)]
    [InlineData("Left", false)]
    public void OnlySmallRecordsWithoutThemselvesInsideAreValues(string name, bool isValue)
    {
        var code = GeneratedProgram.Generate(Program("print(1);"), optimize: true);
        Assert.Contains($"public {(isValue ? "readonly record struct" : "sealed record")} {name}(", code, StringComparison.Ordinal);
        Assert.DoesNotContain("record struct", GeneratedProgram.Generate(Program("print(1);"), optimize: false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("print(Pair(1, 2)); print(Named(\"a\", Pair(1, 2))); print(Measure(1.5, Kind.Large, true));")]
    [InlineData("let a = Pair(1, 2); let b = a with { y: 5 }; print(a == Pair(1, 2)); print(a == b); print(a != b); print(b);")]
    [InlineData("let list = List<Pair>(); for i in 0..5 { list.append(Pair(i, i * i)); } list[2] = Pair(9, 9); for pair in list { print(pair.x + pair.y); } print(list.contains(Pair(3, 9)));")]
    [InlineData("let map = HashMap<Pair, Named>(); map[Pair(1, 1)] = Named(\"one\", Pair(3, 4)); print(map[Pair(1, 1)].pair.y); print(map.contains(Pair(1, 2)));")]
    [InlineData("let list = [Pair(3, 1), Pair(1, 2), Pair(3, 0), Pair(2, 2)]; list.sort_with(fn(a: Pair, b: Pair) -> Int { if a.x != b.x { return a.x - b.x; } return a.y - b.y; }); for pair in list { print(pair); }")]
    [InlineData("let tree = Tree(1, [Tree(2, List<Tree>()), Tree(3, [Tree(4, List<Tree>())])]); print(tree.children[1].children[0].value); print(tree.children.count);")]
    [InlineData("let link = Link(1, some<Link>(Link(2, nil))); print(link.next.value.value); print(link.next.value.next.has_value);")]
    [InlineData("let loop = Loop(List<Loop>(), Turn(List<Loop>())); loop.self_list.append(loop); print(loop.self_list.count + loop.other.loops.count);")]
    [InlineData("let v = Force(2.0, 1.0); print(v.plus(v)); for value in v.scaled([1.0, 2.0]) { print(value); } let work = v.later(); print(work()); print(v.norm());")]
    [InlineData("let holder = Holder(Pair(1, 2)); print(holder.last); print(holder.maybe.has_value); holder.put(Pair(3, 4)); holder.last = holder.last with { x: 8 }; print(holder.last); print(holder.first); print(holder.maybe.value);")]
    [InlineData("let cell = Cell<Pair>(Pair(1, 2)); cell.value = Pair(5, 6); print(cell.value.y); print(identity<Pair>(cell.value)); print(identity(Named(\"n\", Pair(0, 0))).name);")]
    [InlineData("var best = Pair(0, 0); let work = fn(pair: Pair) -> Void { if pair.y > best.y { best = pair; } }; work(Pair(1, 5)); work(Pair(2, 3)); print(best); best = Pair(7, 7); work(Pair(8, 8)); print(best.x);")]
    [InlineData("var best = Pair(0, 0); for i in 0..4 { if i % 2 == 0 { best = Pair(i, best.x); } } print(best); let read = fn(i: Int) -> Int { return i; }; print(read(best.x));")]
    [InlineData("var place = Place(Pair(1, 2), 3); place.pair = Pair(4, 5); let places = [place]; places[0].pair = places[0].pair with { x: 6 }; print(places[0].pair); print(place.pair);")]
    [InlineData("match Shape.Line(Pair(1, 2), Pair(3, 4)) { case Line(a, b) { print(a.x + b.y); } default { print(0); } } print(Shape.Of(Pair(1, 1)) == Shape.Of(Pair(1, 1)));")]
    [InlineData("let text = json.serialize(Named(\"a\", Pair(1, 2))); print(text); print(json.deserialize<Named>(text)); print(json.deserialize<List<Pair>>(\"[{\\\"x\\\":1,\\\"y\\\":2}]\").value[0].y);")]
    [InlineData("let (x, y) = (Pair(1, 2), Pair(3, 4)); print(x.x + y.y); let options = [some<Pair>(Pair(0, 0)), none<Pair>()]; print(options[0].has_value); print(options[1].has_value); print(options[0].value);")]
    [InlineData("let first = if Pair(1, 1) == Pair(1, 1) { Pair(2, 2) } else { Pair(3, 3) }; defer print(first); print(first.x);")]
    [InlineData("let any: Any = Pair(1, 2); print(any);")]
    public void ARecordGivesTheSameInBothForms(string statements)
    {
        var output = GeneratedProgram.RunBothWays(Program(statements));
        Assert.NotEqual(string.Empty, output.Trim());
        Assert.DoesNotContain("Unhandled", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Array<Pair>(3)", "items[1] = Pair(0, 0);", "items[1].x", "items[0].x")]
    [InlineData("Array<Named>(3)", "items[1] = Named(\"\", Pair(0, 0));", "items[1].pair.x", "items[2].name")]
    [InlineData("Array<(Pair, Int)>(3)", "items[1] = (Pair(0, 0), 0);", "items[1]", "items[0]")]
    [InlineData("Array<Place>(3)", "items[1] = Place(Pair(0, 0), 0);", "items[1].label", "items[0].label")]
    [InlineData("Array<Shape>(3)", "items[1] = Shape.Of(Pair(0, 0));", "items[1]", "items[0]")]
    [InlineData("Array<Pair?>(3)", "items[1] = some<Pair>(Pair(0, 0));", "items[0].has_value", "items[0].value")]
    public void AnElementThatNobodyFilledIsAFailure(string array, string fill, string valid, string failure)
    {
        var output = GeneratedProgram.RunBothWays(Program(
            $"let items = {array}; {fill} print({valid}); attempt(fn() -> Void {{ print({failure}); }}); attempt(fn() -> Void {{ for item in items {{ print(item); }} }}); print(items.copy()[1] == items[1]);"));
        Assert.Contains("program.vela", output, StringComparison.Ordinal);
        Assert.EndsWith("True", output.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnElementThatNobodyFilledIsNotEqualToARecordOfZeros()
    {
        const string statements = "let items = Array<Pair>(3); print(items.contains(Pair(0, 0))); items[2] = Pair(0, 0); print(items.contains(Pair(0, 0))); print(items.index_of(Pair(0, 0)).value); items.reverse(); print(items[0]);";
        Assert.Equal("False True 2 Pair { x = 0, y = 0 }", GeneratedProgram.RunBothWays(Program(statements)).ReplaceLineEndings(" ").Trim());
    }

    [Theory]
    [InlineData("var latest = Pair(0, 0);", "latest")]
    [InlineData("let holder = Holder(Pair(0, 0));", "holder.last")]
    public void ARecordThatAnotherTaskPublishesIsComplete(string declaration, string place)
    {
        var source = Header + $$"""
            async fn main() -> Void {
                {{declaration}}
                let wrong = Cell<Int>(0);
                let ends = [concurrent.create(), concurrent.create()];
                let group = concurrent.task_group_create(concurrent.create());
                concurrent.task_group_spawn(group, fn() -> Void { for round in 1..=300000 { {{place}} = Pair(round, round); } concurrent.cancel(ends[0]); });
                concurrent.task_group_spawn(group, fn() -> Void {
                    for _round in 0..300000 { let pair = {{place}}; if pair.x != pair.y { wrong.value += 1; } }
                    concurrent.cancel(ends[1]);
                });
                while !concurrent.is_cancelled(ends[0]) || !concurrent.is_cancelled(ends[1]) { }
                print(wrong.value);
            }
            """;
        Assert.Equal("0", GeneratedProgram.RunBothWays(source).Trim());
        Assert.Contains("VelaShared<Pair>", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyAVariableThatAFunctionValueUsesKeepsItsRecordInAnObject()
    {
        var code = GeneratedProgram.Generate(Program(
            "var best = Pair(0, 0); let numbers = [1, 2].map(fn(i: Int) -> Int { return i + 1; }); for i in numbers { best = Pair(i, best.x); } print(best);"), optimize: true);
        Assert.DoesNotContain("new VelaShared<Pair>", code, StringComparison.Ordinal);
    }

    private static string Program(string statements) => Header + "fn main() -> Void {\n    " + statements + "\n}\n";
}
