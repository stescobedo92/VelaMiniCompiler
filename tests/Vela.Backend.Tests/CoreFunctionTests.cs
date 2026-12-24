using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>The everyday functions on text, numbers and collections, in programs that run.</summary>
public sealed class CoreFunctionTests
{
    private const string Modules = """
        include vela.core.text as text;
        include vela.core.math as math;
        include vela.core.date as date; include vela.core.time as time;

        """;

    // What a failure of the program prints, with its place.
    private const string Helpers = """

        fn fails(action: Fn<(), Void>) -> Void {
            try { action(); print("no failure"); }
            catch VelaRuntimeException error { print(error.message); }
        }
        """;

    [Fact]
    public void TextFunctions() => Check("""
        fn show(parts: List<Text>) -> Text { return $"{parts.count}[{text.join(parts, "|")}]"; }

        fn main() -> Void {
            print(show(text.split("a,b,,c", ",")) + show(text.split("", ",")) + show(text.lines("one\r\ntwo\n")));
            print(text.index_of("banana", "an").value + text.last_index_of("banana", "an").value);
            print(text.index_of("banana", "A").has_value);
            print("[" + text.pad_left("7", 3) + "|" + text.pad_left("7", 3, "0") + "|" + text.pad_right("7", 3) + "|" + text.pad_right("7", 3, ".") + "]");
            print("[" + text.trim_start(" a ") + "|" + text.trim_end(" a ") + "|" + text.repeat("ab", 3) + "|" + text.replace("a.b", ".", "::") + "]");
            print(text.from_decimal(1.50m) + " " + text.from_decimal(text.try_parse_decimal("2.5").value_or(0m)) + " " + text.format_decimal(2.345m, 2) + " " + text.format_double(-0.001, 2));
            print(text.try_parse_decimal("two").has_value);
        }
        """, """
        4[a|b||c]1[]2[one|two]
        4
        False
        [  7|007|7  |7..]
        [a | a|ababab|a::b]
        1.50 2.5 2.35 0.00
        False
        """);

