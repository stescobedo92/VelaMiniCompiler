using System.Reflection;
using System.Text.RegularExpressions;
using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Vela.Runtime;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Checks which calls run the copy of a function that .NET expands, and that the program does the same with it.</summary>
public sealed partial class ShortBodyTests
{
    // The parts of the class that the methods below use, and a loop that calls the method.
    private const string Account = """
        include vela.core.text as text;
        record Move { amount: Int; fee: Int; }
        fn double(value: Int) -> Int { let twice = value + value; return twice; }
        fn apply(values: List<Int>, change: Fn<(Int), Int>) -> Int { let changed = values.map(change); return changed.count; }
        class Account(owner: Int) {
            var balance: Long = 0L;
            var moves: Int = 0;
            var price: Decimal = 1.0m;
            var next: Account? = nil;
            names: List<Text> = List<Text>();
            fn plus(value: Int) -> Int { return value + owner; }
            METHOD
        }
        fn run(account: Account, other: Account) -> Void {
            for i in 0..5 { CALL; }
            print($"{account.balance} {account.moves} {account.price} {account.names.count} {account.next.has_value} {other.next.has_value}");
        }
        fn main() -> Void { run(Account(1), Account(2)); }
        """;

    private const string Work = "fn work(amount: Int) -> Void { self.balance += Long(amount); self.moves += 1; }";

