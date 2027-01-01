using System.Diagnostics;
using System.Globalization;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>The generated code repeats types, constants and default values, so their size has a limit.</summary>
public sealed class CodeSizeTests
{
    private const int MaximumTypeLength = 8 * 1024;
    private const int MaximumLongCode = 4 * 1024 * 1024;
    private const int MaximumJoinedTexts = 8_000_000;

    /// <summary>Each copy of a line uses the one before it, <c>$</c>, several times, so the size grows with every line, <c>#</c>.</summary>
    [Theory]
    [InlineData("fn main() -> Void { let a0 = (1, 2);", "let a# = (a$, a$);", " }")]
    [InlineData("record Pair<A, B> { a: A; b: B; } fn main() -> Void { let a0 = 1;", "let a# = Pair(a$, a$);", " }")]
    [InlineData("fn main() -> Void { let a0 = 1;", "let a# = [[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[a$]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]];", " }")]
    [InlineData("fn twice<T>(x: T) -> ((T, T), (T, T)) { return ((x, x), (x, x)); } fn main() -> Void { let a0 = 1;", "let a# = twice(a$);", " }")]
    [InlineData("const A0: Text = \"0123456789\";", "const A#: Text = A$ + A$;", "fn main() -> Void { }")]
    [InlineData("const A0: Text = \"0123456789\";", "const A#: Text = (A$ + A$);", "fn main() -> Void { }")]
    [InlineData("fn main() -> Void { const A0 = \"0123456789\";", "const A# = if true { A$ + A$ } else { A$ };", " }")]
    [InlineData("fn f0(a: Int = 1) -> Int { return a; }", "fn f#(a: Int = f$() + f$()) -> Int { return a; }", "fn main() -> Void { }")]
    [InlineData("fn f0(a: Int = 1) -> Int { return a; }", "fn f#(a: Int = f$() & f$()) -> Int { return 1; }", "fn main() -> Void { print(f80()); }")]
    public void AProgramThatNeedsTooMuchCodeHasOneError(string before, string line, string after) =>
        AssertSize(Repeat(before, line, after), isError: true);

    [Theory]
    [InlineData("fn main() -> Void { let a0 = 1;", "let a# = fn(x: Int) -> Int { let _y = (a$, (a$, a$)); return x; }; let b# = (a#, a$);", " let _x = ([(b1, b2), (b1, b2)], [1]); }")]
    [InlineData("const A0: Bool = true;", "const A#: Bool = A$ && A$;", "fn main() -> Void { }")]
    [InlineData("const B: Bool = true; const A0: Text = \"\";", "const A#: Text = if B { A$ + A$ } else { A$ };", "fn main() -> Void { }")]
    [InlineData("const B: Bool = true; const A0: Double = 1.5;", "const A#: Double = if B { A$ } else { A$ };", "fn main() -> Void { }")]
    [InlineData("fn f(a0: Bool = true", ", a#: Bool = a$ && a$", ") -> Bool { return a80; } fn main() -> Void { print(f()); }")]
    [InlineData("fn f(a0: Text = \"0123456789\"", ", a#: Text = a$ + a$", ") -> Text { return a80; } fn main() -> Void { print(f(\"\")); }")]
    public void TheCodeOfAValueDoesNotGrowWithItsUses(string before, string line, string after)
    {
        var compilation = Compile(Repeat(before, line, after));

        Assert.DoesNotContain(compilation.Diagnostics, static item => !item.Code.StartsWith("VELW", StringComparison.Ordinal));
        Assert.InRange(compilation.GeneratedSource!.Length, 1, 100_000);
    }

    [Theory]
    [InlineData(MaximumTypeLength, false)]
    [InlineData(MaximumTypeLength + 1, true)]
    public void ATypeHasALimit(int length, bool isError)
    {
        var name = new string('N', length);

        AssertSize($$"""record {{name}} { value: Int; } fn main() -> Void { let _a = {{name}}(1); }""", isError);
    }

    [Theory]
    [InlineData(MaximumLongCode / MaximumTypeLength, false)]
    [InlineData((MaximumLongCode / MaximumTypeLength) + 1, true)]
    public void TheTypesOfAProgramHaveALimit(int expressions, bool isError)
    {
        var name = new string('N', MaximumTypeLength);
        var uses = Repeat(string.Empty, " let _a# = a;", string.Empty, expressions - 1);

        AssertSize($$"""record {{name}} { value: Int; } fn main() -> Void { let a = {{name}}(1);{{uses}} }""", isError);
    }

