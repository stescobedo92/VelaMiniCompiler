using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Functions that compare two elements, whose order the compiler can turn into numbers.</summary>
public sealed class ComparisonOrderTests
{
    private const string Helpers = """
        include vela.core.text as text;

        record Place { row: Int; name: Text; }
        record Sale { id: Int; total: Int; code: Long; price: Double; part: UInt; place: Place; }

        fn sales(spread: Int) -> List<Sale> {
            let result = List<Sale>();
            var k = 1;
            for index in 0..700 {
                k = Int(Long(k) * 48271L % 2147483647L);
                let total = (k % 40 - 20) * spread;
                result.append(Sale(index, total, Long(k % 9) * 3000000000L, Double(k % 7) - 3.0, UInt(k % 11), Place(k % 5, "x")));
            }
            return result;
        }

        fn numbers() -> List<Int> { return sales(1).map(fn(sale: Sale) -> Int { return sale.total; }); }

        fn show(items: List<Sale>) -> Void {
            var hash = 7L;
            for item in items { hash = (hash * 31L + Long(item.id)) % 1000000007L; }
            print(hash);
        }

        fn by_total(a: Sale, b: Sale) -> Int { return a.total - b.total; }


        """;

    [Theory]
    [InlineData("a subtraction", "return a.total - b.total;")]
    [InlineData("a subtraction in the other order", "return b.total - a.total;")]
    [InlineData("a negative subtraction", "return -(a.total - b.total);")]
    [InlineData("two members", "if a.total != b.total { return a.total - b.total; } return b.id - a.id;")]
    [InlineData("three members", "if a.place.row != b.place.row { return a.place.row - b.place.row; } if a.total == b.total { return a.id - b.id; } return b.total - a.total;")]
    [InlineData("a variable with the difference", "let difference = a.total - b.total; if difference != 0 { return difference; } return b.id - a.id;")]
    [InlineData("a Long", "if a.code < b.code { return -1; } if a.code > b.code { return 1; } return 0;")]
    [InlineData("a difference of two Long", "return Int(a.code / 3000000000L - b.code / 3000000000L);", false)]
    [InlineData("a Double that decreases", "if a.price > b.price { return -1; } else if a.price < b.price { return 1; } else { return 0; }")]
    [InlineData("a UInt", "if a.part == b.part { return 0; } if a.part < b.part { return -5; } return 5;")]
    [InlineData("conditions in another condition", "if a.total != b.total { if b.total < a.total { return 1; } return -1; } return 0;")]
    [InlineData("two conditions together", "if a.total < b.total || (a.total == b.total && a.id > b.id) { return -1; } if a.total == b.total && a.id == b.id { return 0; } return 1;")]
    [InlineData("an if expression", "return if a.total < b.total { -1 } else { if a.total > b.total { 1 } else { 0 } };")]
    [InlineData("a denial", "if !(a.total >= b.total) { return -1; } if a.total > b.total { return 1; } return 0;")]
    [InlineData("a member that does not matter", "if a.total == b.total { return 0; } if a.id < b.id { return a.total - b.total; } return a.total - b.total;")]
    [InlineData("equal elements only", "return 0;", false)]
    [InlineData("a UInt that is subtracted", "return Int(a.part) - Int(b.part);", false)]
    [InlineData("a difference of two Double", "return Int(a.price - b.price);", false)]
    [InlineData("a remainder", "return a.total % 3 - b.total % 3;", false)]
    [InlineData("a call", "return by_total(a, b);", false)]
    [InlineData("different members", "if a.id < b.total { return -1; } if a.id > b.total { return 1; } return 0;", false)]
    [InlineData("a contradiction", "if a.total < b.total { return -1; } return 1;", false)]
    [InlineData("a difference with a limit", "let difference = a.total - b.total; if difference > 5 { return 1; } if difference < -5 { return -1; } return 0;", false)]
    [InlineData("four members", "if a.total != b.total { return a.total - b.total; } if a.place.row != b.place.row { return a.place.row - b.place.row; } if a.price < b.price { return -1; } if a.price > b.price { return 1; } return a.id - b.id;", false)]
    [InlineData("a Text", "return text.length(a.place.name) - text.length(b.place.name);", false)]
    public void TheOrderIsTheOneOfTheFunction(string name, string body, bool usesNumbers = true)
    {
        var program = $$"""
            {{Helpers}}fn main() -> Void {
                let items = sales(1);
                items.sort_with(fn(a: Sale, b: Sale) -> Int { {{body}} });
                show(items);
            }
            """;
        Assert.Equal(usesNumbers, GeneratedProgram.Generate(program, optimize: true).Contains("IVelaKeys<", StringComparison.Ordinal));
        Assert.DoesNotContain("IVelaKeys<", GeneratedProgram.Generate(program, optimize: false), StringComparison.Ordinal);

        // The order of a contradictory function depends on which elements the sort compares, so it is the same one too.
        Assert.False(string.IsNullOrWhiteSpace(GeneratedProgram.RunBothWays(program)), name);
    }

    [Fact]
    public void AFunctionWithANameAndAListOfNumbersHaveAnOrderToo()
    {
        const string statements = """
            let items = sales(3);
            items.sort_with(by_total);
            show(items);
            let list = numbers();
            list.sort_with(fn(a: Int, b: Int) -> Int { return b - a; });
            print(list[0]);
            print(list[350]);
            print(list[699]);
            """;
        var program = $"{Helpers}fn main() -> Void {{\n{statements}\n}}\n";
        Assert.Equal(2, GeneratedProgram.Generate(program, optimize: true).Split(": global::Vela.Runtime.IVelaKeys<").Length - 1);
        _ = GeneratedProgram.RunBothWays(program);
    }

    [Fact]
    public void ALocalFunctionValueHidesAFunctionWithTheSameName()
    {
        _ = GeneratedProgram.RunBothWays($$"""
            {{Helpers}}fn main() -> Void {
                let by_total = fn(a: Sale, b: Sale) -> Int { return b.id - a.id; };
                let items = sales(1);
                items.sort_with(by_total);
                show(items);
                print(items[0].id);
            }
            """);
    }

    [Fact]
    public void ASubtractionThatFailsStopsTheProgramAsBefore()
    {
        // The largest difference is 39 times the spread, which does not fit in an Int.
        var output = GeneratedProgram.RunBothWays($$"""
            {{Helpers}}fn main() -> Void {
                let items = sales(100000000);
                try { items.sort_with(by_total); print("sorted"); } catch VelaRuntimeException error { print(error.message); }
                print(items[1].id);
            }
            """);
        Assert.Contains("Int subtraction", output, StringComparison.Ordinal);
    }
}
