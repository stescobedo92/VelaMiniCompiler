using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Functions that receive functions, which the compiler writes for each function that they receive.</summary>
public sealed class FunctionValueTests
{
    private const string Helpers = """
        include vela.core.text as text;

        struct Point { var x: Int; }

        class Counter(start: Int) {
            var total: Int = start;
            step: Int = 2;

            fn add_all(values: List<Int>) -> Int {
                each(values, fn(value: Int) -> Void { self.total += value * self.step; });
                return self.total;
            }

            fn scaled(values: List<Int>, factor: Int) -> Int {
                return fold(values, 0, fn(sum: Int, value: Int) -> Int { return sum + value * factor; });
            }
        }

        class Node(value: Int) {
            number: Int = value;
            var left: Node? = nil;
            var right: Node? = nil;
        }

        fn each(values: List<Int>, work: Fn<(Int), Void>) -> Void {
            for value in values { work(value); }
        }

        fn fold<T, R>(values: List<T>, start: R, step: Fn<(R, T), R>) -> R {
            var result = start;
            for value in values { result = step(result, value); }
            return result;
        }

        fn walk(node: Node?, visit: Fn<(Int), Void>) -> Void {
            if node.has_value {
                walk(node.value.left, visit);
                visit(node.value.number);
                walk(node.value.right, visit);
            }
        }

        fn repeat(times: Int, work: Fn<(), Int>) -> Int {
            var sum = 0;
            for turn in 0..times { sum += work(); }
            return sum;
        }

        fn sum_by(values: List<Int>, value_of: Fn<(Int), Int>, weight_of: Fn<(Int), Int>) -> Int {
            return fold(values.map(value_of), 0, fn(sum: Int, value: Int) -> Int { return sum + value; }) + repeat(2, fn() -> Int { return weight_of(3); });
        }

        fn twice(value: Int) -> Int { return value * 2; }

        fn keep(work: Fn<(Int), Int>) -> Fn<(Int), Int> {
            for turn in 0..2 { print(work(turn)); }
            return work;
        }

        fn numbers() -> List<Int> { return [5, 3, 8, 1]; }


        """;

    [Theory]
    [InlineData("a parameter and a let", """
        let factor = 3;
        print(fold(numbers(), 0, fn(sum: Int, value: Int) -> Int { return sum + value * factor; }));
        """)]
    [InlineData("a variable that changes", """
        var total = 0;
        each(numbers(), fn(value: Int) -> Void { total += value; });
        total += 100;
        each(numbers(), fn(value: Int) -> Void { total += value; });
        print(total);
        """)]
    [InlineData("a variable that changes between calls", """
        var factor = 1;
        let scale = fn(value: Int) -> Int { return value * factor; };
        factor = 10;
        print(numbers().map(scale).sum());
        print(numbers().map(fn(value: Int) -> Int { return value * factor; }).sum());
        """)]
    [InlineData("the elements of an array", """
        let table = Array<Int>(9);
        for index in 0..9 { table[index] = index * index; }
        print(numbers().map(fn(value: Int) -> Int { return table[value] + table.length; }).sum());
        each(numbers(), fn(value: Int) -> Void { table[value] = 0; });
        print(table[5] + table[4]);
        """)]
    [InlineData("a loop variable", """
        for turn in 0..3 {
            for name in ["a", "bc"] {
                print(repeat(2, fn() -> Int { return turn * text.length(name); }));
            }
        }
        """)]
    [InlineData("a function inside another", """
        let factor = 2;
        let result = numbers().map(fn(value: Int) -> Int {
            let base = value + factor;
            return numbers().map(fn(other: Int) -> Int { return other * base + factor; }).sum();
        });
        for item in result { print(item); }
        """)]
    [InlineData("a delegate inside a struct", """
        let factor = 2;
        print(repeat(3, fn() -> Int {
            var calls = 0;
            let count = fn(value: Int) -> Void { calls += value * factor; };
            each(numbers(), count);
            return calls;
        }));
        """)]
    [InlineData("a struct value", """
        var point = Point(1);
        point.x = 4;
        let copy = point;
        print(repeat(2, fn() -> Int { return copy.x; }));
        """)]
    [InlineData("the object of a method", """
        let counter = Counter(10);
        print(counter.add_all(numbers()));
        print(counter.scaled(numbers(), 3));
        """)]
    [InlineData("a function that calls itself", """
        let root = Node(5);
        root.left = some<Node>(Node(2));
        root.right = some<Node>(Node(9));
        let found = List<Int>();
        walk(some<Node>(root), fn(value: Int) -> Void { found.append(value); });
        for item in found { print(item); }
        var sum = 0;
        walk(some<Node>(root), fn(value: Int) -> Void { sum += value; });
        print(sum);
        """)]
    [InlineData("functions with a name", """
        print(numbers().map(twice).sum());
        print(sum_by(numbers(), twice, twice));
        print(sum_by(numbers(), twice, fn(value: Int) -> Int { return value + 1; }));
        print(sum_by(value_of: twice, weight_of: twice, values: numbers()));
        """)]
    [InlineData("a function as a value", """
        let apply = each;
        apply(numbers(), fn(value: Int) -> Void { print(value); });
        let work = keep(twice);
        print(work(21));
        print(keep(fn(value: Int) -> Int { return value - 1; })(8));
        let words: Fn<(List<Int>, Fn<(Int), Void>), Void> = each;
        words([1], fn(value: Int) -> Void { print(value); });
        """)]
    [InlineData("texts and types of the program", """
        let words = ["delta", "alpha", "charlie", "bravo"];
        words.sort_by(fn(word: Text) -> Int { return text.length(word); });
        for word in words { print(word); }
        words.sort_with(fn(a: Text, b: Text) -> Int { return text.length(b) - text.length(a); });
        print(words.map(fn(word: Text) -> Text { return $"<{word}>"; })[0]);
        print(words.any(fn(word: Text) -> Bool { return word == "alpha"; }));
        print(words.all(fn(word: Text) -> Bool { return text.length(word) > 5; }));
        print(words.filter(fn(word: Text) -> Bool { return text.length(word) == 5; }).count);
        print(numbers().map(fn(value: Int) -> Node { return Node(value); })[2].number);
        """)]
    [InlineData("failures", """
        let limit = 2147483647;
        try { print(numbers().map(fn(value: Int) -> Int { return value + limit; }).sum()); } catch VelaRuntimeException error { print(error.message); }
        try { print(fold(numbers(), 1, fn(sum: Int, value: Int) -> Int { return sum / (value - 3); })); } catch VelaRuntimeException error { print(error.message); }
        let list = numbers();
        try { print(list.map(fn(value: Int) -> Int { list.append(value); return value; }).count); } catch VelaConcurrencyException error { print(error.message); }
        try { print(list.filter(fn(value: Int) -> Bool { list.clear(); return true; }).count); } catch VelaConcurrencyException error { print(error.message); }
        """)]
    [InlineData("a function that tries", """
        let checked = numbers().map(fn(value: Int) -> Int {
            try { return 10 / (value - 1); } catch VelaRuntimeException error { return -1; } finally { print(value); }
        });
        print(checked.sum());
        """)]
    public void AFunctionGivesTheSameResultAsAStructAndAsADelegate(string name, string statements)
    {
        var output = GeneratedProgram.RunBothWays($"{Helpers}fn main() -> Void {{\n{statements}\n}}\n");
        Assert.False(string.IsNullOrWhiteSpace(output), name);
    }

