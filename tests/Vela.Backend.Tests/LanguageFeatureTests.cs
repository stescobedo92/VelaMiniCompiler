using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class LanguageFeatureTests
{
    [Fact]
    public async Task LogicalOperatorsShortCircuitAndFollowCPrecedence()
    {
        var lines = await RunAsync("""
            fn touch(result: Bool) -> Bool {
                print("evaluated");
                return result;
            }

            fn main() -> Void {
                let age: Int = 20;
                let blocked: Bool = false;
                print(age >= 18 && !blocked);
                print(false && touch(true));
                print(true || touch(false));
                print(false || touch(true));
                print(true || false && false);
                print(!(age == 20) || age < 30 && !blocked);
                if age > 65 || age < 18 {
                    print("discount");
                } else if !blocked && age != 0 {
                    print("regular");
                }
            }
            """);

        // touch runs only for `false || touch(true)`: the other two calls are short-circuited.
        Assert.Equal(["True", "False", "True", "evaluated", "True", "True", "True", "regular"], lines);
    }

    [Fact]
    public async Task ALocalFunctionValueHidesTheFunctionWithItsName()
    {
        var lines = await RunAsync("""
            fn apply(x: Int) -> Void {
                print("global");
            }

            fn call(apply: Fn<(Int), Int>) -> Int {
                return apply(1);
            }

            fn main() -> Void {
                apply(0);
                print(call(fn(x: Int) -> Int { return x + 1; }));
                let apply = fn(x: Int) -> Text { return "local"; };
                let print_it = fn(text: Text) -> Text { return text + "!"; };
                print(print_it(apply(2)));
            }
            """);

        Assert.Equal(["global", "2", "local!"], lines);
    }

    [Fact]
    public async Task AnExpressionContinuesOnTheNextLineAndCallsAcceptAnyTypeArgument()
    {
        var lines = await RunAsync("""
            fn main() -> Void
            {
                let pairs = Vector<(Int, Text)>();
                pairs.append((1, "one"));
                let actions = Vector<Fn<(Int), Int>>();
                actions.append(fn(x: Int) -> Int { return x * 10; });

                let action = actions[0];
                let (number, name) = pairs[0];
                let total = action(number)
                    + action(
                        2
                    )
                    - 5;
                if total > 20
                    && name == "one"
                {
                    print(name
                        + " "
                        + $"{total}");
                }
            }
            """);

        Assert.Equal(["one 25"], lines);
    }

    [Fact]
    public async Task RemainderAndCompoundAssignmentEvaluateTargetsOnce()
    {
        var lines = await RunAsync("""
            class Counter(start: Int) {
                var value: Int = start;

                fn bump() -> Int {
                    self.value += 1;
                    return self.value;
                }
            }

            fn pick(label: Text, index: Int) -> Int {
                print(label);
                return index;
            }

            fn main() -> Void {
                var total: Int = 10;
                total += 5;
                total -= 3;
                total *= 4;
                total /= 6;
                total %= 5;
                print(total);

                var values = List<Int>();
                values.append(1);
                values.append(2);
                values[pick("index-evaluated", 1)] += 40;
                print(values[1]);

                var name: Text = "Ve";
                name += "la";
                print(name);

                var ages = HashMap<Text, Int>();
                ages["ada"] = 35;
                ages["ada"] += 1;
                print(ages["ada"]);

                let counter = Counter(41);
                print(counter.bump());
                print(17 % 5);
                print(-17 % 5);
                let divisor: Int = 4;
                print(10 % divisor);
                print(7.5 % 2.0);
            }
            """);

        Assert.Equal(["3", "index-evaluated", "42", "Vela", "36", "42", "2", "-2", "2", "1.5"], lines);
    }

    [Fact]
    public async Task NumericLiteralsCarryTheirTypes()
    {
        var lines = await RunAsync("""
            fn main() -> Void {
                let mask: Int = 0xFF;
                let flags: Int = 0b1010;
                let population: Long = 8_100_000_000L;
                let limit: UInt = 4_000_000_000u;
                let tiny: Double = 2.5e-3;
                let ratio: Float = 0.5f;
                let price: Decimal = 19.99m;
                let offset: Long = -40L;
                print(mask + flags);
                print(population + offset);
                print(limit);
                print(tiny * 1_000.0);
                print(ratio * 4.0f);
                print(price * 3);
            }
            """);

        Assert.Equal(["265", "8099999960", "4000000000", "2.5", "2", "59.97"], lines);
    }

    [Theory]
    [InlineData("let big: Int = 3000000000;", "Add an 'L' suffix for a Long literal, for example 3000000000L.")]
    [InlineData("let big: UInt = 5_000_000_000u;", "Use an 'L' suffix for a Long literal.")]
    public void OutOfRangeIntegerLiteralsSuggestASuffix(string statement, string help)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statement} }}", "literal.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "VEL3008" && diagnostic.Help == help);
    }

    [Fact]
    public async Task RangeLoopsCountWithoutAllocatingOrOverflowing()
    {
        var lines = await RunAsync("""
            fn bound(label: Text, value: Int) -> Int {
                print(label);
                return value;
            }

            fn main() -> Void {
                var total: Int = 0;
                for i in bound("start", 0)..bound("end", 5) {
                    if i == 2 {
                        continue;
                    }

                    total += i;
                }

                print(total);
                var countdown: Int = 0;
                for i in 10..=0 step -5 {
                    countdown = countdown * 100 + i;
                }

                print(countdown);
                var edge: Long = 0L;
                for i in 2147483645..=2147483647 {
                    edge += Long(i);
                }

                print(edge);
                var big: Long = 0L;
                for i in 0L..9_000_000_000L step 3_000_000_000L {
                    big += i;
                }

                print(big);
                for i in 3..3 {
                    print("never");
                }
            }
            """);

        Assert.Equal(["start", "end", "8", "100500", "6442450938", "9000000000"], lines);
    }

    [Theory]
    [InlineData("let r = 0..3;", "A range is only valid as the collection of a for loop.")]
    [InlineData("for i in 0.0..3.0 { }", "Range bounds and steps must be Int or Long, but found Double.")]
    [InlineData("for i in 0..3 step 0 { }", "A range step cannot be zero.")]
    public void InvalidRangesReportDiagnostics(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statement} }}", "range.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Message == message);
    }

    [Fact]
    public void ExclusiveUnitStepRangesUseTheCanonicalCSharpLoop()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { for i in 0..10 { print(i); } }", "range.vela"));

        Assert.False(compilation.HasErrors);
        Assert.Contains("for (int __velaRangeValue0 = __velaRangeStart0; __velaRangeValue0 < __velaRangeEnd0; __velaRangeValue0++)", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaRange.Count", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InterpolatedStringsFormatWithTheInvariantCulture()
    {
        var lines = await RunAsync("""
            fn label(value: Int) -> Text {
                return $"<{value}>";
            }

            fn main() -> Void {
                let name: Text = "Ada";
                let age: Int = 36;
                let ratio: Double = 1.5;
                let price: Decimal = 19.99m;
                print($"Hola {name}, tienes {age} anios y {ratio}");
                print($"{price * 2} {age > 18 && ratio < 2.0} {label(age + 1)}");
                print($"{{literal}} \"quoted\" {name}");
                print($"sin huecos");
            }
            """);

        Assert.Equal(["Hola Ada, tienes 36 anios y 1.5", "39.98 True <37>", "{literal} \"quoted\" Ada", "sin huecos"], lines);
    }

    [Fact]
    public void AnInterpolatedStringCanContainAFunction() =>
        Assert.Equal("<6> 7", GeneratedProgram.RunBothWays("""
            fn apply(value: Int, change: Fn<(Int), Int>) -> Int { return change(value); }

            fn main() -> Void {
                print($"<{apply(3, fn(value: Int) -> Int {
                    let twice = value * 2;
                    return twice;
                })}> {apply(6, fn(value: Int) -> Int { return value + 1; })}");
            }
            """).TrimEnd());

    [Fact]
    public void VoidValuesCannotBeInterpolated()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn nothing() -> Void { } fn main() -> Void { print($\"{nothing()}\"); }", "interp.vela"));

        Assert.Contains(compilation.Diagnostics, static diagnostic => diagnostic.Code == "VEL3033");
    }

    [Fact]
    public async Task ConstantsAreSubstitutedAndFolded()
    {
        var lines = await RunAsync("""
            const SECONDS_PER_DAY: Long = MINUTES * 60 * 24;
            const MINUTES: Int = 60;
            const GREETING: Text = "Hola" + ", " + "Vela";
            const DEBUG: Bool = !false && true;
            const RATE: Double = -0.5;

            fn main() -> Void {
                const LIMIT: Int = MINUTES / 4;
                var total: Int = 0;
                for i in 0..LIMIT {
                    total += i;
                }

                print(SECONDS_PER_DAY);
                print(GREETING);
                print(DEBUG);
                print(RATE);
                print(total);
            }
            """);

        Assert.Equal(["86400", "Hola, Vela", "True", "-0.5", "105"], lines);
    }

    [Fact]
    public void ConstantValuesAreInlinedWithoutRuntimeCalls()
    {
        var compilation = VelaCompiler.Compile(new SourceText("const SIZE: Int = 16 * 1024; fn main() -> Void { let bytes: Long = SIZE; print(bytes); }", "const.vela"));

        Assert.False(compilation.HasErrors);
        Assert.Contains("long bytes = 16384L;", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaNumeric", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("const A: Int = B; const B: Int = A; fn main() -> Void { }", "VEL3034", "depends on itself")]
    [InlineData("fn seed() -> Int { return 1; } const X: Int = seed(); fn main() -> Void { }", "VEL3034", "compile-time constant")]
    [InlineData("fn main() -> Void { var n: Int = 1; const X: Int = n; }", "VEL3034", "compile-time constant")]
    [InlineData("const X: Int = 1; fn main() -> Void { X = 2; }", "VEL3004", "Cannot assign to constant 'X'.")]
    [InlineData("fn main() -> Void { const X: Int = 1; X = 2; }", "VEL3004", "immutable binding 'X'")]
    public void InvalidConstantsReportDiagnostics(string code, string diagnosticCode, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "const.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == diagnosticCode && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("print(2147483647 + 1);", "always overflows Int")]
    [InlineData("print(10 / 0);", "always divides by zero")]
    [InlineData("print(10 % (5 - 5));", "always divides by zero")]
    public void CertainConstantFailuresProduceWarnings(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statement} }}", "const.vela"));

        Assert.False(compilation.HasErrors);
        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "VELW004" && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task MatchAndIfExpressionsProduceValues()
    {
        var lines = await RunAsync("""
            enum State { Ready, Running, Failed }

            const TEAPOT: Int = 418;

            fn describe(state: State) -> Text {
                return match state {
                    case State.Ready => "ready",
                    case State.Running => "running",
                    case State.Failed => "failed",
                };
            }

            fn status(code: Int) -> Text {
                return match code {
                    case 200 => "ok",
                    case TEAPOT => "teapot",
                    default => "other",
                };
            }

            fn main() -> Void {
                print(describe(State.Running));
                print(status(418));
                print(status(500));

                let found: Int? = some<Int>(41);
                let next: Int = match found {
                    case Some(value) => value + 1,
                    case None => 0,
                };
                print(next);

                let parsed: Result<Int, Text> = err<Int, Text>("bad input");
                print(match parsed { case Ok(value) => $"value {value}", case Err(problem) => $"error: {problem}" });

                let score: Int = 85;
                let grade: Text = if score >= 90 { "A" } else if score >= 80 { "B" } else { "C" };
                print(grade);
                let wide: Double = if score > 50 { 1 } else { 0.5 };
                print(wide);
            }
            """);

        Assert.Equal(["running", "teapot", "other", "42", "error: bad input", "B", "1"], lines);
    }

    [Theory]
    [InlineData(false, "((light) switch { global::Vela.Generated.Light.Red => global::Vela.Generated.Light.Green, global::Vela.Generated.Light.Green => global::Vela.Generated.Light.Red, _ => throw new InvalidOperationException(")]
    [InlineData(true, "((light) switch { global::Vela.Generated.Light.Red => global::Vela.Generated.Light.Green, _ => global::Vela.Generated.Light.Red, })")]
    public void MatchExpressionsLowerToSwitchExpressionsWithConstantPatterns(bool optimize, string expected)
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            enum Light { Red, Green }
            fn next(light: Light) -> Light {
                return match light { case Light.Red => Light.Green, case Light.Green => Light.Red };
            }
            """, "light.vela"), new VelaCompileOptions { Optimize = optimize });

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        Assert.Contains(expected, compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("enum E { A, B } fn main() -> Void { let e = E.A; print(match e { case E.A => 1 }); }", "VEL3024", "not exhaustive; missing: B")]
    [InlineData("fn main() -> Void { let n = 1; print(match n { case 1 => \"one\", default => 2 }); }", "VEL3002", "Type mismatch")]
    [InlineData("fn nothing() -> Void { } fn main() -> Void { let n = 1; let x = if n > 0 { nothing() } else { nothing() }; }", "VEL3035", "must produce a value")]
    [InlineData("fn main() -> Void { let n = 1; let x = if n > 0 { 1 }; }", "P017", "requires an else branch")]
    public void InvalidMatchAndIfExpressionsReportDiagnostics(string code, string diagnosticCode, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "expressions.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == diagnosticCode && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnumsWithDataAreValueTypesWithPatternMatching()
    {
        var lines = await RunAsync("""
            enum Shape {
                Circle(radius: Double),
                Rect(width: Double, height: Double),
                Empty,
            }

            fn area(shape: Shape) -> Double {
                match shape {
                    case Circle(r) { return 3.0 * r * r; }
                    case Shape.Rect(w, h) { return w * h; }
                    case Shape.Empty { return 0.0; }
                }
            }

            fn label(shape: Shape) -> Text {
                return match shape {
                    case Circle(_) => "circle",
                    case Rect(w, _) => $"rect {w}",
                    case Shape.Empty => "empty",
                };
            }

            fn main() -> Void {
                let circle = Shape.Circle(2.0);
                let square = Shape.Rect(width: 3.0, height: 3.0);
                print(area(circle));
                print(area(square));
                print(area(Shape.Empty));
                print(label(square));
                print(circle);
                print(square == Shape.Rect(3.0, 3.0));
                print(square != Shape.Rect(3.0, 4.0));
                var counts = HashMap<Shape, Int>();
                counts[Shape.Empty] = 1;
                counts[Shape.Circle(1.0)] = 2;
                print(counts[Shape.Circle(1.0)]);
            }
            """);

        Assert.Equal(["12", "9", "0", "rect 3", "Circle(radius: 2)", "True", "True", "2"], lines);
    }

    [Fact]
    public async Task BareEnumMembersMatchInStatementsAndExpressions()
    {
        var lines = await RunAsync("""
            enum Color { Red, Green, Blue }

            enum Shape {
                Circle(radius: Double),
                Empty,
            }

            fn describe(color: Color) -> Text {
                return match color {
                    case Red => "warm",
                    case Green => "fresh",
                    case Color.Blue => "cold",
                };
            }

            fn size(shape: Shape) -> Double {
                match shape {
                    case Circle(r) { return r; }
                    case Empty { return 0.0; }
                }
            }

            fn main() -> Void {
                print(describe(Color.Red));
                print(describe(Color.Blue));
                match Color.Green {
                    case Red { print("r"); }
                    case Green { print("g"); }
                    case Blue { print("b"); }
                }

                print(size(Shape.Empty));
                print(match Shape.Circle(1.5) { case Empty => "none", case Circle(r) => $"r={r}" });
            }
            """);

        Assert.Equal(["warm", "cold", "g", "0", "r=1.5"], lines);
    }

    [Theory]
    [InlineData("enum Color { Red, Green } fn f(c: Color) -> Int { return match c { case Red => 1, case Red => 2, case Green => 3 }; } fn main() -> Void { }", "Duplicate match pattern")]
    [InlineData("enum Color { Red, Green } fn f(c: Color) -> Int { return match c { case Red => 1 }; } fn main() -> Void { }", "missing: Green.")]
    [InlineData("enum Color { Red, Green } const Purple: Int = 1; fn f(c: Color) -> Int { return match c { case Purple => 1, default => 2 }; } fn main() -> Void { }", "'Purple' is not a member of enum 'Color'")]
    [InlineData("enum Shape { Circle(radius: Double), Empty } fn f(s: Shape) -> Int { return match s { case Empty => 1, case Shape.Empty => 2, default => 3 }; } fn main() -> Void { }", "Duplicate match pattern")]
    public void BareEnumMemberPatternsKeepExhaustivenessAndDuplicateChecks(string code, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "bare.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "VEL3024" && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RecordsCanContainTypesThatAreNotPublic()
    {
        var lines = await RunAsync("""
            enum Status { Open, Closed }
            enum Shape { Circle(radius: Int), Empty }
            interface Named { fn name() -> Text; }
            class Box(label: Text) implements Named { public fn name() -> Text { return "box " + label; } }
            struct Point { x: Int; }
            record Drawing { status: Status; shape: Shape; box: Box; point: Point; named: Named; }
            fn main() -> Void {
                let box = Box("4");
                let drawing = Drawing(Status.Open, Shape.Circle(3), box, Point(5), box);
                print(drawing.status == Status.Open);
                print(drawing.shape);
                print(drawing.box.name());
                print(drawing.point.x);
                print(drawing.named.name());
            }
            """);

        Assert.Equal(["True", "Circle(radius: 3)", "box 4", "5", "box 4"], lines);
    }

    [Fact]
    public async Task TuplesAreDeclaredTypes()
    {
        var lines = await RunAsync("""
            record Range { limits: (Int, Int); }
            enum Size { Small, Large }
            fn limits(size: Size) -> (Int, Int) {
                return match size { case Size.Small => (0, 9), case Size.Large => (10, 99) };
            }
            fn width(range: (Int, Int)) -> Int { let (low, high) = range; return high - low; }
            fn named<T>(value: T) -> (Text, T) { return ("value", value); }
            fn main() -> Void {
                print(width(limits(Size.Large)));
                let pairs: List<(Text, Int)> = [("a", 1), ("b", 2)];
                for pair in pairs { let (name, value) = pair; print($"{name}{value}"); }
                let (label, content) = named<Bool>(true);
                print($"{label}={content}");
                let (first, last) = Range((3, 4)).limits;
                print(first + last);
                let (low, _high) = match some<Size>(Size.Small) { case Some(size) => limits(size), case None => (5, 5) };
                print(low);
            }
            """);

        Assert.Equal(["89", "a1", "b2", "value=True", "7", "0"], lines);
    }

    [Fact]
    public async Task ReservedWordsOfCSharpAreOrdinaryNames()
    {
        var lines = await RunAsync("""
            record params { object: Int; string: Text; }
            enum event { checked, virtual(out: Int) }
            class Base(lock: Int, params: params) {
                private var ref: Int = lock;
                public fn sealed(int: Int) -> Int { self.ref += int; return self.ref + lock + params.object; }
            }
            fn using(short: Int, byte: Int = 2) -> Int { let long = short * byte; return long; }
            fn main() -> Void {
                let base = Base(1, params(3, "text"));
                print(base.sealed(4));
                print(using(short: 5));
                let add = fn(namespace: Int) -> Int { return namespace + base.sealed(0); };
                print(add(1));
                let volatile = event.virtual(7);
                match volatile { case event.virtual(out) { print(out); } case event.checked { print("no"); } }
            }
            """);

        Assert.Equal(["9", "10", "10", "7"], lines);
    }

    [Fact]
    public async Task FunctionNamesAreTypedValues()
    {
        var lines = await RunAsync("""
            record Item { id: Int; }
            fn double(value: Int) -> Int { return value * 2; }
            fn show(value: Int) -> Void { print(value); }
            fn make(id: Int, _name: Text) -> Item { return Item(id); }
            async fn later(value: Int) -> Int { return value + 1; }
            fn apply(action: Fn<(Int), Int>, value: Int) -> Int { return action(value); }
            class Runner() { public fn run() -> Int { return apply(double, 5); } }
            async fn main() -> Void {
                let twice = double;
                let report: Fn<(Int), Void> = show;
                let create = make;
                let wait = later;
                print(twice(4));
                report(apply(double, 3));
                print(create(7, "x").id);
                print(await wait(1));
                print(Runner().run());
            }
            """);

        Assert.Equal(["8", "6", "7", "2", "10"], lines);
    }

    [Fact]
    public void AFunctionNameOfAnotherTypeIsAMismatch()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn shout(value: Text) -> Text { return value; }
            fn apply(action: Fn<(Int), Int>) -> Int { return action(1); }
            fn main() -> Void { print(apply(shout)); }
            """, "mismatch.vela"));

        var error = Assert.Single(compilation.Diagnostics);
        Assert.Equal("VEL3002", error.Code);
        Assert.Equal("Type mismatch: expected Fn<Int, Int>, found Fn<Text, Text>.", error.Message);
    }

    [Fact]
    public void EnumVariantsShareFieldSlotsByType()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            enum Shape { Circle(radius: Double), Rect(width: Double, height: Double), Label(text: Text) }
            fn main() -> Void { print(Shape.Circle(1.0)); }
            """, "slots.vela"));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        Assert.Contains("public readonly struct Shape : IEquatable<Shape>", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("internal readonly double __velaSlot0;", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("internal readonly double __velaSlot1;", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("internal readonly string __velaSlot2;", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__velaSlot3", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("enum Tree { Leaf, Node(left: Tree, right: Tree) } fn main() -> Void { }", "VEL3036", "by value")]
    [InlineData("enum Tree { Leaf, Node(child: Tree?) } fn main() -> Void { }", "VEL3036", "by value")]
    [InlineData("enum S { A(x: Int, y: Int) } fn f(s: S) -> Int { match s { case A(x) { return x; } } } fn main() -> Void { }", "VEL3024", "has 2 field(s), but the pattern binds 1")]
    [InlineData("enum S { A(x: Int), B } fn f(s: S) -> Int { match s { case A(x) { return x; } } } fn main() -> Void { }", "VEL3024", "not exhaustive; missing: B")]
    [InlineData("enum S { A(x: Int), B } fn main() -> Void { let s: S = S.A; }", "VEL3002", "expected S, found Fn<Int, S>")]
    [InlineData("enum S { A(x: Int), B } fn main() -> Void { let s = S.B(); }", "VEL3006", "carries no data")]
    [InlineData("enum S { A(x: Int), B } fn main() -> Void { let s = S.C(1); }", "VEL3009", "has no variant 'C'")]
    [InlineData("enum S { A(x: Int), B } fn f(s: S) -> Void { switch s { default { } } } fn main() -> Void { }", "VEL3024", "Use match")]
    public void InvalidEnumsWithDataReportDiagnostics(string code, string diagnosticCode, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "adt.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == diagnosticCode && (diagnostic.Message + diagnostic.Help).Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void RecursionThroughAListIsAllowed()
    {
        var compilation = VelaCompiler.Compile(new SourceText("enum Tree { Leaf(value: Int), Node(children: List<Tree>) } fn main() -> Void { print(Tree.Leaf(1)); }", "tree.vela"));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
    }

    [Fact]
    public async Task ConstrainedGenericsInterfacesAndGeneralLambdasRun()
    {
        var lines = await RunAsync("""
            interface Named {
                fn name() -> Text;
            }

            class Dog(label: Text) implements Named {
                fn name() -> Text {
                    return label;
                }
            }

            record Point {
                x: Int;
                y: Int;
            }

            fn largest<T: Comparable>(a: T, b: T) -> T {
                if a > b {
                    return a;
                }

                return b;
            }

            fn sum<T: Numeric>(values: List<T>) -> T {
                var total: T = 0;
                for value in values {
                    total += value;
                }

                return total * 2 - total;
            }

            fn describe<T: Named>(item: T) -> Text {
                return $"I am {item.name()}";
            }

            fn same<T>(a: T, b: T) -> Bool {
                return a == b;
            }

            fn main() -> Void {
                print(largest(3, 7));
                print(largest("pera", "manzana"));
                let ints: List<Int> = [1, 2, 3, 4];
                let reals: List<Double> = [0.5, 0.25];
                print(sum(ints));
                print(sum(reals));
                print(describe(Dog("Rex")));
                let named: Named = Dog("Fido");
                print(named.name());
                print(same(1, 1));
                print(same("a", "b"));
                let combine: Fn<(Int, Int, Int), Int> = fn(a: Int, b: Int, c: Int) -> Int {
                    return a + b + c;
                };
                print(combine(1, 2, 3));
                let format: Fn<(Point), Text> = fn(p: Point) -> Text {
                    return $"({p.x}, {p.y})";
                };
                print(format(Point(1, 2)));
            }
            """);

        Assert.Equal(["7", "pera", "10", "0.75", "I am Rex", "Fido", "True", "False", "6", "(1, 2)"], lines);
    }

    [Fact]
    public void GenericConstraintsLowerToCSharpConstraintsOnlyWhereNeeded()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            interface Named { fn name() -> Text; }
            fn twice<T: Numeric>(value: T) -> T { return value + value; }
            fn label<T: Named>(item: T) -> Text { return item.name(); }
            fn biggest<T: Comparable>(a: T, b: T) -> T { if a < b { return b; } return a; }
            fn main() -> Void { print(twice(2)); }
            """, "constraints.vela"));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        Assert.Contains("twice<T>(T value) where T : global::System.Numerics.INumber<T>", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("label<T>(T item) where T : Named", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("biggest<T>(T a, T b)\r\n".Replace("\r\n", Environment.NewLine, StringComparison.Ordinal), compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaCompare.Compare(a, b) < 0", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("interface Named { fn name() -> Text; } class Dog(l: Text) { } fn largest<T: Comparable>(a: T, b: T) -> T { return a; } fn main() -> Void { let d = Dog(\"x\"); let e = largest(d, d); }", "VEL3037", "does not satisfy the 'Comparable' constraint")]
    [InlineData("fn add<T>(a: T, b: T) -> T { return a + b; } fn main() -> Void { }", "VEL3002", "requires a Numeric constraint")]
    [InlineData("fn less<T>(a: T, b: T) -> Bool { return a < b; } fn main() -> Void { }", "VEL3002", "requires a Comparable or Numeric constraint")]
    [InlineData("fn f<T: Sortable>(a: T) -> T { return a; } fn main() -> Void { }", "VEL3010", "Unknown constraint 'Sortable'")]
    [InlineData("interface Named { fn name() -> Text; } fn d<T: Named>(x: T) -> Text { return x.name(); } fn main() -> Void { let t = d(5); }", "VEL3037", "does not satisfy the 'Named' constraint")]
    [InlineData("fn main() -> Void { let f = fn(a: Int, b: Int, c: Int, d: Int, e: Int, f1: Int, g: Int, h: Int, i: Int, j: Int, k: Int, l: Int, m: Int, n: Int, o: Int, p: Int, q: Int) -> Int { return a; }; }", "VEL3030", "at most 16 parameters")]
    public void InvalidGenericsAndLambdasReportDiagnostics(string code, string diagnosticCode, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "generics.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == diagnosticCode && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void NonCapturingLambdasAreEmittedAsCacheableLambdaExpressions()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { let square: Fn<(Int), Int> = fn(x: Int) -> Int { return x * x; }; print(square(4)); }", "lambda.vela"));

        Assert.False(compilation.HasErrors);
        Assert.Contains("((Func<int, int>)((int x) =>", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new Func<", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let fixed: Int = 1; fixed += 1;", "VEL3004")]
    [InlineData("var total: Int = 1; let copy: Int = (total += 1);", "VEL3031")]
    [InlineData("var label: Text = \"a\"; label -= \"b\";", "VEL3002")]
    public void CompoundAssignmentReportsInvalidUses(string statements, string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statements} }}", "compound.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == code);
    }

    [Fact]
    public void RemainderConstantsFoldAndCompoundOperatorsReportTheirLocation()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn main() -> Void {
                var total: Int = 17 % 5;
                print(total);
            }

            fn reduce(start: Int, divisor: Int) -> Int {
                var total = start;
                total %= divisor;
                return total;
            }
            """, "remainder.vela"));

        Assert.False(compilation.HasErrors);
        Assert.Contains("int total = 2;", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("total = VelaNumeric.Remainder(total, divisor, \"remainder.vela:8:11\");", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("print(1 && true);", "Operator '&&' requires Bool operands, but found Int.")]
    [InlineData("print(!5);", "Operator '!' requires Bool operands, but found Int.")]
    public void LogicalOperatorsRequireBoolOperands(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statement} }}", "logical.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "VEL3002" && diagnostic.Message == message);
    }

    [Fact]
    public void SingleAmpersandIsBitwiseAndOnBool()
    {
        // Since bitwise operators landed, '&' is the non-short-circuit and on Bool.
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { print(true & false); }", "bitwise.vela"));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("(true & false)", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    internal static Task<string[]> RunAsync(string code) =>
        RunAsync(VelaCompiler.Compile(new SourceText(code, "feature.vela")));

    internal static async Task<string[]> RunAsync(VelaCompilation compilation)
    {
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));

        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new VelaBuildService(RuntimeProjectPath("Vela.Runtime"), httpRuntimeProjectPath: RuntimeProjectPath("Vela.Http.Runtime"),
                grpcRuntimeProjectPath: RuntimeProjectPath("Vela.Grpc.Runtime"), appRuntimeProjectPath: RuntimeProjectPath("Vela.App.Runtime")).WriteSourceProject(
                compilation,
                new BuildOptions("FeatureProgram", directory, Mode: ExecutableMode.FrameworkDependent));
            var result = await VelaBuildService.RunGeneratedProjectAsync(project);
            Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
            return result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static string RuntimeProjectPath(string project)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", project, project + ".csproj");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Unable to locate the Vela runtime project.");
    }
}
