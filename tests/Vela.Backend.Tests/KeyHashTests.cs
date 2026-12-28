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
        fn wide(index: Int) -> Long { return Long(index) * 4294967297L; }

        """;

    [Theory]
    [InlineData("(Long, Long)", "(value, value)")]
    [InlineData("((Long, Int), Text, Bool, Double, Int, Int, Int, Int)", "((value, 1), \"a\", true, 0.5, 1, 2, 3, 4)")]
    [InlineData("Id", "Id(value, \"a\")")]
    [InlineData("Box<Long>", "Box<Long>(value, (value, 1))")]
    [InlineData("Spot", "Spot(value, 1)")]
    [InlineData("Shape", "Shape.Wide(value)")]
    [InlineData("Shape", "Shape.Pair((value, 1), nil)")]
    [InlineData("Option<Long>", "some<Long>(value)")]
    [InlineData("Option<(Long, Long)>", "some<(Long, Long)>((value, value))")]
    public void AMapIsFastWithKeysThatShareTheirHashInDotNet(string type, string key)
    {
        // Each of these numbers has the hash 0 in .NET. Without a hash of its own, each insertion compares all the previous keys.
        var run = GeneratedProgram.Prepare($$"""
            {{Declarations}}
            fn main() -> Int {
                let seen = HashMap<{{type}}, Int>();
                for index in 0..60000 {
                    let value = wide(index);
                    seen[{{key}}] = index;
                }
                let value = wide(59999);
                print($"{seen.count} {seen[{{key}}]}");
                return 0;
            }
            """, optimize: true);
        var watch = Stopwatch.StartNew();
        Assert.Equal("60000 59999", run().Trim());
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

    [Theory]
    [InlineData("fn main() -> Int { print(HashSet<(Int, Text)>().count); return 0; }", 1)]
    [InlineData("fn main() -> Int { print(HashSet<(Int, Text)>().count + HashMap<(Int, Text), Int>().count + HashSet<(Text, Int)>().count); return 0; }", 2)]
    [InlineData("record Item { spot: (Int, Text); }\nfn main() -> Int { print(HashSet<Item>().count); return 0; }", 0)]
    [InlineData("fn main() -> Int { print((1, 2) == (1, 2)); return 0; }", 0)]
    public void OnlyTheTuplesThatAreKeysHaveAComparer(string program, int comparers)
    {
        var generated = GeneratedProgram.Generate(program, optimize: true);
        Assert.Equal(comparers, generated.Split("internal sealed class __VelaTupleComparer").Length - 1);
        Assert.Equal(comparers != 0, generated.Contains("ModuleInitializer", StringComparison.Ordinal));
    }
}