    [Theory]
    [InlineData("x: T, y: List<(T, T)>", "a, []")]
    [InlineData("y: List<(T, T)>, x: T", "[], a")]
    [InlineData("x: T, y: List<(T, T)> = []", "a")]
    [InlineData("y: (T, T)?, x: T, z: Int = if y == nil { 1 } else { 2 }", "nil, a")]
    public void TheTypeOfAParameterHasALimit(string parameters, string arguments)
    {
        AssertSize(Program(100), isError: false);
        AssertSize(Program(MaximumTypeLength - 1), isError: true);

        string Program(int length)
        {
            var name = new string('N', length);
            return $$"""
                record {{name}} { value: Int; }
                fn call<T>({{parameters}}) -> Int { return 1; }
                fn main() -> Void { let a = {{name}}(1); print(call({{arguments}})); }
                """;
        }
    }

    [Fact]
    public void AnArgumentHasNoCodeWhenTheTypeOfItsParameterIsTooLarge()
    {
        var name = new string('N', MaximumTypeLength - 1);

        AssertSize(
            $"record {name} {{ value: Int; }} fn call<T>(x: T, y: List<(T, T)>) -> Int {{ return 1; }} fn main() -> Void {{ let a = {name}(1); print(call<{name}>(a, [missing])); }}",
            isError: true);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(1200, true)]
    public void TheDefaultValuesOfTheCallsHaveALimit(int calls, bool isError)
    {
        var value = string.Join(", ", Enumerable.Repeat("1000000", 500));

        AssertSize(
            $"fn large(values: List<Int> = [{value}]) -> Int {{ return values.count; }} fn main() -> Void {{ {string.Concat(Enumerable.Repeat("print(large()); ", calls))} }}",
            isError);
    }

    /// <summary>The compiler emits a default value in each call that uses it, and it has the same error or warning each time.</summary>
    [Theory]
    [InlineData("missing(f$(), f$())", "VEL3005", 80)]
    [InlineData("f$(1, 2, f$()) + f$()", "VEL3023", 160)]
    [InlineData("f$(b: f$()) + f$(b: 1)", "VEL3023", 160)]
    [InlineData("g(f$(), f$(), f$())", "VEL3023", 240)]
    [InlineData("1 / 0", "VELW004", 80)]
    [InlineData("\"one\"", "VEL3002", 80)]
    public void ADefaultValueReportsItsErrorsOnce(string value, string code, int count)
    {
        var diagnostics = Compile(Repeat(
            "fn g() -> Int { return 1; } fn f0(a: Int = 1) -> Int { return a; }",
            $"fn f#(a: Int = {value}) -> Int {{ return a; }} fn call#() -> Int {{ return f#() + f#(); }}",
            "fn main() -> Void { }")).Diagnostics;

        Assert.Equal(count, diagnostics.Count);
        Assert.All(diagnostics, item => Assert.Equal(code, item.Code));
    }

