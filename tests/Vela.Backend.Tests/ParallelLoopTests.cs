using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Checks the loops of <c>vela.core.parallel</c>, and which functions the compiler rejects because two cores would change the same thing.</summary>
public sealed class ParallelLoopTests
{
    private const string Declarations = """
        include vela.core.parallel as parallel;

        record Order { id: Int; total: Double; }
        record Basket { items: List<Int>; }
        struct Point { var x: Int; var y: Int; fn move(by: Int) -> Void { self.x = self.x + by; } fn sum() -> Int { return self.x + self.y; } }
        enum Shape { Circle(radius: Int), Group(sizes: Array<Int>) }

        interface IBox { fn put(value: Int) -> Void; fn get() -> Int; }
        class Box() implements IBox {
            var value: Int = 0;
            fn put(value: Int) -> Void { self.value = value; }
            fn get() -> Int { return self.value; }
        }

        class Grid(width: Int, cells: Array<Int>) {
            var total: Int = 0;
            fn at(x: Int) -> Int { return cells[x]; }
            fn set(x: Int, value: Int) -> Void { cells[x] = value; }
            fn cell_list() -> Array<Int> { return cells; }
            fn double_all() -> Void { let mine = cells; parallel.for_each(0..width, fn(i: Int) -> Void { mine[i] = mine[i] * 2; }); }
        }

        fn square(value: Int) -> Int { return value * value; }
        fn fill(row: Array<Int>, value: Int) -> Void { for x in 0..row.length { row[x] = value; } }
        fn fill_again(row: Array<Int>, value: Int, depth: Int) -> Void { if depth == 0 { fill(row, value); } else { fill_again(row, value, depth - 1); } }
        fn read(row: Array<Int>, index: Int) -> Int { return row[index]; }
        fn same(row: Array<Int>) -> Array<Int> { return row; }
        fn add_to(list: List<Int>, value: Int) -> Void { list.append(value); }
        fn each(size: Int, work: Fn<(Int), Void>) -> Void { parallel.for_each(0..size, work); }
        fn each_twice(size: Int, work: Fn<(Int), Void>) -> Void { each(size, work); each(size, fn(i: Int) -> Void { work(i); }); }
        fn call_all(works: List<Fn<(Int), Int>>) -> Int { return works[0](1); }

        """;

    // What each program declares before its loop.
    private const string Values = """
        let n = 12;
        let width = 4;
        let height = 3;
        let data = Array<Int>(n);
        data.fill(1);
        let other = Array<Int>(n);
        other.fill(2);
        let list = List<Int>();
        for i in 0..n { list.append(i); }
        let rows = parallel.map(0..n, fn(i: Int) -> Array<Int> { let row = Array<Int>(4); row.fill(i); return row; });
        let boxes = parallel.map(0..n, fn(i: Int) -> Box { return Box(); });
        let points = parallel.map(0..n, fn(i: Int) -> Point { return Point(i, i); });
        let grid = Grid(n, data);
        let box = Box();
        let map = HashMap<Int, Int>();
        let functions = List<Fn<(Int), Int>>();
        functions.append(square);
        var total = 0;
        total = total + 1;
        var point = Point(1, 2);
        point.x = 3;

        """;