    [Theory]
    [InlineData("account.work(i)", Work)]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Bool { if Long(amount) > self.balance { return false; } self.balance -= Long(amount); return true; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { var left = amount - 1; if left < 0 { left = 0; } else { self.moves += owner; } return left; }")]
    [InlineData("account.work(other)", "fn work(other: Account) -> Void { other.next = self.next; self.next = some<Account>(other); }")]
    [InlineData("account.work(\"a\")", "fn work(name: Text) -> Void { self.names.append(name); self.moves += text.length(name) + text.code_at(name, 0); }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { self.moves += 1; return self.plus(amount); }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { self.moves += 1; return double(amount); }")]
    [InlineData("account.work(1.5m)", "fn work(amount: Decimal) -> Void { let before = self.price; self.price = before + amount; self.moves += 1; }")]
    [InlineData("account.work(Move(i, 2))", "fn work(move: Move) -> Move { let Move { amount, fee } = move; const extra = 3; self.moves += amount; return Move(fee, extra); }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Move { let first = Move(amount, 1); let second = Move(first.fee, self.plus(amount)); return second; }")]
    [InlineData("account.work<Text>(\"a\")", "fn work<T>(value: T) -> T { self.moves += 1; return value; }")]
    public void ALoopExpandsAShortMethodOfSeveralStatements(string call, string method)
    {
        var source = Program(call, method);
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["work"], Copies(generated));
        Assert.Equal(["work"], ExpandedIn(generated, "run"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { for i in 0..amount { self.moves += i; } }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { while self.moves < amount { self.moves += 1; } }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { try { self.moves += amount; } catch VelaRuntimeException error { self.moves = 0; } }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { defer self.plus(1); self.moves += amount; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Fn<(Int), Int> { self.moves += 1; return fn(value: Int) -> Int { return value + amount; }; }")]
    [InlineData("account.work(i)", "async fn work(amount: Int) -> Int { self.moves += 1; return amount; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Text { self.moves += 1; return $\"{amount} {self.moves}\"; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> List<Int> { self.moves += 1; return [amount, self.moves]; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { let first = self.plus(amount); return first + self.plus(first); }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { if amount == 0 { return 0; } return self.work(amount - 1); }")]
    [InlineData("apply([i], double)", Work)]
    public void AFunctionThatWouldNotGainIsCalled(string call, string method)
    {
        Assert.DoesNotContain("__velaExpanded", GeneratedProgram.Generate(Program(call, method), optimize: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("after += -at; let last = at;", true)]
    [InlineData("after += -at; let last = -at;", false)]
    public void AFunctionOfMoreThan60NodesIsCalled(string end, bool isExpanded)
    {
        // Every sum has 4 nodes, a declaration has 2, and so does the end of the function.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at; {{string.Concat(Enumerable.Repeat("after += at; ", 12))}}{{end}} return after; }
            fn main() -> Void { var total = 0; for i in 0..9 { total += next(i); } print(total); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], Copies(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void AMethodThatOnlyReturnsAShortExpressionHasNoCopy()
    {
        var generated = GeneratedProgram.Generate(Program("account.plus(i)", Work), optimize: true);

        Assert.Empty(Copies(generated));
        Assert.Matches(@"AggressiveInlining\)\]\s+public int plus\(", generated);
    }

    [Fact]
    public void ACallOutsideALoopUsesTheFunctionItself()
    {
        // Expanding the calls before the loop would leave .NET without room for the loop.
        var setup = string.Concat(Enumerable.Range(0, 40).Select(static index => $"account.work({index}); "));
        var source = Program("account.work(i)", Work).Replace("fn run(account: Account, other: Account) -> Void {", $"fn run(account: Account, other: Account) -> Void {{ {setup}", StringComparison.Ordinal);
        var body = BodyOf(GeneratedProgram.Generate(source, optimize: true), "run");

        Assert.Equal(40, Regex.Count(body, @"\.work\("));
        Assert.Single(Regex.Matches(body, @"\.work__velaExpanded\("));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("while next(at) < 20 { at += 3; } return at;")]
    [InlineData("for i in 0..at { at = next(at); } return at;")]
    [InlineData("while at < 20 { if at % 2 == 0 { at = next(at); } else { at += 3; } } return at;")]
    [InlineData("let step = fn(value: Int) -> Int { let after = next(value); return after + 1; }; for i in 0..3 { at = step(at); } return at;")]
    public void EveryKindOfLoopExpandsItsCalls(string body)
    {
        var source = $$"""
            fn next(at: Int) -> Int { var after = at + 5; after = after % 90; return after; }
            fn count(start: Int) -> Int { var at = start; {{body}} }
            fn main() -> Void { print(count(4)); }
            """;

        Assert.Equal(["next"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "count"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("for i in 0..9 { total += step(i); }", "", "after += -at; ", true)]
    [InlineData("total += step(1);", "", "after += -at; ", false)]
    [InlineData("for i in 0..9 { total += step(i); }", "for i in 0..2 { value += i; }", "after += -at; ", false)]
    [InlineData("for i in 0..9 { total += step(i); }", "", "after += at + 1; ", false)]
    public void AFunctionWithoutLoopsExpandsTheBodiesOf30NodesWhenALoopRunsIt(string calls, string loop, string end, bool isExpanded)
    {
        var source = $$"""
            fn next(at: Int) -> Int { var after = at; {{string.Concat(Enumerable.Repeat("after += at; ", 5))}}{{end}}return after; }
            fn step(at: Int) -> Int { var value = at; {{loop}} let first = next(value); let second = next(first); return first + second; }
            fn main() -> Void { var total = 0; {{calls}} print(total); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(generated, "step"));
        Assert.Equal(isExpanded ? ["next"] : [], Copies(generated));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("return step(at) + 1;")]
    [InlineData("let after = long(at); return after + 1;")]
    public void ALambdaRunsManyTimesLikeALoop(string body)
    {
        // Without loops, only the lambda tells that `step` can run often and that the body of 45 nodes is worth its size.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn long(at: Int) -> Int { var after = at; {{string.Concat(Enumerable.Repeat("after += at; ", 10))}}return after; }
            fn step(at: Int) -> Int { let first = next(at); let second = next(first); return first + second; }
            fn main() -> Void { let run = fn(at: Int) -> Int { {{body}} }; print(run(1)); }
            """;

        Assert.Single(Copies(GeneratedProgram.Generate(source, optimize: true)));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ALongFunctionKeepsTheRoomForItsDeepestLoopsAndShortestBodies()
    {
        static string Repeat(string call, int count) => string.Concat(Enumerable.Repeat(call, count));
        var source = $$"""
            fn long(at: Int) -> Int { var after = at; {{Repeat("after += at % 3; ", 7)}}return after; }
            fn short(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn fill(size: Int) -> Int {
                var total = 0;
                for i in 0..size {
                    {{Repeat("total += long(i); ", 16)}}
                    {{Repeat("total += short(i); ", 20)}}
                    for j in 0..size { {{Repeat("total += long(j); ", 6)}} }
                }
                return total;
            }
            fn main() -> Void { print(fill(4)); }
            """;
        var body = BodyOf(GeneratedProgram.Generate(source, optimize: true), "fill");

        Assert.Equal(6, Regex.Count(body, @"long__velaExpanded\("));
        Assert.Equal(16, Regex.Count(body, @"long\("));
        Assert.Equal(20, Regex.Count(body, @"short__velaExpanded\("));
        Assert.Equal(["1:1 True", "2:1 True", "6:18 False"], Report(source));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(60, false)]
    public void TheUsesOfAnOptionTakeMoreRoom(int calls, bool isExpanded)
    {
        // .NET keeps several variables for each one. With as many nodes, 60 calls to other functions would fit.
        var source = $$"""
            fn next(at: Int?) -> Int { var after = 1; if at.has_value { after += at.value; } return after; }
            fn fill(size: Int?) -> Int {
                var total = 0;
                for i in 0..3 { {{string.Concat(Enumerable.Repeat("total += next(size); ", calls))}} }
                return total;
            }
            fn main() -> Void { print(fill(some<Int>(4))); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("for j in 0..size { total += values[j]; }", false)]
    [InlineData("for j in 0..size { total += other[j].value; }", false)]
    [InlineData("for j in 0..size { total += last.value; }", false)]
    [InlineData("for j in 0..size { total += text.code_at(\"abcdefgh\", j); }", false)]
    [InlineData("for j in 0..size { total += read(values, j); }", false)]
    [InlineData("while total < values[0] { total += 1; }", false)]
    [InlineData("let bits = BitSet(9); for j in 0..size { bits.set(j); }", false)]
    [InlineData("let few = SmallList<Int>(); for j in 0..size { few.append(j); }", false)]
    [InlineData("let names = text.builder(); for j in 0..size { names.append_int(j); }", false)]
    [InlineData("let first = PriorityQueue<Int>(); for j in 0..size { first.push(j); }", false)]
    [InlineData("let sorted = SortedMap<Int, Int>(); for j in 0..size { sorted.set(j, j); }", false)]
    [InlineData("let sorted = SortedSet<Int>(); for j in 0..size { let _ = sorted.add(j); }", false)]
    [InlineData("let list = List<Int>(); for j in 0..size { list.append(j); }", false)]
    [InlineData("let list = [1, 2]; for j in 0..size { total += list.pop().value_or(j); }", false)]
    [InlineData("let list = List<Int>(); for j in 0..size { list.append(j); } BEFORE", true)]
    [InlineData("let list = List<Int>(); total += next(1); for j in 0..size { list.append(j); } BEFORE", true)]
    [InlineData("total += next(1); let list = List<Int>(); for j in 0..size { list.append(j); } total += next(2); BEFORE", true)]
    [InlineData("let bits = BitSet(9); for j in 0..size { bits.set(j); } BEFORE", false)]
    [InlineData("let list = List<Int>(); for j in 0..size { list.append(next(j)); }", true)]
    [InlineData("let ages = HashMap<Int, Int>(); for j in 0..size { ages.set(j, j); }", false)]
    [InlineData("for j in 0..size { for k in 0..j { total += values[k]; } }", false)]
    [InlineData("for j in 0..size { for k in 0..j { total += k; } }", false)]
    [InlineData("for j in 0..size { total += j; }", true)]
    [InlineData("total += values[0];", true)]
    [InlineData("for j in 0..size { total += values[j] + next(j); }", true)]
    [InlineData("for j in 0..size { total += values[j] + few(j); }", false)]
    [InlineData("for j in 0..size { total += values[j] + smaller(j); }", false)]
    [InlineData("let sum = fn(at: Int) -> Int { return values[at]; }; total += sum(1);", true)]
    public void AnotherLoopThatReadsElementsKeepsTheFactsOfItsMethod(string loop, bool isExpanded)
    {
        // .NET removes the checks of the elements with a limited number of facts, and the expansions would use them. A loop
        // that fills a list for the next one only loses a little.
        const string calls = "for i in 0..size { total += next(i); }";
        var isBefore = loop.EndsWith("BEFORE", StringComparison.Ordinal);
        var source = $$"""
            include vela.core.math as math;
            include vela.core.text as text;
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn few(at: Int) -> Int { let after = at % 5; if after > 2 { return 2; } return after; }
            fn smaller(at: Int) -> Int { var after = at % 5; after += 1; return math.min(after, 3); }
            fn at_index(values: Array<Int>, at: Int) -> Int { return values[at]; }
            fn read(values: Array<Int>, at: Int) -> Int { return at_index(values, at) + 1; }
            fn fill(values: Array<Int>, other: List<Int?>, last: Int?, size: Int) -> Int {
                var total = 0;
                {{(isBefore ? loop.Replace("BEFORE", string.Empty, StringComparison.Ordinal) : calls)}}
                {{(isBefore ? calls : loop)}}
                return total;
            }
            fn main() -> Void { print(fill(Array<Int>(8), [some<Int>(3), some<Int>(4)], some<Int>(5), 2)); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        var report = Report(source);
        Assert.Equal((isExpanded, !isExpanded), (report.Contains("3:1 True"), report.Contains($"{(isBefore ? 11 : 10)}:33 False")));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("Queue", "items.enqueue(i); total += next(i);", false)]
    [InlineData("Queue", "total += items.dequeue().value_or(1) + next(i);", false)]
    [InlineData("Stack", "items.push(i); total += next(i);", false)]
    [InlineData("Deque", "items.push_back(i); total += next(i);", false)]
    [InlineData("RingBuffer", "let _ = items.try_enqueue(i); total += next(i);", false)]
    [InlineData("Queue", "total += take(items) + next(i);", false)]
    [InlineData("Queue", "total += next(i); } for i in 0..size { items.enqueue(i);", false)]
    [InlineData("Queue", "items.enqueue(i); for j in 0..i { total += next(j); }", true)]
    [InlineData("List", "items.append(i); total += next(i) + items.pop().value_or(1);", true)]
    public void AQueueOrAStackKeepsTheVariablesOfItsMethod(string collection, string loop, bool isExpanded)
    {
        // .NET expands their operations only in a method that has few variables, and each one would be a call.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            {{(collection == "Queue" ? "fn take(items: Queue<Int>) -> Int { return items.dequeue().value_or(2); }" : string.Empty)}}
            fn fill(size: Int) -> Int {
                let items = {{collection}}<Int>({{(collection == "RingBuffer" ? "4" : string.Empty)}});
                var total = 0;
                for i in 0..size { {{loop}} }
                return total;
            }
            fn main() -> Void { print(fill(9)); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("items.enqueue(at); ", false)]
    public void AFunctionWithoutLoopsThatUsesAQueueExpandsNothing(string operation, bool isExpanded)
    {
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn step(items: Queue<Int>, at: Int) -> Int { {{operation}}let first = next(at); let second = next(first); return first + second; }
            fn main() -> Void { let items = Queue<Int>(); var total = 0; for i in 0..9 { total += step(items, i); } print(total + items.count); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "step"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("Append")]
    [InlineData("Pop")]
    public void AnOperationOfAListHasAnotherVersionThatDotNetExpandsInAnyMethod(string operation)
    {
        // The first one must not ask for it: the frame of a function that calls itself would be larger.
        Assert.False(IsAlwaysExpanded(operation));
        Assert.True(IsAlwaysExpanded(operation + "Expanded"));

        static bool IsAlwaysExpanded(string name) =>
            typeof(VelaVector<int>).GetMethod(name)!.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveInlining);
    }

    [Theory]
    [InlineData("for i in 0..size { items.append(next(i)); } return items.pop().value_or(1);", "AppendExpanded PopExpanded")]
    [InlineData("for i in 0..size { items.append(i); } return items.pop().value_or(1);", "Append Pop")]
    [InlineData("for i in 0..size { items.append(next(i)); } if size == 0 { return 1; } return items.count + fill(size - 1, other);", "Append")]
    [InlineData("for i in 0..size { items.append(next(i)); } let step = fn(at: Int) -> Int { items.append(at); return if at > 9 { at } else { other.value(at + 1) }; }; return step(1);", "Append Append")]
    [InlineData("for i in 0..size { items.append(next(i)); } walk(3, fn(at: Long) -> Int { items.append(Int(at)); return 1; }); return items.count;", "Append")]
    [InlineData("for i in 0..size { items.append(next(i)); } walk(3, last); return items.count;", "AppendExpanded")]
    [InlineData("for i in 0..size { items.append(next(i)); } return apply(3, fn(at: Int) -> Int { items.append(at); return at; });", "AppendExpanded AppendExpanded")]
    public void AMethodWithExpansionsAlsoExpandsTheOperationsOfItsLists(string body, string operations)
    {
        // .NET expands them by itself in a method with few variables, and the expansions add many. A function that can call
        // itself keeps its frame, also when it is a lambda or runs one.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn walk(depth: Int, action: Fn<(Long), Int>) -> Void { let _ = action(Long(depth)); if depth > 0 { walk(depth - 1, action); } }
            fn last(at: Long) -> Int { return 1; }
            fn apply(at: Int, action: Fn<(Int), Int>) -> Int { return action(at) + action(at + 1); }
            fn fill(size: Int, other: Fn<(Int), Int>?) -> Int { let items = List<Int>(); {{body}} }
            fn main() -> Void { print(fill(3, some<Fn<(Int), Int>>(fn(at: Int) -> Int { return at; }))); for i in 0..3 { print(next(i)); } }
            """;

        Assert.Equal(operations, ListOperations(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("return at;", "PopExpanded")]
    [InlineData("if at == 0 { return last(items).value_or(1); } return walk(items, at - 1);", "Pop")]
    public void TheFunctionsInsideALoopExpandTheOperationsOfItsListToo(string walk, string last)
    {
        var source = $$"""
            fn add(items: List<Int>, at: Int) -> Void { let after = at * 2; items.append(after); }
            fn last(items: List<Int>) -> Int? { return items.pop(); }
            fn walk(items: List<Int>, at: Int) -> Int { {{walk}} }
            fn main() -> Void {
                let items = List<Int>();
                for i in 0..9 { add(items, i); print(last(items).value_or(1)); }
                add(items, 4);
                print(walk(items, 2));
            }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal("AppendExpanded", ListOperations(generated, "add__velaExpanded"));
        Assert.Equal("Append", ListOperations(generated, "add"));
        Assert.Equal(last, ListOperations(generated, "last"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ARecursiveFunctionWithCopiesKeepsTheOperationsOfItsLists()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn walk(items: List<Int>, at: Int) -> Int { items.append(at); if at < 2 { return next(at); } return walk(items, at - 1) + walk(items, at - 2); }
            fn main() -> Void { let items = List<Int>(); print(walk(items, 9)); print(items.count); for i in 0..3 { print(next(i)); } }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Contains("walk__velaLevel1(", generated, StringComparison.Ordinal);
        Assert.Equal("Append", ListOperations(generated, "walk"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("var x = at >> 1; if at % 2 == 1 { x = x ^ 46080; } return x;", false)]
    [InlineData("var x = at; if at > 9 { x -= 9; } x += 1; return x;", false)]
    [InlineData("var x = at; if at > 9 { x = 9; } else { x = -(at); } return x;", false)]
    [InlineData("let x = at % 7; if x > 3 { return x; } return at;", false)]
    [InlineData("let x = at % 7; if x > 3 { return x; } else { return 5; }", false)]
    [InlineData("let x = at % 7; let y = if x > 3 { x } else { 5 }; return x + y;", false)]
    [InlineData("var x = at; if at > 9 { if x > 20 { x = 20; } x += 1; } return x;", false)]
    [InlineData("var x = at % 7; x += 1; return math.min(x, 5);", false)]
    [InlineData("var x = at % 7; x += 1; return math.max(x, 5);", false)]
    [InlineData("var x = at % 7; x += 1; return math.clamp(x, 2, 5);", false)]
    [InlineData("let x = Long(at) + 1L; return Int(math.min(x, 5L));", false)]
    [InlineData("let x = Double(at) + 1.0; return Int(math.min(x, 5.0));", true)]
    [InlineData("var x = 5.5; x += 1.0; return Int(math.min(half(at), x));", true)]
    [InlineData("var x = 5.5m; x += 1.0m; return Int(math.min(Decimal(at), x));", true)]
    [InlineData("var x = at % 7; x += 1; return math.abs(x);", true)]
    [InlineData("var x = at % 7; x += 1; return smaller(x);", false)]
    [InlineData("var x = at % 7; x += 1; return least(x);", false)]
    [InlineData("var x = at % 7; x += 1; return inside(x);", false)]
    [InlineData("var x = at % 7; x += 1; return smallest(x);", false)]
    [InlineData("var x = at % 7; x += 1; return named(x);", false)]
    [InlineData("var x = at % 7; x += 1; return named_first(x);", false)]
    [InlineData("var x = at % 7; x += 1; return cased(x);", false)]
    [InlineData("var x = at; if at > 9 { x = double(at); } return x;", false)]
    [InlineData("var x = Long(at); if at > 9 { x = Long(at - 9); } return Int(x);", false)]
    [InlineData("var x = at + 1; if at > 9 { return Int(Long(x)); } return x;", false)]
    [InlineData("var x = at; let y = if at > 9 { double(x) } else { x }; return x + y;", false)]
    [InlineData("var x = at; let y = if at > 9 { if at > 20 { 2 } else { 1 } } else { x }; return x + y;", false)]
    [InlineData("var x = at; if at > 9 { x += 1; x = x * 2; } return x;", false)]
    [InlineData("var x = at; if at > 9 { let y = x * 2; const z = 3; x = y - z; } return x;", false)]
    [InlineData("var x = at; if at > 9 { var y = x * 2; y -= 3; x = y; } return x;", false)]
    [InlineData("var x = at; if at > 9 { return 9; } x += 1; return x;", false)]
    [InlineData("let x = some<Int>(at); return x.value_or(3) + 1;", false)]
    [InlineData("let x = parse(at); return x.value_or(3) + 1;", false)]
    [InlineData("var x = at; if at > 9 { x = 9; } else { return 1; } return x;", true)]
    [InlineData("var x = at; var y = 1; if at > 9 { x = 9; y = 2; } return x + y;", true)]
    [InlineData("var x = at; if at > 9 { } return x;", true)]
    [InlineData("var x = at; if at > 9 { if at > 20 { return 5; } } return x;", true)]
    [InlineData("var x = at; let y = some<Int>(at); if at > 9 { x = y.value; } return x;", true)]
    [InlineData("var x = at; let y = some<Int>(at); return if at > 9 { y.value } else { x };", true)]
    [InlineData("var x = at; let y = Array<Int>(60); if at > 9 { return 1; } return y[x];", true)]
    [InlineData("var x = at; if at >= text.length(\"abc\") { return 1; } return text.code_at(\"abc\", x);", true)]
    public void AFunctionWhoseChoiceDotNetWritesWithoutAJumpIsCalled(string body, bool isExpanded)
    {
        // In a loop it would write the jump, and the processor cannot guess the one of a hash or of a random generator.
        // The choice can also be in a function that .NET expands in the copy, with or without being asked.
        var source = $$"""
            include vela.core.math as math;
            include vela.core.text as text;
            fn double(at: Int) -> Int { return at * 2; }
            fn half(at: Int) -> Double { let x = Double(at); return x * 0.5; }
            fn smaller(at: Int) -> Int { return if at < 5 { at } else { 5 }; }
            fn least(at: Int) -> Int { return math.min(at, 5); }
            fn inside(at: Int) -> Int { return least(at) + 1; }
            fn smallest(at: Int) -> Int { let x = at + 1; if x < 5 { return x; } return 5; }
            fn named(at: Int) -> Int { let big = at > 3; return match big { case true => 5, case false => 7 }; }
            fn named_first(at: Int) -> Int { let big = at > 3; match big { case true { return 5; } case false { return 7; } } }
            fn cased(at: Int) -> Int { switch at { case 1 { return 5; } default { return 0; } } }
            fn parse(at: Int) -> Result<Int, Text> { return ok<Int, Text>(at); }
            fn next(at: Int) -> Int { {{body}} }
            fn fill(size: Int) -> Int { var at = 1; for i in 0..size { at = next(at + i) % 50; } return at; }
            fn main() -> Void { print(fill(40)); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void TheChoicesOfALongFunctionAreFoundInOnePass()
    {
        // Each one looked at all the statements after it, which took 560 MB.
        var choices = string.Concat(Enumerable.Range(0, 8000).Select(static index => $"if at == {index} {{ return {index + 1}; }} "));
        var source = $"fn find(at: Int) -> Int {{ {choices} return 0; }} fn main() -> Void {{ print(find(7)); }}";

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.DoesNotContain(VelaCompiler.Compile(new SourceText(source, "program.vela")).Diagnostics, static item => item.Severity == DiagnosticSeverity.Error);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 1024 * 1024, 200L * 1024 * 1024);
    }

    [Theory]
    [InlineData("fn next(at: Int) -> Int { let first = some<Int>(at); let second = some<Int>(at + 1); self.last = first; return second.value; }")]
    [InlineData("fn next(at: Int) -> Int { let first = math.abs(at); let second = math.sqrt(Double(at)); return first + Int(second); }")]
    [InlineData("fn next(at: Int) -> Int { let first = Long(at); let second = Long(at + 1); return Int(first + second); }")]
    public void AnOperationThatIsWrittenLikeACallIsNotOne(string method)
    {
        var source = $$"""
            include vela.core.math as math;
            class Counter() { var last: Int? = none<Int>(); {{method}} }
            fn fill(counter: Counter, size: Int) -> Int { var total = 0; for i in 0..size { total += counter.next(i); } return total; }
            fn main() -> Void { print(fill(Counter(), 9)); }
            """;

        Assert.Equal(["next"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ALoopInsideAnotherExpandsItsCallsWhenTheOuterOneReadsElements()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn fill(values: Array<Int>) -> Int {
                var total = 0;
                for i in 0..4 { total += values[i]; for j in 0..4 { total += next(j); } }
                for i in 0..4 { total += values[i]; }
                return total;
            }
            fn main() -> Void { print(fill(Array<Int>(4))); }
            """;

        Assert.Equal(["next"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("total += 1 + 1;", true)]
    [InlineData("total += 1 + -1;", false)]
    public void AMethodExpandsUpTo1500NodesWithTheFunctionsInsideTheExpandedOnes(string end, bool isExpanded)
    {
        // .NET also expands `more` in `next`, and `most` in `more`, which have most of the nodes.
        static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));
        var source = $$"""
            fn most(at: Int) -> Int { return at{{Repeat(" + at", 19)}}; }
            fn more(at: Int) -> Int { return most(at){{Repeat(" + at", 17)}}; }
            fn next(at: Int) -> Int { var after = more(at); after %= 7; return after; }
            fn fill(size: Int) -> Int {
                var total = 0;
                for i in 0..size { {{Repeat("total += next(i); ", 12)}} }
                {{Repeat("total += 1; ", 71)}} {{end}}
                return total;
            }
            fn main() -> Void { print(fill(4)); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(40, false)]
    public void ACallInAFunctionThatDotNetExpandsTakesRoomToo(int calls, bool isExpanded)
    {
        // `get` is a short expression, and in it .NET can expand `next`, which has 25 nodes.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at; {{string.Concat(Enumerable.Repeat("after += at; ", 5))}}return after; }
            fn get(at: Int) -> Int { return next(at); }
            fn other(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn fill(size: Int) -> Int { var total = 0; for i in 0..size { {{string.Concat(Enumerable.Repeat("total += get(i); ", calls))}} total += other(i); } return total; }
            fn main() -> Void { print(fill(4)); }
            """;

        Assert.Equal(isExpanded ? ["other"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData(6, 12)]
    [InlineData(20, 0)]
    public void ALoopThatIsWrittenTwiceTakesTheRoomOfBoth(int calls, int copies)
    {
        // One of the loops over `column` checks its indexes once, and the other one is for when they do not fit.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; {{string.Concat(Enumerable.Repeat("after += at; ", 8))}}return after; }
            fn fill(cells: Array<Int>, columns: Int, rows: Int) -> Int {
                var total = 0;
                for row in 0..rows { for column in 0..columns {
                    total += cells[row * columns + column];
                    {{string.Concat(Enumerable.Repeat("total += next(column); ", calls))}}
                } }
                return total;
            }
            fn main() -> Void { print(fill(Array<Int>(200), 20, 10)); }
            """;

        Assert.Equal(copies, Regex.Count(BodyOf(GeneratedProgram.Generate(source, optimize: true), "fill"), @"next__velaExpanded\("));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ADeferredCallUsesTheFunctionItself()
    {
        // It runs once when the block ends, and the compiler writes it with other arguments.
        var source = Program("defer account.work(i); print(i)", Work);

        Assert.DoesNotContain("__velaExpanded", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionThatFillsAMethodByItselfExpandsNothing()
    {
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn fill(size: Int) -> Int {
                var total = 0;
                {{string.Concat(Enumerable.Repeat("total += size % 7; ", 300))}}
                for i in 0..size { total += next(i); }
                return total;
            }
            fn main() -> Void { print(fill(4)); }
            """;

        Assert.Empty(ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
    }

    [Theory]
    [InlineData("fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + walk(depth - 1); }")]
    [InlineData("fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + back(depth); } fn back(depth: Int) -> Int { var left = depth; while left > 5 { left -= 1; } return walk(left - 1); }")]
    [InlineData("interface Step { fn go(depth: Int) -> Int; } class Down() implements Step { fn go(depth: Int) -> Int { return walk(depth - 1); } } fn through(step: Step, depth: Int) -> Int { return step.go(depth); } fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + through(Down(), depth); }")]
    [InlineData("fn call(action: Fn<(Int), Int>, depth: Int) -> Int { return action(depth); } fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + call(walk, depth - 1); }")]
    [InlineData("fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } let action = fn() -> Int { return walk(depth - 1); }; return total + action(); }")]
    [InlineData("class Later(action: Fn<(Int), Int>) { fn run(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + action(depth - 1); } } fn walk(depth: Int) -> Int { return Later(walk).run(depth); }")]
    [InlineData("class Node(depth: Int) { value: Int = walk(depth - 1); } fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } let node = Node(depth); return total + node.value; }")]
    [InlineData("class Later() { action: Fn<(Int), Int> = walk; fn run(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + self.action(depth - 1); } } fn walk(depth: Int) -> Int { return Later().run(depth); }")]
    [InlineData("fn run(action: Fn<(Int), Int>?, depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + action.value(depth - 1); } fn walk(depth: Int) -> Int { return run(some<Fn<(Int), Int>>(walk), depth); }")]
    [InlineData("fn run(actions: List<Fn<(Int), Int>>, depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + actions.first().value(depth - 1); } fn walk(depth: Int) -> Int { return run([walk], depth); }")]
    [InlineData("class Later() { action: Fn<(Int), Int> = walk; fn run(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + [depth - 1].map(self.action).first().value; } } fn walk(depth: Int) -> Int { return Later().run(depth); }")]
    [InlineData("fn run<T>(action: Fn<(T), Int>, at: T, depth: Int) -> Int { LOOP return total + action(at); } fn walk(depth: Int) -> Int { if depth == 0 { return 0; } return run<Int>(walk, depth - 1, depth); }")]
    [InlineData("fn later<T>(back: Fn<(T, Int), Int>) -> Fn<(T), Int> { return fn(at: T) -> Int { return back(at, 1); }; } fn run(action: Fn<(Int), Int>, depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + action(depth); } fn again(depth: Int, by: Int) -> Int { return run(later<Int>(again), depth - by); } fn walk(depth: Int) -> Int { return again(depth, 1); }")]
    [InlineData("class Walker() { fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + self.other(depth); } fn other(depth: Int) -> Int { return self.walk(depth - 1); } } fn walk(depth: Int) -> Int { return Walker().walk(depth); }")]
    public void AFunctionThatCanCallItselfExpandsNothing(string functions)
    {
        // A larger frame would reach the end of the stack with fewer calls.
        const string next = "fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }";
        var source = $"{next} {functions.Replace("LOOP", "var total = 0; for i in 0..depth { total += next(i); }", StringComparison.Ordinal)} fn main() -> Void {{ print(walk(6)); }}";
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Empty(Copies(generated));
        Assert.DoesNotContain("__velaExpanded", generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("fn help(at: Int) -> Int { let first = next(at); return next(first); }", false)]
    [InlineData("fn help(at: Int) -> Int { return next(at); }", false)]
    [InlineData("fn help(at: Int) -> Int { let step = fn(by: Int) -> Int { let after = next(by); return after + 1; }; return step(at); }", false)]
    [InlineData("fn help(at: Int) -> Int { let step = fn(by: Int) -> Int { var after = by; for i in 0..by { after = next(after); } return after; }; return step(at); }", false)]
    [InlineData("fn help(at: Int) -> Int { var total = 0; for i in 0..at { total += next(i); } return total; }", true)]
    [InlineData("fn help(at: Int) -> Int { return other(at) + 1; } fn other(at: Int) -> Int { var left = at; while next(left) > 2 { left += 1; } return left; }", true)]
    public void AFunctionThatARecursiveOneRunsIsNotPartOfItsFrameWhenItExpandsCalls(string help, bool isExpanded)
    {
        // .NET can expand the helper in the recursive function, whose frame would then have the variables of both.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            {{help}}
            fn walk(depth: Int) -> Int { var total = 0; for i in 0..3 { total += help(i); } if depth == 0 { return total; } return total + walk(depth - 1); }
            fn main() -> Void { print(walk(6)); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(isExpanded ? ["next"] : [], Copies(generated));
        Assert.Equal(isExpanded ? 1 : 0, Regex.Count(generated, @"NoInlining\)\] internal static int (help|other)\("));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("class Node(services: ServiceCollection, depth: Int) { value: Int = walk(services, depth - 1); }")]
    [InlineData("class Node(services: ServiceCollection) { value: Int = walk(services, 0); }")]
    public void TheConstructorOfAServiceRunsWhenTheProviderNeedsIt(string node)
    {
        const string program = """
            include vela.core.di as di;
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            NODE
            fn walk(services: ServiceCollection, depth: Int) -> Int {
                var total = 0;
                for i in 0..depth { total += next(i); }
                if depth == 0 { return total; }
                di.add_transient<Node>(di.create_collection());
                return total;
            }
            fn main() -> Void { print(walk(di.create_collection(), 3)); }
            """;

        Assert.DoesNotContain("__velaExpanded", GeneratedProgram.Generate(program.Replace("NODE", node, StringComparison.Ordinal), optimize: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tabs", "gui.on_tab_changed(tabs, fn(at: Int) -> Void { show(tabs, at); });")]
    [InlineData("other", "gui.on_text_changed(tabs, fn(text: Text) -> Void { print(text); show(tabs, 1); });")]
    [InlineData("none", "show(tabs, 1);")]
    public void AModuleThatKeepsAFunctionRunsItInALaterCall(string kept, string register)
    {
        const string program = """
            include vela.core.gui as gui;
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn show(tabs: GuiControl, at: Int) -> Void {
                var total = 0;
                for i in 0..at { total += next(i); }
                if gui.tabs_select(tabs, 1 - at) { print(total); }
            }
            fn main() -> Void {
                let form = gui.create_form("Steps", 300, 200);
                let tabs = gui.add_tabs(form, 0, 0, 200, 100);
                REGISTER
            }
            """;

        string[] expected = kept == "none" ? ["next"] : [];
        Assert.Equal(expected, Copies(GeneratedProgram.Generate(program.Replace("REGISTER", register, StringComparison.Ordinal), optimize: true)));
    }

    [Theory]
    [InlineData("Node", "di.add_transient<Node>(services);")]
    [InlineData("Node", "di.add_transient_factory<Node>(services, make);")]
    [InlineData("Other", "di.add_transient<Other>(services);")]
    public void AServiceThatResolvesItselfIsRecursiveWhereverItIsRegistered(string service, string register)
    {
        const string program = """
            include vela.core.di as di;
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            class Depth() { var left: Int = 4; }
            class Node(services: ServiceProvider, depth: Depth) { value: Int = walk(services, depth); }
            class Other(services: ServiceProvider, depth: Depth, total: Int = walk(services, depth)) { value: Int = total; }
            fn walk(services: ServiceProvider, depth: Depth) -> Int {
                var total = 0;
                for i in 0..depth.left { total += next(i); }
                if depth.left == 0 { return total; }
                depth.left -= 1;
                return total + di.get_required<SERVICE>(services).value;
            }
            fn make(services: ServiceProvider) -> Node { return Node(services, di.get_required<Depth>(services)); }
            fn main() -> Void {
                let services = di.create_collection();
                di.add_singleton<Depth>(services);
                REGISTER
                let provider = di.build_provider(services);
                print(walk(provider, di.get_required<Depth>(provider)));
            }
            """;
        var source = program.Replace("REGISTER", register, StringComparison.Ordinal).Replace("SERVICE", service, StringComparison.Ordinal);

        Assert.Empty(Copies(GeneratedProgram.Generate(source, optimize: true)));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionBetweenTwoRecursiveOnesIsNotOneOfThem()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn solve(depth: Int) -> Int { if depth == 0 { return 1; } return 1 + solve(depth - 1); }
            fn work(size: Int) -> Int { var total = solve(size); for i in 0..size { total += next(i); } return total; }
            fn walk(depth: Int) -> Int { let total = work(depth); if depth == 0 { return total; } return total + walk(depth - 1); }
            fn main() -> Void { print(walk(5)); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["next"], ExpandedIn(generated, "work"));
        Assert.Contains("NoInlining)] internal static int work(", generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionWithTwoVersionsThatARecursiveOneRunsExpandsNothing()
    {
        // The version that receives a function as a struct is another method, without a hint for .NET.
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn help(change: Fn<(Int), Int>, at: Int) -> Int { var total = 0; for i in 0..at { total += change(next(i)); } return total; }
            fn double(at: Int) -> Int { return at * 2; }
            fn walk(depth: Int) -> Int { let total = help(double, 3); if depth == 0 { return total; } return total + walk(depth - 1); }
            fn main() -> Void { print(walk(6)); }
            """;

        Assert.Empty(Copies(GeneratedProgram.Generate(source, optimize: true)));
        Assert.Equal(["next"], Copies(GeneratedProgram.Generate(source.Replace("walk(depth - 1)", "depth", StringComparison.Ordinal), optimize: true)));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionValueOnlyRunsTheOnesOfItsType()
    {
        // A function that measures others is common, and one of them can run function values too.
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn steps(size: Int) -> Int { let step = fn(at: Long) -> Long { return at + 2L; }; var at = 0L; for i in 0..size { at = step(at); } return Int(at); }
            fn fill(size: Int) -> Int { var total = 0; for i in 0..size { total += next(i); } return total; }
            fn measure(work: Fn<(Int), Int>) -> Void { print(work(9)); }
            fn main() -> Void { measure(steps); measure(fill); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["next"], ExpandedIn(generated, "fill"));
        Assert.DoesNotContain("NoInlining)] internal static int fill(", generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("fn gcd(a: Int, b: Int) -> Int { if b == 0 { return a; } return gcd(b, a % b); }")]
    [InlineData("fn gcd(a: Int, b: Int) -> Int { if b == 0 { return a; } let rest = gcd(b, a % b); return rest + 0; }")]
    [InlineData("fn gcd(a: Int, b: Int) -> Int { let gcd = fn(x: Int, y: Int) -> Int { return x + y; }; return gcd(a, b); }")]
    [InlineData("fn greatest_common_divisor(a: Int, b: Int) -> Int { if b == 0 { return a; } return greatest_common_divisor(b, a % b); } fn gcd(a: Int, b: Int) -> Int { return greatest_common_divisor(a, b); }")]
    public void AFunctionThatIsWrittenWithAnotherNameFirstKeepsItsCode(string function)
    {
        // The compiler writes a recursive function several times, so it does not know its name until the end.
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            {{function}}
            fn main() -> Void { var total = 0; for i in 1..20 { total += next(gcd(i, 12)); } print(total); }
            """;

        Assert.Equal(["next"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "main"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionThatOnlyRunsARecursiveOneExpandsItsCalls()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn walk(depth: Int) -> Int { if depth == 0 { return 0; } return 1 + walk(depth - 1); }
            fn main() -> Void { var total = 0; for i in 0..9 { total += walk(next(i)); } print(total); }
            """;

        Assert.Equal(["next"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "main"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ABodyThatIsExpandedCallsTheOthers()
    {
        const string source = """
            fn first(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn second(at: Int) -> Int { let before = first(at); return before + at; }
            fn third(at: Int) -> Int { let before = second(at); return before + at; }
            fn main() -> Void { var total = 0; for i in 0..9 { total += third(i) + second(i); } print(total); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["second", "third"], Copies(generated));
        Assert.Equal(["second", "third"], ExpandedIn(generated, "main"));
        Assert.Empty(ExpandedIn(generated, "third"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ABodyThatStaysACallBecauseOfItsChoiceExpandsTheOthers()
    {
        const string source = """
            fn first(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn second(at: Int) -> Int { let before = first(at); if before > 2 { return 2; } return before; }
            fn main() -> Void { var total = 0; for i in 0..9 { total += second(i); } print(total); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["first"], Copies(generated));
        Assert.Equal(["first"], ExpandedIn(generated, "second"));
        Assert.Empty(ExpandedIn(generated, "main"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void TheScriptExpandsTheCallsOfItsLoops()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            var total = next(3);
            for i in 0..9 { total += next(i); }
            print(total);
            """;
        var body = BodyOf(GeneratedProgram.Generate(source, optimize: true), "__script");

        Assert.Single(Regex.Matches(body, @"next__velaExpanded\("));
        Assert.Single(Regex.Matches(body, @"next\("));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AProgramThatIsMeasuredOrKeptSmallCallsEveryFunction()
    {
        VelaCompileOptions[] settings = [new() { Profile = true }, new(Coverage: true), new(DebugHooks: true), new() { Optimize = false }, new() { PrefersSize = true }];

        Assert.All(settings, options => Assert.DoesNotContain(
            "__velaExpanded",
            VelaCompiler.Compile(new SourceText(Program("account.work(i)", Work), "program.vela"), options).GeneratedSource!,
            StringComparison.Ordinal));
    }

    [Fact]
    public void AProfileRaisesTheLimitOfAShortExpressionOnce()
    {
        var sum = string.Join(" + ", Enumerable.Repeat("at % 3", 12));
        var report = new List<string>();
        var generated = VelaCompiler.Compile(
            new SourceText($"fn next(at: Int) -> Int {{ return {sum}; }} fn main() -> Void {{ for i in 0..9 {{ print(next(i)); }} }}", "program.vela"),
            new VelaCompileOptions { HotFunctions = new HashSet<string> { "next" }, OptimizationReport = (_, _, message) => report.Add(message) }).GeneratedSource!;

        Assert.Single(report, static message => message.StartsWith("Profile raised", StringComparison.Ordinal));
        Assert.Empty(Copies(generated));
        Assert.Matches(@"AggressiveInlining\)\]\s+internal static int next\(", generated);
    }

    [Fact]
    public void ANativeLibraryExpandsTheCallsOfItsLoops()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            public ffi fn count(size: Int) -> Int { var total = 0; for i in 0..size { total += next(i); } return total; }
            """;
        string Generate(VelaCompileOptions? options) =>
            VelaCompiler.CompileLibrary(new SourceText(source, "library.vela"), "sample", options).Compilation.GeneratedSource!;

        Assert.Equal(["next"], Copies(Generate(null)));
        Assert.Empty(Copies(Generate(new VelaCompileOptions { PrefersSize = true })));
    }

    [Fact]
    public void AnExpandedMethodFailsInItsOwnPlaceAndKeepsWhatItHasDone()
    {
        const string source = """
            class Counter(limit: Int) {
                var total: Int = 2147483600;
                var moves: Int = 0;
                fn add(value: Int) -> Void {
                    self.moves += 1;
                    self.total += value;
                    self.moves += 100 % (limit - self.moves);
                }
            }

            fn fill(counter: Counter, step: Int) -> Void {
                try {
                    for i in 0..100 { counter.add(i * step); }
                } catch VelaRuntimeException error {
                    print(error.message);
                }
                print($"{counter.total} {counter.moves}");
            }

            fn main() -> Void {
                fill(Counter(1000000), 1);
                fill(Counter(1000000), -1);
                fill(Counter(1), 0);
            }
            """;

        Assert.Equal(["add"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        var output = GeneratedProgram.RunBothWays(source);
        Assert.Contains("program.vela:6:", output, StringComparison.Ordinal);
        Assert.Contains("program.vela:7:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ATextKeepsTheNamesThatTheCompilerGivesToTheCopies()
    {
        const string text = "a__velaExpanded0_ b__velaExpanded( \u0003 \u00030\u0003";
        const string source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn walk(depth: Int) -> Int { for i in 0..next(depth) { print(next(i)); } if depth > 0 { print("{{text}}"); return walk(depth - 1); } return depth; }
            fn main() -> Void { for i in 0..2 { print($"{next(i)} {{text}}"); } print(walk(1)); }
            """;

        var output = GeneratedProgram.RunBothWays(source);
        Assert.Contains($"\n{text}", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains($"\n2 {text}", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void AProgramCanUseTheNamesThatTheCompilerGivesToTheCopies()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn next__velaExpanded(at: Int) -> Int { return at + 70; }
            fn main() -> Void { for next__velaExpanded_ in 0..2 { print(next(next__velaExpanded_)); print(next__velaExpanded(1)); } }
            """;

        Assert.Contains(" next__velaExpanded__(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.Equal("1\n71\n2\n71\n", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AClassWithAFieldNamedSystemHasCopiesToo()
    {
        const string source = """
            class Station() {
                var System: Int = 0;
                fn next(at: Int) -> Int { self.System += at; return self.System; }
                fn fill(size: Int) -> Int { var total = 0; for i in 0..size { total += self.next(i); } return total; }
                fn walk(depth: Int) -> Int { if depth == 0 { return self.fill(3); } return self.walk(depth - 1) + self.fill(depth); }
            }
            fn main() -> Void { print(Station().walk(4)); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["next"], Copies(generated));
        Assert.Contains("NoInlining)] public int fill(", generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ASummaryKeepsEveryValueInItsText()
    {
        var summary = new BodySummary(
            (3, 14, 159),
            [("run", "(Fn<(Int), Int>)", true), ("run#26", "Account.work", false)],
            [
                new MethodSummary("run", 53, [
                    new LoopSummary(0, LoopWork.None, [("Account.plus", 5), ("double", 8)], []),
                    new LoopSummary(1, LoopWork.UsesQueues | LoopWork.Chooses, [("double", 1)], [new ExpansionSite(0, "Account.work", 3), new ExpansionSite(1, "next", 1)])]),
                new MethodSummary("run#26", 5, [new LoopSummary(1, LoopWork.ReadsElements, [], [])]),
            ]);

        Assert.Equivalent(summary, BodySummary.Read(summary.Write()), strict: true);
        Assert.Equivalent(BodySummary.Empty, BodySummary.Read(BodySummary.Empty.Write()), strict: true);
        Assert.DoesNotContain('\0', summary.Write());
    }

    [Fact]
    public void ACopyHasTheLinesOfItsFunction()
    {
        var lines = GeneratedProgram.Generate(Program("account.work(i)", Work), optimize: true).ReplaceLineEndings("\n").Split('\n');
        var function = Array.FindIndex(lines, static line => line.Contains(" work(", StringComparison.Ordinal));
        var copy = Array.FindIndex(lines, static line => line.Contains(" work__velaExpanded(", StringComparison.Ordinal));
        var length = Array.IndexOf(lines, "    }", function) - function + 1;

        // Everything is the same but the name and the hint, which is in the line of the declaration to keep the numbers.
        Assert.StartsWith("#line", lines[function - 1].TrimStart(), StringComparison.Ordinal);
        Assert.Equal(lines[function - 1], lines[copy - 1]);
        Assert.EndsWith(lines[function].Trim(), lines[copy].Replace("__velaExpanded", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(lines[(function + 1)..(function + length)], lines[(copy + 1)..(copy + length)]);
    }

    /// <summary>Returns the places that the optimization report gives for the expansions, and whether each one was made.</summary>
    private static string[] Report(string source)
    {
        var report = new List<string>();
        _ = VelaCompiler.Compile(new SourceText(source, "program.vela"), new VelaCompileOptions
        {
            OptimizationReport = (site, applied, message) =>
            {
                if (message.Contains("xpanded", StringComparison.Ordinal))
                {
                    report.Add($"{site["program.vela:".Length..]} {applied}");
                }
            }
        });
        return [.. report.Order(StringComparer.Ordinal)];
    }

    private static string Program(string call, string method) =>
        Account.Replace("CALL", call, StringComparison.Ordinal).Replace("METHOD", method, StringComparison.Ordinal);

    /// <summary>Returns the functions that have a copy that .NET expands.</summary>
    private static string[] Copies(string generated) => [.. CopyDeclaration().Matches(generated).Select(static match => match.Groups[1].Value)];

    /// <summary>Returns the functions whose copies another function calls.</summary>
    private static string[] ExpandedIn(string generated, string function) =>
        [.. CopyCall().Matches(BodyOf(generated, function)).Select(static match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>Returns the operations of a list that a function has.</summary>
    private static string ListOperations(string generated, string function) =>
        string.Join(' ', ListOperation().Matches(BodyOf(generated, function)).Select(static match => match.Groups[1].Value));

    private static string BodyOf(string generated, string function)
    {
        var match = Regex.Match(generated, $@"^    (?:\[[^\n]*\] )?(?:public|internal|private) [^\n]* {function}\([^\n]*\n    {{.*?^    }}\r?$", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.True(match.Success, generated);
        return match.Value;
    }

    [GeneratedRegex(@"AggressiveInlining\)\] [^(]*?(\w+)__velaExpanded")]
    private static partial Regex CopyDeclaration();

    [GeneratedRegex(@"\.((?:Append|Pop)\w*)\(")]
    private static partial Regex ListOperation();

    [GeneratedRegex(@"(\w+)__velaExpanded[<(]")]
    private static partial Regex CopyCall();
}