    /// <summary>The first call is before the declaration, in code that the compiler tries to write in two ways.</summary>
    [Theory]
    [InlineData("print(missing); let values = [1, 2]; var total = 0; for value in values { total += value * next(); } print(total);")]
    [InlineData("print(missing); print(shifted(2));")]
    public void ADefaultValueKeepsItsErrorWhenACallHasItFirst(string body)
    {
        var errors = Compile(
            $"fn main() -> Void {{ {body} }} fn shifted(x: Int) -> Int {{ return x + next(); }} fn next(a: Int = unknown) -> Int {{ return a; }}").Diagnostics;

        Assert.Single(errors, static item => item.Message.Contains("missing", StringComparison.Ordinal));
        Assert.Single(errors, static item => item.Message.Contains("unknown", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fn next(a: Int = next()) -> Int { return a; }", 1)]
    [InlineData("fn next(a: Int = other()) -> Int { return a; } fn other(a: Int = next()) -> Int { return a; }", 2)]
    [InlineData("fn next(a: Int = Item().value) -> Int { return a; } class Item(start: Int = next()) { value: Int = start; }", 2)]
    [InlineData("class Item(start: Int = Item(1).read()) { fn read(by: Int = Item().read(2)) -> Int { return by + start; } }", 2)]
    public void ADefaultValueThatUsesItselfIsAnError(string declarations, int count)
    {
        var diagnostics = Compile($"{declarations} fn main() -> Void {{ }}").Diagnostics;

        Assert.InRange(diagnostics.Count, 1, count);
        Assert.All(diagnostics, static item => Assert.Equal(("VEL3023", "The default value of a parameter uses itself."), (item.Code, item.Message)));
    }

    /// <summary>
    /// The compiler emits a default value inside the call that uses it, and a long chain of them does not fit in the call
    /// stack. The limit counts the levels of all of them, because a short chain can have long expressions.
    /// </summary>
    [Theory]
    [InlineData("f$()", 200, false)]
    [InlineData("f$()", 300, true)]
    [InlineData("f$()", 20_000, true)]
    [InlineData("LEFTf$()RIGHT", 5, false)]
    [InlineData("LEFTf$()RIGHT", 6, true)]
    [InlineData("LEFTf$()RIGHT", 250, true)]
    public void TheDefaultValuesInsideOtherOnesHaveALimit(string value, int count, bool isError)
    {
        value = value.Replace("LEFT", string.Concat(Enumerable.Repeat("(1 + ", 45)), StringComparison.Ordinal).Replace("RIGHT", new string(')', 45), StringComparison.Ordinal);

        // The first call is before the declarations or after them.
        AssertSize(Chain(string.Empty, $"fn main() -> Void {{ print(f{count}()); }}"), isError);
        AssertSize(Chain($"fn main() -> Void {{ print(f{count}()); }}", string.Empty), isError);

        string Chain(string before, string after) => Repeat(
            $"{before} fn f0(a: Int = 1) -> Int {{ return a; }}", $"fn f#(a: Int = {value}) -> Int {{ return a; }}", after, count);
    }

    /// <summary>The parser already limits the levels of one default value.</summary>
    [Fact]
    public void ADefaultValueCanHaveAllTheLevelsOfASource() => AssertSize(
        $"fn same(a: Int) -> Int {{ return a; }} fn next(a: Int = {string.Concat(Enumerable.Repeat("same(", 400))}1{new string(')', 400)}) -> Int {{ return a; }} fn main() -> Void {{ print(next()); }}",
        isError: false);

    /// <summary>A thread can have a small stack, which has room for the levels of a normal program.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDefaultValuesInsideOtherOnesDoNotUseTheStackOfTheCaller(bool isProject)
    {
        var program = Repeat("fn f0(a: Int = 1) -> Int { return a; }", "fn f#(a: Int = f$()) -> Int { return a; }", "fn main() -> Void { print(f240()); }", count: 240);
        VelaCompilation? compilation = null;
        var thread = new Thread(() => compilation = isProject ? VelaCompiler.Compile([new VelaSourceDocument(new SourceText(program, "main.vela"))]) : Compile(program), maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();

        Assert.Empty(compilation!.Diagnostics);
    }

    /// <summary>Each statement adds levels to the type of the one before, so code without deep expressions can have a very deep type.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLevelsOfATypeDoNotUseTheStackOfTheCaller(bool isLibrary)
    {
        const string Wrap = "public fn wrap<T>(x: T) -> List<List<List<List<List<List<List<List<List<List<T>>>>>>>>>> { return [[[[[[[[[[x]]]]]]]]]]; }";
        var program = Repeat(Wrap + " public fn run() -> Int { let a0 = 1;", "let a# = wrap(a$);", " return a120.count; }" + (isLibrary ? string.Empty : " fn main() -> Void { print(run()); }"), count: 120);
        VelaCompilation? compilation = null;
        var thread = new Thread(() => compilation = isLibrary ? VelaCompiler.CompileLibrary(new SourceText(program, "types.vela"), "types").Compilation : Compile(program), maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Empty(compilation!.Diagnostics);
    }

    /// <summary>Each level of an expression copies the code of the call inside it, so a short program could need gigabytes.</summary>
    [Theory]
    [InlineData(1_048_572, false)]
    [InlineData(1_048_574, true)]
    public void TheDefaultValuesOfOneExpressionHaveALimit(int length, bool isError)
    {
        const int Levels = 126;
        var half = new string('x', length / 2);
        var print = $"print({new string('(', Levels)}join(){new string(')', Levels)}); ";

        // The next expression starts to count again.
        AssertSize($"fn join(a: Text = \"{half}\", b: Text = \"{half}\") -> Text {{ return a + b; }} fn main() -> Void {{ {print}{print}}}", isError);
    }

    /// <summary>Several calls of an expression can have together the code that one of them cannot.</summary>
    [Theory]
    [InlineData("f$() + f$()", 11, 1, 100, false)]
    [InlineData("f$() + f$()", 11, 26, 5, false)]
    [InlineData("f$() + f$()", 11, 26, 100, true)]
    [InlineData("f$() + f$()", 3, 4_000, 200, true)]
    public void TheCallsOfOneExpressionShareTheirLimit(string value, int count, int calls, int levels, bool isError)
    {
        var functions = string.Concat(Enumerable.Range(1, count).Select(index => $"fn f{index}(a: Int = {value.Replace("$", (index - 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)}) -> Int {{ return a; }} "));
        var list = $"[{string.Join(", ", Enumerable.Repeat($"f{count}()", calls))}].count";

        AssertSize($"fn f0(a: Int = 1) -> Int {{ return a; }} {functions}fn main() -> Void {{ print({new string('(', levels)}{list}{new string(')', levels)}); }}", isError);
    }

    /// <summary>The code of a function can be outside the code of the call that has it, and each copy of a default value repeats it.</summary>
    [Theory]
    [InlineData("[1].map(fn(x: Int) -> Int { return f$() + f$(); }).count", 30, 1, true)]
    [InlineData("[1].map(fn(x: Int) -> Int { return f$() + f$(); }).count", 10, 12, true)]
    [InlineData("[1].map(fn(x: Int) -> Int { return f$(); }).count", 30, 12, false)]
    [InlineData("run(fn(x: Int) -> Int { return f$() + f$(); })", 10, 12, true)]
    [InlineData("run(fn(x: Int) -> Int { let list = [2, 1]; list.sort_with(fn(a: Int, b: Int) -> Int { return b - a; }); return 1; })", 1, 400, false)]
    [InlineData("run(fn(x: Int) -> Int { let list = [2, 1]; list.sort_with(fn(a: Int, b: Int) -> Int { return b - a; }); return 1; })", 1, 4_200, true)]
    [InlineData("run(fn(x: Int) -> Int { let list = [2, 1]; var sum = 0; for i in list { sum += i * 3; } return sum; })", 1, 300, false)]
    [InlineData("run(fn(x: Int) -> Int { let list = [2, 1]; var sum = 0; for i in list { sum += i * 3; } return sum; })", 1, 3_300, true)]
    public void TheFunctionsInsideDefaultValuesHaveALimit(string value, int count, int calls, bool isError) =>
        AssertSize(
            Repeat(
                "fn run(f: Fn<(Int), Int>) -> Int { var sum = 0; for i in 0..3 { sum += f(i); } return sum; } fn f0(a: Int = 1) -> Int { return a; }",
                $"fn f#(a: Int = {value}) -> Int {{ return a; }}",
                $"fn main() -> Void {{ {string.Concat(Enumerable.Repeat($"print(f{count}()); ", calls))} }}",
                count),
            isError);

    /// <summary>A constant can be before the ones that it uses, and a long chain of them does not fit in the call stack.</summary>
    [Fact]
    public void AConstantCanStartALongChain()
    {
        const int Count = 20_000;
        var chain = string.Concat(Enumerable.Range(0, Count).Select(static index => $"const C{index}: Int = C{index + 1} + 1; "));

        AssertSize($"{chain}const C{Count}: Int = 1; fn main() -> Void {{ print(C0); }}", isError: false);

        var diagnostics = Compile($"{chain}const C{Count}: Int = C0; fn main() -> Void {{ }}").Diagnostics;
        Assert.Single(diagnostics, static item => item.Message == "Constant 'C0' depends on itself.");
    }

    /// <summary>The name of the module and the constant are different, so <c>First</c> does not use itself.</summary>
    [Fact]
    public void AConstantCanHaveTheNameOfAModule()
    {
        var diagnostics = VelaCompiler.Compile([
            new VelaSourceDocument(new SourceText("module limits; const Size: Int = 4;", "limits.vela")),
            new VelaSourceDocument(new SourceText("include limits as top; const First: Int = top.Size + 1; const top: Int = First; fn main() -> Void { print(top); }", "main.vela"))]).Diagnostics;

        Assert.Empty(diagnostics);
    }

    /// <summary>The compiler also evaluates the constants of two modules that import each other, which is an error.</summary>
    [Fact]
    public void AChainOfConstantsCanGoThroughTwoModules()
    {
        const int Count = 20_000;
        var first = string.Concat(Enumerable.Range(0, Count).Select(static index => $"const C{index}: Int = other.C{index} + 1; "));
        var second = string.Concat(Enumerable.Range(0, Count).Select(static index => $"const C{index}: Int = first.C{index + 1} + 1; "));

        var diagnostics = VelaCompiler.Compile([
            new VelaSourceDocument(new SourceText($"module first; include other; {first}const C{Count}: Int = 1;", "first.vela")),
            new VelaSourceDocument(new SourceText($"module other; include first; {second}", "other.vela"))]).Diagnostics;

        Assert.Equal(["VEL3042"], diagnostics.Select(static item => item.Code).Distinct());
    }

    /// <summary>Each default value adds little code to the one inside it, but each call has the code of all of them.</summary>
    [Fact]
    public void TheCodeOfTheDefaultValuesInsideOtherOnesHasALimit()
    {
        var program = Repeat(
            "fn f0(a: Int = 1) -> Int { return a; }",
            $"fn f#(a: Int = f$(), b: Text = \"{new string('b', 100)}\") -> Int {{ return a; }}",
            "fn main() -> Void { CALLS }",
            count: 40);

        AssertSize(program.Replace("CALLS", string.Concat(Enumerable.Repeat("print(f40()); ", 200)), StringComparison.Ordinal), isError: false);
        AssertSize(program.Replace("CALLS", string.Concat(Enumerable.Repeat("print(f40()); ", 2000)), StringComparison.Ordinal), isError: true);
    }

    /// <summary>Each lambda declares the same name in a separate block, and the compiler does not look at all of them for the next one.</summary>
    [Fact]
    public void ManyLambdasInDefaultValuesDoNotTakeLong()
    {
        var program = Repeat(
            "fn f0(a: Fn<(Int), Int> = fn(x: Int) -> Int { return x; }) -> Fn<(Int), Int> { return a; }",
            "fn f#(a: Fn<(Int), Int> = fn(x: Int) -> Int { return f$()(f$()(x)); }) -> Fn<(Int), Int> { return a; }",
            "fn main() -> Void { }",
            count: 30);

        // It takes about a second, and 50 when the compiler compares each name with all the others.
        var start = Stopwatch.GetTimestamp();
        AssertSize(program, isError: true);
        Assert.InRange(Stopwatch.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromSeconds(20));
    }

    /// <summary>Each default value can read all the parameters before it, but a call does not prepare them again for each one.</summary>
    [Fact]
    public void TheMemoryOfACallGrowsWithItsDefaultValues()
    {
        var parameters = string.Join(", ", Enumerable.Range(0, 1000).Select(static index => $"a{index}: Int = ONE"));
        var source = $"const ONE: Int = 1; fn many({parameters}) -> Int {{ return a0; }} fn main() -> Void {{ {string.Concat(Enumerable.Repeat("print(many()); ", 20))} }}";

        Assert.InRange(GeneratedProgram.MemoryOf(() => AssertSize(source, isError: false)), 1024 * 1024, 200L * 1024 * 1024);
    }

    /// <summary>The calls that a loop could expand have a mark until the whole program is written, which is not in its code.</summary>
    [Theory]
    [InlineData("List<Int>", "[", "next(1)", ", ", "]", "values.count", 450)]
    [InlineData("Int", "apply(fn(at: Int) -> Int { let all = [", "next(at)", ", ", "]; return all.count; })", "values", 350)]
    public void TheMarksOfTheCallsAreNotPartOfALongDefaultValue(string type, string start, string call, string separator, string end, string result, int uses)
    {
        const int calls = 1000;
        var value = start + string.Join(separator, Enumerable.Repeat(call, calls)) + end;
        var source = $"fn next(at: Int) -> Int {{ var after = at % 5; after += 1; return after; }} fn apply(action: Fn<(Int), Int>) -> Int {{ var sum = 0; for at in 0..3 {{ sum += action(at); }} return sum; }} fn many(values: {type} = {value}) -> Int {{ return {result}; }} fn main() -> Void {{ {string.Concat(Enumerable.Repeat("print(many()); ", uses))} }}";

        AssertSize(source, isError: false);
    }

    /// <summary>The compiler does not emit the expressions after the error, so it does not know which variables they use.</summary>
    [Fact]
    public void TheErrorOfASizeIsTheLastProblem()
    {
        var name = new string('N', MaximumTypeLength);
        var owned = Compile($"include vela.core.ownership as mem; record {name} {{ value: Int; }} class Stock(units: Int) {{ units: Int = units; }} fn use() -> Void {{ let _large: {name}? = nil; }} fn main() -> Void {{ let stock = mem.own(Stock(4)); let view = mem.borrow(stock); let next = mem.move(stock); print(view.units + next.units); }}").Diagnostics;
        Assert.Equal(["VEL3055"], owned.Select(static item => item.Code));

        var lines = "let values = [1, 2]; let total = Array<Int>(2); var sum = 0; for value in values { sum += value; } print(sum); print(missing); parallel.for_each(0..2, fn(index: Int) -> Void { total[index] = values.count; });";
        var diagnostics = Compile($"include vela.core.parallel as parallel; record {name} {{ value: Int; }} fn main() -> Void {{ let _large: {name}? = nil; {lines} }}").Diagnostics;

        Assert.Equal(["VEL3055"], diagnostics.Select(static item => item.Code));
    }

    /// <summary>The compiler does not prepare the rest of the calls after the error, and there can be thousands.</summary>
    [Fact]
    public void TheCallsAfterTheErrorOfASizeDoNotUseMemory()
    {
        var type = $"({string.Join(", ", Enumerable.Repeat($"({string.Join(", ", Enumerable.Repeat("(Int, Int, Int, Int, Int, Int, Int, Int)", 8))})", 4))})";
        var parameters = string.Join(", ", Enumerable.Range(0, 60).Select(index => $"a{index}: List<{type}> = []"));
        var source = $"fn many({parameters}) -> Int {{ return a0.count; }} fn main() -> Void {{ {string.Concat(Enumerable.Repeat("print(many()); ", 1000))} }}";

        Assert.InRange(GeneratedProgram.MemoryOf(() => AssertSize(source, isError: true)), 1024 * 1024, 500L * 1024 * 1024);
    }

    /// <summary>Many short default values with other ones inside are normal in a program with a user interface.</summary>
    [Fact]
    public void ManyCallsCanUseShortDefaultValuesWithOtherOnesInside() =>
        AssertSize($"{NestedDefaults} fn main() -> Void {{ {string.Concat(Enumerable.Repeat("print(button()); ", 3000))} }}", isError: false);

    [Fact]
    public void ADependencyOfAClassHasALimit()
    {
        var name = new string('N', MaximumTypeLength / 2);
        var parameters = string.Join(", ", Enumerable.Range(0, 1100).Select(static index => $"a{index}: List<T>"));

        AssertSize(
            $"include vela.core.di as di; record {name} {{ value: Int; }} class Large<T>({parameters}) {{ }} fn use(services: ServiceCollection) -> Void {{ di.add_singleton<Large<{name}>, Large<{name}>>(services); }} fn main() -> Void {{ }}",
            isError: true);
    }

    /// <summary>Each time that a program adds a class, the code of its constructor has all the dependencies.</summary>
    [Theory]
    [InlineData(10, false)]
    [InlineData(400, true)]
    public void TheConstructorsOfTheDependenciesHaveALimit(int registrations, bool isError)
    {
        var parameters = string.Join(", ", Enumerable.Range(0, 400).Select(static index => $"a{index}: Item"));

        AssertSize(
            $"include vela.core.di as di; class Item() {{ }} class Large({parameters}) {{ }} fn use(services: ServiceCollection) -> Void {{ {string.Concat(Enumerable.Repeat("di.add_singleton<Large>(services); ", registrations))} }} fn main() -> Void {{ }}",
            isError);
    }

    /// <summary>Two types with long names have the same short name in the messages, but they are not the same type.</summary>
    [Fact]
    public void ALongTypeKeepsItsIdentity()
    {
        var name = new string('N', 600);

        // The type of the value contains the enum after another type with the same short name.
        Assert.Contains(
            Compile($"record {name} {{ value: Int; }} enum Tree {{ Leaf, Node(value: (({name}, Int), ({name}, Tree))) }} fn main() -> Void {{ }}").Diagnostics,
            static item => item.Code == "VEL3036");
        AssertSize(
            $"record {name}A {{ value: Int; }} record {name}B {{ value: Int; }} interface Reader<T> {{ fn read() -> Int; }} class Both() implements Reader<{name}A>, Reader<{name}B> {{ fn read() -> Int {{ return 1; }} }} fn main() -> Void {{ print(Both().read()); }}",
            isError: false);
    }

    [Fact]
    public void AMessageShortensALongType()
    {
        var type = new string('(', 100) + "1, 2" + string.Concat(Enumerable.Repeat("), 3", 99)) + ")";

        var error = Assert.Single(Compile($"fn main() -> Void {{ let _a: Int = {type}; }}").Diagnostics, static item => item.Code == "VEL3002");

        Assert.Equal("Type mismatch: expected Int, found Tuple<...>.", error.Message);
    }

    [Theory]
    [InlineData("print(text.length(HALF + HALF));", "8000000")]
    [InlineData("print(text.length(HALF + (HALF + \"\")));", "8000000")]
    [InlineData("print(text.length(HALF + HALF + \"+\"));", null)]
    [InlineData("print(text.length(HALF + \"\")); print(text.length(HALF + \"+\"));", null)]
    public void TheTextsThatTheCompilerJoinsHaveALimit(string statements, string? expected)
    {
        var source = $$"""
            include vela.core.text as text;
            const PART: Text = "{{new string('x', MaximumJoinedTexts / 20)}}";
            fn main() -> Void { {{statements.Replace("HALF", "PART + PART + PART + PART + PART + PART + PART + PART + PART + PART", StringComparison.Ordinal)}} }
            """;

        if (expected is null)
        {
            AssertSize(source, isError: true);
        }
        else
        {
            Assert.Equal(expected, GeneratedProgram.Run(source, optimize: false).Trim());
        }
    }

    /// <summary>C# joins the constants that are next to each other in a sum, although the rest of the sum is not constant.</summary>
    [Theory]
    [InlineData("other", " + PART", "")]
    [InlineData("", "PART + (", "other", ")")]
    [InlineData("other + \"-\"", " + (PART)", "")]
    [InlineData("other", " + $\"{PART}\"", "")]
    public void ASumWithAValueDoesNotStoreItsTextsTogether(string before, string part, string after, string close = "")
    {
        var source = $$"""
            include vela.core.text as text;
            const PART: Text = "{{new string('x', MaximumJoinedTexts / 20)}}";
            fn join(other: Text) -> Int { return text.length({{before}}{{string.Concat(Enumerable.Repeat(part, 22))}}{{after}}{{string.Concat(Enumerable.Repeat(close, 22))}}); }
            fn main() -> Void { print(join("") >= {{MaximumJoinedTexts / 20 * 22}}); }
            """;

        Assert.Equal("True", Run(source, optimize: true));
    }

    /// <summary>The compiler emits some loops twice and keeps one of the two, so it can forget the errors of the other one.</summary>
    [Fact]
    public void AnOptimizationDoesNotHideTheError()
    {
        const string loop = """

            fn work(n: Int) -> Int {
                let p = VALUE;
                var total = 0;
                for x in 0..n {
                    let cr = Double(x) * 0.001 - 0.5;
                    var zr = 0.0;
                    var i = 0;
                    while zr * zr <= 4.0 && i < 50 {
                        zr = zr * zr + cr;
                        i += 1;
                    }
                    total += pick(p);
                }
                return total;
            }
            fn pick(value: NAME) -> Int { return value.value; }
            fn main() -> Void { print(work(100)); }
            """;
        var name = new string('N', MaximumTypeLength);
        var complete = Work(0)!;
        Assert.Contains("pick(", complete, StringComparison.Ordinal);

        const int uses = MaximumLongCode / MaximumTypeLength;
        var results = Enumerable.Range(uses - 12, 14).AsParallel().Select(Work).ToArray();

        Assert.Contains(results, static result => result is null);
        Assert.All(results, result => Assert.True(result is null || result == complete));

        // Returns the code of the function, or null when the program has the error.
        string? Work(int count)
        {
            var compilation = VelaCompiler.Compile(
                new SourceText(
                    $"record {name} {{ value: Int; }} fn pad(a: {name}) -> Void {{ {Repeat(string.Empty, "let _a# = a; ", string.Empty, count)} }}"
                        + loop.Replace("NAME", name, StringComparison.Ordinal).Replace("VALUE", name + "(7)", StringComparison.Ordinal),
                    "program.vela"),
                new VelaCompileOptions { Optimize = true });
            Assert.Equal(compilation.HasErrors ? 1 : 0, compilation.Diagnostics.Count(static item => !item.Code.StartsWith("VELW", StringComparison.Ordinal)));
            return compilation.GeneratedSource is { } generated ? generated[generated.IndexOf(" work(int n)", StringComparison.Ordinal)..] : null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AConstantWithLongCodeKeepsItsValue(bool optimize)
    {
        var text = new string('x', 300);
        var source = $$"""
            const LONG: Text = "{{text}}";
            const JOINED: Text = LONG + "-" + LONG;
            const CHOSEN: Text = if true { JOINED } else { "" };
            const FLAG: Bool = {{string.Join(" && ", Enumerable.Repeat("true", 60))}};
            fn same(value: Text, other: Text = value + "!") -> Bool { return value + "!" == other; }
            fn main() -> Void {
                const LOCAL = CHOSEN + "é\n";
                print(LOCAL == LONG + "-" + LONG + "é\n");
                print(match CHOSEN { case JOINED => 1, default => 2 });
                print(same(JOINED));
                print(!FLAG);
                print([LONG, LONG].count);
            }
            """;

        Assert.Equal("True 1 True False 2", Run(source, optimize));
        Assert.Equal(1, GeneratedProgram.Generate(source, optimize).Split($"\"{text}\"").Length - 1);
    }

    [Theory]
    [InlineData("record VelaConstants { value: Int; }", "let a = VelaConstants(1); print(a.value);")]
    [InlineData("enum VelaConstants { value }", "print(match VelaConstants.value { case VelaConstants.value => 1 });")]
    [InlineData("class VelaConstants(value: Int) { var size: Int = value; }", "let a = VelaConstants(1); print(a.size);")]
    [InlineData("fn VelaConstants() -> Int { return 1; }", "print(VelaConstants());")]
    [InlineData("const VelaConstants: Int = 1;", "print(VelaConstants);")]
    [InlineData("", "let VelaConstants = 1; print(VelaConstants);")]
    [InlineData("class Box(value: Int) { var VelaConstants: Int = value; fn read() -> Bool { return self.VelaConstants == 1 && LONG == LONG; } }", "print(if Box(1).read() { 1 } else { 2 });")]
    [InlineData("class Box() { fn VelaConstants() -> Int { return 1; } fn read() -> Int { return if LONG == LONG { self.VelaConstants() } else { 2 }; } }", "print(Box().read());")]
    [InlineData("class Box(VelaConstants: Int) { var value: Text = LONG; fn read() -> Int { return if self.value == LONG { VelaConstants } else { 2 }; } }", "print(Box(1).read());")]
    [InlineData("struct Box { VelaConstants: Int; fn read() -> Int { return if LONG == LONG { self.VelaConstants } else { 2 }; } }", "print(Box(1).read());")]
    [InlineData("interface Reader { fn VelaConstants() -> Int; } class Box() implements Reader { fn VelaConstants() -> Int { return if LONG == LONG { 1 } else { 2 }; } }", "print(Box().VelaConstants());")]
    [InlineData("fn read<VelaConstants>(value: VelaConstants) -> VelaConstants { print(if LONG == LONG { 1 } else { 2 }); return value; }", "let _a = read(1);")]
    public void AProgramCanUseTheNameOfTheClassOfTheConstants(string declaration, string statements)
    {
        var text = new string('x', 200);

        Assert.Equal($"1 {text}", Run($"const LONG: Text = \"{text}\"; {declaration} fn main() -> Void {{ {statements} print(LONG); }}", optimize: true));
    }

    /// <summary>C# does not accept the conversion of a number in a constant when it needs the runtime of Vela.</summary>
    [Theory]
    [InlineData("1.5f", "2.5", "1.5")]
    [InlineData("1", "2.5", "1")]
    [InlineData("1", "2.5f", "1")]
    [InlineData("1", "2.5m", "1")]
    [InlineData("1", "5L", "1")]
    [InlineData("ONE", "5L", "1")]
    [InlineData("3000000000U", "2.5", "3000000000")]
    [InlineData("1.5f", "2.5f", "1.5")]
    public void AConstantWithLongCodeCanConvertANumber(string first, string second, string expected)
    {
        var chain = $"if YES {{ {first} }} else {{ if NO {{ {first} }} else {{ if NO {{ {first} }} else {{ if NO {{ {first} }} else {{ {second} }} }} }} }}";
        var source = $$"""
            const YES: Bool = true;
            const NO: Bool = false;
            const ONE: Int = 1;
            const FIRST = {{chain}};
            const SECOND = if NO { {{second}} } else { if YES { FIRST } else { if NO { FIRST } else { FIRST } } };
            fn main() -> Void {
                const LOCAL = if YES { SECOND } else { {{chain}} };
                print(FIRST); print(SECOND); print(LOCAL);
            }
            """;

        foreach (var optimize in new[] { false, true })
        {
            Assert.Equal($"{expected} {expected} {expected}", Run(source, optimize));
        }
    }

    [Fact]
    public void ACaseWithALongConstantIsEqualToItsLiteral()
    {
        var literal = $"\"{new string('x', 200)}\"";

        AssertDuplicate("VEL3024", "let _b = match a { case LONG => 1, case LITERAL => 2, default => 3 };");
        AssertDuplicate("VEL3024", "match a { case LITERAL { print(1); } case LONG { print(2); } default { print(3); } }");
        AssertDuplicate("VEL3000", "switch a { case LONG { print(1); } case LITERAL { print(2); } default { print(3); } }");

        void AssertDuplicate(string code, string statement) => Assert.Contains(
            Compile($"const LONG: Text = {literal}; fn main() -> Void {{ let a = \"\"; {statement.Replace("LITERAL", literal, StringComparison.Ordinal)} }}").Diagnostics,
            item => item.Code == code && item.Message.StartsWith("Duplicate", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADefaultValueCanReadALongConstant(bool optimize)
    {
        var text = new string('x', 300);
        var source = $$"""
            include vela.core.text as text;
            fn join(a: Text = "{{text}}", b: Text = a + a, c: Bool = b == a + a) -> Int { return if c { text.length(b) } else { 0 }; }
            fn add(a: Int = 1, b: Int = a + a, c: Int = add_two(b) + add_two(b)) -> Int { return a + b + c; }
            fn add_two(a: Int, b: Int = a + 2) -> Int { return b; }
            fn main() -> Void { print(join()); print(join("ab")); print(add()); print(add(5)); }
            """;

        Assert.Equal("600 4 11 39", Run(source, optimize));
    }

    /// <summary>Each call of <c>button</c> has thirteen default values inside its own one.</summary>
    internal const string NestedDefaults = """
        record Border { width: Int; radius: Int; color: Text; }
        record Font { family: Text; size: Int; bold: Bool; }
        record Style { color: Text; padding: Int; left: Border; right: Border; font: Font; }
        fn border(width: Int = 1, radius: Int = 4, color: Text = "gray") -> Border { return Border(width, radius, color); }
        fn font(family: Text = "Inter", size: Int = 14, bold: Bool = false) -> Font { return Font(family, size, bold); }
        fn style(color: Text = "black", padding: Int = 8, left: Border = border(), right: Border = border(2), text: Font = font()) -> Style { return Style(color, padding, left, right, text); }
        fn button(look: Style = style()) -> Int { return look.padding; }
        """;

    private static string Repeat(string before, string line, string after, int count = 80) => before
        + string.Join(' ', Enumerable.Range(1, count).Select(index => line
            .Replace("#", index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("$", (index - 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))
        + after;

    private static VelaCompilation Compile(string source) => VelaCompiler.Compile(new SourceText(source, "program.vela"));

    private static string Run(string source, bool optimize) =>
        string.Join(' ', GeneratedProgram.Run(source, optimize).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static void AssertSize(string source, bool isError)
    {
        var errors = Compile(source).Diagnostics.Where(static item => !item.Code.StartsWith("VELW", StringComparison.Ordinal)).Select(static item => item.Code);
        Assert.Equal(isError ? ["VEL3055"] : [], errors);
    }
}