    public static TheoryData<string> Safe =>
    [
        "parallel.for_each(0..n, fn(i: Int) -> Void { data[i] = i; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { data[i] = data[i] + other[i]; data[i] += 1; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let place = i; data[place] = other[n - 1 - i]; });",
        "parallel.for_each(1..n, fn(i: Int) -> Void { data[i - 1] = other[i]; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { data[n - 1 - i] = i; });",
        "parallel.for_each(0..n step 2, fn(i: Int) -> Void { data[i] = 1; });",
        "parallel.for_each(0..height, fn(y: Int) -> Void { for x in 0..width { data[y * width + x] = x * y; } });",
        "parallel.for_each(0..height, fn(y: Int) -> Void { let start = width * y; for x in 0..=width - 1 { let place = x + start; data[place] = data[place] + 1; } });",
        "parallel.for_each(0..height, fn(y: Int) -> Void { data[y * 4 + 0] = 1; data[y * 4 + 1] = 2; data[y * 4] = data[y * 4 + 3]; });",
        "parallel.for_each(0..height, fn(y: Int) -> Void { parallel.for_each(0..width, fn(x: Int) -> Void { data[y * width + x] = x; }); });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let row = rows[i]; for x in 0..row.length { row[x] = x; } });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { rows[i][0] = rows[i][1]; });",
        "parallel.for_each(rows, fn(row: Array<Int>) -> Void { fill(row, 3); });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { fill_again(rows[i], i, 3); });",
        "parallel.for_each(boxes, fn(item: Box) -> Void { item.put(4); });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { boxes[i].value = i; boxes[i].put(i); });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { points[i].x = i; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { var mine = point; mine.x = i; mine.move(2); data[i] = mine.sum() + point.sum(); });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { var sum = 0; for value in other { sum += value; } data[i] = sum; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let mine = List<Int>(); mine.append(i); add_to(mine, 2); data[i] = mine.count; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { data[i] = grid.total + total + list[i] + map.count; });",
        "print(parallel.sum(0..n, fn(i: Int) -> Int { return grid.at(i) + read(data, i) + box.get(); }));",
        "print(parallel.sum(list, square));",
        "print(parallel.sum(list, fn(value: Int) -> Int { return list.index_of(value).value_or(0) + total; }));",
        "print(parallel.map(list, fn(value: Int) -> Int { return value + 1; }).count);",
        "print(parallel.reduce(0..n, List<Int>(), fn(i: Int) -> List<Int> { let one = List<Int>(); one.append(i); return one; }, fn(a: List<Int>, b: List<Int>) -> List<Int> { a.append_all(b); return a; }).count);",
        "parallel.sort(list); parallel.sort(data); parallel.sort_by(list, fn(value: Int) -> Int { return -value; });",
        "parallel.sort_with(list, fn(a: Int, b: Int) -> Int { return other[a] - other[b]; });",
        "each(n, fn(i: Int) -> Void { print(i + other[0]); });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let mine = List<Array<Int>>(); mine.append(data); mine.append(other); rows[i][0] = mine.count; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let mine = data.copy(); mine[0] = i; fill(mine, i); let all = rows.copy(); all[0] = mine; });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let basket = Basket([i, 1]); basket.items.append(i); let (first, second) = (data, List<Int>()); second.append(first[i]); });",
        "each_twice(n, fn(i: Int) -> Void { let mine = Array<Int>(1); mine[0] = i; });",
        "let twice = fn(value: Int) -> Int { return value * 2; }; print(twice(2)); parallel.for_each(0..n, fn(i: Int) -> Void { let half = fn(value: Int) -> Int { return value / 2; }; data[i] = half(i); });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let shape = if i > 2 { Shape.Circle(i) } else { Shape.Group(rows[i]) }; match shape { case Circle(radius) { data[i] = radius; } case Group(sizes) { sizes[0] = i; } } });",
        "grid.double_all();",
        "parallel.for_each(0..n, fn(i: Int) -> Void { try { data[i] = 1 / i; } catch VelaRuntimeException error { data[i] = 0; } });",
        "parallel.for_each(0..n, fn(i: Int) -> Void { let n = i + 1; data[i] = n; });",
        "print(parallel.map(0..n, fn(i: Int) -> Order { return Order(i, 1.0) with { id: i + 1 }; })[2].id);"
    ];