    [Fact]
    public void ALoopReadsTheCodesOfAText()
    {
        const string source = Modules + """
            fn digits(value: Text) -> Int {
                var total = 0;
                for index in 0..text.length(value) {
                    let code = text.code_at(value, index);
                    if code >= 48 && code <= 57 { total = total * 10 + (code - 48); }
                }
                return total;
            }

            fn main() -> Void { print(digits("a1b2c3")); }
            """;

        Assert.StartsWith("123", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);

        // The optimizer knows the values of a code, so the subtraction needs no check.
        Assert.Contains("(code - 48)", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void ABuilderCreatesALongText() => Check("""
        class Report(output: TextBuilder) {
            fn row(name: Text, count: Int) -> Void {
                output.append(name);
                output.append_char(61);
                output.append_int(count);
                output.append_line(";");
            }
        }

        fn main() -> Void {
            let output: TextBuilder = text.builder();
            let report = Report(output);
            report.row("a", 1);
            report.row("b", -2);
            print(output.to_text());
            print(output.length);
            output.clear();
            print(output.length);
        }
        """, """
        a=1;
        b=-2;

        11
        0
        """);

    [Fact]
    public void NumberFunctions() => Check("""
        fn main() -> Void {
            print($"{math.round(2.5)} {math.round(-2.5)} {math.round_even(2.5)} {math.round(2.345m, 2)} {math.round_even(2.345m, 2)} {math.round(1.25f, 1)}");
            print($"{math.floor(-1.5)} {math.ceil(-1.5)} {math.truncate(-1.5)} {math.floor(1.5m)} {math.ceil(1.5f)}");
            print($"{math.log2(8)} {math.log10(1000)} {math.log(1.0)} {math.exp(0)} {math.sin(0.0)} {math.cos(0.0)} {math.tan(0.0)}");
            print($"{math.asin(0.0)} {math.acos(1.0)} {math.atan(0.0)} {math.atan2(0.0, 1.0)} {math.round(math.pi(), 4)}");
            let price: Decimal = math.round(10.005m, 2);
            let part: Float = math.floor(2.5f);
            print($"{price} {part}");
        }
        """, """
        3 -3 2 2.35 2.34 1.3
        -2 -1 -1 1 2
        3 3 0 1 0 1 0
        0 0 0 0 3.1416
        10.01 2
        """);

    [Fact]
    public void SortsOfAList() => Check("""
        enum Level { Low, High }

        record Order {
            customer: Text;
            amount: Int;
            day: Date;
            level: Level;
        }

        fn amount_of(order: Order) -> Int { return order.amount; }

        fn show(orders: List<Order>) -> Text { return text.join(orders.map(fn(order: Order) -> Text { return order.customer; }), " "); }

        fn main() -> Void {
            let first = date.parse("2026-01-01").value;
            let later = date.parse("2026-02-01").value;
            let orders = [Order("eva", 3, later, Level.High), Order("ana", 1, later, Level.Low), Order("leo", 3, first, Level.High), Order("Zoe", 2, first, Level.Low)];
            orders.sort_by(amount_of); print(show(orders));
            orders.sort_by(fn(order: Order) -> Text { return order.customer; }); print(show(orders));
            orders.sort_by(fn(order: Order) -> Date { return order.day; }); print(show(orders));
            orders.sort_by(fn(order: Order) -> Level { return order.level; }); print(show(orders));
            orders.sort_with(fn(left: Order, right: Order) -> Int { return right.amount - left.amount; }); print(show(orders));

            let levels = [Level.High, Level.Low]; levels.sort(); print(levels.first().value);
            let flags = [true, false]; flags.sort(); print(flags.first().value);
            let days = [later, first]; days.sort(); print(date.to_text(days.first().value));
            let moments = [time.parse("2026-02-01T10:00:00Z").value, time.parse("2026-02-01T10:00:00+01:00").value]; moments.sort(); print(moments.first().value);
            let words = ["b", "C", "a"]; words.sort(); print(text.join(words, ""));
            let numbers = [2.5, -1.0, 2.0]; numbers.sort(); print(numbers.first().value);
        }
        """, """
        ana Zoe eva leo
        Zoe ana eva leo
        Zoe leo ana eva
        Zoe ana leo eva
        leo eva Zoe ana
        Low
        False
        2026-01-01
        2026-02-01T09:00:00Z
        Cab
        -1
        """);

    [Fact]
    public void SearchesAndTransformationsOfAList() => Check("""
        fn main() -> Void {
            let numbers = [5, 3, 8, 3];
            print($"{numbers.contains(8)} {numbers.index_of(3).value} {numbers.index_of(9).has_value} {numbers.is_empty}");
            print($"{numbers.first().value} {numbers.last().value} {numbers.sum()} {numbers.slice(1, 2).sum()}");
            print($"{numbers.any(fn(value: Int) -> Bool { return value > 7; })} {numbers.all(fn(value: Int) -> Bool { return value > 7; })}");
            print(numbers.filter(fn(value: Int) -> Bool { return value != 3; }).map(fn(value: Int) -> Double { return Double(value) / 2.0; }).sum());
            numbers.sort();
            print($"{numbers.binary_search(3).value} {numbers.binary_search(4).has_value}");
            numbers.reverse();
            numbers.append_all([1, 2]);
            print($"{numbers.first().value} {numbers.count}");

            let names: List<Text> = [];
            let slots = Array<Text>(2);
            slots.fill("x");
            names.append_all(slots);
            print($"{names.count} {names.is_empty} {List<Int>().is_empty} {List<Int>().first().has_value} {List<Int>().sum()}");
        }
        """, """
        True 1 False False
        5 3 19 11
        True False
        6.5
        0 False
        8 6
        2 False True False 0
        """);

    [Fact]
    public void ArraysMapsAndSets() => Check("""
        fn main() -> Void {
            let slots = Array<Int>(4);
            slots.fill(7);
            slots[2] = 1;
            let copy = slots.copy();
            slots.sort();
            slots.reverse();
            print($"{slots[0]} {slots[3]} {copy[2]} {slots.contains(1)} {slots.index_of(1).value}");

            let hash = HashMap<Text, Int>(); hash.set("b", 2); hash.set("a", 1);
            let sorted = SortedMap<Date, Int>(); sorted.set(date.parse("2026-01-02").value, 2); sorted.set(date.parse("2026-01-01").value, 1);
            let ordered = OrderedMap<Text, Int>(); ordered.set("z", 1); ordered.set("a", 2);
            let keys = hash.keys(); keys.sort();
            print($"{text.join(keys, "")} {hash.values().sum()} {hash.get_or("a", 9)} {hash.get_or("c", 9)}");
            print($"{date.to_text(sorted.keys().first().value)} {sorted.values().first().value} {sorted.get_or(date.parse("2020-01-01").value, 9)}");
            print($"{text.join(ordered.keys(), "")} {ordered.values().last().value} {ordered.get_or("a", 9)} {ordered.is_empty}");

            let left = HashSet<Int>(); left.add(1); left.add(2);
            let right = HashSet<Int>(); right.add(2); right.add(3);
            print($"{left.union(right).count} {left.intersect(right).contains(2)} {left.except(right).contains(1)} {left.count}");
        }
        """, """
        7 1 1 True 3
        ab 3 1 9
        2026-01-01 1 9
        za 2 2 False
        3 True True 2
        """);

    [Fact]
    public void AnotherValueForWhatIsMissing() => Check("""
        fn half(value: Int) -> Result<Int, Text> {
            if value % 2 == 0 { return ok<Int, Text>(value / 2); }
            return err<Int, Text>("odd");
        }

        async fn later(value: Int?) -> Int? { return value; }

        async fn main() -> Void {
            print($"{half(4).is_ok} {half(3).is_ok} {half(4).value_or(0)} {half(3).value_or(-1)}");
            print($"{text.index_of("abc", "c").value_or(-1)} {text.index_of("abc", "z").value_or(-1)}");
            print((await later(none<Int>())).value_or(5));
            try { print([1][3]); }
            catch VelaRuntimeException error { print(error.source_location.value_or("nowhere") != "nowhere" && error.source_location.has_value); }
        }
        """, """
        True False 2 -1
        2 -1
        5
        True
        """);

    [Fact]
    public void GenericFunctionsUseTheOrderAndTheNumbersOfTheirType() => Check("""
        enum Level { Low, High }
        fn largest<T: Comparable>(items: List<T>) -> T? {
            let sorted = items.copy();
            sorted.sort();
            return sorted.last();
        }
        fn total<T: Numeric>(items: List<T>) -> T { return items.sum(); }
        fn position<T: Equatable>(items: List<T>, item: T) -> Int { return items.index_of(item).value_or(-1); }

        fn main() -> Void {
            print($"{largest([3, 9, 4]).value} {largest(["b", "a"]).value} {largest([Level.High, Level.Low]).value} {date.to_text(largest([date.parse("2026-01-01").value]).value)}");
            print($"{total([1, 2, 3])} {total([1.5, 2.5])} {total([1.5m, 2.25m])}");
            print(position(["a", "b"], "b"));
        }
        """, """
        9 b High 2026-01-01
        6 4 3.75
        1
        """);

    [Fact]
    public void ADeclaredTypeKeepsItsMembersWhenABuiltInTypeHasItsName() => Assert.Equal("ab 7 3 5 1", GeneratedProgram.RunBothWays("""
        record Date { day: Int; }
        class TextBuilder(prefix: Text) {
            length: Int = 7;
            fn append(value: Text) -> Text { return prefix + value; }
        }
        class Result(value: Int) {
            is_ok: Int = 5;
            fn value_or(other: Int) -> Int { return value + other; }
        }

        fn main() -> Void {
            let builder = TextBuilder("a");
            let result = Result(1);
            print($"{builder.append("b")} {builder.length} {result.value_or(2)} {result.is_ok} {[Date(3), Date(4)].index_of(Date(4)).value}");
        }
        """).TrimEnd());

    [Theory]
    [InlineData("print(text.split(\"a\", \"\").count);", "The separator cannot be empty.")]
    [InlineData("print(text.replace(\"a\", \"\", \"b\"));", "The text to replace cannot be empty.")]
    [InlineData("print(text.repeat(\"a\", -1));", "A text cannot be repeated -1 times.")]
    [InlineData("print(text.pad_left(\"a\", 5, \"ab\"));", "The text that fills must be one character, but it has 2.")]
    [InlineData("print(text.code_at(\"a\", 1));", "Index 1 is outside the valid range [0, 0] for length 1.")]
    [InlineData("print(text.format_double(1.0, 16));", "The number of decimals must be between 0 and 15, but it is 16.")]
    [InlineData("print(math.round(1.0m, 29));", "The number of decimals must be between 0 and 28, but it is 29.")]
    [InlineData("print(math.log(0.0));", "Invalid arithmetic operation 'logarithm of zero or a negative value'.")]
    [InlineData("print(math.exp(1000.0));", "Arithmetic overflow during 'Double exponential'.")]
    [InlineData("print([1, 2, 3].slice(1, 3).count);", "Index 3 is outside the valid range [0, 2] for length 3.")]
    [InlineData("print([1, 2, 3].slice(0, -1).count);", "Index -1 is outside the valid range [0, 2] for length 3.")]
    [InlineData("print([2147483647, 1].sum());", "Arithmetic overflow during 'sum'.")]
    [InlineData("print([1.0e308, 1.0e308].sum());", "Arithmetic overflow during 'sum'.")]
    [InlineData("Array<Text>(2).sort();", "Cannot dereference a null value.")]
    public void AFailureSaysWhereItIs(string statement, string message)
    {
        // The statement is alone in line 6, and what fails starts in one of its columns.
        var output = GeneratedProgram.RunBothWays($"{Modules}fn main() -> Void {{\n    fails(fn() -> Void {{\n{statement}\n    }});\n}}{Helpers}");
        Assert.Matches($@"^{System.Text.RegularExpressions.Regex.Escape(message)} \(program\.vela:6:\d+\)\r?\n$", output);
    }

    [Theory]
    [InlineData("map", "list.map(fn(value: Int) -> Int { list.clear(); return value; });")]
    [InlineData("filter", "list.filter(fn(value: Int) -> Bool { list.append(1); return true; });")]
    [InlineData("any", "list.any(fn(value: Int) -> Bool { list.reverse(); return false; });")]
    [InlineData("all", "list.all(fn(value: Int) -> Bool { list[0] = 9; return true; });")]
    [InlineData("sort_by", "list.sort_by(fn(value: Int) -> Int { list.sort(); return value; });")]
    [InlineData("sort_with", "list.sort_with(fn(left: Int, right: Int) -> Int { list.pop(); return left - right; });")]
    public void AFunctionThatChangesItsListFails(string operation, string statement) =>
        Assert.StartsWith($"The list changed while '{operation}' was reading it. (program.vela:", GeneratedProgram.RunBothWays(
            $"{Modules}fn main() -> Void {{ let list = [3, 1, 2]; fails(fn() -> Void {{ {statement} }}); }}{Helpers}"), StringComparison.Ordinal);

    [Fact]
    public void AFailureInsideAFunctionReachesTheCallerAndKeepsTheOrder() => Check("""
        fn main() -> Void {
            let values = [3, 1, 2];
            fails(fn() -> Void { values.sort_by(fn(value: Int) -> Int { return 10 / (value - 2); }); });
            print($"{values[0]}{values[1]}{values[2]}");
        }
        """ + Helpers, """
        Invalid arithmetic operation 'Int division by zero'. (program.vela:6:75)
        312
        """);

    [Theory]
    [InlineData("orders.sort();", "VEL3006", "Type 'Order' does not have a defined ordering.")]
    [InlineData("[(1, 2)].sort();", "VEL3006", "Type 'Tuple<Int, Int>' does not have a defined ordering.")]
    [InlineData("[Shape.Point].sort();", "VEL3006", "Type 'Shape' does not have a defined ordering.")]
    [InlineData("[[1]].sort();", "VEL3006", "Type 'List<Int>' does not have a defined ordering.")]
    [InlineData("Array<Order>(1).sort();", "VEL3006", "Type 'Order' does not have a defined ordering.")]
    [InlineData("print(orders.binary_search(orders[0]).has_value);", "VEL3006", "Type 'Order' does not have a defined ordering.")]
    [InlineData("orders.sort_by(itself);", "VEL3006", "Type 'Order' does not have a defined ordering.")]
    [InlineData("print(SortedMap<Order, Int>().count);", "VEL3006", "Type 'Order' does not have a defined ordering.")]
    [InlineData("print([\"a\"].sum());", "VEL3006", "The elements of type 'Text' cannot be added.")]
    [InlineData("orders.sort_by(show);", "VEL3002", "Method 'sort_by' expects a function that takes Order and returns a value, but received Fn<Order, Unit>.")]
    [InlineData("orders.map(show);", "VEL3002", "Method 'map' expects a function that takes Order and returns a value, but received Fn<Order, Unit>.")]
    [InlineData("orders.map(3);", "VEL3002", "Method 'map' expects a function that takes Order and returns a value, but received Int.")]
    [InlineData("orders.filter(itself);", "VEL3002", "Type mismatch: expected Fn<Order, Bool>, found Fn<Order, Order>.")]
    [InlineData("[1].sort(2);", "VEL3006", "Method 'sort' expects 0 argument(s), but received 1.")]
    [InlineData("print([1].slice(count: 1, start: 0).count);", "VEL3023", "Method 'slice' does not expose named arguments.")]
    [InlineData("print([1].is_empty());", "VEL3009", "Type 'List<Int>' does not contain method 'is_empty'.")]
    [InlineData("print(math.round(3));", "VEL3002", "Core function 'math.round' expects a Double, a Float or a Decimal, but received Int.")]
    [InlineData("print(math.floor(1.5, 2));", "VEL3006", "Core function 'math.floor' expects 1 argument(s), but received 2.")]
    [InlineData("print(text.repeat(\"a\", \"b\"));", "VEL3002", "Type mismatch: expected Int, found Text.")]
    [InlineData("text.builder().append(3);", "VEL3002", "Type mismatch: expected Text, found Int.")]
    public void AWrongUseIsAnErrorOfTheCompiler(string statement, string code, string message)
    {
        var compilation = Compile($$"""
            {{Modules}}
            record Order { customer: Text; }
            enum Shape { Circle(radius: Double), Point }
            fn itself(order: Order) -> Order { return order; }
            fn show(order: Order) -> Void { print(order.customer); }
            fn main() -> Void { let orders = [Order("ana")]; {{statement}} print(orders.count); }
            """);

        // Only one message, because a second one would be noise caused by the first.
        var error = Assert.Single(compilation.Diagnostics, static diagnostic => !diagnostic.Code.StartsWith("VELW", StringComparison.Ordinal));
        Assert.Equal((code, message), (error.Code, error.Message));
    }

    [Theory]
    [InlineData("fn use<T>(items: List<T>) -> Void { items.sort(); }", "Declare the type parameter as 'T: Comparable'.")]
    [InlineData("fn use<T: Comparable>(items: List<T>) -> T { return items.sum(); }", "Declare the type parameter as 'T: Numeric'.")]
    public void AGenericFunctionNeedsAConstraint(string function, string help)
    {
        var error = Assert.Single(Compile(function + " fn main() -> Void { print(1); }").Diagnostics, static diagnostic => diagnostic.Code == "VEL3006");
        Assert.Equal(help, error.Help);
    }

    [Fact]
    public void AListOfNumbersIsSortedWithoutAComparer()
    {
        var generated = GeneratedProgram.Generate("fn main() -> Void { let numbers = [2, 1]; numbers.sort(); print(numbers[0]); }", optimize: true);
        Assert.Contains("numbers.Sort();", generated, StringComparison.Ordinal);
    }

    private static void Check(string program, string expected) =>
        Assert.Equal(expected.ReplaceLineEndings("\n"), GeneratedProgram.RunBothWays(Modules + program).ReplaceLineEndings("\n").TrimEnd('\n'));

    private static VelaCompilation Compile(string source) => VelaCompiler.Compile(new SourceText(source, "program.vela"));
}
