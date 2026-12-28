using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Collections that only one variable can reach, which generated code does not keep as objects.</summary>
public sealed class OwnedCollectionTests
{
    private const string Functions = """
        fn sum(values: List<Int>) -> Int {
            var total = 0;
            for value in values { total += value; }
            return total;
        }
        fn show(lists: List<List<Int>>) -> Void { for row in lists { print(sum(row) * 100 + row.count); } }
        fn attempt(work: Fn<(Int), Int>) -> Void {
            for n in [0, 1, 2, 5, 9] { try { print(work(n)); } catch VelaRuntimeException error { print(error.message); } }
        }

        """;

    private static string Lists(string statements, string type = "Int") => Functions + $$"""
        fn work(n: Int) -> Int {
            var total = 0;
            let lists = List<List<{{type}}>>();
            for _i in 0..n { lists.append(List<{{type}}>()); }
            for i in 0..n * 3 { lists[i * 2 % n].append({{(type == "Text" ? "$\"{i}\"" : "i")}}); }
            {{statements}}
            for row in lists { for value in row { total = (total * 3 + {{(type == "Text" ? "(if value == \"0\" { 5 } else { 1 })" : "value")}}) % 10007; } }
            return total * 100 + lists.count;
        }
        fn main() -> Void { attempt(work); }
        """;