    [Theory]
    [InlineData("numbers().map(fn(value: Int) -> Int { return value * factor; }).sum()", true)]
    [InlineData("numbers().map(twice).sum()", true)]
    [InlineData("fold(numbers(), 0, fn(sum: Int, value: Int) -> Int { return sum + value * factor; })", true)]
    [InlineData("numbers().map(fn(value: Int) -> Int { return value * changing; }).sum()", false)]
    [InlineData("keep(fn(value: Int) -> Int { return value * factor; })(1)", false)]
    [InlineData("fold(numbers(), 0, fold_step)", false)]
    public void OnlyAFunctionThatSharesNoVariableIsAStruct(string expression, bool isStruct)
    {
        var generated = GeneratedProgram.Generate($$"""
            {{Helpers}}fn main() -> Void {
                let factor = 3;
                var changing = 4;
                changing += 1;
                let fold_step = fn(sum: Int, value: Int) -> Int { return sum - value; };
                print({{expression}});
            }
            """, optimize: true);
        Assert.Equal(isStruct, generated.Contains("struct __velaFunction_main_", StringComparison.Ordinal));
    }

    /// <summary>The struct has members with these names. A method that calls itself would never end.</summary>
    [Fact]
    public void AFunctionValueCallsTheFunctionOfTheProgramAndNotAMemberOfItsStruct() => Assert.Equal("12 12 True 12 9 3 1 9 9", GeneratedProgram.RunBothWays("""
        fn Invoke(value: Int) -> Int { var sum = 0; for i in 0..2 { sum += value; } return sum; }
        fn InvokeBoth(value: Long) -> Long { return value * 2L; }
        fn ReadKey(value: Int) -> Int { return value + 1; }
        fn Count(value: Int) -> Int { return 0 - value; }
        fn IsSmall(value: Int) -> Int { return value + 1; }
        fn argument0(value: Int) -> Int { return value + 1; }
        fn apply(change: Fn<(Int), Int>, value: Int) -> Int { return change(value); }
        fn main() -> Void {
            let items = [1, 2, 3];
            print(items.map(fn(item: Int) -> Int { return Invoke(item); }).sum());
            print(items.map(Invoke).sum());
            print(items.any(fn(item: Int) -> Bool { return Invoke(item) > 5; }));
            print(items.map(fn(item: Int) -> Long { return InvokeBoth(Long(item)); }).sum());
            print(items.map(fn(item: Int) -> Int { return ReadKey(item); }).sum());
            items.sort_by(fn(item: Int) -> Int { return Count(item); });
            print(items[0]);
            items.sort_by(fn(item: Int) -> Int { return ReadKey(item); });
            print(items[0]);
            print(items.map(fn(item: Int) -> Long { return Long(apply(IsSmall, item) % 100); }).sum());
            print(items.map(argument0).sum());
        }
        """).ReplaceLineEndings(" ").Trim());

    /// <summary>The value of a constant is written in its place, so the struct has nothing to keep.</summary>
    [Fact]
    public void AFunctionValueReadsTheConstantsOfItsFunction() => Assert.Equal("2 18 True", GeneratedProgram.RunBothWays("""
        fn main() -> Void {
            const ON: Bool = true;
            const OFF: Bool = false;
            const FACTOR: Int = 3;
            let items = [1, 2, 3];
            print(items.filter(fn(item: Int) -> Bool { return (item > 1) == ON; }).count);
            print(items.map(fn(item: Int) -> Int { return item * FACTOR; }).sum());
            print(items.any(fn(item: Int) -> Bool { return (item > 5) == OFF; }));
        }
        """).ReplaceLineEndings(" ").Trim());

    [Fact]
    public void AFunctionWithoutTheOptimizerUsesDelegates()
    {
        var generated = GeneratedProgram.Generate($"{Helpers}fn main() -> Void {{ print(numbers().map(twice).sum()); }}", optimize: false);
        Assert.DoesNotContain("__velaFunction_", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("__velaDirect", generated, StringComparison.Ordinal);
    }
}
