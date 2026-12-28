using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Sums of real numbers that test once what several operations, calls or iterations compute.</summary>
public sealed class RealSumTests
{
    private const string Types = """
        include vela.core.math as math;
        interface Shape { fn area(scale: Double) -> Double; }
        class Square(size: Double) implements Shape {
            var side: Double = size;
            fn area(scale: Double) -> Double { return self.side * self.side * scale; }
        }
        class Always(size: Double) implements Shape {
            fn area(scale: Double) -> Double { return size; }
        }
        class Least(size: Double) implements Shape {
            sides: List<Double> = [size, 2.0];
            fn area(scale: Double) -> Double { return math.min(self.sides[0] * self.sides[0] * scale, 3.0) + 1.0 / self.sides[1]; }
        }

        """;

    private const string Unchecked = "__velaUnchecked_";

    private const string Batches = "VelaBatch.EndOfSum(";

    [Theory]
    [InlineData("1.0 + shape.area(scale)")]
    [InlineData("shape.area(scale) - 1.0")]
    [InlineData("shape.area(scale) - shape.area(scale)")] // Infinity minus infinity.
    [InlineData("(shape.area(scale)) * 0.0")] // Infinity by zero.
    [InlineData("shape.area(scale) / 1.0e300")]
    [InlineData("shape.area(scale) % 3.0")]
    [InlineData("shape.area(scale) * 2.0 + shape.area(1.0) / 3.0")]
    [InlineData("grow(square) + shape.area(scale)")]
    [InlineData("grow(square) + shape.area(scale) + grow(square)")]
    [InlineData("shape.area(scale) + grow(square)", false)] // The second call changes what the first one reads.
    [InlineData("shape.area(scale * 1.0e10) + 1.0", false)] // The argument has a failure of its own.
    [InlineData("1.0 / shape.area(scale)", false)] // One divided by infinity is zero.
    [InlineData("1.0 % shape.area(scale)", false)] // The remainder of one and infinity is one.
    [InlineData("math.min(shape.area(scale), 1.0)", false)]
    [InlineData("shape.area(scale)", false)]
    public void AnOperationTestsTheMethodsThatItUses(string value, bool isUnchecked = true)
    {
        var source = Types + $$"""
            fn grow(square: Square) -> Double {
                square.side = square.side * 2.0;
                return square.side;
            }
            fn probe(shape: Shape, square: Square, scale: Double) -> Double {
                let value = {{value}};
                return value;
            }
            fn attempt(shape: Shape, square: Square, scale: Double) -> Void {
                try { print(probe(shape, square, scale)); } catch VelaRuntimeException error { print(error.message); }
                print(square.side);
            }
            fn main() -> Void {
                for scale in [0.0, 1.0, -2.0, 1.0e300, -1.0e300] {
                    for size in [0.0, 0.5, 1.0e10, 1.0e160] {
                        let square = Square(size);
                        attempt(square, square, scale);
                        attempt(Always(size), square, scale);
                        attempt(Least(size), square, scale);
                    }
                }
            }
            """;
        Assert.Equal(isUnchecked, Function(source, "probe").Contains(Unchecked, StringComparison.Ordinal));
        Assert.DoesNotContain(Unchecked, GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("class Other(size: Double) implements Shape { var side: Double = size; fn area(scale: Double) -> Double { self.side += 1.0; return self.side * scale; } }")]
    [InlineData("class Other(size: Double) implements Shape { fn area(scale: Double) -> Double { print(scale); return size * scale; } }")]
    [InlineData("class Other(size: Double) implements Shape { fn area(scale: Double) -> Double { return size * show(scale); } }")]
    [InlineData("class Other(size: Double) implements Shape { fn area(scale: Double) -> Double { return size * self.other(); } fn other() -> Double { return 2.0; } }")]
    [InlineData("class Other(size: Double) implements Shape { fn area(scale: Double) -> Double { return Double(math.abs(3) * 2) * size; } }")] // The product can overflow.
    [InlineData("class Other<T>(size: Double, item: T) implements Shape { fn area(scale: Double) -> Double { return size * scale; } }", ", 1")]
    public void AnInterfaceNeedsThatAllItsMethodsOnlyCompute(string other, string argument = "")
    {
        var source = Types + other + $$"""

            fn show(value: Double) -> Double { print(value); return value; }
            fn sum(shapes: List<Shape>, scale: Double) -> Double {
                var total = 0.0;
                for shape in shapes { total += shape.area(scale); }
                return total;
            }
            fn main() -> Void {
                let shapes = List<Shape>();
                for i in 0..40 { shapes.append(Square(Double(i))); shapes.append(Other(Double(i){{argument}})); }
                print(sum(shapes, 2.0));
                try { print(sum(shapes, 1.0e306)); } catch VelaRuntimeException error { print(error.message); }
            }
            """;
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.DoesNotContain(Unchecked, Function(source, "sum"), StringComparison.Ordinal);
        Assert.DoesNotContain(Batches, code, StringComparison.Ordinal);
        Assert.DoesNotContain(Unchecked, code[code.IndexOf("interface Shape", StringComparison.Ordinal)..code.IndexOf("class Square", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void RecordsStructsAndOtherNumbersWork()
    {
        const string source = """
            record Point { x: Double; y: Double; fn dot(k: Double) -> Double { return self.x * k + self.y * k; } }
            record Wide { a: Double; b: Double; c: Double; d: Double; e: Double; fn sum() -> Double { return self.a + self.b + self.c + self.d + self.e; } }
            record Named<T> { item: T; size: Double; fn twice() -> Double { return self.size * 2.0; } }
            struct Pair { a: Float; b: Float; fn sum() -> Float { return self.a * self.b + 1.0f; } }
            class Line(from: Double, string: Double) {
                fn length(double: Double, times: Double = 2.0) -> Double { return (string - from) * double * times; }
                fn whole() -> Int { return 3; }
            }
            fn records(k: Double) -> Double { let p = Point(k, 2.0); let w = Wide(k, k, 1.0, 2.0, 3.0); return p.dot(k) - 1.0 + w.sum(); }
            fn structs(k: Float) -> Float { let q = Pair(k, k); return q.sum() - q.sum(); }
            fn generics(k: Double) -> Double { let n = Named("a", k); return n.twice() * 2.0; }
            fn positions(k: Double) -> Double { let line = Line(k, 1.0); return 1.0 + line.length(k, 3.0); }
            fn defaults(k: Double) -> Double { let line = Line(k, 1.0); return 1.0 + line.length(k); }
            fn names(k: Double) -> Double { let line = Line(k, 1.0); return 1.0 + line.length(times: k, double: 3.0); }
            fn attempt(work: Fn<(Double), Double>, k: Double) -> Void {
                try { print(work(k)); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                for k in [2.0, 1.0e160, 1.0e308] {
                    attempt(records, k); attempt(generics, k); attempt(positions, k); attempt(defaults, k); attempt(names, k);
                }
                for k in [2.0f, 1.0e30f] {
                    try { print(structs(k)); } catch VelaRuntimeException error { print(error.message); }
                }
                print(Line(1.0, 2.0).whole());
            }
            """;
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("p.__velaUnchecked_dot(k)", Function(source, "records"), StringComparison.Ordinal);
        Assert.Contains("w.__velaUnchecked_sum()", Function(source, "records"), StringComparison.Ordinal);
        Assert.Contains("q.__velaUnchecked_sum()", Function(source, "structs"), StringComparison.Ordinal);
        Assert.Contains("line.__velaUnchecked_length(k, 3.0d)", Function(source, "positions"), StringComparison.Ordinal);
        Assert.DoesNotContain(Unchecked, Function(source, "defaults"), StringComparison.Ordinal);
        Assert.DoesNotContain(Unchecked, Function(source, "names"), StringComparison.Ordinal);
        Assert.DoesNotContain("__velaUnchecked_twice", code, StringComparison.Ordinal);
        Assert.DoesNotContain("__velaUnchecked_whole", code, StringComparison.Ordinal);
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void AMethodSeesTheFieldsAndElementsThatChangeBetweenItsCalls()
    {
        const string source = """
            class Box() {
                var side: Double = 1.0;
                m: List<Double> = [1.0, 2.0];
                fn twice() -> Double { return self.side * 2.0; }
                fn first() -> Double { return self.m[0] * 2.0; }
            }
            fn stores(b: Box, k: Double) -> Double {
                let a = b.twice() + 1.0;
                b.side = a * k;
                let c = b.twice() + a;
                b.side = c * k;
                b.m[0] = c + b.first();
                let d = b.first() * k;
                b.m[1] = d;
                return b.first() + b.twice() + d;
            }
            fn others(b: Box, c: Box, k: Double) -> Double {
                b.side = c.twice() + 1.0;
                c.side = b.twice() + 1.0;
                b.side = c.twice() * b.twice() * k;
                return b.side + c.side;
            }
            fn main() -> Void {
                for k in [2.0, 1.0e77, 1.0e100, 1.0e150, 1.0e300, 1.0e308] {
                    let b = Box();
                    let c = Box();
                    try { print(stores(b, k)); } catch VelaRuntimeException error { print(error.message); }
                    print($"{b.side} {b.m[0]} {b.m[1]}");
                    try { print(others(b, c, k)); print(others(b, b, k)); } catch VelaRuntimeException error { print(error.message); }
                    print($"{b.side} {c.side}");
                }
            }
            """;
        Assert.Contains("b.__velaUnchecked_twice() + a", Function(source, "stores"), StringComparison.Ordinal);
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void OtherWaysToBuildKeepTheMethodsAsTheyAre()
    {
        const string source = Types + """
            fn sum(shapes: List<Shape>) -> Double { var total = 0.0; for shape in shapes { total += shape.area(2.0); } return total; }

            """;
        const string program = source + "fn main() -> Void { print(sum([Square(2.0)])); }";
        foreach (var options in new[] { new VelaCompileOptions { Coverage = true }, new VelaCompileOptions { Profile = true }, new VelaCompileOptions { DebugHooks = true } })
        {
            var code = VelaCompiler.Compile(new SourceText(program, "program.vela"), options).GeneratedSource!;
            Assert.DoesNotContain(Unchecked, code, StringComparison.Ordinal);
            Assert.DoesNotContain(Batches, code, StringComparison.Ordinal);
        }

        // A program in C# can implement the interface of a library.
        var library = VelaCompiler.CompileLibrary(new SourceText(source + "public fn answer(k: Double) -> Double { let square = Square(k); return 1.0 + square.area(k) + sum([square]); }", "library.vela"), "shapes").Compilation;
        Assert.False(library.HasErrors, string.Join(Environment.NewLine, library.Diagnostics.Select(static item => item.Message)));
        Assert.DoesNotContain(Unchecked, library.GeneratedSource!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for s in shapes { total += s.area(scale); }")]
    [InlineData("for s in shapes { total -= s.area(scale); }")]
    [InlineData("for s in shapes { total = total - s.area(scale) * 2.0; }")]
    [InlineData("for s in shapes { let a = s.area(scale); total += a; other -= a * a; }")]
    [InlineData("for s in shapes { let a = s.area(scale); let b = 1.0 / (a - 6.0); total += b; }")]
    [InlineData("for x in numbers { total += x; }")]
    [InlineData("for x in numbers { total += 1.0 / x; }")]
    [InlineData("for x in numbers { total += 1.0 % (x * 1.0e10); }")]
    [InlineData("for x in numbers { let d = x - 3.0; total += d * d; }")]
    [InlineData("for x in numbers { let d = x * 1.0e300; total += 1.0 / d; }")]
    [InlineData("for x in numbers { let d = x * 1.0e300; total += math.min(d, 5.0); }")]
    [InlineData("for x in numbers { total += x; other = x * 1.0e200; }")]
    [InlineData("for x in numbers { other = x * 1.0e200; other = 1.0; }")]
    [InlineData("for x in numbers { total += x; other = 2.0; }")]
    [InlineData("for x in numbers { total += x; total = total * 0.25; }")]
    [InlineData("for x in numbers { total = x * 1.0e200; total += 1.0; }")]
    [InlineData("for x in numbers { total += x; other += total; }")]
    [InlineData("for x in numbers { other += total; total += x; }")]
    [InlineData("for x in numbers { total = total * 0.5 + x; }")]
    [InlineData("for x in numbers { total = x - total * 2.0; }")]
    [InlineData("for x in numbers { total = 1.0 / (total * x * 1.0e200); }")]
    [InlineData("for x in numbers { small += Float(x); }")] // The conversion fails before the sum.
    [InlineData("for x in numbers { small = small - Float(x) * 2.0f; total += Double(small); }")]
    [InlineData("for x in numbers { let y = numbers[30]; total += y * x; }")] // Some lists do not have the element.
    [InlineData("for x in numbers { total += numbers[260] * x; }")]
    [InlineData("for x in numbers { total += math.sqrt(x) + math.abs(-x) + math.floor(x) + math.max(x, 1.0); }")]
    [InlineData("for x in numbers { total += square(x) - square(2.0); }")]
    [InlineData("for x in array { total += x * scale; }")]
    [InlineData("for x in copied(numbers) { total += x; }")] // The call prints, so it can only run once.
    [InlineData("for k in wholes { total += Double(k) * scale; }")]
    [InlineData("for p in points { total += p.x * p.y; }")]
    [InlineData("for p in points { total += p.dot(scale); }")]
    [InlineData("for x in numbers { for y in numbers { total += x * y; } }")]
    public void ALoopThatOnlyComputesTestsManyIterationsAtOnce(string loop)
    {
        var source = Program(loop);
        Assert.Contains(Batches, Function(source, "run"), StringComparison.Ordinal);
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for x in numbers { if x > 1.0 { total += x; } }")]
    [InlineData("for x in numbers { total += x; print(total); }")]
    [InlineData("for x in numbers { total += x; if total > 50.0 { break; } }")]
    [InlineData("for x in numbers { total += x; count += 1; }")]
    [InlineData("for x in numbers { let k = Int(x); total += x; }")]
    [InlineData("for x in numbers { let k = wholes[0] + 1; total += x; }")]
    [InlineData("for x in numbers { let k = wholes[0]; total += x; }")]
    [InlineData("for x in numbers { total += loud(x); }")]
    [InlineData("for x in numbers { let y = loud(x); total += y; }")]
    [InlineData("for x in numbers { let y = 1.0 / x; loud(y); }")]
    [InlineData("for s in shapes { total += 1.0 / s.area(scale); }")]
    [InlineData("for p in points { holder.side += p.x; }")]
    [InlineData("for x in numbers { array[0] += x; }")]
    [InlineData("for x in numbers { total += x; defer print(x); }")]
    [InlineData("for x in numbers { let y = x; }")]
    [InlineData("for x in numbers { other = x; }")] // There is nothing to test.
    [InlineData("for s in shapes { let a = s.area(scale); total += 1.0; }")] // Nothing uses the value.
    [InlineData("for x in numbers { let y = numbers[30]; total += 1.0; }")]
    [InlineData("for x in numbers { var d = x; total += d; }")]
    [InlineData("for i in 0..numbers.count { total += numbers[i]; }")]
    [InlineData("for x in numbers { let f = fn(y: Double) -> Double { return y * x; }; total += f(2.0); }")]
    public void ALoopThatDoesSomethingElseTestsEachIteration(string loop)
    {
        var source = Program(loop);
        Assert.DoesNotContain(Batches, Function(source, "run"), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void LoopsOfOtherKindsOfFunctionsWork()
    {
        const string source = Types + """
            class Scene(first: Double) {
                shapes: List<Shape> = [Square(first), Always(1.0)];
                var total: Double = 0.0;
                fn fill(count: Int) -> Void { for i in 0..count { self.shapes.append(Square(Double(i))); } }
                fn sum(scale: Double) -> Double { var total = self.total; for s in self.shapes { total += s.area(scale) * scale; } return total; }
                async fn later(scale: Double) -> Double { var total = 0.0; for s in self.shapes { total += s.area(scale); } return total; }
            }
            struct Group { numbers: List<Double>; fn sum() -> Double { var total = 0.0; for x in self.numbers { total += x * 1.0e300; } return total; } }
            fn all<T>(items: List<T>, numbers: List<Double>) -> Double { var total = Double(items.count); for x in numbers { total += x * x; } return total; }
            fn numbers(count: Int) -> List<Double> { let result = List<Double>(); for i in 0..count { result.append(Double(i)); } return result; }
            async fn main() -> Void {
                let scene = Scene(3.0);
                scene.fill(300);
                for scale in [1.0, 0.5, 1.0e307, 1.0e200] {
                    try { print(scene.sum(scale)); } catch VelaRuntimeException error { print(error.message); }
                    try { print(await scene.later(scale)); } catch VelaRuntimeException error { print(error.message); }
                }
                try { print(Group(numbers(300)).sum()); } catch VelaRuntimeException error { print(error.message); }
                try { print(Group(numbers(20000)).sum()); } catch VelaRuntimeException error { print(error.message); }
                print(all(["a"], numbers(1000)));
                print(all([1], List<Double>()));
            }
            """;
        Assert.Equal(4, GeneratedProgram.Generate(source, optimize: true).Split(Batches).Length - 1);
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed)
    {
        var source = RandomRealSums.Create(seed);
        Assert.Contains(Batches, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    /// <summary>A loop over lists of many lengths, where some elements or none are so large or so small that something fails.</summary>
    private static string Program(string loop) => Types + $$"""
        record Point { x: Double; y: Double; fn dot(k: Double) -> Double { return self.x * k + self.y * k; } }
        fn square(value: Double) -> Double { return value * value; }
        fn loud(value: Double) -> Double { print(value); return value; }
        fn copied(numbers: List<Double>) -> List<Double> { print("copied"); let result = List<Double>(); for x in numbers { result.append(x); } return result; }
        fn run(shapes: List<Shape>, numbers: List<Double>, array: Array<Double>, wholes: List<Int>, points: List<Point>, holder: Square, scale: Double) -> Void {
            var total = 1.0;
            var other = 2.0;
            var small = 0.5f;
            var count = 0;
            try { {{loop}} } catch VelaRuntimeException error { print(error.message); }
            print($"{total} {other} {small} {count} {holder.side} {array.length}");
        }
        fn main() -> Void {
            for size in [0, 1, 23, 24, 25, 256, 257, 279, 280, 300] {
                for place in [-1, 0, 22, 23, 24, 255, 256, 279, 299] {
                    if place < size {
                        for value in [0.0, 1.0e200, -1.7e308] {
                            let shapes = List<Shape>();
                            let numbers = List<Double>();
                            let array = Array<Double>(size);
                            let wholes = List<Int>();
                            let points = List<Point>();
                            for i in 0..size {
                                let number = if place >= 0 && (i == place || i == place + 1 || i == size - 1) { value } else { Double(i % 5) + 1.0 };
                                if i % 3 == 0 { shapes.append(Square(number)); } else if i % 3 == 1 { shapes.append(Always(number)); } else { shapes.append(Least(number)); }
                                numbers.append(number);
                                array[i] = number;
                                wholes.append(i);
                                points.append(Point(number, number));
                            }
                            run(shapes, numbers, array, wholes, points, Square(1.0), if place == 23 { 1.0e307 } else { 2.0 });
                        }
                    }
                }
            }
        }
        """;

    /// <summary>Returns the C# code of a function.</summary>
    private static string Function(string source, string name)
    {
        var code = GeneratedProgram.Generate(source, optimize: true);
        var start = code.IndexOf($" {name}(", code.IndexOf("class Program", StringComparison.Ordinal), StringComparison.Ordinal);
        return code[start..code.IndexOf("\n    }", start, StringComparison.Ordinal)];
    }
}
