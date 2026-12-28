using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A match that names every case, whose last one takes the values that the others leave.</summary>
public sealed class EnumMatchTests
{
    private const string Impossible = "Unreachable exhaustive Vela match.";
    private const string InliningHint = "MethodImplOptions.AggressiveInlining)]";

    [Theory]
    [InlineData("return match shape { case Circle(r) => r, case Rect(w, h) => w * h, case Empty => 0 };")]
    [InlineData("return match shape { case Empty => 0, case Circle(_) => 1, case Rect(w, h) => w * h };")]
    [InlineData("return match light { case Red => 1, case Light.Green => 2 };")]
    [InlineData("return match maybe { case Some(n) => n, case None => 0 };")]
    [InlineData("return match maybe { case None => 0, case Some(n) => n };")]
    [InlineData("return match result { case Ok(n) => n, case Err(text) => 0 - 1 };")]
    [InlineData("match shape { case Circle(r) { return r; } case Rect(w, h) { return w * h; } case Empty { return 0; } }")]
    [InlineData("match light { case Green { return 2; } case Red { return 1; } }")]
    [InlineData("match maybe { case Some(n) { return n; } case None { return 0; } }")]
    [InlineData("match result { case Err(text) { return 0 - 1; } case Ok(n) { return n; } }")]
    [InlineData("match flag { case true { return 1; } case false { return 0; } }")]
    public void TheLastCaseNeedsNoTest(string body)
    {
        var source = $$"""
            enum Shape { Circle(radius: Int), Rect(width: Int, height: Int), Empty }
            enum Light { Red, Green }
            fn pick(shape: Shape, light: Light, maybe: Int?, result: Result<Int, Text>, flag: Bool) -> Int { {{body}} }
            fn main() -> Void { print(pick(Shape.Empty, Light.Red, nil, ok<Int, Text>(1), true)); }
            """;
        Assert.DoesNotContain(Impossible, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.Contains(Impossible, GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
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
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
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
    public void AFunctionThatOnlyPicksAShortValueEntersItsCallers(bool isShort, string body)
    {
        var source = $$"""
            enum Shape { Circle(radius: Int), Rect(width: Int, height: Int) }
            fn pick(shape: Shape, n: Int, text: Text) -> Int { {{body}} }
            fn main() -> Void { print(pick(Shape.Rect(2, 3), 1, "a")); }
            """;
        var lines = GeneratedProgram.Generate(source, optimize: true).Split('\n');
        var declaration = Array.FindIndex(lines, static line => line.Contains("static int pick(", StringComparison.Ordinal));
        Assert.Equal(isShort, lines[declaration - 1].Contains(InliningHint, StringComparison.Ordinal));
        GeneratedProgram.RunBothWays(source);
    }
}
