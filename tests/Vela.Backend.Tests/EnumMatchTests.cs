using System.Globalization;
using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A match that names every member of an enum, whose last case takes the values that the others leave.</summary>
public sealed class EnumMatchTests
{
    private const string Impossible = "Unreachable exhaustive Vela match.";
    private const string InliningHint = "MethodImplOptions.AggressiveInlining)]";

    [Theory]
    [InlineData("return match shape { case Circle(r) => r, case Rect(w, h) => w * h, case Empty => 0 };")]
    [InlineData("return match shape { case Empty => 0, case Circle(_) => 1, case Rect(w, h) => w * h };")]
    [InlineData("return match light { case Red => 1, case Light.Green => 2 };")]
    [InlineData("match shape { case Circle(r) { return r; } case Rect(w, h) { return w * h; } case Empty { return 0; } }")]
    [InlineData("match light { case Green { return 2; } case Red { return 1; } }")]
    public void TheLastCaseOfAnEnumNeedsNoTest(string body)
    {
        var source = $$"""
            enum Shape { Circle(radius: Int), Rect(width: Int, height: Int), Empty }
            enum Light { Red, Green }
            fn pick(shape: Shape, light: Light) -> Int { {{body}} }
            fn main() -> Void { print(pick(Shape.Empty, Light.Red)); }
            """;
        Assert.DoesNotContain(Impossible, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.Contains(Impossible, GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        GeneratedProgram.RunBothWays(source);
    }

    /// <summary>.NET removes the second test by itself. Without it in the C#, a recursion over results took up to 14 % more time.</summary>
    [Theory]
    [InlineData("return match maybe { case Some(n) => n, case None => 0 };")]
    [InlineData("return match result { case Ok(n) => n, case Err(text) => 0 - 1 };")]
    [InlineData("match maybe { case None { return 0; } case Some(n) { return n; } }")]
    [InlineData("match result { case Err(text) { return 0 - 1; } case Ok(n) { return n; } }")]
    [InlineData("match flag { case true { return 1; } case false { return 0; } }")]
    public void AValueWithTwoStatesKeepsBothTests(string body)
    {
        var source = $$"""
            fn pick(maybe: Int?, result: Result<Int, Text>, flag: Bool) -> Int { {{body}} }
            fn main() -> Void { print(pick(nil, ok<Int, Text>(1), true)); print(pick(some<Int>(7), err<Int, Text>("no"), false)); }
            """;
        Assert.Contains(Impossible, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void EveryCaseKeepsItsResultInAnyPlace()
    {
        var output = GeneratedProgram.RunBothWays("""
            enum Shape { Circle(radius: Double), Rect(width: Double, height: Double), Empty }
            enum Light { Red, Green, Yellow }
            enum Only { One(value: Int) }
            enum Single { Alone }
            class Counter() { var calls: Int = 0; fn next() -> Only { self.calls += 1; return Only.One(self.calls); } fn alone() -> Single { self.calls += 1; return Single.Alone; } }

            fn first(shape: Shape) -> Text { return match shape { case Circle(r) => $"circle {r}", case Rect(w, h) => $"rect {w} {h}", case Empty => "empty" }; }
            fn second(shape: Shape) -> Text { return match shape { case Empty => "empty", case Circle(_) => "circle", case Shape.Rect(_, h) => $"rect {h}" }; }
            fn third(shape: Shape) -> Text { match shape { case Rect(w, _) { return $"rect {w}"; } case Shape.Empty { return "empty"; } case Circle(r) { return $"circle {r}"; } } }
            fn after(light: Light) -> Light { return match light { case Yellow => Light.Red, case Red => Light.Green, case Green => Light.Yellow }; }
            fn unwrap(value: Result<Int?, Text>) -> Text {
                return match value { case Err(text) => text, case Ok(inner) => match inner { case None => "none", case Some(n) => $"some {n}" } };
            }

            fn main() -> Void {
                for shape in [Shape.Circle(1.5), Shape.Rect(2.0, 3.0), Shape.Empty] { print($"{first(shape)}, {second(shape)}, {third(shape)}"); }
                var light = Light.Red;
                for i in 0..4 { light = after(light); print($"{light}"); }
                print(unwrap(ok<Int?, Text>(some<Int>(4))));
                print(unwrap(ok<Int?, Text>(nil)));
                print(unwrap(err<Int?, Text>("failed")));

                // Nothing tests the value of an enum with one case, but the program still computes it, once.
                let counter = Counter();
                print(match counter.next() { case One(n) => n * 10 });
                print(match counter.alone() { case Alone => 7 });
                match counter.alone() { case Alone { print("alone"); } }
                match counter.next() { case One(n) { print(n); } }
                print(counter.calls);

                // The elements of a new array are the first case.
                let lights = Array<Light>(2);
                let shapes = Array<Shape>(1);
                print($"{after(lights[1])} {first(shapes[0])}");

                var changed = Shape.Rect(1.0, 1.0);
                let later = fn() -> Text { return match changed { case Circle(r) => $"{r}", case Empty => "empty", case Rect(w, h) => $"{w + h}" }; };
                changed = Shape.Rect(5.0, 6.0);
                print(later());
            }
            """);
        Assert.Equal(
            [
                "circle 1.5, circle, circle 1.5", "rect 2 3, rect 3, rect 2", "empty, empty, empty", "Green", "Yellow", "Red", "Green",
                "some 4", "none", "failed", "10", "7", "alone", "4", "4", "Green circle 0", "11"
            ],
            Lines(output));
    }

    [Theory]
    [InlineData("return match step { case Add(a, b) => a + b, case Stop => 0, case Times(a, b) => a * b };")]
    [InlineData("match step { case Times(a, b) { return a * b; } case Stop { return 0; } case Add(a, b) { return a + b; } }")]
    public void AFailureKeepsItsPlaceInAFunctionThatEntersALoop(string body)
    {
        var output = GeneratedProgram.RunBothWays($$"""
            enum Step { Add(a: Int, b: Int), Times(a: Int, b: Int), Stop }
            fn run(step: Step) -> Int { {{body}} }
            fn total(steps: List<Step>) -> Long { var s = 0L; for step in steps { s += Long(run(step)); print(s); } return s; }
            fn main() -> Void {
                for last in [Step.Add(2147483647, 1), Step.Times(65536, 65536)] {
                    try { print(total([Step.Add(1, 2), Step.Stop, Step.Times(3, 4), last, Step.Add(9, 9)])); }
                    catch VelaRuntimeException error { print(error.message); }
                }
            }
            """);
        Assert.Equal(["3", "3", "15"], output.Split('\n', StringSplitOptions.TrimEntries)[..3]);
        Assert.Equal(2, output.Split("program.vela:2:").Length - 1);
    }

    [Theory]
    [InlineData("match x { case Red { return \"red\"; } case Green { return \"green\"; } case Blue { return \"blue\"; } }")]
    [InlineData("match x { case Light.Red { return \"red\"; } case Light.Green { return \"green\"; } case Light.Blue { return \"blue\"; } }")]
    [InlineData("return match x { case Red => \"red\", case Green => \"green\", case Blue => \"blue\" };")]
    [InlineData("return match x { case Light.Red => \"red\", case Light.Green => \"green\", case Light.Blue => \"blue\" };")]
    [InlineData("switch x { case Light.Red { return \"red\"; } case Light.Green { return \"green\"; } case Light.Blue { return \"blue\"; } }")]
    public void AVariableWithTheNameOfTheEnumDoesNotChangeACase(string body)
    {
        string[] places =
        [
            $"fn pick(x: Light, Light: Lamp) -> Text {{ {body} }}",
            $"fn pick(x: Light, lamp: Lamp) -> Text {{ let Light = lamp; {body} }}",
            $"fn pick(x: Light, lamp: Lamp) -> Text {{ for Light in [lamp] {{ {body} }} return \"none\"; }}",
            $"class Room(lamp: Lamp) {{ var Light: Lamp = lamp; fn pick(x: Light) -> Text {{ {body} }} }} fn pick(x: Light, lamp: Lamp) -> Text {{ return Room(lamp).pick(x); }}"
        ];
        foreach (var place in places)
        {
            var output = GeneratedProgram.RunBothWays($$"""
                enum Light { Red, Green, Blue }
                record Lamp { Red: Light; Green: Light; Blue: Light; }
                {{place}}
                fn main() -> Void { for x in [Light.Red, Light.Green, Light.Blue] { print(pick(x, Lamp(Light.Green, Light.Blue, Light.Red))); } }
                """);
            Assert.Equal(["red", "green", "blue"], Lines(output));
        }
    }

    /// <summary>These enums have another name in the generated C#, because it is one of .NET or several declarations have it.</summary>
    [Theory]
    [InlineData("enum Action { Start, Stop }", "Action", "Start", "Stop")]
    [InlineData("enum State { State, Ready }", "State", "State", "Ready")]
    public void AVariableDoesNotHideAnEnumWithAnotherNameInTheGeneratedCode(string declaration, string name, string first, string second)
    {
        var output = GeneratedProgram.RunBothWays($$"""
            {{declaration}}
            enum Other { {{first}}, {{second}} }
            record Plan { {{first}}: {{name}}; {{second}}: {{name}}; }
            fn done(x: {{name}}, {{name}}: Plan) -> Text { match x { case {{name}}.{{first}} { return "first"; } case {{name}}.{{second}} { return "second"; } } }
            fn value(x: {{name}}, {{name}}: Plan) -> Text { return match x { case {{name}}.{{first}} => "first", case {{name}}.{{second}} => "second" }; }
            fn chosen(x: {{name}}, {{name}}: Plan) -> Text { switch x { case {{name}}.{{first}} { return "first"; } case {{name}}.{{second}} { return "second"; } } }
            fn same({{name}}: {{name}}) -> Bool { return {{name}} == {{name}}.{{second}}; }
            fn main() -> Void {
                let plan = Plan({{name}}.{{second}}, {{name}}.{{first}});
                for x in [{{name}}.{{first}}, {{name}}.{{second}}] { print($"{done(x, plan)} {value(x, plan)} {chosen(x, plan)} {same(x)}"); }
            }
            """);
        Assert.Equal(["first first first False", "second second second True"], Lines(output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AVariableDoesNotHideTheEnumOfAModule(bool optimize)
    {
        const string orders = """
            module orders;
            public enum Status { Open, Closed }
            public record Row { Open: Status; Closed: Status; }
            public record Page { Status: Row; }
            public fn label(x: Status, Status: Row) -> Text { match x { case Status.Open { return "open"; } case Status.Closed { return "closed"; } } }
            """;
        const string program = """
            include orders;
            include stock;
            fn done(x: orders.Status, orders: orders.Page) -> Text { match x { case orders.Status.Open { return "open"; } case orders.Status.Closed { return "closed"; } } }
            fn value(x: orders.Status, orders: orders.Page) -> Text { return match x { case orders.Status.Open => "open", case orders.Status.Closed => "closed" }; }
            fn chosen(x: orders.Status, orders: orders.Page) -> Text { switch x { case orders.Status.Open { return "open"; } case orders.Status.Closed { return "closed"; } } }
            fn main() -> Void {
                let row = orders.Row(orders.Status.Closed, orders.Status.Open);
                let page = orders.Page(row);
                for x in [orders.Status.Open, orders.Status.Closed] { print($"{orders.label(x, row)} {done(x, page)} {value(x, page)} {chosen(x, page)}"); }
            }
            """;
        var output = GeneratedProgram.Run(
            [Unit("orders.vela", orders), Unit("stock.vela", "module stock;\npublic enum Status { Full, Empty }"), Unit("program.vela", program)], optimize);
        Assert.Equal(["open open open open", "closed closed closed closed"], Lines(output));
    }

    /// <summary>When two imports have the name of a variable, it never means the enum of one of them.</summary>
    [Fact]
    public void AVariableHidesTheEnumsOfTwoModules()
    {
        static VelaSourceDocument[] Program(string member) =>
        [
            Unit("orders.vela", "module orders;\npublic enum Status { Closed, Open }"),
            Unit("stock.vela", "module stock;\npublic enum Status { Open, Full }"),
            Unit("program.vela", $"include stock;\ninclude orders;\nrecord Row {{ n: Int; }}\nfn read(Status: Row) -> Text {{ return $\"{{Status.{member}}}\"; }}\nfn main() -> Void {{ print(read(Row(3))); }}")
        ];

        Assert.Equal(["3"], Lines(GeneratedProgram.Run(Program("n"), optimize: true)));
        Assert.Equal("Type 'Row' does not contain member 'Open'.", Assert.Single(VelaCompiler.Compile(Program("Open")).Diagnostics).Message);
    }

    /// <summary>The enums of two modules are different types, although they have the same name and the same cases.</summary>
    [Theory]
    [InlineData("return match x { case stock.Status.Open => 1, case orders.Status.Closed => 2 };")]
    [InlineData("match x { case orders.Status.Open { return 1; } case stock.Status.Closed { return 2; } }")]
    [InlineData("switch x { case orders.Status.Open { return 1; } case stock.Status.Closed { return 2; } }")]
    public void ACaseOfTheEnumOfAnotherModuleIsAnError(string body)
    {
        var program = $"include orders;\ninclude stock;\nfn pick(x: orders.Status) -> Int {{ {body} }}\nfn main() -> Void {{ print(pick(orders.Status.Open)); }}";
        var compilation = VelaCompiler.Compile(
            [Unit("orders.vela", "module orders;\npublic enum Status { Open, Closed }"), Unit("stock.vela", "module stock;\npublic enum Status { Open, Closed }"), Unit("program.vela", program)]);
        Assert.Contains(compilation.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void AVariableOfAPatternHidesTheMembersThatItHas()
    {
        var output = GeneratedProgram.RunBothWays("""
            enum Light { Red, Green, Blue }
            record Lamp { Red: Light; }
            fn value(lamp: Lamp?) -> Light { return match lamp { case Some(Light) => Light.Red, case None => Light.Blue }; }
            fn done(lamp: Lamp?) -> Light { match lamp { case Some(Light) { return Light.Red; } case None { return Light.Red; } } }
            fn main() -> Void { let lamp = some<Lamp>(Lamp(Light.Green)); print($"{value(lamp)} {value(nil)} {done(lamp)} {done(nil)}"); }
            """);
        Assert.Equal(["Green Blue Green Red"], Lines(output));
    }

    [Fact]
    public void AVariableOnlyHidesTheMembersThatItHas()
    {
        var output = GeneratedProgram.RunBothWays("""
            enum Light { Red, Green, Blue }
            enum Shape { Circle(radius: Int), Empty }
            record Lamp { Red: Light; size: Int; }
            class Room(lamp: Lamp) {
                var Light: Lamp = lamp;
                var Shape: Int = 3;
                fn first() -> Light { return Light.Red; }
                fn own() -> Light { return self.Light.Red; }
                fn circle() -> Shape { return Shape.Circle(self.Shape); }
                fn radius(shape: Shape) -> Int { return match shape { case Shape.Circle(r) => r, case Empty => 0 - self.Shape }; }
                fn area(shape: Shape) -> Int { match shape { case Circle(r) { return 3 * r * r; } case Shape.Empty { return 0; } } }
            }
            fn field(Light: Lamp) -> Light { return Light.Red; }
            fn member(Light: Lamp) -> Light { return Light.Blue; }
            fn same(Light: Light) -> Bool { return Light == Light.Red; }
            fn main() -> Void {
                let lamp = Lamp(Light.Green, 4);
                let room = Room(lamp);
                print($"{room.first()} {room.own()} {room.radius(room.circle())} {room.radius(Shape.Empty)} {room.area(room.circle())} {room.area(Shape.Empty)}");
                print($"{field(lamp)} {member(lamp)} {same(Light.Red)} {same(Light.Blue)}");
            }
            """);
        Assert.Equal(["Red Green 3 -3 27 0", "Green Blue True False"], Lines(output));
    }

    [Theory]
    [InlineData("return match x { case A => 1 };", "Match does not support values of type 'T'.")]
    [InlineData("match x { case T.A { return 1; } }", "Match does not support values of type 'T'.")]
    [InlineData("switch x { case T.A { return 1; } }", "Switch does not support values of type 'T'.")]
    public void ATypeParameterWithTheNameOfAnEnumIsNotTheEnum(string body, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"enum T {{ A }} fn pick<T>(x: T) -> Int {{ {body} }} fn main() -> Void {{ print(pick<Int>(3)); }}", "generic.vela"));
        Assert.Equal(message, compilation.Diagnostics[0].Message);
    }

    [Fact]
    public void AMatchTakesTheResultOfAnyOperator()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn same(a: Bool, b: Bool) -> Text { return match a == b { case true => "same", case false => "other" }; }
            fn small(n: Int) -> Text { return match n < 2 { case false => "large", case true => "small" }; }
            fn both(a: Bool, b: Bool) -> Int { return match a && b { case true => 1, case false => 0 }; }
            fn next(n: Int) -> Int { return match n + 1 { case 2 => 20, default => 0 - n } + 1; }
            fn main() -> Void {
                print($"{same(true, true)} {same(false, false)} {same(true, false)} {same(false, true)}");
                print($"{small(1)} {small(2)} {both(true, true)} {both(false, true)} {next(1)} {next(2)}");
                print(match "a" + "b" { case "ab" => 1, default => 2 });
            }
            """);
        Assert.Equal(["same same other other", "small large 1 0 21 -1", "1"], Lines(output));
    }

    [Theory]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    public void AnEnumWithDataCanHaveMoreVariantsThanAByteHasValues(int count)
    {
        var names = Enumerable.Range(0, count).Select(static index => "V" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        var output = GeneratedProgram.RunBothWays($$"""
            enum Code { {{string.Join(", ", names.Select(static name => name + "(n: Int)"))}} }
            fn read(code: Code) -> Int { return match code { {{string.Join(", ", names.Select(static (name, index) => $"case {name}(n) => n + {index}"))}} }; }
            fn main() -> Void { print($"{read(Code.V0(1))} {read(Code.{{names[^1]}}(1))} {Code.{{names[^1]}}(2)} {Code.V0(1) == Code.{{names[^1]}}(1)}"); }
            """);
        Assert.Equal([$"1 {count} {names[^1]}(n: 2) False"], Lines(output));
    }

    [Theory]
    [InlineData(true, "return match shape { case Circle(r) => r, case Rect(w, h) => w * h };")]
    [InlineData(true, "match shape { case Circle(r) { return r; } case Rect(w, h) { return w * h; } }")]
    [InlineData(true, "return match n { case 1 => 10, case 2 => 20, default => 0 };")]
    [InlineData(true, "match n { case 1 { return 10; } default { return 0; } }")]
    [InlineData(false, "match shape { case Circle(r) { print(r); return r; } case Rect(w, h) { return w * h; } }")]
    [InlineData(false, "match n { case 1 { return 10; } default { print(n); return 0; } }")]
    [InlineData(false, "return match text { case \"a\" => 1, default => 0 };")]
    [InlineData(false, "match text { case \"a\" { return 1; } default { return 0; } }")]
    [InlineData(false, "return match shape { case Circle(r) => r, case Rect(w, h) => if w == 0 { h } else { pick(Shape.Rect(w - 1, h), n, text) } };")]
    [InlineData(false, "return match n { case 1 => n + n + n + n + n + n + n + n + n + n, case 2 => n * n * n * n * n * n * n * n * n * n, default => 0 };")]
    [InlineData(false, "return match text { case NAME => 1, default => 0 };")]
    [InlineData(false, "match text { case NAME { return 1; } default { return 0; } }")]
    [InlineData(false, "return match text { case \"b\" + NAME => 1, default => 0 };")]
    [InlineData(true, "return match n { case LIMIT => 1, default => 0 };")]
    public void AFunctionThatOnlyPicksAShortValueEntersItsCallers(bool isShort, string body)
    {
        var source = $$"""
            const NAME = "a";
            const LIMIT = 1;
            enum Shape { Circle(radius: Int), Rect(width: Int, height: Int) }
            fn pick(shape: Shape, n: Int, text: Text) -> Int { {{body}} }
            fn main() -> Void { for n in 1..4 { print(pick(Shape.Rect(2, 3), n, "a")); } }
            """;
        Assert.Equal(isShort, HasHint(GeneratedProgram.Generate(source, optimize: true), " pick("));
        GeneratedProgram.RunBothWays(source);
    }

    /// <summary>
    /// .NET keeps the fields of a small value in registers when it expands a match. It would write some fields of a larger
    /// one back to memory before the next call that takes the whole value, and that call would wait for them.
    /// </summary>
    [Theory]
    [InlineData(true, "x: Light", "case Red => 1.0, case Green => 2.0")]
    [InlineData(true, "x: Three", "case Full(a, _, _) => a, case Empty => 0.0")]
    [InlineData(true, "x: Mixed", "case Full(a, _, _) => Double(a), case Other(_, b) => b, case Empty => 0.0")]
    [InlineData(true, "x: Lamp", "case Full(_, _, a) => a, case Empty => 0.0")]
    [InlineData(true, "x: Drawing", "case Full(_, a) => a, case Empty => 0.0")]
    [InlineData(true, "x: Double?", "case Some(a) => a, case None => 0.0")]
    [InlineData(true, "x: Option<Light>", "case Some(_) => 1.0, case None => 0.0")]
    [InlineData(true, "x: Result<Double, Text>", "case Ok(a) => a, case Err(_) => 0.0")]
    [InlineData(true, "x: Int", "case 1 => 1.0, default => 2.0")]
    [InlineData(true, "x: Light, owner: Owner, names: List<Text>", "case Red => 1.0, case Green => owner.rate")]
    [InlineData(false, "x: Four", "case Full(a, _, _, _) => a, case Empty => 0.0")]
    [InlineData(false, "x: Spread", "case Full(a, _) => Double(a), case Other(a, _) => a, case Empty => 0.0")]
    [InlineData(false, "x: Pair", "case Full(_, a) => a, case Empty => 0.0")]
    [InlineData(false, "x: Price", "case Full(_, a) => a, case Empty => 0.0")]
    [InlineData(false, "x: Maybe", "case Full(_, a) => a, case Empty => 0.0")]
    [InlineData(false, "x: Nested", "case Full(_, a) => a, case Empty => 0.0")]
    [InlineData(false, "x: Three?", "case Some(_) => 1.0, case None => 0.0")]
    [InlineData(false, "x: Point?", "case Some(a) => a.x, case None => 0.0")]
    [InlineData(false, "x: Result<Double, Three>", "case Ok(a) => a, case Err(_) => 0.0")]
    [InlineData(true, "x: Light, point: Point", "case Red => 1.0, case Green => point.x")]
    [InlineData(true, "x: Light, item: Item", "case Red => 1.0, case Green => item.price")]
    [InlineData(true, "x: Light, place: Place", "case Red => 1.0, case Green => place.x")]
    [InlineData(true, "x: Light, bill: Bill", "case Red => 1.0, case Green => bill.price")]
    [InlineData(false, "x: Light, order: Order", "case Red => 1.0, case Green => order.price")]
    [InlineData(false, "x: Light, line: Line", "case Red => 1.0, case Green => line.width")]
    [InlineData(false, "x: Light, area: Area", "case Red => 1.0, case Green => area.x")]
    [InlineData(false, "x: Light, four: Four", "case Red => 1.0, case Green => 2.0")]
    public void AMatchOverALargeValueStaysACall(bool isShort, string parameters, string cases)
    {
        var source = $$"""
            record Point { x: Double; y: Double; }
            record Item { name: Text; price: Double; light: Light; }
            record Order { name: Text; price: Double; light: Light; count: Int; }
            record Bill { name: Text; price: Double; light: Light; count: Int; tax: Double; }
            record Line { start: Point; width: Double; }
            struct Place { var x: Double; var y: Double; var light: Light; }
            struct Area { var x: Double; var y: Double; var width: Double; var height: Double; }
            class Owner() { var rate: Double = 2.0; }
            enum Light { Red, Green }
            enum Three { Full(a: Double, b: Double, c: Double), Empty }
            enum Mixed { Full(a: Int, b: Double, c: Text), Other(a: Text, b: Double), Empty }
            enum Lamp { Full(on: Bool, light: Light, b: Double), Empty }
            enum Drawing { Full(owner: Owner, b: Double), Empty }
            enum Four { Full(a: Double, b: Double, c: Double, d: Double), Empty }
            enum Spread { Full(a: Int, b: Int), Other(a: Double, b: Double), Empty }
            enum Pair { Full(p: Point, b: Double), Empty }
            enum Price { Full(p: Decimal, b: Double), Empty }
            enum Maybe { Full(p: Int?, b: Double), Empty }
            enum Nested { Full(p: Three, b: Double), Empty }
            fn pick({{parameters}}) -> Double { return match x { {{cases}} }; }
            fn keep<F>(_work: F) -> Int { return 1; }
            fn main() -> Void { print(keep(pick)); }
            """;
        Assert.Equal(isShort, HasHint(GeneratedProgram.Generate(source, optimize: true), " pick("));
        Assert.False(HasHint(GeneratedProgram.Generate(source, optimize: false), " pick("));
        Assert.Equal(["1"], Lines(GeneratedProgram.RunBothWays(source)));
    }

    /// <summary>Without the test of the last case, .NET would expand a short function over a large value by itself.</summary>
    [Theory]
    [InlineData(true, "fn pick(x: Four) -> Double { return match x { case Full(a, _, _, _) => a, case Empty => 0.0 }; }")]
    [InlineData(true, "fn pick(x: Four) -> Double { match x { case Full(a, _, _, _) { return a; } case Empty { return 0.0; } } }")]
    [InlineData(true, "fn pick(x: Four) -> Double { let n = match x { case Full(a, _, _, _) => a, case Empty => 0.0 }; return n; }")]
    [InlineData(true, "class Tool() { fn pick(x: Four) -> Double { return match x { case Full(a, _, _, _) => a, case Empty => 0.0 }; } }")]
    [InlineData(true, "record Order { a: Double; b: Double; c: Double; light: Light; fn pick() -> Double { return match self.light { case Red => self.a, case Green => 0.0 }; } }")]
    [InlineData(true, "struct Order { var a: Double; var b: Double; var c: Double; var light: Light; fn pick() -> Double { return match self.light { case Red => self.a, case Green => 0.0 }; } }")]
    [InlineData(true, "enum Option { Full(a: Double, b: Double, c: Double, d: Double), Empty } fn pick(x: Option) -> Double { return match x { case Full(a, _, _, _) => a, case Empty => 0.0 }; }")]
    [InlineData(false, "record Item { a: Double; b: Double; light: Light; fn pick() -> Double { return match self.light { case Red => self.a, case Green => 0.0 }; } }")]
    [InlineData(false, "class Tool(start: Four) { var x: Four = start; fn pick() -> Double { return match self.x { case Full(a, _, _, _) => a, case Empty => 0.0 }; } }")]
    [InlineData(false, "fn pick(x: Three) -> Double { return match x { case Full(a, _, _) => a, case Empty => 0.0 }; }")]
    [InlineData(false, "fn pick(all: List<Four>) -> Double { var sum = 0.0; for x in all { sum += match x { case Full(a, _, _, _) => a, case Empty => 0.0 }; } return sum; }")]
    [InlineData(false, "fn pick(x: Four) -> Double { var sum = 0.0; for i in 0..3 { sum = sum * 2.0 + Double(i) / 4.0 - 1.0 + sum * 3.0 - Double(i * i) * 2.0 + sum / 5.0; sum += match x { case Full(a, b, c, d) => a + b * c - d, case Empty => 0.0 }; } return sum; }")]
    public void AShortFunctionOverALargeValueKeepsTheTestOfTheLastCase(bool keepsTest, string function)
    {
        // The other function and the script do not have its decision.
        var source = $$"""
            enum Light { Red, Green }
            enum Three { Full(a: Double, b: Double, c: Double), Empty }
            enum Four { Full(a: Double, b: Double, c: Double, d: Double), Empty }
            fn other(all: List<Four>) -> Int { for x in all { match x { case Full(_, _, _, _) { return 1; } case Empty { return 2; } } } return 3; }
            {{function}}
            print(other([Four.Empty]));
            for x in [Four.Empty] { match x { case Full(_, _, _, _) { print(4); } case Empty { print(5); } } }
            """;
        Assert.Equal(keepsTest ? 1 : 0, GeneratedProgram.Generate(source, optimize: true).Split("Unreachable exhaustive Vela match.").Length - 1);
        Assert.Equal(["2", "5"], Lines(GeneratedProgram.RunBothWays(source)));
    }

    /// <summary>The size of a value is needed before its type is checked, and the error has to say where the name is.</summary>
    [Theory]
    [InlineData("fn pick(x: nowhere.Item) -> Int { return 1; }")]
    [InlineData("fn pick(x: shop.Itm) -> Int { return 1; }")]
    [InlineData("fn pick(x: nowhere.Item?) -> Int { return 1; }")]
    [InlineData("fn pick(x: Result<nowhere.Item, Int>) -> Int { return 1; }")]
    [InlineData("struct Cart { var item: nowhere.Item; fn pick() -> Int { return 1; } }")]
    [InlineData("record Cart { item: shop.Itm; fn pick() -> Int { return 1; } }")]
    [InlineData("struct Cart { var item: shop.Itm; } fn pick(x: Cart) -> Int { return 1; }")]
    [InlineData("enum Cart { Full(item: shop.Itm), Empty } fn pick(x: Cart) -> Int { return 1; }")]
    public void ATypeThatNoModuleDeclaresIsAnError(string declaration)
    {
        VelaSourceDocument[] program =
        [
            new(new SourceText("module shop; public record Item { id: Int; }", "shop.vela")),
            new(new SourceText($"include shop as shop;\n{declaration}\nfn main() -> Void {{ print(1); }}", "main.vela"))
        ];
        foreach (var options in new[] { new VelaCompileOptions(), new VelaCompileOptions { SyntaxCache = new VelaSyntaxCache() }, new VelaCompileOptions { CollectSemanticModel = true } })
        {
            var compilation = VelaCompiler.Compile(program, options: options);
            Assert.Contains(compilation.Diagnostics, item => item.Code == "VEL3044" && compilation.MapDiagnostic(item).Source.FilePath == "main.vela");
        }
    }

    /// <summary>The size of a value is needed before its type is checked, so a name that two modules declare is not an error yet.</summary>
    [Theory]
    [InlineData("fn pick<Key>(x: Key) -> Key { return x; }", "pick<Int>(3)")]
    [InlineData("fn pick<Key>(all: List<Key>, x: Option<Key>) -> Int { return 3; }", "pick<Int>([3], nil)")]
    [InlineData("struct Pair<Key> { var a: Key; fn pick(x: Key) -> Key { return x; } }", "Pair<Int>(1).pick(3)")]
    [InlineData("class Pair<Key>(start: Key) { var a: Key = start; fn pick(x: Key) -> Key { return x; } }", "Pair<Int>(1).pick(3)")]
    [InlineData("fn pick(x: Date) -> Int { return 3; } fn show() -> Int { return 3; }", "show()")]
    [InlineData("struct Cart { var a: Option<Int>; fn pick() -> Int { return 3; } }", "Cart(nil).pick()")]
    public void AGenericParameterCanHaveTheNameOfTheTypesOfTwoModules(string declaration, string call)
    {
        const string types = "public record Key { id: Int; } public record Date { day: Int; } public enum Option { Yes, No }";
        VelaSourceDocument[] program =
        [
            new(new SourceText("module shop; " + types, "shop.vela")),
            new(new SourceText("module bank; " + types, "bank.vela")),
            new(new SourceText($"include shop as shop;\ninclude bank as bank;\n{declaration}\nfn main() -> Void {{ print({call}); }}", "main.vela"))
        ];
        foreach (var options in new[] { new VelaCompileOptions(), new VelaCompileOptions { SyntaxCache = new VelaSyntaxCache() }, new VelaCompileOptions { CollectSemanticModel = true } })
        {
            var compilation = VelaCompiler.Compile(program, options: options);
            Assert.False(compilation.HasErrors, string.Join("\n", compilation.Diagnostics));
        }
    }

    /// <summary>A constant is computed before the rest of the program, when nothing is known about its calls yet.</summary>
    [Theory]
    [InlineData("return match n { case 1 => 2, default => 3 };")]
    [InlineData("return match n { case X => 2, default => 3 };")]
    [InlineData("match n { case 1 { return 2; } default { return 3; } }")]
    public void AConstantThatCallsAFunctionWithAMatchIsAnError(string body)
    {
        var source = new SourceText($"fn pick(n: Int) -> Int {{ {body} }} const X = pick(1); fn main() -> Void {{ print(X); }}", "constant.vela");
        Assert.Contains(VelaCompiler.Compile(source).Diagnostics, static diagnostic => diagnostic.Code == "VEL3034");
        Assert.Contains(VelaCompiler.CompileLibrary(source, "constant").Compilation.Diagnostics, static diagnostic => diagnostic.Code == "VEL3034");
    }

    [Theory]
    [InlineData("record Host { System: Int; fn pick(x: Light) -> Int { return match x { case Red => 1, case Green => self.System }; } }", "Host(7).pick(x)")]
    [InlineData("class Host(start: Int) { var System: Int = start; fn pick(x: Light) -> Int { match x { case Red { return 1; } case Green { return self.System; } } } }", "Host(7).pick(x)")]
    [InlineData("fn System(x: Light) -> Int { return match x { case Red => 1, case Green => 7 }; }", "System(x)")]
    [InlineData("record Host { System: Int; fn pick(x: Light) -> Int { return self.System * (if x == Light.Red { 1 } else { 7 }); } }", "Host(1).pick(x)")]
    public void AShortFunctionCanBeNextToTheNameSystem(string declaration, string call)
    {
        var output = GeneratedProgram.RunBothWays($$"""
            enum Light { Red, Green }
            {{declaration}}
            fn main() -> Void { for x in [Light.Red, Light.Green] { print({{call}}); } }
            """);
        Assert.Equal(["1", "7"], Lines(output));
    }

    [Theory]
    [InlineData("return match x { case Light.Red => 1, case Light.Green => 2 };")]
    [InlineData("match x { case Light.Red { return 1; } case Light.Green { return 2; } }")]
    [InlineData("switch x { case Light.Red { return 1; } case Light.Green { return 2; } }")]
    public void TheMemberOfACaseKeepsItsType(string body)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"enum Light {{ Red, Green }} fn pick(x: Light) -> Int {{ {body} }} fn main() -> Void {{ print(pick(Light.Red)); }}", "types.vela"));
        Assert.Equal(3, compilation.Intermediate!.Describe(mir: true).Split('\n').Count(static line => line.Contains("= Member ", StringComparison.Ordinal) && line.TrimEnd().EndsWith(": Light", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A match has code for each case, so only a loop gains from it. The hint belongs to the function: with a call in a loop,
    /// the other places that call it get its code too.
    /// </summary>
    [Theory]
    [InlineData(true, "for shape in shapes { total += pick(shape); }")]
    [InlineData(true, "while total < 9 { total += pick(shapes[0]); }")]
    [InlineData(true, "let work = fn(shape: Shape) -> Int { return pick(shape); }; total += work(shapes[0]);")]
    [InlineData(true, "total += apply(pick, shapes[0]);")]
    [InlineData(true, "for shape in shapes { total += twice(shape); }")]
    [InlineData(true, "for shape in shapes { total += other(shape); }")]
    [InlineData(true, "for shape in shapes { total += tool.twice(shape); }")]
    [InlineData(true, "for shape in shapes { if total < 99 { total += match shape { case Circle(_) => pick(shape), case Empty => 0 }; } }")]
    [InlineData(false, "total += pick(shapes[0]);")]
    [InlineData(false, "total += twice(shapes[0]);")]
    [InlineData(false, "total += walk(shapes, 1);")]
    [InlineData(false, "for shape in shapes { total += walk(shapes, 1); }")]
    public void AFunctionWithAMatchEntersItsCallersWhenALoopCallsIt(bool isShort, string body)
    {
        var source = $$"""
            enum Shape { Circle(radius: Int), Empty }
            class Tool() { fn twice(shape: Shape) -> Int { return 2 * pick(shape); } }
            fn pick(shape: Shape) -> Int { return match shape { case Circle(r) => r * r, case Empty => 0 }; }
            fn twice(shape: Shape) -> Int { return 2 * pick(shape); }
            fn other(shape: Shape) -> Int { return match shape { case Circle(_) => pick(shape), case Empty => 1 }; }
            fn none_of(_shape: Shape) -> Int { return 0; }
            fn apply(work: Fn<(Shape), Int>, shape: Shape) -> Int { return work(shape); }
            fn walk(shapes: List<Shape>, at: Int) -> Int { if at < 0 { return 0; } return pick(shapes[at]) + walk(shapes, at - 1); }
            fn main() -> Void {
                let shapes = [Shape.Circle(3), Shape.Empty];
                let tool = Tool();
                var total = 0;
                {{body}}
                print($"{total} {tool.twice(shapes[1])} {twice(shapes[1])} {other(shapes[1])} {walk(shapes, 0)} {apply(none_of, shapes[1])}");
            }
            """;
        Assert.Equal(isShort, HasHint(GeneratedProgram.Generate(source, optimize: true), " pick("));
        GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AConstantOfTextWithTheNameOfAMemberDoesNotKeepAMatchAsACall()
    {
        const string source = """
            enum Light { Red, Green }
            const Red = "red";
            const Off = "off";
            fn pick(light: Light) -> Int { return match light { case Red => 1, case Light.Green => 2 }; }
            fn read(text: Text) -> Int { return match text { case Off => 1, default => 0 }; }
            fn main() -> Void { for light in [Light.Red, Light.Green] { print($"{pick(light)} {read(Red)} {read(Off)}"); } }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.True(HasHint(generated, " pick("));
        Assert.False(HasHint(generated, " read("));
        Assert.Equal(["1 0 1", "2 0 1"], Lines(GeneratedProgram.RunBothWays(source)));
    }

    /// <summary>The code that creates a text or a list is large. Every caller would carry it, with the stack that it needs.</summary>
    [Theory]
    [InlineData(false, "fn pick(shape: Shape) -> Text { return match shape { case Circle(r) => $\"circle {r}\", case Empty => \"empty\" }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> Text { match shape { case Circle(r) { return $\"circle {r}\"; } case Empty { return \"empty\"; } } }")]
    [InlineData(false, "fn pick(shape: Shape) -> Text { return $\"{shape}\" + match shape { case Circle(r) => \"circle\", case Empty => \"empty\" }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> List<Int> { return match shape { case Circle(r) => [r], case Empty => [] }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> List<Int> { match shape { case Circle(r) { return [r]; } case Empty { return []; } } }")]
    [InlineData(true, "fn pick(shape: Shape) -> Text { return match shape { case Circle(r) => \"circle\", case Empty => \"empty\" }; }")]
    [InlineData(true, "fn pick(shape: Shape) -> Text { return $\"shape {shape}\"; }")]
    [InlineData(false, "fn pick(shape: Shape) -> Text { return match shape { case Circle(r) => name(r), case Empty => \"empty\" }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> List<Int> { match shape { case Circle(r) { return repeat(r); } case Empty { return repeat(0); } } }")]
    [InlineData(false, "fn pick(shape: Shape) -> Result<Text, Text> { return match shape { case Circle(r) => ok<Text, Text>(name(r)), case Empty => err<Text, Text>(\"empty\") }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> Int { return match shape { case Circle(r) => letters(r), case Empty => 0 }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> Tag { return match shape { case Circle(r) => tag(r), case Empty => Tag(\"empty\") }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> Tag? { match shape { case Circle(r) { return some<Tag>(tag(r)); } case Empty { return nil; } } }")]
    [InlineData(false, "fn pick(shape: Shape) -> Result<Tag, Text> { return match shape { case Circle(r) => found(r), case Empty => err<Tag, Text>(\"empty\") }; }")]
    [InlineData(false, "fn pick(shape: Shape) -> Bool { return match shape { case Circle(r) => Tool().is_large(r), case Empty => false }; }")]
    [InlineData(true, "fn pick(shape: Shape) -> Int { return match shape { case Circle(r) => double(r), case Empty => 0 }; }")]
    [InlineData(true, "fn pick(shape: Shape) -> Text { return match shape { case Circle(r) => label(shape), case Empty => \"empty\" }; }")]
    public void AFunctionWhoseMatchCreatesATextOrAListStaysACall(bool isShort, string function)
    {
        var source = $$"""
            include vela.core.text as text;
            enum Shape { Circle(radius: Int), Empty }
            record Tag { name: Text; }
            class Tool() { fn is_large(size: Int) -> Bool { return letters(size) > 10; } }
            fn name(size: Int) -> Text { return $"circle {size}"; }
            fn repeat(size: Int) -> List<Int> { return [size, size]; }
            fn double(size: Int) -> Int { return size * 2; }
            fn letters(size: Int) -> Int { return text.length(name(size)); }
            fn tag(size: Int) -> Tag { return Tag($"circle {size}"); }
            fn found(size: Int) -> Result<Tag, Text> { return ok<Tag, Text>(tag(size)); }
            fn label(shape: Shape) -> Text { return match shape { case Circle(r) => $"circle {r}", case Empty => "empty" }; }
            {{function}}
            fn main() -> Void { for shape in [Shape.Circle(2), Shape.Empty] { let picked = pick(shape); print($"{picked} {letters(1)} {found(2)} {label(shape)}"); } }
            """;
        Assert.Equal(isShort, HasHint(GeneratedProgram.Generate(source, optimize: true), " pick("));
        GeneratedProgram.RunBothWays(source);
    }

    /// <summary>A generic function can receive a value of any size.</summary>
    [Theory]
    [InlineData(true, " area(")]
    [InlineData(false, " either<T>(")]
    public void AMethodEntersItsCallersTooButAGenericFunctionStaysACall(bool isShort, string name)
    {
        const string source = """
            enum Shape { Circle(radius: Int), Empty }
            class Tool() { fn area(shape: Shape) -> Int { match shape { case Circle(r) { return 3 * r * r; } case Empty { return 0; } } } }
            fn either<T>(maybe: T?, other: T) -> T { return match maybe { case Some(value) => value, case None => other }; }
            fn main() -> Void { for r in 1..3 { print(Tool().area(Shape.Circle(r)) + either<Int>(nil, 4) + either<Int>(some<Int>(1), 5)); } }
            """;
        Assert.Equal(isShort, HasHint(GeneratedProgram.Generate(source, optimize: true), name));
        Assert.Equal(["8", "17"], Lines(GeneratedProgram.RunBothWays(source)));
    }

    /// <summary>A method also receives the record or the struct that has it. The object of a class is only a reference.</summary>
    [Theory]
    [InlineData(true, "record Item { light: Light; size: Int; name: Text;", "Item(light, 1, \"a\")")]
    [InlineData(false, "record Item { light: Light; size: Int; name: Text; price: Double;", "Item(light, 1, \"a\", 2.0)")]
    [InlineData(false, "record Item { light: Light; size: Int; point: Point;", "Item(light, 1, Point(1, 2))")]
    [InlineData(true, "struct Item { var light: Light; var size: Int; var name: Text;", "Item(light, 1, \"a\")")]
    [InlineData(false, "struct Item { var light: Light; var size: Int; var name: Text; var price: Double;", "Item(light, 1, \"a\", 2.0)")]
    [InlineData(true, "record Item<T> { light: Light; size: Int; name: Text; price: T; count: T;", "Item<Int>(light, 1, \"a\", 2, 3)")]
    [InlineData(false, "struct Item<T> { var light: Light; var size: T;", "Item<Int>(light, 1)")]
    [InlineData(true, "class Item(light: Light, size: Int, name: Text, price: Double, count: Int) { var light: Light = light; var size: Int = size; var name: Text = name; var price: Double = price; var count: Int = count;", "Item(light, 1, \"a\", 2.0, 3)")]
    public void AMethodOfALargeValueStaysACall(bool isShort, string declaration, string value)
    {
        var source = $$"""
            enum Light { Red, Green }
            record Point { x: Int; y: Int; }
            {{declaration}} fn pick() -> Int { return match self.light { case Red => 1, case Green => 2 }; } }
            fn main() -> Void { for light in [Light.Red, Light.Green] { let item = {{value}}; print(item.pick()); } }
            """;
        Assert.Equal(isShort, HasHint(GeneratedProgram.Generate(source, optimize: true), " pick("));
        Assert.Equal(["1", "2"], Lines(GeneratedProgram.RunBothWays(source)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProfileRaisesTheLimitOfAMatchToo(bool isHot)
    {
        const string source = """
            enum Shape { Circle(radius: Int), Rect(width: Int, height: Int), Empty }
            fn pick(shape: Shape) -> Int {
                return match shape { case Circle(r) => r * r * r * r * r * r + 1, case Rect(w, h) => w * h + w * w + h * h + w * w * h + w + h + 1, case Empty => 0 };
            }
            fn main() -> Void { print(pick(Shape.Rect(2, 3))); }
            """;
        var compilation = VelaCompiler.Compile(new SourceText(source, "profile.vela"), new VelaCompileOptions { HotFunctions = isHot ? new HashSet<string>(["pick"]) : null });
        Assert.Equal(isHot, HasHint(compilation.GeneratedSource!, " pick("));
    }

    /// <summary>A library does not know the loops of the programs that use it.</summary>
    [Fact]
    public void AFunctionOfALibraryWithAMatchEntersItsCallers()
    {
        const string source = "public enum Shape { Circle(radius: Int), Empty } public fn pick(shape: Shape) -> Int { return match shape { case Circle(r) => r, case Empty => 0 }; }";
        var library = VelaCompiler.CompileLibrary(new SourceText(source, "library.vela"), "shapes").Compilation;
        Assert.False(library.HasErrors);
        Assert.True(HasHint(library.GeneratedSource!, " pick("));
    }

    /// <summary>A profile also makes .NET expand a longer function, so the texts that it creates count like the ones of a short one.</summary>
    [Fact]
    public void AMatchThatCallsAHotFunctionWhichCreatesTextsStaysACall()
    {
        const string source = """
            enum Shape { Circle(radius: Int), Empty }
            fn name(n: Int) -> Text { return $"circle {n + n + n + n + n + n + n + n + n + n + n + n + n + n + n + n + n + n + n + n + n + n}"; }
            fn pick(shape: Shape) -> Text { return match shape { case Circle(r) => name(r), case Empty => "empty" }; }
            fn main() -> Void { for r in 0..3 { print(pick(Shape.Circle(r))); } }
            """;
        var options = new VelaCompileOptions { HotFunctions = new HashSet<string>(["name", "pick"]) };
        var generated = VelaCompiler.Compile(new SourceText(source, "profile.vela"), options).GeneratedSource!;
        Assert.True(HasHint(generated, " name("));
        Assert.False(HasHint(generated, " pick("));
    }

    private static VelaSourceDocument Unit(string path, string text) => new(new SourceText(text, path));

    private static string[] Lines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Whether the function whose declaration has <paramref name="name"/> asks .NET to expand its calls.</summary>
    private static bool HasHint(string generated, string name)
    {
        var lines = generated.Split('\n');
        var declaration = Array.FindIndex(lines, line => line.TrimStart() is var text
            && (text.StartsWith("public ", StringComparison.Ordinal) || text.StartsWith("internal ", StringComparison.Ordinal))
            && text.Contains(name, StringComparison.Ordinal));
        Assert.True(declaration > 0, generated);
        return lines[declaration - 1].Contains(InliningHint, StringComparison.Ordinal);
    }
}