    public static TheoryData<string, string> Unsafe => new()
    {
        { "total", "parallel.for_each(0..n, fn(i: Int) -> Void { total = total + i; });" },
        { "total", "parallel.for_each(0..n, fn(i: Int) -> Void { total += 1; });" },
        { "total", "print(parallel.sum(0..n, fn(i: Int) -> Int { total = i; return i; }));" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { data[0] = i; });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { data[i / 2] = i; });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { data[i % 4] = i; });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { data[other[i]] = i; });" },
        { "data", "parallel.for_each(1..n, fn(i: Int) -> Void { data[i] = data[i - 1]; });" },
        { "data", "parallel.for_each(1..n, fn(i: Int) -> Void { data[i] = 1; data[i - 1] = 2; });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { data[i] = read(data, 0); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { for value in data { data[i] = value; } });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { data[i] = data.index_of(1).value_or(0); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { let mine = data; mine[0] = i; });" },
        { "data", "parallel.for_each(0..height, fn(y: Int) -> Void { for x in 0..=width { data[y * width + x] = x; } });" },
        { "data", "parallel.for_each(0..height, fn(y: Int) -> Void { for x in 0..n { data[y * width + x] = x; } });" },
        { "data", "parallel.for_each(0..height, fn(y: Int) -> Void { for x in -1..width { data[y * width + x] = x; } });" },
        { "data", "parallel.for_each(0..height, fn(y: Int) -> Void { let width = 2; for x in 0..width { data[y * n + x] = x; data[y * width] = 1; } });" },
        { "data", "parallel.for_each(0..height, fn(y: Int) -> Void { data[y * 4 + 4] = 1; data[y * 4] = 2; });" },
        { "data", "parallel.for_each(0..height, fn(y: Int) -> Void { data[y * width] = 1; });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { fill(data, i); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { fill_again(data, i, 2); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { fill(same(data), i); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { let mine = same(data); mine[1] = i; });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { let pair = (data, i); let (first, second) = pair; first[0] = second; });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { let shape = Shape.Group(data); match shape { case Circle(radius) { } case Group(sizes) { sizes[0] = i; } } });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { let mine = List<Array<Int>>(); mine.append(data); mine[0][0] = i; });" },
        { "rows", "parallel.for_each(0..n, fn(i: Int) -> Void { let mine = rows.copy(); mine[0][0] = i; });" },
        { "list", "parallel.for_each(0..n, fn(i: Int) -> Void { let basket = Basket(list); basket.items.append(i); });" },
        { "list", "parallel.for_each(0..n, fn(i: Int) -> Void { let (first, second) = (list, i); first.append(second); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { data.fill(i); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { parallel.sort(data); });" },
        { "data", "parallel.for_each(0..n, fn(i: Int) -> Void { let change = fn(value: Int) -> Void { data[0] = value; }; change(i); });" },
        { "change", "let change = fn(i: Int) -> Void { data[0] = i; }; parallel.for_each(0..n, change);" },
        { "data", "each(n, fn(i: Int) -> Void { data[0] = i; });" },
        { "data", "each_twice(n, fn(i: Int) -> Void { data[0] = i; });" },
        { "list", "parallel.for_each(0..n, fn(i: Int) -> Void { list.append(i); });" },
        { "list", "parallel.for_each(0..n, fn(i: Int) -> Void { add_to(list, i); });" },
        { "list", "parallel.for_each(0..n, fn(i: Int) -> Void { list[i] = i; });" },
        { "list", "parallel.for_each(list, fn(value: Int) -> Void { list.clear(); });" },
        { "map", "parallel.for_each(0..n, fn(i: Int) -> Void { map[i] = i; });" },
        { "map", "parallel.for_each(0..n, fn(i: Int) -> Void { map.remove(i); });" },
        { "rows", "parallel.for_each(1..n, fn(i: Int) -> Void { rows[i][0] = rows[i - 1][0]; });" },
        { "rows", "parallel.for_each(rows, fn(row: Array<Int>) -> Void { row[0] = rows[0][0]; });" },
        { "rows", "parallel.for_each(0..n, fn(i: Int) -> Void { rows[0][i] = 1; });" },
        { "box", "parallel.for_each(0..n, fn(i: Int) -> Void { box.value = i; });" },
        { "box", "parallel.for_each(0..n, fn(i: Int) -> Void { box.put(i); });" },
        { "other_box", "let other_box: IBox = box; parallel.for_each(0..n, fn(i: Int) -> Void { other_box.put(i); });" },
        { "boxes", "parallel.for_each(0..n, fn(i: Int) -> Void { boxes[0].put(i); });" },
        { "boxes", "parallel.for_each(0..n, fn(i: Int) -> Void { for item in boxes { item.value = i; } });" },
        { "point", "parallel.for_each(0..n, fn(i: Int) -> Void { point.x = i; });" },
        { "point", "parallel.for_each(0..n, fn(i: Int) -> Void { point.move(i); });" },
        { "grid", "parallel.for_each(0..n, fn(i: Int) -> Void { grid.set(0, i); });" },
        { "grid", "parallel.for_each(0..n, fn(i: Int) -> Void { grid.total = i; });" },
        { "grid", "parallel.for_each(0..n, fn(i: Int) -> Void { grid.cell_list()[0] = i; });" },
        { "this function", "parallel.for_each(0..n, fn(i: Int) -> Void { let value = functions[0](i); });" },
        { "call_all", "parallel.for_each(0..n, fn(i: Int) -> Void { let value = call_all(functions); });" },
        { "a", "print(parallel.reduce(0..n, data, fn(i: Int) -> Array<Int> { return data; }, fn(a: Array<Int>, b: Array<Int>) -> Array<Int> { a[0] = 1; return a; }).length);" },
        { "a", "let sorted = List<Array<Int>>(); parallel.sort_with(sorted, fn(a: Array<Int>, b: Array<Int>) -> Int { a[0] = 1; return 0; });" }
    };

    [Theory]
    [MemberData(nameof(Safe))]
    public void AcceptsFunctionsThatChangeOnlyTheirOwnData(string loop) => Assert.Empty(Errors(loop));

    [Theory]
    [MemberData(nameof(Unsafe))]
    public void RejectsFunctionsThatChangeSharedData(string name, string loop)
    {
        var errors = Errors(loop);
        Assert.NotEmpty(errors);
        Assert.All(errors, static error => Assert.Equal("VEL3054", error.Code));
        Assert.Contains(errors, error => error.Message.Contains(name, StringComparison.Ordinal));
    }

    // The optimizer does not write parts of these bodies, and the check needs the type of each expression.
    [Theory]
    [InlineData(true, "if shared.counts.contains(i) { shared.counts.set(i, shared.counts[i] + 1); } else { shared.counts.set(i, 1); }")]
    [InlineData(true, "if !shared.counts.contains(i) { shared.counts[i] = 1; } else { shared.counts[i] = shared.counts[i] + 1; }")]
    [InlineData(true, "if shared.counts.contains(i) { shared.counts[i] += 1; } else { shared.counts[i] = 1; }")]
    [InlineData(true, "shared.counts.set(i, shared.counts.get_or(i, 0) + 1);")]
    [InlineData(true, "shared.count(i);")]
    [InlineData(true, "if shared.boxes.contains(0) { shared.boxes[0].value = i; }")]
    [InlineData(true, "if shared.boxes.contains(0) { let mine = shared.boxes[0]; mine.put(i); }")]
    [InlineData(true, "if shared.rows.contains(0) { shared.rows[0][i] = i; }")]
    [InlineData(true, "if !shared.rows.contains(i) { shared.rows[i] = data; } shared.rows[i][0] = i;")]
    [InlineData(true, "if counts.contains(data[0]) { data[i] = counts[data[0]]; }")]
    [InlineData(false, "if counts.contains(data[i]) { data[i] = counts[data[i]]; }")]
    [InlineData(false, "if shared.rows.contains(0) { data[i] = shared.rows[0][i] + shared.rows[0].length; }")]
    [InlineData(false, "let mine = Tally(); mine.count(i); if mine.counts.contains(i) { mine.counts[i] += 1; } else { mine.counts[i] = 1; } data[i] = mine.counts[i];")]
    [InlineData(false, "let mine = Tally(); if !mine.rows.contains(i) { mine.rows[i] = Array<Int>(2); } mine.rows[i][0] = i; data[i] = mine.rows[i][0];")]
    public void ALoopThatUsesMapsIsCheckedTheSameWithoutOptimizing(bool isRejected, string body)
    {
        var source = new SourceText($$"""
            include vela.core.parallel as parallel;
            class Box() { var value: Int = 0; fn put(value: Int) -> Void { self.value = value; } }
            class Tally() {
                var counts: HashMap<Int, Int> = HashMap<Int, Int>();
                var boxes: HashMap<Int, Box> = HashMap<Int, Box>();
                var rows: HashMap<Int, Array<Int>> = HashMap<Int, Array<Int>>();
                fn count(key: Int) -> Void { if self.counts.contains(key) { self.counts.set(key, self.counts[key] + 1); } else { self.counts.set(key, 1); } }
            }
            fn main() -> Void {
                let shared = Tally();
                let counts = HashMap<Int, Int>();
                let data = Array<Int>(8);
                parallel.for_each(0..8, fn(i: Int) -> Void { {{body}} });
            }
            """, "program.vela");
        var expected = Messages(optimize: false);
        Assert.Equal(isRejected, expected.Any(static message => message.Contains(" VEL3054 ", StringComparison.Ordinal)));
        Assert.All(expected, static message => Assert.Matches(" (VEL3054|VELW005) ", message));
        Assert.Equal(expected, Messages(optimize: true));

        string[] Messages(bool optimize) =>
            [.. VelaCompiler.Compile(source, new VelaCompileOptions { Optimize = optimize }).Diagnostics.Select(static message => $"{message.Span} {message.Code} {message.Message}")];
    }

    [Fact]
    public void GivesTheSameResultsAsTheLoopsOfOneCore()
    {
        const string program = Declarations + """
            fn expected(size: Int) -> Int { var sum = 0; for i in 0..size { sum += (i * 31) % 17; } return sum; }

            fn main() -> Void {
                for size in [0, 1, 2, 7, 1000, 1023, 1024, 1025, 50000] {
                    let made = parallel.map(0..size, fn(i: Int) -> Int { return (i * 31) % 17; });
                    var same = 0;
                    for i in 0..size { if made[i] == (i * 31) % 17 { same += 1; } }
                    let written = Array<Int>(size);
                    parallel.for_each(0..size, fn(i: Int) -> Void { written[size - 1 - i] = made[i]; });
                    var turned = 0;
                    for i in 0..size { if written[i] == made[size - 1 - i] { turned += 1; } }
                    let longest = parallel.reduce(0..size, -1, fn(i: Int) -> Int { return (i * 7919) % 100003; }, fn(a: Int, b: Int) -> Int { return if a > b { a } else { b }; });
                    var largest = -1;
                    for i in 0..size { if (i * 7919) % 100003 > largest { largest = (i * 7919) % 100003; } }
                    print($"{size} {same} {turned} {parallel.sum(made, fn(value: Int) -> Int { return value; }) - expected(size)} {longest - largest}");
                }

                let orders = parallel.map(0..30000, fn(i: Int) -> Order { return Order(i, Double((i * 7919) % 100) / 4.0); });
                let sorted = List<Order>();
                sorted.append_all(orders);
                let one = sorted.copy();
                parallel.sort_by(sorted, fn(order: Order) -> Double { return order.total; });
                one.sort_by(fn(order: Order) -> Double { return order.total; });
                var different = 0;
                for i in 0..sorted.count { if sorted[i].id != one[i].id { different += 1; } }
                parallel.sort_with(sorted, fn(a: Order, b: Order) -> Int { return if a.total == b.total { b.id - a.id } else { if a.total < b.total { 1 } else { -1 } }; });
                one.sort_with(fn(a: Order, b: Order) -> Int { return if a.total == b.total { b.id - a.id } else { if a.total < b.total { 1 } else { -1 } }; });
                for i in 0..sorted.count { if sorted[i].id != one[i].id { different += 1; } }
                print(different);
                print(parallel.map(1..=9 step 4, fn(i: Int) -> Text { return $"<{i}>"; })[2]);
                print(parallel.reduce(10..0 step -3, "", fn(i: Int) -> Text { return $"{i} "; }, fn(a: Text, b: Text) -> Text { return a + b; }));
            }
            """;
        Assert.Equal("""
            0 0 0 0 0
            1 1 1 0 0
            2 2 2 0 0
            7 7 7 0 0
            1000 1000 1000 0 0
            1023 1023 1023 0 0
            1024 1024 1024 0 0
            1025 1025 1025 0 0
            50000 50000 50000 0 0
            0
            <9>
            10 7 4 1 
            """, GeneratedProgram.RunBothWays(program).TrimEnd('\r', '\n'), ignoreLineEndingDifferences: true);
    }

    [Theory]
    [InlineData("parallel.for_each(0..5000, fn(i: Int) -> Void { if i % 1000 == 700 { data[0 - i] = 1; } });", "-700")]
    [InlineData("print(parallel.map(0..5000, fn(i: Int) -> Int { return 10 / (1234 - i); }).length);", "Invalid arithmetic operation")]
    [InlineData("print(parallel.sum(0..5000, fn(i: Int) -> Int { return 2147483; }));", "Arithmetic overflow during 'sum'")]
    [InlineData("print(parallel.sum(0..10, fn(i: Int) -> Int { return if i < 5 { 2147483647 } else { -2147483647 }; }));", "0")]
    [InlineData("let same_data = data; parallel.for_each(0..11, fn(i: Int) -> Void { data[i] = same_data[i + 1]; });", "'data' and 'same_data' are the same collection")]
    [InlineData("rows[5] = data; parallel.for_each(0..n, fn(i: Int) -> Void { rows[i][0] = data[i]; });", "'data' and the element 5 of 'rows' are the same object")]
    [InlineData("rows[7] = rows[2]; parallel.for_each(0..n, fn(i: Int) -> Void { rows[i][0] += 1; });", "The elements 2 and 7 of 'rows' are the same object")]
    [InlineData("rows.fill(data); parallel.for_each(rows, fn(row: Array<Int>) -> Void { fill(row, 2); });", "The elements 0 and 1 of 'rows' are the same object")]
    [InlineData("let more = rows.copy(); parallel.for_each(0..11, fn(i: Int) -> Void { rows[i][0] = more[i + 1][0]; });", "The element 0 of 'rows' and the element 0 of 'more' are the same object")]
    [InlineData("rows[7] = rows[2]; parallel.for_each(0..n, fn(i: Int) -> Void { rows[i] = Array<Int>(i); }); print(rows[7].length);", "7")]
    [InlineData("rows[7] = rows[2]; parallel.for_each(3..n, fn(i: Int) -> Void { rows[i][0] = 5; }); print(rows[2][0]);", "5")]
    [InlineData("let first = rows[0]; parallel.for_each(1..n, fn(i: Int) -> Void { rows[i][0] -= first[1]; }); print(rows[3][0]);", "3")]
    [InlineData("let row = rows[3]; parallel.for_each(1..n step 2, fn(i: Int) -> Void { rows[i][0] = row[1]; });", "'row' and the element 3 of 'rows' are the same object")]
    [InlineData("let row = rows[3]; let k = 4; parallel.for_each(0..4, fn(i: Int) -> Void { row[i] += rows[k - 2][3 - i]; }); print(row[0]);", "5")]
    [InlineData("let row = rows[3]; let k = 4; parallel.for_each(0..4, fn(i: Int) -> Void { row[i] += rows[k - 1][3 - i]; });", "'row' and the element 3 of 'rows' are the same object")]
    [InlineData("let first = boxes[5]; parallel.for_each(0..n, fn(i: Int) -> Void { boxes[i].value += first.value; });", "'first' and the element 5 of 'boxes' are the same object")]
    [InlineData("let row = rows[3]; parallel.for_each(0..4, fn(i: Int) -> Void { row[i] = rows[i][2]; });", "'row' and the element 3 of 'rows' are the same object")]
    [InlineData("parallel.for_each(0..11, fn(i: Int) -> Void { data[i] = other[i + 1]; }); print(data[3]);", "2")]
    [InlineData("let copy = data; parallel.for_each(0..12, fn(i: Int) -> Void { data[i] = copy[i] + 4; }); print(data[3]);", "5")]
    [InlineData("parallel.for_each(0..10 step n - n, fn(i: Int) -> Void { });", "step")]
    public void FailsAsOneCoreDoes(string loop, string expected)
    {
        var output = GeneratedProgram.RunBothWays($$"""
            {{Declarations}}
            fn main() -> Void {
            {{Values}}
                try {
            {{loop}}
                } catch VelaRuntimeException error { print(error.message); }
            }
            """);
        Assert.Contains(expected, output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOrderOfTheIterationsOfAnAcceptedLoopDoesNotMatter()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 4) };
        _ = Parallel.For(1, 5, options, seed =>
        {
            var random = new RandomIterations(seed);
            var bodies = Enumerable.Range(0, 60).Select(_ => random.Body()).ToArray();
            var accepted = Accepted(bodies);
            Assert.InRange(accepted.Length, 5, bodies.Length - 5);
            var output = GeneratedProgram.Run(RandomIterations.Comparison(accepted), optimize: true);
            Assert.StartsWith("stopped ", output, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("for_each(0..500000, fn(i: Int) -> Void { wait_or_cancel(i, stop); }, stop)")]
    [InlineData("map(0..500000, fn(i: Int) -> Int { wait_or_cancel(i, stop); return i; }, stop)")]
    [InlineData("sum(0..500000, fn(i: Int) -> Int { wait_or_cancel(i, stop); return 0; }, stop)")]
    [InlineData("reduce(0..500000, 0, fn(i: Int) -> Int { wait_or_cancel(i, stop); return 0; }, fn(a: Int, b: Int) -> Int { return a + b; }, stop)")]
    public void ACancelledLoopFails(string loop) => Assert.Equal("cancelled", GeneratedProgram.RunBothWays($$"""
        include vela.core.parallel as parallel;
        include vela.concurrent as concurrent;

        // The other threads wait, so the loop cannot end before the first part cancels it.
        fn wait_or_cancel(i: Int, stop: Cancellation) -> Void {
            if i == 20 { concurrent.cancel(stop); }
            while i > 20 && !concurrent.is_cancelled(stop) { }
        }

        fn main() -> Void {
            let stop = concurrent.create();
            try { let _result = parallel.{{loop}}; print("ended"); } catch VelaCancellationException error { print("cancelled"); }
        }
        """.Replace(loop.StartsWith("for_each", StringComparison.Ordinal) ? "let _result = " : "\0", string.Empty, StringComparison.Ordinal)).Trim());

    [Fact]
    public void TheChecksOfALoopDoNotMultiplyItsCode()
    {
        var names = Enumerable.Range(0, 30).Select(static index => $"a{index}").ToArray();
        var source = $$"""
            include vela.core.parallel as parallel;
            fn add({{string.Join(", ", names.Select(static name => name + ": Array<Int>"))}}) -> Void {
                parallel.for_each(0..a0.length, fn(i: Int) -> Void { a0[i] = {{string.Join(" + ", names.Select(static name => name + "[0]").Skip(1))}}; });
            }
            fn main() -> Void { }
            """;
        Assert.InRange(GeneratedProgram.Generate(source, optimize: true).Length, 1000, 30_000);
    }

    internal static string[] Accepted(IReadOnlyList<string> bodies)
    {
        var program = RandomIterations.Program(bodies);
        var errors = VelaCompiler.Compile(new SourceText(program, "loops.vela")).Diagnostics.Where(static item => item.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.All(errors, error => Assert.True(error.Code == "VEL3054", $"{error} in {bodies[RandomIterations.BodyAt(program, error.Span.Start)]}"));
        var rejected = errors.Select(error => RandomIterations.BodyAt(program, error.Span.Start)).ToHashSet();
        return [.. bodies.Where((_, index) => !rejected.Contains(index))];
    }

    private static Diagnostic[] Errors(string loop) =>
        [.. VelaCompiler.Compile(new SourceText($"{Declarations}fn main() -> Void {{\n{Values}{loop}\n}}\n", "loop.vela")).Diagnostics.Where(static item => item.Severity == DiagnosticSeverity.Error)];
}
