using System.Globalization;
using System.Text;
using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class FlatBranchTests
{
    [Fact]
    public void RandomBranchesGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 5, options, seed =>
        {
            var source = RandomBranches.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            Assert.True(CountFlat(GeneratedProgram.Generate(source, optimize: true)) > 20, "The programs have few branches without a jump.");
        });
    }

    [Theory]
    [InlineData("if x > 3 { total += 1; }")]
    [InlineData("if x > 3 { total -= x; }")]
    [InlineData("if x > 3 { total = total + x; }")]
    [InlineData("if a[i] > 3 { total += a[i]; }")]
    [InlineData("if x > 3 { total += 1; big += Long(x); }")]
    [InlineData("if x > 3 { big += x; }")]
    [InlineData("if x > 3 { big = x; } else { big = 7; }")]
    [InlineData("if x > 3 { total += x / 10; }")]
    [InlineData("if a[i] > a[a.length - 1 - i] { total += 1; }")]
    [InlineData("if x > 3 { total += 1; } else { other += 1; }")]
    [InlineData("if x > 3 { total += 1; } else { total -= 1; }")]
    [InlineData("if x > 3 { total = x; } else { total = 7; }")]
    [InlineData("if x > 3 { total = x * 3; } else { total -= 1; }")]
    [InlineData("if !(x > 3) { total += 1; }")]
    [InlineData("if x >= 2 && x <= 5 { total += 1; }")]
    [InlineData("if x == 2 || x == 5 { total += 1; }")]
    [InlineData("if x < 0 || x >= a.length { total += 1; }")]
    [InlineData("if big >= 0L && big < 7L || x > 3 { total += 1; }")]
    [InlineData("if k > x && x < a.length { total += 1; }")]
    [InlineData("if i > 2 && a[i - 1] > x { total += 1; }")]
    [InlineData("if flags[i] { total += 1; }")]
    [InlineData("if x > 7 || k > x || big > 90L || i > 15 { total += 1; }")]
    [InlineData("if x > 3 { total += ((x & 1) ^ 2) + (x & 4); }")]
    [InlineData("if Double(x) > 2.5 { total += 1; }")]
    [InlineData("if Decimal(x) > 2.5m { total += 1; }")]
    [InlineData("if Decimal(x) == 3m { total += 1; }")]
    [InlineData("if (x & 1) == 1 { total = (total >> 1) ^ 40961; } else { total = total >> 1; }")]
    [InlineData("if big % 2L == 0L { big = big / 2L; } else { big = big - 1L; }")]
    [InlineData("if Long(x) * 922337203685477580L > big { total += 1; }")]
    [InlineData("if Long(x) == big { total += 1; } else { other += 1; }")]
    [InlineData("if twice(x) > 6 { total += 1; }")]
    [InlineData("if i < 3 { other += 2; other -= 2; } else if x > 3 { total += 1; }")]
    public void AShortBranchThatDependsOnTheDataHasNoJump(string branch)
    {
        _ = GeneratedProgram.RunBothWays(Loop(branch));

        // Some optimizations write a loop more than once.
        Assert.NotEqual(0, CountFlat(GeneratedProgram.Generate(Loop(branch), optimize: true)));
    }

    [Theory]

    // The processor guesses a condition that only depends on counters and on what the loop does not change.
    [InlineData("if i > 3 { total += 1; }")]
    [InlineData("if k > 3 && i < 5 { total += 1; }")]

    // The next iteration would wait for the result to compute the same condition.
    [InlineData("if total < x { total += 1; }")]
    [InlineData("if a[other] < k { other += 1; }")]
    [InlineData("if a[other] <= a[x] { other += 1; }")]
    [InlineData("if a[other] < a[other + 1] { other += 1; }")]
    [InlineData("if other > 1000 { if a[other + 100] <= a[other] { other += 1; } }")]
    [InlineData("let middle = (total + 10) / 2; if a[middle % 10] < k { total = middle + 1; } else { total = middle; }")]

    // Nobody can guess these conditions, but the next iteration would wait for a product or for a sum that can fail.
    [InlineData("if total % 2 == 0 { total = total / 2; } else { total = (total & 1023) * 3; }")]
    [InlineData("if big % 2L == 0L { big = big / 2L; } else { big = 3L * big + 1L; }")]
    [InlineData("if (total & 1) == 1 { total = total + k; } else { total = total >> 1; }")]

    // The values can fail, do something else or cost more than the jump.
    [InlineData("if x > 3 { total += 100 / x; }")]
    [InlineData("if x > 3 { total += a[x]; }")]
    [InlineData("if x > 3 { total += next(a); }")]
    [InlineData("if x > 3 { total += (x * x + 1) * (x + 2) - x; }")]
    [InlineData("if x > 3 { total += ((x & 1) ^ 2) + ((x & 4) ^ 8); }")]
    [InlineData("if x > 7 || k > x || big > 90L || i > 15 || x == 2 { total += 1; }")]
    [InlineData("if x > 3 { total += x / 7 % 13; }")]
    [InlineData("if isSmall(x) { total += 1; }")]
    [InlineData("if next(a) > 9 { total += 1; }")]
    [InlineData("if x > 3 || a[x] > 2 { total += 1; }")]

    // A second sum that uses the first one, and other statements.
    [InlineData("if x > 3 { total += 1; other += total; }")]
    [InlineData("if x > 3 { total += 1; a[i] = 2; }")]
    [InlineData("if x > 3 { real += 1.5; }")]
    public void AnyOtherBranchKeepsItsJump(string branch)
    {
        _ = GeneratedProgram.RunBothWays(Loop(branch));
        Assert.Equal(0, CountFlat(GeneratedProgram.Generate(Loop(branch), optimize: true)));
    }

    [Theory]
    [InlineData("total += 1;", "2147483647")]
    [InlineData("total -= 2;", "-2147483647")]
    [InlineData("total += x;", "2147483640")]
    public void ASumOverflowsOnlyWhenItsBranchRuns(string sum, string start)
    {
        var source = $$"""
            fn run(a: List<Int>, start: Int) -> Text {
                var total = start;
                var step = 0;
                try {
                    for x in a {
                        step += 1;
                        if x > 50 {
                            {{sum}}
                        }
                    }
                } catch VelaRuntimeException error {
                    return $"{total} {step} {error.message}";
                }
                return $"{total} {step}";
            }

            fn main() -> Void {
                print(run([1, 2, 50, -7], {{start}}));
                print(run([1, 2, 51, 3], {{start}}));
            }
            """;
        var lines = GeneratedProgram.RunBothWays(source).Split(Environment.NewLine);
        Assert.Equal($"{start} 4", lines[0]);
        Assert.StartsWith($"{start} 3 ", lines[1], StringComparison.Ordinal);
        Assert.Contains("program.vela:8:", lines[1], StringComparison.Ordinal);
        Assert.Contains("overflow", lines[1], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void AnOperationThatDoesNotRunDoesNotFail()
    {
        // Some of the even numbers are too large for the product, which only the odd ones compute.
        const string source = """
            fn run(numbers: List<Long>) -> Text {
                var result = "";
                for n in numbers {
                    var next = 0L;
                    try {
                        if n % 2L == 0L { next = n / 2L; } else { next = 3L * n + 1L; }
                        result += $"{next};";
                    } catch VelaRuntimeException error {
                        result += $"{n} {next} {error.message};";
                    }
                }
                return result;
            }

            fn main() -> Void {
                print(run([7L, 0L, -7L, -8L, 9223372036854775807L, 9223372036854775806L, -9223372036854775807L, 3074457345618258603L, 3074457345618258601L]));
            }
            """;
        Assert.Contains("program.vela:6:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal(1, CountFlat(code));

        // The product by a constant is faster, so the mask goes to the other factor.
        Assert.Contains("VelaProducts.LongBy3((n & ~__velaMask0)", code, StringComparison.Ordinal);
    }

    [Theory]

    // The operation runs with the type of its operands, and the variable receives the result.
    [InlineData("n = x * 1000000;", "n = 1L;")]
    [InlineData("n = 2147483647 + x * 1;", "n = 1;")]
    [InlineData("n = 2 * x * 300000 + 1;", "n = n - 1L;")]
    [InlineData("n = n + x * 1000000 + k;", "n = 0L;")]
    public void AnIntThatALongReceivesOverflowsAsAnInt(string whenTrue, string whenFalse)
    {
        var source = $$"""
            fn run(a: List<Int>, k: Int) -> Text {
                var n = 0L;
                try {
                    for x in a {
                        if x > 3 { {{whenTrue}} } else { {{whenFalse}} }
                    }
                } catch VelaRuntimeException error {
                    return $"{n} {error.message}";
                }
                return $"{n}";
            }

            fn main() -> Void { print(run([1, 2], 1)); print(run([1, 5000], 1)); }
            """;
        var lines = GeneratedProgram.RunBothWays(source).Split(Environment.NewLine);
        Assert.Contains("during 'Int ", lines[1], StringComparison.Ordinal);
        Assert.Equal(1, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void HalfOfAnEvenNumberHasTheTypeOfTheDivision()
    {
        const string source = """
            fn main() -> Void {
                let k = 100;
                var big = 0L;
                var small = 0;
                for v in [2000000000, 7, -2000000000] {
                    let n = v;
                    if n % 2 == 0 { big = n / 2L * k + 1L; } else { big = 0L; }
                    if n % 2 == 0 { small = n / 2 + 1; } else { small = n; }
                    print($"{big} {small}");
                }
            }
            """;
        Assert.Equal(["100000000001 1000000001", "0 7", "-99999999999 -999999999"], GeneratedProgram.RunBothWays(source).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(2, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]
    [InlineData("x % 2U == 0")]
    [InlineData("x % 2 == 0U")]
    [InlineData("(x & 1U) == 1")]
    [InlineData("(x & 1) == 1U")]
    [InlineData("(x & 1L) == 1")]
    [InlineData("x > 1 && x")]
    [InlineData("x && x > 1")]
    [InlineData("x")]
    [InlineData("missing > 1")]
    public void AWrongConditionHasTheSameErrors(string condition)
    {
        var source = $"fn main() -> Void {{ var total = 0; for x in [1, 2, 3] {{ if {condition} {{ total += 1; }} }} print(total); }}";
        var expected = Errors(false);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, Errors(true));

        List<string> Errors(bool optimize) => [.. VelaCompiler.Compile(new SourceText(source, "program.vela"), new VelaCompileOptions { Optimize = optimize })
            .Diagnostics.Select(static diagnostic => $"{diagnostic.Code} {diagnostic.Span} {diagnostic.Message}")];
    }

    [Theory]
    [InlineData("if order.kind == 7 { total += order.amount; }", true)]
    [InlineData("if order.kind == 7 { total += first.amount; }", true)]
    [InlineData("if order.kind == 7 && order.amount > 3 { total += 1; }", true)]
    [InlineData("if order.kind == 7 { total += point.x; }", true)]

    // These read an object that the condition has not read, which can be far away.
    [InlineData("if order.kind == 7 { total += order.owner.amount; }", false)]
    [InlineData("if order.kind == 7 { total += order.lines.count; }", false)]
    [InlineData("if order.kind == 7 { last = order.owner.amount; } else { last = order.amount; }", false)]
    [InlineData("if order.kind == 7 { total += amountOf(order.owner); }", false)]
    [InlineData("if flags[i] { total += order.amount; }", false)]
    [InlineData("if orders[i] == first { total += orders[i].amount; }", false)]
    [InlineData("if order.kind == 7 { total += values[order.amount & 7]; }", false)]
    [InlineData("if order.kind == 7 && order.lines.count > 3 { total += 1; } else { last += 1; }", false)]
    [InlineData("if order.kind == 7 && lines.count > 3 { total += 1; } else { last += 1; }", false)]
    public void ABranchThatReadsAnotherObjectKeepsItsJump(string branch, bool isFlat)
    {
        var source = $$"""
            record Point { x: Int; y: Int; }

            class Owner(start: Int) { var amount: Int = start; }

            class Order(start: Int, by: Owner) { var kind: Int = start % 8; var amount: Int = start; var owner: Owner = by; var lines: List<Int> = [1, 2, 3, start]; }

            fn amountOf(owner: Owner) -> Int { return owner.amount; }

            fn run(orders: List<Order>, flags: Array<Bool>, values: Array<Int>, first: Order) -> Int {
                var total = 0;
                var last = 0;
                for i in 0..flags.length {
                    let order = orders[i];
                    let lines = order.lines;
                    let point = Point(order.kind, i);
                    {{branch}}
                    total += last + point.y;
                }
                return total;
            }

            fn main() -> Void {
                let orders = List<Order>();
                let flags = Array<Bool>(20);
                let values = Array<Int>(20);
                for i in 0..20 { orders.append(Order(i * 5, Owner(i * 3))); flags[i] = i % 3 == 0; values[i] = i * i; }
                print(run(orders, flags, values, orders[4]));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat ? 1 : 0, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]
    [InlineData("", "if cell.kind == 7 { total += cursor.current.amount; }", true)]

    // A method or a function can put another object in the field.
    [InlineData("cursor.move(cell);", "if cell.kind == 7 { total += cursor.current.amount; }", false)]
    [InlineData("move(cursor, cell);", "if cell.kind == 7 { total += cursor.current.amount; }", false)]
    [InlineData("cursor.current = cell;", "if cell.kind == 7 { total += cursor.current.amount; }", false)]

    // So the processor guesses a field only when the loop has no calls.
    [InlineData("", "if cursor.mode == 2 { total += 1; }", false)]
    [InlineData("cursor.move(cell);", "if cursor.mode == 2 { total += 1; }", true)]
    public void ACallCanChangeTheFieldsOfAnObject(string before, string branch, bool isFlat)
    {
        var source = $$"""
            class Cell(start: Int) { var kind: Int = start % 8; var amount: Int = start; }

            class Cursor(first: Cell) {
                var current: Cell = first;
                var mode: Int = 1;
                fn move(to: Cell) -> Void { self.current = to; self.mode = to.kind; }
            }

            fn move(cursor: Cursor, to: Cell) -> Void { cursor.move(to); }

            fn run(cells: List<Cell>, cursor: Cursor) -> Int {
                var total = 0;
                for cell in cells {
                    {{before}}
                    {{branch}}
                }
                return total;
            }

            fn main() -> Void {
                let cells = List<Cell>();
                for i in 0..40 { cells.append(Cell(i * 5)); }
                print(run(cells, Cursor(cells[3])));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat ? 1 : 0, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]

    // The size decides what the next iteration reads, through an object.
    [InlineData("let b = reader.peek();", "reader.skip(size);", false)]
    [InlineData("let b = reader.peek();", "skip(reader, size);", false)]
    [InlineData("let b = bytes[reader.at % 40];", "reader.skip(size);", false)]
    [InlineData("reader.step = size; reader.move(); let b = reader.peek();", "", false)]
    [InlineData("let b = queue.pop_front().value;", "queue.push_back(size * 90);", false)]
    [InlineData("let b = self.peek();", "self.skip(size);", false)]

    // These calls only give the size to other values.
    [InlineData("let b = reader.peek();", "reader.skip(1); total = larger(size, b);", true)]
    [InlineData("let b = reader.peek();", "reader.skip(1); sizes.append(size);", true)]
    public void AResultThatComesBackThroughAnObjectKeepsItsJump(string before, string after, bool isFlat)
    {
        var source = $$"""
            class Reader(bytes: Array<Int>) {
                var at: Int = 0;
                var step: Int = 1;
                fn peek() -> Int { return bytes[self.at % 40]; }
                fn skip(size: Int) -> Void { self.at += size; }
                fn move() -> Void { self.at += self.step; }
                fn run(reader: Reader, queue: Deque<Int>, sizes: List<Int>) -> Int {
                    var total = 0;
                    var size = 1;
                    for i in 0..40 {
                        {{before}}
                        if b >= 128 { size = 2; } else { size = 1; }
                        {{after}}
                        total += size * (i + 1);
                    }
                    return total + reader.at + self.at;
                }
            }

            fn skip(reader: Reader, size: Int) -> Void { reader.skip(size); }

            fn larger(left: Int, right: Int) -> Int { return if left > right { left } else { right }; }

            fn main() -> Void {
                let bytes = Array<Int>(40);
                let queue = Deque<Int>();
                for i in 0..40 { bytes[i] = i * 91 % 256; queue.push_back(bytes[i]); }
                print(Reader(bytes).run(Reader(bytes), queue, List<Int>()));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat ? 1 : 0, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]

    // The loop around waits for the size after two iterations, and after many ones it does not matter.
    [InlineData("0..2", false)]
    [InlineData("0..4", false)]
    [InlineData("0..5", true)]
    [InlineData("0..bytes.length / 2", true)]
    public void AShortLoopIsAPartOfTheLoopAroundIt(string range, bool isFlat)
    {
        var source = $$"""
            fn run(bytes: Array<Int>) -> Int {
                var at = 0;
                var groups = 0;
                while at < bytes.length / 2 {
                    var size = 1;
                    for k in {{range}} { if bytes[at + k] >= 128 { size += 1; } }
                    at += size;
                    groups += 1;
                }
                return groups;
            }

            fn main() -> Void {
                let bytes = Array<Int>(40);
                for i in 0..40 { bytes[i] = i * 91 % 256; }
                print(run(bytes));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat, CountFlat(GeneratedProgram.Generate(source, optimize: true)) > 0);
    }

    [Theory]

    // The size changes in every iteration, and the owner is another object each time.
    [InlineData("if size > limit { total += 1; }", "", true)]
    [InlineData("", "if parts.count * x % 3 == 1 { total += owner.amount; }", false)]
    public void TheValuesOfAMatchComeFromItsSubject(string whenSize, string whenOwner, bool isFlat)
    {
        var source = $$"""
            class Owner(start: Int) { var amount: Int = start; }

            enum Part { Size(size: Int), Of(owner: Owner) }

            fn run(parts: List<Part>, limit: Int) -> Int {
                var total = 0;
                for x in 0..parts.count {
                    match parts[x] {
                        case Size(size) { {{whenSize}} }
                        case Of(owner) { {{whenOwner}} }
                    }
                }
                return total;
            }

            fn main() -> Void {
                let parts = List<Part>();
                for x in 0..20 { parts.append(Part.Size(x)); parts.append(Part.Of(Owner(x))); }
                print(run(parts, 7));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat ? 1 : 0, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]

    // The next element that the loop reads depends on the first branch through the second one, which only has literals.
    [InlineData("if d[at] >= 128 { size = 2; } else { size = 1; } if size == 1 { at += 1; } else { at += 2; }", 0)]
    [InlineData("if d[at] >= 128 { size = 2; } else { size = 1; } if size == 2 { total += 1; } if size == 1 { at += 1; } else { at += 2; }", 1)]
    [InlineData("if d[at] == d[at + 1] { size = 1; } else { size = 0; } total += size + 1; if size == 1 { at += 1; } at += 1;", 0)]

    // Each branch decides the value that the other one tests.
    [InlineData("if size == 1 { other = 200; } else { other = 100; } if d[at] < other { size = 1; } else { size = 0; } at += 1;", 0)]
    [InlineData("if other > 2 { size = 1; } else { size = 0; } if size == 1 { other = 1; } else { other = d[at]; } at += 1;", 0)]

    // The second branch depends on the first one, but nothing comes back.
    [InlineData("if d[at] >= 128 { size = 2; } else { size = 1; } if size == 1 { total += 1; } at += 1;", 2)]

    // With a call, the second branch keeps its jump, so the next iteration does not wait for the first one.
    [InlineData("if d[at] >= 128 { size = 2; } else { size = 1; } if size == 1 { show(at); at += 1; } else { at += 2; }", 1)]
    public void ABranchCanDecideWhatTheNextIterationReads(string body, int flat)
    {
        var source = $$"""
            fn show(at: Int) -> Void { print(at); }

            fn run(d: Array<Int>) -> Text {
                var at = 0;
                var size = 0;
                var other = 0;
                var total = 0;
                while at < d.length - 2 { {{body}} }
                return $"{at} {size} {other} {total}";
            }

            fn main() -> Void {
                let d = Array<Int>(40);
                for i in 0..40 { d[i] = i * i * 91 % 256; }
                print(run(d));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);

        // Some optimizations write the loop more than once.
        var copies = GeneratedProgram.Generate(source, optimize: true).Split('\n').Count(static line => line.Contains("while (", StringComparison.Ordinal));
        Assert.Equal(flat * copies, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]
    [InlineData("if bill.total > limit { total += bill.total; }")]
    [InlineData("if bill.count > limit { count += 1; }")]
    public void AFieldAndAVariableWithTheSameNameAreNotTheSame(string branch)
    {
        var source = $$"""
            class Bill(start: Int) { var total: Int = start; var count: Int = start / 2; }

            fn run(bills: List<Bill>, limit: Int) -> Text {
                var total = 0;
                var count = 0;
                for bill in bills { {{branch}} }
                return $"{total} {count}";
            }

            fn main() -> Void {
                let bills = List<Bill>();
                for i in 0..20 { bills.append(Bill(i * 7 % 13)); }
                print(run(bills, 3));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.NotEqual(0, CountFlat(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Theory]

    // It goes the same way until the top.
    [InlineData("if h[at + 1] > h[at] { at += 1; } else { at -= 1; }", false)]
    [InlineData("if h[at + 1] > h[at] { at += 1; } else if h[at - 1] > h[at] { at -= 1; }", false)]
    [InlineData("if h[at + 1] > h[at] { at += 1; }", false)]
    [InlineData("if h[at] < h[at + 1] { at = at + 2; }", false)]

    // Nobody can guess which one of two children is the largest.
    [InlineData("if h[at + 1] > h[at] { at += 1; } at = at * 2 % 30;", true)]
    [InlineData("let left = at * 2 % 30; if h[left + 1] > h[left] { at = left + 1; } else { at = left; }", true)]
    public void AWalkOverNeighboursKeepsItsJump(string step, bool isFlat)
    {
        var source = $$"""
            fn run(h: Array<Int>) -> Int {
                var at = 9;
                for i in 0..8 { {{step}} }
                return at;
            }

            fn main() -> Void {
                let h = Array<Int>(40);
                for i in 0..40 { h[i] = i * i * 91 % 256; }
                print(run(h));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat, CountFlat(GeneratedProgram.Generate(source, optimize: true)) > 0);
    }

    [Theory]

    // An index that a branch moves.
    [InlineData("while at + 2 < d.length { if d[at + 1] > d[at] { at += 1; } total += d[at]; at += 1; }", false, false)]
    [InlineData("while at + 1 < d.length && other < 50 { if d[at + 1] > d[at] { at += 1; } other += 1; }", false, false)]
    [InlineData("while at + 1 < d.length && other < e.length { if e[other] > 50 { at += 1; } total += d[at] + d[at + 1]; at += 1; other += 1; }", true, false)]
    [InlineData("while at + 3 < d.length && other < e.length { let wide = e[other]; if wide > 50 { at += 2; } total += d[at] * 2 + d[at + 1]; at += 1; other += 1; }", true, false)]

    // Any other variable.
    [InlineData("while at < d.length && at < e.length { if d[at] < e[at] { total += 1; } at += 1; }", true, true)]
    [InlineData("while at + 1 < d.length { if d[at] > d[at + 1] { total -= 3; other += 1; } at += 1; }", true, true)]
    public void ALoopThatTestedItsIndexesMovesThemOnlyWhenTheBranchRuns(string loop, bool isFlat, bool isFlatThere)
    {
        var source = $$"""
            fn run(d: Array<Int>, e: Array<Int>) -> Text {
                var at = 0;
                var other = 0;
                var total = 0;
                {{loop}}
                return $"{at} {other} {total}";
            }

            fn main() -> Void {
                let d = Array<Int>(60);
                let e = Array<Int>(60);
                for i in 0..60 { d[i] = i * i * 91 % 97; e[i] = i * 37 % 101; }
                print(run(d, e));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("ref __velaLinear", code, StringComparison.Ordinal);
        Assert.Equal(isFlat, CountFlat(code) > 0);
        Assert.Equal(isFlatThere, code.Split('\n').Any(static line => line.Contains("VelaBranchless.", StringComparison.Ordinal) && line.Contains("ref __velaLinear", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("w > 9000000000000000000L", "AnyGreater(")]
    [InlineData("w <= -9000000000000000000L", "AnyLessOrEqual(")]
    [InlineData("w != 5L", "Different(")]
    [InlineData("u == 5U", "Equal(")]
    [InlineData("r == 0.5", "Equal(")]
    [InlineData("wide[i] == 5L", "One(VelaBranchless.Equal(")]
    [InlineData("reals[i] != 0.5", "One(VelaBranchless.Different(")]
    [InlineData("!f", "(VelaBranchless.One(f) ^ 1)")]
    [InlineData("!(f == other)", "((VelaBranchless.One(f) ^ VelaBranchless.One(other) ^ 1) ^ 1)")]
    [InlineData("f == other", "(VelaBranchless.One(f) ^ VelaBranchless.One(other) ^ 1)")]
    [InlineData("f != (r > 0.6)", "(VelaBranchless.One(f) ^ VelaBranchless.One(VelaBranchless.Greater(")]
    [InlineData("ready[i] == false", "One(false) ^ 1)")]
    public void AConditionBecomesANumberWithoutTheBoolOfAComparison(string condition, string code)
    {
        // That Bool only changes a part of a register, so each iteration would wait for the one before.
        var source = $$"""
            fn run(wide: List<Long>, sizes: List<UInt>, reals: List<Double>, ready: List<Bool>, other: Bool) -> Text {
                var count = 0;
                var total = 0L;
                for i in 0..wide.count {
                    let w = wide[i];
                    let u = sizes[i];
                    let r = reals[i];
                    let f = ready[i];
                    if {{condition}} { count += 1; }
                    if {{condition}} { total += Long(i); } else { total -= 1L; }
                }
                return $"{count} {total}";
            }

            fn main() -> Void {
                let wide = [9223372036854775807L, -9223372036854775807L - 1L, 0L, 5L, 9000000000000000000L, -9000000000000000000L];
                for other in [true, false] {
                    print(run(wide, [0U, 5U, 4294967295U, 6U, 5U, 1U], [0.5, -0.0, 0.0, 1.5, 0.5, 2.0], [true, false, false, true, true, false], other));
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Contains(code, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public void ABranchInsideManyLoopsKeepsItsJump(int depth, bool isFlat)
    {
        // Each loop would read all the ones that it has inside.
        var loops = string.Concat(Enumerable.Range(0, depth).Select(static number => string.Create(CultureInfo.InvariantCulture, $"for i{number} in 0..a.count {{ ")));
        var source = $$"""
            fn run(a: List<Int>) -> Int {
                var count = 0;
                {{loops}} if a[i{{(depth - 1).ToString(CultureInfo.InvariantCulture)}}] > 1 { count += 1; } {{new string('}', depth)}}
                return count;
            }

            fn main() -> Void { print(run([1, 2])); }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat, CountFlat(GeneratedProgram.Generate(source, optimize: true)) > 0);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(60, false)]
    public void ALoopWithManyCallsInsideOthersKeepsItsJumps(int depth, bool isFlat)
    {
        // The arguments of each call include the ones of all the calls inside it.
        var value = string.Concat(Enumerable.Repeat("next(", depth)) + "x" + new string(')', depth);
        var source = $$"""
            fn next(x: Int) -> Int { return x + 1; }

            fn main() -> Void {
                var count = 0;
                var other = 0;
                let cells = [1, 2, 3];
                for x in cells {
                    other = {{value}};
                    if cells[x - 1] > 1 { count += 1; }
                }
                print($"{count} {other}");
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat, CountFlat(GeneratedProgram.Generate(source, optimize: true)) > 0);
    }

    [Fact]
    public void TheSearchOfALongLoopStops()
    {
        // Each condition depends on all the variables before it, so following them every time would take quadratic time.
        const int variables = 600;
        var source = new StringBuilder("fn main() -> Void {\n    var count = 0;\n    for x in [1, 2, 3] {\n        let v0 = x;\n");
        for (var index = 1; index <= variables; index++)
        {
            source.Append(CultureInfo.InvariantCulture, $"        let v{index} = v{index - 1} ^ x;\n        if v{index} > 1 {{ count += 1; }}\n");
        }

        source.Append("    }\n    print(count);\n}\n");
        _ = GeneratedProgram.RunBothWays(source.ToString());
        Assert.InRange(CountFlat(GeneratedProgram.Generate(source.ToString(), optimize: true)), 50, 256);
    }

    [Fact]
    public void ElementsThatTheConditionDidNotReadKeepTheirFailure()
    {
        const string source = """
            fn run(a: List<Int>, use: Bool, at: Int) -> Text {
                var total = 0;
                try {
                    for x in a {
                        if use && a[at + x] > 0 { total += 1; }
                        if !(use && a[at + x] > 0) { total += 2; } else { total += a[at + x]; }
                    }
                } catch VelaRuntimeException error {
                    return $"{total} {error.message}";
                }
                return $"{total}";
            }

            fn main() -> Void {
                print(run([1, 0, 2], false, 5));
                print(run([1, 0, 2], true, 0));
                print(run([1, 0, 2], true, 1));
            }
            """;
        var lines = GeneratedProgram.RunBothWays(source).Split(Environment.NewLine);
        Assert.Equal("6", lines[0]);
        Assert.Contains("program.vela:5:", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void AnElementThatTheConditionRemovesIsNotReadAgain()
    {
        const string source = """
            fn shrink(items: List<Int>) -> Int { return items.remove_at(items.count - 1); }

            fn main() -> Void {
                let items = [9, 8, 7, 6, 5];
                var total = 0;
                for i in 0..5 {
                    if items.count > i && items[i] < shrink(items) { total += items[i]; }
                }
                print($"{total} {items.count}");
            }
            """;
        Assert.Equal("0 2", GeneratedProgram.RunBothWays(source).Trim());
    }

    [Fact]
    public void ADivisionThatNeedsTheConditionDoesNotRunWithoutIt()
    {
        // The small function takes the place of its call, so the division is in the branch.
        const string source = """
            fn ratio(x: Int, y: Int) -> Int { return x / y; }

            fn main() -> Void {
                let a = [3, 0, 5, 0];
                var total = 0;
                for x in a {
                    if x > 0 { total += ratio(60, x); }
                }
                print(total);
            }
            """;
        Assert.Equal("32", GeneratedProgram.RunBothWays(source).Trim());
    }

    [Fact]
    public void AVariableOutsideTheLimitOfItsGuardKeepsItsRange()
    {
        // The guard limits the variable only inside its branch, so the sum after it still needs its check.
        const string source = """
            fn run(a: List<Int>, start: Int) -> Text {
                var count = start;
                var last = 0;
                try {
                    for x in a {
                        if count < 10 && x > 3 { count += 1; }
                        last = count + 2147483630;
                    }
                } catch VelaRuntimeException error {
                    return error.message;
                }
                return $"{count} {last}";
            }

            fn main() -> Void {
                print(run([1, 5, 9], 0));
                print(run([1, 5, 9], 100));
            }
            """;
        var lines = GeneratedProgram.RunBothWays(source).Split(Environment.NewLine);
        Assert.Equal("2 2147483632", lines[0]);
        Assert.Contains("program.vela:7:", lines[1], StringComparison.Ordinal);
        Assert.InRange(CountFlat(GeneratedProgram.Generate(source, optimize: true)), 1, 2);
    }

    [Fact]
    public void AConditionRunsOnceAndBeforeTheSum()
    {
        const string source = """
            fn take(items: List<Int>) -> Bool {
                items.append(items.count);
                return items.count % 3 == 0;
            }

            fn main() -> Void {
                let items = [4, 5];
                var total = 0;
                for _i in 0..10 {
                    if take(items) { total += items.count; }
                }
                print($"{total} {items.count}");
            }
            """;
        Assert.Equal("30 12", GeneratedProgram.RunBothWays(source).Trim());
    }

    [Fact]
    public void GenericValuesCompareWithoutAThreeWayResult()
    {
        const string source = """
            fn largest<T: Comparable>(items: List<T>) -> Int {
                var best = 0;
                var rises = 0;
                for i in 1..items.count {
                    if items[i] > items[best] { best = i; }
                    if items[i] >= items[i - 1] { rises += 1; }
                }
                return best * 100 + rises;
            }

            fn main() -> Void {
                print(largest<Int>([3, -2147483647, 9, 9, 2]));
                print(largest<Long>([3L, 9223372036854775807L, -9223372036854775807L]));
                print(largest<Double>([0.0, -0.0, 2.5, 2.5]));
                print(largest<Text>(["b", "a", "c", ""]));
            }
            """;
        Assert.Equal(["202", "101", "203", "201"], GeneratedProgram.RunBothWays(source).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("VelaCompare.Greater(", generated, StringComparison.Ordinal);
        Assert.Contains("VelaBranchless.GreaterOrEqualOf(", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaCompare.Compare(", generated, StringComparison.Ordinal);
    }

    /// <summary>Counts the branches that became arithmetic. Each one has one number, whose name is optional.</summary>
    private static int CountFlat(string generated) =>
        generated.Split('\n').Count(static line => line.Contains("long __velaMask", StringComparison.Ordinal)
            || (!line.Contains("__velaMask", StringComparison.Ordinal) && (line.Contains("VelaBranchless.One(", StringComparison.Ordinal) || line.Contains("VelaBranchless.All(", StringComparison.Ordinal))));

    private static string Loop(string branch) => $$"""
        fn next(a: Array<Int>) -> Int { a[0] += 1; return a[0]; }

        fn twice(x: Int) -> Int { return x * 2; }

        fn isSmall(x: Int) -> Bool {
            if x < 2 { return false; }
            for i in 2..x { if x % i == 0 { return false; } }
            return true;
        }

        fn run(a: Array<Int>, flags: Array<Bool>, k: Int) -> Text {
            var total = 0;
            var other = 0;
            var big = 27L;
            var real = 0.5;
            for i in 0..a.length {
                let x = a[i];
                {{branch}}
            }
            return $"{total} {other} {big} {real}";
        }

        fn main() -> Void {
            for k in 0..6 {
                let a = Array<Int>(20);
                let flags = Array<Bool>(20);
                for i in 0..20 { a[i] = (i * 7 + k * 5) % 11; flags[i] = a[i] % 3 == 0; }
                print(run(a, flags, k));
            }
        }
        """;
}
