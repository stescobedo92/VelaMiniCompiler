using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Changes to a struct in a variable, a field or an element, and the ones that only a copy would receive.</summary>
public sealed class StructPlaceTests
{
    private const string Declarations = """
        class Node(name: Text) { label: Text = name; }
        struct Pair { var id: Int; var weight: Double; var node: Node?; fn set(value: Int) -> Void { self.id = value; } fn next() -> Int { self.id += 1; return self.id; } }
        struct Big { var pair: Pair; fixed: Pair; }
        class Holder() { var pair: Pair = pair_of(1); fixed: Pair = pair_of(2); var items: List<Pair> = pairs(3); }
        class Table(size: Int) { cells: Array<Int> = numbers(size); var total: Int = sum(numbers(size)); }

        fn numbers(size: Int) -> Array<Int> { let row = Array<Int>(size); for i in 0..size { row[i] = i; } return row; }
        fn sum(row: Array<Int>) -> Int { var total = 0; for value in row { total += value; } return total; }
        fn pair_of(id: Int) -> Pair { return Pair(id, 0.5, nil); }
        fn pairs(count: Int) -> List<Pair> { let list = List<Pair>(); for i in 0..count { list.append(pair_of(i)); } return list; }
        fn grow(list: List<Pair>) -> Int { for i in 0..100 { list.append(pair_of(i)); } return 77; }
        fn change<T>(items: List<T>, place: Int, work: Fn<(T), T>) -> Void { items[place] = work(items[place]); }

        """;

    private const string Values = """
        let list = pairs(4);
        let array = Array<Pair>(4);
        for i in 0..4 { array[i] = pair_of(i * 10); }
        let holder = Holder();
        let map = HashMap<Int, Pair>();
        map[1] = pair_of(5);
        let bigs = List<Big>();
        bigs.append(Big(pair_of(1), pair_of(2)));

        """;

    [Theory]
    [InlineData("list[1].id = 9; print(list[1].id); print(list[0].id);", "9 0")]
    [InlineData("list[1].id += 9; array[3].id -= 1; print(list[1].id); print(array[3].id);", "10 29")]
    [InlineData("list[2].set(8); array[2].set(7); print(list[2].id); print(array[2].id);", "8 7")]
    [InlineData("print(array[1].next()); print(array[1].next()); print(array[1].id);", "11 12 12")]
    [InlineData("array[1].weight = array[1].weight * 3.0; array[1].weight += 0.25; print(array[1].weight);", "1.75")]
    [InlineData("list[1].node = some<Node>(Node(\"first\")); print(list[1].node.value.label); list[1].node = nil; print(list[1].node.has_value);", "first False")]
    [InlineData("var pair = pair_of(1); pair.node = some<Node>(Node(\"own\")); print(pair.node.value.label); pair.node = nil; print(pair.node.has_value);", "own False")]
    [InlineData("bigs[0].pair.id = 4; bigs[0].pair.set(bigs[0].pair.id + 1); bigs[0].pair.id *= 2; print(bigs[0].pair.id);", "10")]
    [InlineData("holder.items[1].id = 6; holder.items[1].id += 1; holder.pair.id = 3; print(holder.items[1].id); print(holder.pair.id);", "7 3")]
    [InlineData("list[1].id = grow(list); print(list[1].id); print(list.count);", "77 104")]
    [InlineData("var turn = 0; let step = fn() -> Int { turn += 1; return turn; }; list[step()].id += 5; print(turn); print(list[1].id);", "1 6")]
    [InlineData("let copy = list[1]; list[1].id = 9; print(copy.id);", "1")]
    [InlineData("var mine = list[1]; mine.id = 9; print(list[1].id); list[1] = mine; print(list[1].id);", "1 9")]
    [InlineData("for i in 0..list.count { list[i].id = i * i; } print(list[3].id);", "9")]
    [InlineData("try { list[4].id = 1; } catch VelaRuntimeException error { print(\"wrong index\"); }", "wrong index")]
    [InlineData("try { array[-1].set(1); } catch VelaRuntimeException error { print(\"wrong index\"); }", "wrong index")]
    [InlineData("change(list, 1, fn(pair: Pair) -> Pair { var mine = pair; mine.set(12); return mine; }); print(list[1].id);", "12")]
    [InlineData("for pair in list { list.reserve(200); list[3].id += 10; list[0].id = 99; print(pair.id); }", "0 1 2 33")]
    [InlineData("print(map[1].next()); print(map[1].id);", "6 5")]
    [InlineData("let table = Table(5); print(table.cells.length); print(table.total);", "5 10")]
    public void ChangesTheStructWhereItIs(string statements, string expected) =>
        Assert.Equal(expected, GeneratedProgram.RunBothWays($"{Declarations}fn main() -> Void {{\n{Values}{statements}\n}}").ReplaceLineEndings(" ").Trim());

    [Fact]
    public void AFieldThatDoesNotChangeCanBeOptional() => Assert.Equal("b d 4 False False", GeneratedProgram.RunBothWays("""
        interface Named { fn name() -> Text; }
        class Dog() implements Named { fn name() -> Text { return "d"; } }
        struct Tag { label: Text?; owner: Named?; size: Int?; var next: Text?; }
        fn main() -> Void {
            let tag = Tag(some<Text>("b"), some<Named>(Dog()), some<Int>(4), nil);
            print(tag.label.value);
            print(tag.owner.value.name());
            print(tag.size.value);
            print(tag.next.has_value);
            print(Tag(nil, nil, nil, nil).label.has_value);
        }
        """).ReplaceLineEndings(" ").Trim());

    [Theory]
    [InlineData("for pair in list { pair.id = 9; }", "VEL3031")]
    [InlineData("for pair in list { pair.set(9); }", "VEL3031")]
    [InlineData("map[1].id = 9;", "VEL3031")]
    [InlineData("map[1].id += 9;", "VEL3031")]
    [InlineData("map[1].set(9);", "VEL3031")]
    [InlineData("pair_of(1).id = 9;", "VEL3031")]
    [InlineData("pair_of(1).set(9);", "VEL3031")]
    [InlineData("holder.fixed.id = 9;", "VEL3004")]
    [InlineData("holder.fixed.set(9);", "VEL3004")]
    [InlineData("bigs[0].fixed.id = 9;", "VEL3004")]
    [InlineData("bigs[0].fixed.id += 9;", "VEL3004")]
    public void RejectsAChangeThatOnlyACopyWouldReceive(string statements, string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"{Declarations}fn main() -> Void {{\n{Values}{statements}\n}}", "place.vela"));
        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == code);
    }
}