    [Theory]
    [InlineData("")]
    [InlineData("lists.append([4, 5, 6]);")]
    [InlineData("lists.append(List<Int>(4)); lists.reserve(40); lists.append([7]);")]
    [InlineData("for row in lists { row.append(3); total += row.count; }")]
    [InlineData("for row in lists { row.clear(); if row.is_empty { row.append(3); } }")]
    [InlineData("let row = lists[0]; row.append(8); for value in row { total += value; }")]
    [InlineData("for i in 0..n { let row = lists[i]; match row.pop() { case Some(value) { total += value; } case None { total -= 1; } } }")]
    [InlineData("let own = lists[1].copy(); own.append(9); total += sum(own) + lists[1].count; let same = own; same.append(1); total += own.count;")]
    [InlineData("let own = lists[0].copy(); own[0] = 99; lists[0].append(7); own.append(8); total += sum(own);")]
    [InlineData("for value in lists[1] { lists[0].append(value); }")]
    [InlineData("for value in lists[1] { lists[1].append(value); }")]
    [InlineData("for row in lists { for value in row { if value == 4 { row.clear(); } } }")]
    [InlineData("for value in lists[n - 1] { if value > 3 { break; } total += value; }")]
    [InlineData("while lists.count < 9 { lists.append(List<Int>()); let row = lists[lists.count - 1]; row.append(total); }")]
    [InlineData("total += lists[n].count;")]
    [InlineData("lists[-1].append(1);")]
    [InlineData("lists[total + 7].clear();")]
    [InlineData("for value in lists[n * 2] { total += value; }")]
    [InlineData("if n > 1 { let lists = List<List<Int>>(); lists.append([1]); total += sum(lists[0]); }")]
    [InlineData("for lists in [1, 2] { total += lists; }")]
    public void AListOfListsHasItsListsItself(string statements)
    {
        var source = Lists(statements);
        Assert.Contains("VelaListTable<int> lists = new VelaListTable<int>(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.DoesNotContain("VelaListTable", GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("show(lists);")]
    [InlineData("total += sum(lists[0]);")]
    [InlineData("total += lists[0][0];")]
    [InlineData("lists[0][0] = 5;")]
    [InlineData("lists[0] = [5, 6];")]
    [InlineData("let other = lists; other.append([5]);")]
    [InlineData("let own = [5, 6]; lists.append(own); own.append(7);")]
    [InlineData("lists.append(lists[0]); lists[0].append(7);")]
    [InlineData("for row in lists { total += sum(row); }")]
    [InlineData("var last = List<Int>(); for row in lists { last = row; } last.append(7);")]
    [InlineData("let row = lists[0]; let same = row; same.append(7);")]
    [InlineData("let row = lists[0]; for _i in 0..20 { lists.append(List<Int>()); } row.append(7);")]
    [InlineData("for value in lists[0] { lists.append([value]); }")]
    [InlineData("for row in lists { if lists.count < 20 { lists.append([row.count]); } }")]
    [InlineData("lists[0].append((fn() -> Int { return lists.count; })());")]
    [InlineData("let work = fn(i: Int) -> Int { return lists[i].count; }; total += work(0);")]
    [InlineData("match lists.pop() { case Some(row) { total += row.count; } case None { } }")]
    [InlineData("lists[0].sort();")]
    [InlineData("defer print(lists.count);")]
    [InlineData("lists[0].append(1); lists.clear();")]
    public void AListThatSomethingElseCanHaveIsAnObject(string statements)
    {
        var source = Lists(statements);
        Assert.DoesNotContain("VelaListTable<int> lists = ", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("for row in lists { match row.pop() { case Some(value) { print(value); } case None { } } }")]
    [InlineData("for name in lists[0] { if name == \"0\" { lists[0].append(name); } }")]
    [InlineData("lists[0].clear(); lists[0].append(\"other\");")]
    public void TheListsCanHaveTexts(string statements)
    {
        var source = Lists(statements, "Text");
        Assert.Contains("VelaListTable<string> lists", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFailureNamesTheSamePlace()
    {
        var output = GeneratedProgram.RunBothWays(Lists("lists[2].append(1);"));
        Assert.Contains("Index 2 is outside", output, StringComparison.Ordinal);
        Assert.Contains("(program.vela:", output, StringComparison.Ordinal);
        output = GeneratedProgram.RunBothWays(Lists("for value in lists[0] { lists[0].append(value); }"));
        Assert.Contains("program.vela:", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let seen = Array<Int>(5); seen[i % 5] += 1; for value in seen { total += value * i; }", 1)]
    [InlineData("let seen = Array<Bool>(n); seen[i % n] = true; for value in seen { if value { total += 1; } }", 1)]
    [InlineData("let sums = Array<Double>(i + 1); sums[i] += 1.5; for value in sums { if value > 1.0 { total += 1; } }", 1)]
    [InlineData("let queue = List<Int>(); queue.append(i); queue.append(total); for value in queue { total += value; }", 1)]
    [InlineData("var queue = List<Int>(i); for j in 0..i { queue.append(j); } queue.sort(); total += queue.count;", 1)]

    // The inner loop is written twice, with the tests of its indexes and without them. Only one of the two runs.
    [InlineData("let a = Array<Int>(3); for j in 0..3 { let b = Array<Int>(j + 1); b[j] += a[j] + 1; a[j] = b[j]; } total += a[2];", 3)]
    [InlineData("let a = List<Int>(); a.append(i); if i == 1 { continue; } a.append(2); total += a.count;", 1)]
    [InlineData("let a = Array<Int>(2 - i); total += a.length;", 1)]
    [InlineData("let a = List<Int>(1 - i); total += a.count;", 1)]
    [InlineData("let a = Array<Int>(4); let own = a.copy(); a[1] = 7; let same = own; same[0] = 2; total += own[0] + own[1];", 1)]
    [InlineData("let a = Array<Text>(3); a[0] = \"x\"; total += a.length;", 0)]
    [InlineData("let a = Array<Int>(3); keep.append(a); a[0] = i;", 0)]
    [InlineData("let a = Array<Int>(3); let same = a; same[0] = 2; total += a[0];", 0)]
    [InlineData("var a = Array<Int>(3); a = Array<Int>(2); total += a.length;", 0)]
    [InlineData("let a = Array<Int>(3); total += (fn() -> Int { return a[0]; })();", 0)]
    public void ALoopUsesTheSameCollectionAgain(string statements, int reused)
    {
        var source = Functions + $$"""
            fn work(n: Int) -> Int {
                var total = 0;
                let keep = List<Array<Int>>();
                for i in 0..n { {{statements}} }
                for values in keep { for value in values { total = total * 2 + value; } }
                return total;
            }
            fn main() -> Void { attempt(work); }
            """;
        Assert.Equal(reused, GeneratedProgram.Generate(source, optimize: true).Split(" = VelaReuse.").Length - 1);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void TheIterationsOfAParallelLoopDoNotShareACollection()
    {
        const string Source = """
            include vela.core.parallel as parallel;
            fn main() -> Void {
                let results = Array<Long>(400);
                parallel.for_each(0..400, fn(n: Int) -> Void {
                    var total = 0L;
                    for i in 0..50 {
                        let seen = Array<Int>(16);
                        for j in 0..200 { seen[(i * j + n) % 16] += j; }
                        for value in seen { total = (total * 31L + Long(value)) % 1000003L; }
                    }
                    results[n] = total;
                });
                for value in results { print(value); }
            }
            """;
        Assert.DoesNotContain("VelaReuse", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(Source);
    }

    [Fact]
    public void EachCallOfARecursiveFunctionHasItsCollections()
    {
        const string Source = """
            fn walk(depth: Int) -> Int {
                var total = 0;
                for i in 0..3 {
                    let seen = Array<Int>(4);
                    seen[i] = depth;
                    let queue = List<Int>();
                    queue.append(i);
                    if depth > 0 { total += walk(depth - 1); }
                    queue.append(seen[i]);
                    for value in queue { total = (total * 3 + value) % 100003; }
                    for value in seen { total = (total * 5 + value) % 100003; }
                }
                return total;
            }
            fn main() -> Void { for depth in 0..5 { print(walk(depth)); } }
            """;
        Assert.Equal(3, GeneratedProgram.Generate(Source, optimize: true).Split("VelaReuse.").Length);
        _ = GeneratedProgram.RunBothWays(Source);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomCollections.Create(seed));
}
