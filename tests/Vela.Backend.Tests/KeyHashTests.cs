using System.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class KeyHashTests
{
    private const string Declarations = """
        record Id { value: Long; name: Text; }
        record Box<T> { value: T; spot: (T, Int); }
        struct Spot { value: Long; count: Int; }
        enum Shape { Wide(value: Long), Pair(spot: (Long, Int), name: Text?), Empty }
        enum Cell { Number(value: Int), Missing }
        enum Corner { All(first: Int, second: Int, third: Int, fourth: Int), Other(value: Int) }
        interface Filter { fn name() -> Text; }
        struct Not implements Filter { inner: Filter; fn name() -> Text { return "not"; } }
        struct Negative implements Filter { inner: Filter; fn name() -> Text { return "negative"; } }
        struct Leaf implements Filter { value: Int; fn name() -> Text { return "leaf"; } }
        record Query { filter: Filter; limit: Int; }
        record Cells { a: Cell; b: Cell; c: Cell; d: Cell; e: Cell; f: Cell; g: Cell; h: Cell; i: Cell; j: Cell; k: Cell; l: Cell; m: Cell; n: Cell; o: Cell; }
        record Corners { a: Corner; b: Corner; c: Corner; d: Corner; e: Corner; f: Corner; g: Corner; h: Corner; i: Corner; j: Corner; k: Corner; l: Corner; m: Corner; n: Corner; o: Corner; }
        enum Twin { Left(value: Int), Right(value: Int) }
        record Twins { a: Twin; b: Twin; c: Twin; d: Twin; e: Twin; f: Twin; g: Twin; h: Twin; i: Twin; j: Twin; k: Twin; l: Twin; m: Twin; n: Twin; o: Twin; }
        record Maybes { a: Int?; b: Int?; c: Int?; d: Int?; e: Int?; f: Int?; g: Int?; h: Int?; i: Int?; j: Int?; k: Int?; l: Int?; m: Int?; n: Int?; o: Int?; }
        record Anything { value: Any; }
        fn bit(index: Int, position: Int) -> Bool { return ((index >> position) & 1) == 1; }
        fn cell(index: Int, position: Int) -> Cell { if bit(index, position) { return Cell.Missing; } return Cell.Number(1); }
        fn corner(index: Int, position: Int) -> Corner { if bit(index, position) { return Corner.Other(7); } return Corner.All(0, 0, 1, 7); }
        fn twin(index: Int, position: Int) -> Twin { if bit(index, position) { return Twin.Left(7); } return Twin.Right(7); }
        fn maybe(index: Int, position: Int) -> Int? { if bit(index, position) { return some<Int>(0); } return nil; }
        fn filter(index: Int) -> Filter {
            var result: Filter = Leaf(7);
            for position in 0..15 { if bit(index, position) { result = Not(result); } else { result = Negative(result); } }
            return result;
        }
        fn wide(index: Int) -> Long { return Long(index) * 4294967297L; }

        """;

    [Theory]
    [InlineData("(Long, Long)", "(value, value)")]
    [InlineData("((Long, Int), Text, Bool, Double, Int, Int, Int, Int)", "((value, 1), \"a\", true, 0.5, 1, 2, 3, 4)")]
    [InlineData("Id", "Id(value, \"a\")")]
    [InlineData("Box<Long>", "Box<Long>(value, (value, 1))")]
    [InlineData("Box<(Long, Int)>", "Box<(Long, Int)>((value, 1), ((value, 1), 1))")]
    [InlineData("Spot", "Spot(1L, index)")]
    [InlineData("Shape", "Shape.Wide(value)")]
    [InlineData("Shape", "Shape.Pair((value, 1), nil)")]
    [InlineData("Option<Long>", "some<Long>(value)")]
    [InlineData("Option<(Long, Long)>", "some<(Long, Long)>((value, value))")]
    public void AMapIsFastWithKeysThatShareTheirHashInDotNet(string type, string key)
    {
        // Each of these numbers has the hash 0 in .NET, which also ignores the second field of a struct. Without a hash of its
        // own, each insertion compares all the previous keys.
        IsFast(type, key, 60_000);
    }

    [Theory]
    [InlineData("Cells", "Cells(cell(index, 0), cell(index, 1), cell(index, 2), cell(index, 3), cell(index, 4), cell(index, 5), cell(index, 6), cell(index, 7), cell(index, 8), cell(index, 9), cell(index, 10), cell(index, 11), cell(index, 12), cell(index, 13), cell(index, 14))")]
    [InlineData("Corners", "Corners(corner(index, 0), corner(index, 1), corner(index, 2), corner(index, 3), corner(index, 4), corner(index, 5), corner(index, 6), corner(index, 7), corner(index, 8), corner(index, 9), corner(index, 10), corner(index, 11), corner(index, 12), corner(index, 13), corner(index, 14))")]
    [InlineData("Twins", "Twins(twin(index, 0), twin(index, 1), twin(index, 2), twin(index, 3), twin(index, 4), twin(index, 5), twin(index, 6), twin(index, 7), twin(index, 8), twin(index, 9), twin(index, 10), twin(index, 11), twin(index, 12), twin(index, 13), twin(index, 14))")]
    [InlineData("Maybes", "Maybes(maybe(index, 0), maybe(index, 1), maybe(index, 2), maybe(index, 3), maybe(index, 4), maybe(index, 5), maybe(index, 6), maybe(index, 7), maybe(index, 8), maybe(index, 9), maybe(index, 10), maybe(index, 11), maybe(index, 12), maybe(index, 13), maybe(index, 14))")]
    [InlineData("Query", "Query(filter(index), 1)")]
    [InlineData("Anything", "Anything(value)")]
    [InlineData("Anything", "Anything((value, 1))")]
    [InlineData("(Query, Int)", "(Query(filter(index), 1), 1)")]
    public void AMapIsFastWithKeysOfSeveralShapes(string type, string key)
    {
        // Two variants, or two types behind an interface, can have the same values. Their hash has to tell them apart.
        IsFast(type, key, 32_768);
    }

    private static void IsFast(string type, string key, int count)
    {
        var run = GeneratedProgram.Prepare($$"""
            {{Declarations}}
            fn main() -> Int {
                let seen = HashMap<{{type}}, Int>();
                for index in 0..{{count}} {
                    let value = wide(index);
                    seen[{{key}}] = index;
                }
                let index = {{count - 1}};
                let value = wide(index);
                print($"{seen.count} {seen[{{key}}]}");
                return 0;
            }
            """, optimize: true);
        var watch = Stopwatch.StartNew();
        Assert.Equal($"{count} {count - 1}", run().Trim());
        Assert.True(watch.ElapsedMilliseconds < 1500, $"{type} took {watch.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public void AGenericFunctionIsFastWithKeysThatShareTheirHashInDotNet()
    {
        var run = GeneratedProgram.Prepare($$"""
            {{Declarations}}
            fn total<T: Equatable>(items: List<T>) -> Int {
                let seen = HashSet<T>();
                let pairs = HashMap<(T, Int), Int>();
                for item in items { seen.add(item); pairs[(item, 1)] = 1; }
                return seen.count + pairs.count;
            }
            fn main() -> Int {
                let tuples = List<(Long, Long)>();
                let numbers = List<Long>();
                for index in 0..60000 { tuples.append((wide(index), 1L)); numbers.append(wide(index)); }
                print($"{total(tuples)} {total(numbers)}");
                return 0;
            }
            """, optimize: true);
        var watch = Stopwatch.StartNew();
        Assert.Equal("120000 120000", run().Trim());
        Assert.True(watch.ElapsedMilliseconds < 3000, $"It took {watch.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public void EqualKeysAreTheSameKey()
    {
        var output = GeneratedProgram.RunBothWays("""
            record Reading { value: Double; price: Decimal; mode: Mode; }
            record Nothing { }
            struct Spot { value: Double; tag: (Text, Decimal); }
            enum Mode { Fast, Slow }
            enum Shape { Circle(radius: Double), Line(from: (Double, Decimal), to: Option<Double>), Empty }
            fn same<T: Equatable>(first: T, second: T) -> Text {
                let seen = HashSet<T>();
                seen.add(first);
                let again = seen.add(second);
                return $"{again} {seen.count} {first == second}";
            }
            fn main() -> Int {
                let zero = 0.0;
                let minus = -zero;
                print(same((zero, 1.5m), (minus, 1.50m)));
                print(same(Reading(zero, 1.5m, Mode.Slow), Reading(minus, 1.50m, Mode.Slow)));
                print(same(Reading(zero, 1.5m, Mode.Slow), Reading(zero, 1.5m, Mode.Fast)));
                print(same(Nothing(), Nothing()));
                print(same(Spot(zero, ("a", 1.5m)), Spot(minus, ("a", 1.50m))));
                print(same(Shape.Circle(zero), Shape.Circle(minus)));
                print(same(Shape.Line((zero, 1.5m), some<Double>(zero)), Shape.Line((minus, 1.50m), some<Double>(minus))));
                print(same(Shape.Line((zero, 1.5m), nil), Shape.Line((zero, 1.5m), some<Double>(zero))));
                print(same(Shape.Empty, Shape.Empty));
                print(same(Shape.Empty, Shape.Circle(zero)));
                return 0;
            }
            """);
        Assert.Equal("""
            False 1 True
            False 1 True
            True 2 False
            False 1 True
            False 1 True
            False 1 True
            False 1 True
            True 2 False
            False 1 True
            True 2 False
            """.ReplaceLineEndings("\n"), output.Trim().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AFieldCanHaveTheNameOfAClassOfTheRuntime()
    {
        var output = GeneratedProgram.RunBothWays("""
            record Item { VelaHash: Int; spot: (Int, Long); }
            struct Point { VelaHash: Int; VelaTupleComparer: Double; }
            enum Kind { VelaHash(VelaHash: Int), Vela(Runtime: Long), Empty }
            fn main() -> Int {
                let items = HashSet<Item>();
                items.add(Item(1, (2, 3L)));
                let points = HashSet<(Point, Int)>();
                points.add((Point(1, 2.0), 1));
                let kinds = HashSet<Kind>();
                kinds.add(Kind.VelaHash(1));
                kinds.add(Kind.Vela(1L));
                kinds.add(Kind.Empty);
                print($"{items.count} {points.count} {kinds.count}");
                return 0;
            }
            """);
        Assert.Equal("1 1 3", output.Trim());
    }

    [Fact]
    public void AStructKeepsItsOwnMethodToCompare()
    {
        const string Program = """
            interface Named { fn name() -> Text; }
            record IEquatable { value: Int; }
            record EqualityComparer { value: Int; }
            struct Tag implements Named {
                other: Int; var note: Named?; var pair: (Double, Text);
                fn name() -> Text { return "tag"; }
                fn Equals(second: Tag) -> Bool { return false; }
            }
            struct Twin<T> { first: T; second: T; }
            fn main() -> Int {
                let first = Tag(1, nil, (0.0, "a"));
                let second = Tag(1, some<Named>(first), (0.0, "a"));
                var third = second;
                print($"{first == second} {second == third} {second.Equals(third)}");
                third.pair = (1.0, "a");
                print($"{second == third} {Twin<Text>("a", "b") == Twin<Text>("a", "b")} {Twin<Int>(1, 2) == Twin<Int>(2, 1)}");
                let tags = HashSet<Tag>();
                print($"{tags.add(first)} {tags.add(second)} {tags.add(third)} {tags.add(second)} {tags.count}");
                return 0;
            }
            """;

        // Without this interface, .NET compares the fields by reflection.
        Assert.Contains("struct Twin<T> : global::System.IEquatable<Twin<T>>", GeneratedProgram.Generate(Program, optimize: true), StringComparison.Ordinal);
        Assert.Equal("""
            False True False
            False True False
            True True True False 3
            """.ReplaceLineEndings("\n"), GeneratedProgram.RunBothWays(Program).Trim().ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("fn main() -> Int { print(HashSet<(Int, Text)>().count); return 0; }", "int, string")]
    [InlineData("fn main() -> Int { print(HashSet<(Text, Int)>().count + HashMap<(Text, Int), Int>().count); return 0; }", "string, int")]
    [InlineData("fn main() -> Int { print(HashSet<((Int, Bool), Text)>().count); return 0; }", "(int, bool), string|int, bool")]
    [InlineData("record Box<T> { value: T; }\nfn main() -> Int { print(HashSet<Box<(Int, Text)>>().count); return 0; }", "int, string")]
    [InlineData("record Item { spot: (Int, Text); }\nfn main() -> Int { print(HashSet<Item>().count); return 0; }", "")]
    [InlineData("fn main() -> Int { print(List<(Int, Text)>().count); print((1, 2) == (1, 2)); return 0; }", "")]
    [InlineData("fn total<T: Equatable>(value: T) -> Int { return HashSet<T>().count; }\nfn main() -> Int { print(total((1, \"a\"))); return 0; }", "int, string")]
    public void TheProgramPreparesTheTuplesThatAreKeysWhenItStarts(string program, string tuples)
    {
        var lines = GeneratedProgram.Generate(program, optimize: true).Split('\n')
            .Where(static line => line.TrimStart().StartsWith("global::Vela.Runtime.VelaHash.AddTuple<", StringComparison.Ordinal))
            .Select(static line => line.Trim()["global::Vela.Runtime.VelaHash.AddTuple<".Length..^">();".Length]);
        Assert.Equal(tuples, string.Join('|', lines));
    }

    [Fact]
    public void AGenericDeclarationPreparesItsTuplesWhenItStarts()
    {
        const string Program = """
            interface Labeled { fn label() -> Text; }
            record Box<T> { value: Option<(T, Int)>; }
            struct Tag<T> implements Labeled { value: T; fn label() -> Text { return "tag"; } }
            class Cache<K: Equatable>(size: Int) {
                private items: LruCache<(K, Int), Text> = LruCache<(K, Int), Text>(size);
                fn put(key: K, value: Text) -> Int { self.items[(key, 1)] = value; self.items[(key, 2)] = value; return self.items.count; }
                fn wrap<V: Equatable>(key: K, value: V) -> Int { return unique((key, value, 1.5)); }
            }
            fn unique<U: Equatable>(item: U) -> Int { let keys = HashSet<U>(); keys.add(item); keys.add(item); return keys.count; }
            fn boxed<T>(item: T) -> Int { return unique(Box<T>(some<(T, Int)>((item, 1)))); }
            fn present<T>(item: T) -> Int { let keys = HashSet<Option<T>>(); keys.add(some<T>(item)); keys.add(nil); return keys.count; }
            fn shown<T: Labeled>(item: T) -> Int { let keys = HashSet<Option<T>>(); keys.add(some<T>(item)); return keys.count; }
            fn total<A: Equatable, B: Equatable>(a: A, b: B) -> Int {
                let keys = HashSet<((A, B), Option<(B, Int)>)>();
                keys.add(((a, b), some<(B, Int)>((b, 1))));
                keys.add(((a, b), some<(B, Int)>((b, 1))));
                keys.add(((a, b), nil));
                let twice = fn(item: A) -> Int { return unique((item, item)); };
                return keys.count + twice(a);
            }
            fn main() -> Int {
                print($"{total(1, "a")} {total(1.5m, (1, true))} {Cache<Text>(5).put("a", "b")} {Cache<Int>(1).put(1, "b")} {Cache<Int>(1).wrap(1, "a")} {boxed("a")} {present((2.5m, 1))} {shown(Tag<(Long, Text)>((1L, "b")))}");
                return 0;
            }
            """;
        var lines = GeneratedProgram.Generate(Program, optimize: true).Split('\n').Select(static line => line.Trim()).ToArray();

        // The function that receives the tuple only knows that it is a type, so the one that creates it has to prepare it.
        Assert.Equal(["AddTuple<K, int>"], StartOf("public Cache(int size)"));
        Assert.Equal(["AddTuple<K, V, double>"], StartOf("public int wrap<V>("));
        Assert.Equal(["AddTuple<(A, B), Option<(B, int)>>", "AddTuple<A, A>", "AddTuple<A, B>", "AddTuple<B, int>"], StartOf("internal static int total<A, B>("));
        Assert.Empty(StartOf("public int put("));
        Assert.Empty(StartOf("internal static int unique<U>("));
        Assert.Contains("(global::Vela.Runtime.VelaHash.AddTuple<T, int>() ? global::Vela.Runtime.VelaHash.Hash(value) : 0)", string.Concat(lines), StringComparison.Ordinal);
        Assert.Contains("global::Vela.Runtime.VelaHash.AddTuple<decimal, int>();", lines);
        Assert.Contains("global::Vela.Runtime.VelaHash.AddTuple<long, string>();", lines);
        Assert.Equal("3 3 2 1 1 1 2 1", GeneratedProgram.RunBothWays(Program).Trim());

        string[] StartOf(string declaration) => [.. lines
            .SkipWhile(line => !line.StartsWith(declaration, StringComparison.Ordinal)).Skip(2)
            .TakeWhile(static line => line.StartsWith("global::Vela.Runtime.VelaHash.AddTuple<", StringComparison.Ordinal))
            .Select(static line => line["global::Vela.Runtime.VelaHash.".Length..^"();".Length])];
    }

    [Theory]
    [InlineData("record Item { id: Int; fn Equals(other: Item) -> Bool { return true; } }", true)]
    [InlineData("record Item<T> { id: T; fn Equals(other: Item<T>) -> Bool { return true; } }", true)]
    [InlineData("record Item { id: Int; fn Equals(other: Int) -> Bool { return self.id == other; } }", false)]
    [InlineData("record Item { id: Int; fn Equals<T>(other: T) -> Bool { return true; } }", false)]
    [InlineData("record Item { id: Int; fn Equals(other: Item, exact: Bool) -> Bool { return exact; } }", false)]
    [InlineData("record Item { id: Int; fn Equals(other: Any) -> Bool { return true; } }", true)]
    [InlineData("struct Item { id: Int; fn Equals(other: Any) -> Bool { return true; } }", true)]
    [InlineData("struct Item { id: Int; fn Equals(other: Item) -> Bool { return true; } }", false)]
    [InlineData("class Item() { fn Equals(other: Any) -> Bool { return true; } }", true)]
    [InlineData("class Item() { fn Equals(other: Item) -> Bool { return true; } }", false)]
    public void AMethodCannotReplaceTheEqualityOfItsType(string declaration, bool isRefused)
    {
        var program = declaration + " fn main() -> Int { print(1); return 0; }";

        if (isRefused)
        {
            Assert.Equal("VEL3000", Assert.Single(VelaCompiler.Compile(new SourceText(program)).Diagnostics).Code);
        }
        else
        {
            Assert.Equal("1", GeneratedProgram.RunBothWays(program).Trim());
        }
    }
}
