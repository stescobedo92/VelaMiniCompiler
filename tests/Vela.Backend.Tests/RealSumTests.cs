using System.Globalization;
using System.Text.RegularExpressions;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Sums of real numbers that test once what several operations, calls or iterations compute.</summary>
public sealed class RealSumTests
{
    private const string Types = """
        include vela.core.math as math;
        include vela.core.text as text;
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

    private const string Together = "VelaBatch.IsLongSum";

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
        Assert.DoesNotContain(Together, code, StringComparison.Ordinal);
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
    public void ACallStaysInItsStatementWhenALoopIsJoinedOrRepeated()
    {
        const string source = """
            include vela.core.math as math;
            class Limit(first: Double) {
                var value: Double = first;
                numbers: List<Double> = [first, 2.0];
                fn times(k: Double) -> Double { return self.value * k; }
                fn first_number() -> Double { return self.numbers[0] * 1.0; }
            }
            class Body(start: Double) { var x: Double = start; var v: Double = 1.0; }
            fn condition(limit: Limit) -> Void {
                for i in 0..8 {
                    var x = 1.0;
                    var steps = 0;
                    while steps < 100 && x < limit.times(1.0) + 1.0 {
                        x = x * 2.0;
                        steps += 1;
                    }
                    limit.value = limit.value / 4.0;
                    print(steps);
                }
            }
            fn declared(limit: Limit) -> Void {
                for i in 0..8 {
                    let start = limit.first_number() + 1.0;
                    var x = start;
                    var steps = 0;
                    while steps < 50 && x < 1000.0 {
                        x = x * 2.0 + start;
                        steps += 1;
                    }
                    limit.numbers[0] = limit.numbers[0] / 4.0;
                    print($"{steps} {x}");
                }
            }
            fn stored(limit: Limit, out: Array<Double>) -> Void {
                for i in 0..out.length { out[i] = Double(i) * (limit.times(2.0) + 1.0); }
                for i in 1..out.length { out[i] = out[i - 1] + limit.times(2.0) * 0.5; limit.value = out[i]; }
            }
            fn added(limit: Limit, rows: Array<Double>, out: Array<Double>, n: Int) -> Void {
                for i in 0..n {
                    let factor = limit.times(1.0) + rows[i];
                    for j in 0..n { out[j] += factor * rows[i * n + j]; }
                }
            }
            fn moved(limit: Limit, bodies: List<Body>) -> Void {
                for step in 0..100 {
                    for i in 0..bodies.count { bodies[i].v += limit.times(0.001) * bodies[i].x; bodies[i].x += bodies[i].v * 0.01; }
                }
            }
            fn main() -> Void {
                condition(Limit(1000.0));
                declared(Limit(64.0));
                let out = Array<Double>(40);
                try { stored(Limit(3.0), out); } catch VelaRuntimeException error { print(error.message); }
                print($"{out[1]} {out[7]} {out[39]}");
                let rows = Array<Double>(256);
                for i in 0..256 { rows[i] = Double(i); }
                let sums = Array<Double>(16);
                added(Limit(2.0), rows, sums, 16);
                print($"{sums[0]} {sums[15]}");
                let bodies = List<Body>();
                for i in 0..10 { bodies.append(Body(Double(i))); }
                moved(Limit(2.0), bodies);
                print($"{bodies[1].x} {bodies[9].v}");
                try { moved(Limit(1.0e308), bodies); } catch VelaRuntimeException error { print(error.message); }
                print($"{bodies[1].x} {bodies[9].v}");
            }
            """;
        Assert.Contains("limit.__velaUnchecked_times(1.0d) + 1.0d", Function(source, "condition"), StringComparison.Ordinal);
        Assert.StartsWith("10\n8\n6\n5\n3\n1\n1\n1\n", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void ATypeParameterWithTheNameOfAClassIsAnotherType()
    {
        const string source = """
            interface Shape { fn area(k: Double) -> Double; }
            class Other(a: Double) implements Shape { fn area(k: Double) -> Double { print(k); return a * k; } }
            class Plain(a: Double) { fn area(k: Double) -> Double { return a + k * 2.0; } }
            fn once<Plain: Shape>(item: Plain, k: Double) -> Double { return item.area(k) + 1.0; }
            fn all<Plain: Shape>(items: List<Plain>, k: Double) -> Double { var total = 0.0; for item in items { total += item.area(k); } return total; }
            fn main() -> Void {
                print(once(Other(1.0), 2.0));
                print(all([Other(1.0), Other(2.0)], 2.0));
                let plain = Plain(1.0);
                print(plain.area(2.0) + 1.0);
            }
            """;
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.DoesNotContain("item." + Unchecked, code, StringComparison.Ordinal);
        Assert.Contains("plain." + Unchecked, code, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AVariableThatALaterStatementReplacesKeepsItsFailure()
    {
        // The sums between both statements are so many that they do not wait for the same test.
        var names = Enumerable.Range(0, 40).Select(static index => "s" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        var source = $$"""
            fn run(numbers: List<Double>) -> Void {
                var t = 100.0;
                {{string.Join(" ", names.Select(static name => $"var {name} = 0.0;"))}}
                for x in numbers {
                    t = t * x;
                    {{string.Join(" ", names.Select(static name => $"{name} += x * 1.0e-200;"))}}
                    t = 5.0;
                }
                print(t + {{string.Join(" + ", names)}});
            }
            fn main() -> Void {
                let numbers = List<Double>();
                for i in 0..64 { numbers.append(1.0); }
                run(numbers);
                numbers[40] = 1.7e308;
                numbers[41] = 1.7e308;
                run(numbers);
            }
            """;
        Assert.Contains(Together, Function(source, "run"), StringComparison.Ordinal);
        Assert.Contains("program.vela:5:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void ALambdaSeesTheVariablesOfALoop()
    {
        const string source = """
            fn run(numbers: List<Double>) -> Double {
                var total = 0.0;
                let read = fn() -> Double { return total; };
                for x in numbers { total += x; }
                let before = read();
                for x in numbers { total += x; }
                return before + read();
            }
            fn main() -> Void {
                let numbers = List<Double>();
                for i in 0..100 { numbers.append(Double(i)); }
                print(run(numbers));
            }
            """;
        Assert.DoesNotContain(Together, Function(source, "run"), StringComparison.Ordinal);
        Assert.Equal("14850\n", GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n"));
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
            Assert.DoesNotContain(Together, code, StringComparison.Ordinal);
        }

        // A program in C# can implement the interface of a library.
        var library = VelaCompiler.CompileLibrary(new SourceText(source + "public fn answer(k: Double) -> Double { let square = Square(k); return 1.0 + square.area(k) + sum([square]); }", "library.vela"), "shapes").Compilation;
        Assert.False(library.HasErrors, string.Join(Environment.NewLine, library.Diagnostics.Select(static item => item.Message)));
        Assert.DoesNotContain(Unchecked, library.GeneratedSource!, StringComparison.Ordinal);
    }

    [Fact]
    public void TheEditorSeesEachVariableOfALoopOnce()
    {
        const string source = "fn sum(numbers: List<Double>) -> Double { var total = 0.0; for x in numbers { let part = x * 0.5; total += part; } return total; }";
        Assert.Contains(Together, Function(source, "sum"), StringComparison.Ordinal);

        var model = VelaCompiler.Compile(new SourceText(source, "program.vela"), new VelaCompileOptions(CollectSemanticModel: true)).SemanticModel!;
        var part = Assert.Single(model.Declarations, static symbol => symbol.Name == "part");
        _ = Assert.Single(model.FindUses(part));
        Assert.Equal(model.References.Distinct(), model.References);
    }

    [Theory]
    [InlineData("for s in shapes { total += s.area(scale); }")]
    [InlineData("for s in shapes { total -= s.area(scale); }")]
    [InlineData("for s in shapes { total = total - s.area(scale) * 2.0; }")]
    [InlineData("for s in shapes { let a = s.area(scale); total += a; other -= a * a; }")]
    [InlineData("for s in shapes { let double_scale = scale * 2.0; total += s.area(double_scale); }")]
    [InlineData("for s in shapes { let a = s.area(scale); let b = 1.0 / (a - 6.0); total += b; }")]
    [InlineData("for x in numbers { let next = total * 0.5 + x; total = next; }")]
    [InlineData("for x in numbers { let next = total * 2.0 + x; other = total; total = next; }")]
    [InlineData("for x in numbers { let y = x - other; let sum = total + y; other = (sum - total) - y; total = sum; }")]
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
    [InlineData("for x in numbers { small += Float(x); }")] // The conversion fails before the sum.
    [InlineData("for x in numbers { small = small - Float(x) * 2.0f; total += Double(small); }")]
    [InlineData("for x in numbers { let y = numbers[30]; total += y * x; }")] // Some lists do not have the element.
    [InlineData("for x in numbers { total += numbers[260] * x; }")]
    [InlineData("for x in numbers { total += math.sqrt(x) + math.abs(-x) + math.floor(x) + math.max(x, 1.0); }")]
    [InlineData("for x in numbers { total += square(x) - square(2.0); }")]
    [InlineData("for x in array { total += x * scale; }")]
    [InlineData("for x in copied(numbers) { total += x; }")] // The call prints, so it can only run once.
    [InlineData("for k in wholes { total += Double(k) * scale; }")]
    [InlineData("for k in wholes { total += Double(k) * 2.0 * scale; }")]
    [InlineData("for p in points { total += p.x * p.y; }")]
    [InlineData("for p in points { total += p.dot(scale); }")]
    [InlineData("for x in numbers { for y in numbers { total += x * y; } }")]
    public void ALoopThatOnlyComputesTestsItsIterationsTogether(string loop)
    {
        var source = Program(loop);
        Assert.Contains(Together, Function(source, "run"), StringComparison.Ordinal);
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for x in numbers { if x > 1.0 { total += x; } }")]
    [InlineData("for x in numbers { total += x; print(total); }")]
    [InlineData("for x in numbers { total += x; if total > 50.0 { break; } }")]
    [InlineData("for x in numbers { total += x; count += 1; }")]
    [InlineData("for x in numbers { let k = Int(x); total += x; }")]
    [InlineData("for x in numbers { let isBig = x > 1.0; total += x; }")]
    [InlineData("for x in numbers { total += math.min(x * 1.5, 5.0) + math.min(x * 2.5, 6.0); }")]
    [InlineData("for x in numbers { let k = wholes[0] + 1; total += x; }")]
    [InlineData("for x in numbers { let k = wholes[0]; total += x; }")]
    [InlineData("for x in numbers { total += loud(x); }")]
    [InlineData("for x in numbers { let y = loud(x); total += y; }")]
    [InlineData("for x in numbers { let y = 1.0 / x; loud(y); }")]
    [InlineData("for s in shapes { total += 1.0 / s.area(scale); }")]
    [InlineData("for s in shapes { total += s.area(scale * 2.0); }")]
    [InlineData("for x in numbers { total += square(x * 2.0); }")]
    [InlineData("for p in points { total += p.twice(scale); }")]
    [InlineData("for k in wholes { total += Double(k * 2); }")]
    [InlineData("for x in numbers { total += larger(x); }")]
    [InlineData("for x in numbers { total += math.round(x, 2); }")]
    [InlineData("for x in numbers { total = 1.0 / (total * x * 1.0e200); }")] // Two values that no sum shows cost more than their tests.
    [InlineData("for x in numbers { let a = x * 1.0e200; let b = x * 1.0e300; total += 1.0 / a + 1.0 / b; }")]
    [InlineData("for part in text.split(\"1,2,3\", \",\") { total += Double(text.length(part)); }")]
    [InlineData("for part in text.split(\"1,2,3\", \",\") { total += 1.5; }")] // The parts are not in a list.
    [InlineData("for (a, b) in [(1.0, scale), (2.0, scale)] { total += a * b; }")]
    [InlineData("for p in points { holder.side += p.x; }")]
    [InlineData("for x in numbers { array[0] += x; }")]
    [InlineData("for x in numbers { total += x; defer print(x); }")]
    [InlineData("for x in numbers { let y = x; }")]
    [InlineData("for x in numbers { other = x; }")] // There is nothing to test.
    [InlineData("for s in shapes { let a = s.area(scale); total += 1.0; }")] // Nothing uses the value.
    [InlineData("for x in numbers { let y = numbers[30]; total += 1.0; }")]
    [InlineData("for x in numbers { var d = x; total += d; }")]
    [InlineData("for x in numbers { var total = x * 1.0e200; total += 1.0; }")] // The other variable with that name keeps its value.
    [InlineData("for i in 0..numbers.count { total += numbers[i]; }")]
    [InlineData("for x in numbers { let f = fn(y: Double) -> Double { return y * x; }; total += f(2.0); }")]
    public void ALoopThatDoesSomethingElseTestsEachIteration(string loop)
    {
        var source = Program(loop);
        Assert.DoesNotContain(Together, Function(source, "run"), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("let items = Array<Double>(12); for q in 0..12 { items[q] = Double(q); }", "items[i]")]
    [InlineData("let items = List<Double>(); for q in 0..12 { items.append(Double(q)); }", "items[i]")]
    [InlineData("let items = [1.0, 2.0, 3.0];", "items[i % 3]")]
    [InlineData("let items = List<List<Double>>(); for q in 0..12 { items.append([Double(q), 1.0]); }", "items[i][0]", false)]
    [InlineData("let items = List<Point>(); for q in 0..12 { items.append(Point(Double(q), 1.0)); }", "items[i].x", false)]
    [InlineData("var item = Point(1.0, 2.0);", "item.y")]
    [InlineData("var item = Pair(1.0, 2.0);", "item.first")]
    [InlineData("let item = Least(3.0);", "item.sides[0]")]
    [InlineData("let item = Least(3.0);", "item.area(0.5)")]
    [InlineData("let item = 7;", "Double(item + i)")]
    public void ALoopInsideAnotherOneReadsWhatTheOtherOneKeeps(string setup, string value, bool isTogether = true)
    {
        string[] outer = ["for i in 0..12 { LOOP }", "var i = 0; while i < 12 { LOOP i += 1; }", "for i in wholes { LOOP }", "for i in 0..12 { for j in 0..3 { LOOP } }"];
        string[] collections = ["numbers", "array", "rows[i % 2]", "[1.0, 2.0, other]"];
        var functions = outer.SelectMany((_, first) => collections.Select((_, second) => (first, second))).Select(pair => $$"""
            fn run{{pair.first}}{{pair.second}}(numbers: List<Double>, array: Array<Double>, rows: List<List<Double>>, wholes: List<Int>, scale: Double) -> Void {
                var total = 0.0;
                var other = 1.0;
                {{setup}}
                try { {{outer[pair.first].Replace("LOOP", $"for x in {collections[pair.second]} {{ total += x * {value} * scale; }} other += total * 0.5;", StringComparison.Ordinal)}} } catch VelaRuntimeException error { print(error.message); }
                print($"{total} {other}");
            }

            """).ToArray();
        var source = Types + "record Point { x: Double; y: Double; }\nstruct Pair { first: Double; second: Double; }\n" + string.Concat(functions) + $$"""
            fn main() -> Void {
                for scale in [1.0, 1.0e306] {
                    let numbers = List<Double>();
                    let array = Array<Double>(30);
                    let rows = List<List<Double>>();
                    let wholes = List<Int>();
                    rows.append(List<Double>());
                    rows.append(List<Double>());
                    for i in 0..30 { numbers.append(Double(i)); array[i] = Double(i); rows[i % 2].append(Double(i)); if i < 12 { wholes.append(i); } }
                    {{string.Concat(outer.SelectMany((_, first) => collections.Select((_, second) => $"run{first}{second}(numbers, array, rows, wholes, scale); ")))}}
                }
            }
            """;
        Assert.Equal(isTogether, Function(source, "run00").Contains(Together, StringComparison.Ordinal));
        Assert.Contains("program.vela:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void ListsInsideOthersAndMethodsOfStructsTestEachIteration()
    {
        const string source = """
            struct Group { numbers: List<Double>; k: Double; fn sum() -> Double { var total = 0.0; for x in self.numbers { total += x * self.k; } return total; } }
            record Factor { k: Double; fn sum(numbers: List<Double>) -> Double { var total = 0.0; for x in numbers { total += x * self.k; } return total; } }
            fn rows(numbers: List<Double>, scale: Double) -> Double {
                let table = List<List<Double>>();
                for i in 0..4 { table.append(List<Double>()); }
                for x in numbers { table[1].append(x); }
                var total = 0.0;
                for i in 0..4 { for x in table[i] { total += x * scale; } }
                for row in table { for x in row { total += x; } }
                for i in 0..4 { let row = table[i]; for x in row { total += x; } }
                return total;
            }
            fn main() -> Void {
                let numbers = List<Double>();
                for i in 0..30 { numbers.append(Double(i)); }
                for scale in [2.0, 1.0e306] {
                    try { print(rows(numbers, scale)); } catch VelaRuntimeException error { print(error.message); }
                    try { print(Group(numbers, scale).sum()); } catch VelaRuntimeException error { print(error.message); }
                    try { print(Factor(scale).sum(numbers)); } catch VelaRuntimeException error { print(error.message); }
                }

                print(rows(numbers, 1.0e306));
            }
            """;
        Assert.DoesNotContain(Together, Function(source, "rows"), StringComparison.Ordinal);
        Assert.Single(Regex.Matches(GeneratedProgram.Generate(source, optimize: true), Regex.Escape(Together))); // The one of the record.
        Assert.Contains("program.vela:8:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void AVariableTakesTheTestOfTheValueThatItCopies()
    {
        var code = Function(Program("for x in numbers { let next = total * 0.5 + x; total = next; }"), "run");
        Assert.Contains(Together, code, StringComparison.Ordinal);
        Assert.DoesNotContain("__velaHidden", code, StringComparison.Ordinal);
    }

    [Fact]
    public void CompilingALoopTakesMemoryInProportionToItsSize()
    {
        static long Allocated(int count)
        {
            // Each value carries the one before, so a list with all the previous names would grow with every statement.
            var statements = string.Concat(Enumerable.Range(1, count).Select(static index => string.Create(CultureInfo.InvariantCulture, $"let a{index} = a{index - 1} * 1.5 + x; total += a{index};\n")));
            var source = $"fn sum(numbers: List<Double>) -> Double {{ var total = 0.0; for x in numbers {{ let a0 = x * 0.5;\n{statements}}} return total; }}\nfn main() -> Void {{ print(sum([1.0])); }}";
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Contains(Together, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        _ = Allocated(10);
        var (small, large) = (Allocated(500), Allocated(4000));
        Assert.True(large < 12 * small, string.Create(CultureInfo.InvariantCulture, $"8 times as many statements took {(double)large / small:0.0} times as much memory."));
    }

    [Fact]
    public void OnlyANativeProgramTestsTheCallsOfAnInterfaceTogether()
    {
        const string source = Types + """
            fn interfaces(shapes: List<Shape>) -> Double { var total = 0.0; for shape in shapes { total += shape.area(2.0); } return total; }
            fn classes(squares: List<Square>) -> Double { var total = 0.0; for square in squares { total += square.area(2.0); } return total; }
            fn numbers(values: List<Double>) -> Double { var total = 0.0; for x in values { total += x; } return total; }
            fn main() -> Void { print($"{interfaces([Square(1.0)])} {classes([Square(1.0)])} {numbers([1.0])}"); }
            """;
        Assert.Contains("VelaBatch.IsLongSumOfCalls(", Function(source, "interfaces"), StringComparison.Ordinal);
        Assert.Contains("VelaBatch.IsLongSum(", Function(source, "classes"), StringComparison.Ordinal);
        Assert.Contains("VelaBatch.IsLongSum(", Function(source, "numbers"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("try { totals.net += item.cost(2.0); totals.tax = totals.net * totals.net; } catch VelaRuntimeException error { print(error.message); }")]
    [InlineData("try { totals.net = item.cost(2.0) + 0.0; let tax = totals.net * totals.net; totals.tax = tax; } catch VelaRuntimeException error { print(error.message); }")]
    [InlineData("try { totals.net = price * 2.0; totals.tax = totals.net * totals.net; } catch VelaRuntimeException error { print(error.message); }")]
    [InlineData("try { pair.first.net = price * 2.0; pair.first.tax = pair.first.net * pair.first.net; } catch VelaRuntimeException error { print(error.message); }")]
    [InlineData("try { shared.net = price * 2.0; shared.tax = shared.net * shared.net; } catch VelaRuntimeException error { print(error.message); }")]
    [InlineData("try { list[0].net = price * 2.0; list[0].tax = list[0].net * list[0].net; } catch VelaRuntimeException error { print(error.message); }")]
    public void AFailureKeepsWhatWasAlreadyInAStruct(string statement)
    {
        // The repetition that reports a failure has a copy of each struct, and the program can read the original later.
        GeneratedProgram.RunBothWays($$"""
            struct Totals { var net: Double; var tax: Double; }
            struct Pair { var first: Totals; var second: Double; }
            class Shared() { var net: Double = 0.0; var tax: Double = 0.0; }
            class Item(price: Double) { fn cost(units: Double) -> Double { return price * units; } }
            fn main() -> Void {
                var totals = Totals(0.0, 0.0);
                var pair = Pair(Totals(0.0, 0.0), 1.0);
                let shared = Shared();
                let list = [Totals(0.0, 0.0)];
                for price in [10.0, 1.0e200, 20.0] {
                    let item = Item(price);
                    {{statement}}
                    print($"{totals.net} {totals.tax} {pair.first.net} {pair.first.tax} {shared.net} {shared.tax} {list[0].net} {list[0].tax}");
                }
            }
            """);
    }

    [Theory]
    [InlineData("let totals = Totals(0.0, 0.0);", "totals.net = item.cost(2.0) + 0.0; totals.tax = totals.net * totals.net;", "totals")]
    [InlineData("let totals = Totals(0.0, 0.0);", "totals.net = price * 2.0; let tax = totals.net * totals.net; totals.tax = tax;", "totals")]
    [InlineData("let pair = Pair(Totals(0.0, 0.0), 1.0);", "pair.first.net = item.cost(2.0) + 0.0; pair.first.tax = pair.first.net * pair.first.net;", "pair.first")]
    [InlineData("", "given.net = item.cost(2.0) + 0.0; given.tax = given.net * given.net;", "given")]
    public void AFailureInALambdaKeepsWhatWasAlreadyInAStruct(string declaration, string statements, string changed)
    {
        // The variable is not a var, but its fields can change, and the function around the lambda reads them after the failure.
        GeneratedProgram.RunBothWays($$"""
            struct Totals { var net: Double; var tax: Double; }
            struct Pair { var first: Totals; var second: Double; }
            class Item(price: Double) { fn cost(units: Double) -> Double { return price * units; } }
            fn run(given: Totals, price: Double) -> Void {
                let item = Item(price);
                {{declaration}}
                let change = fn() -> Void { {{statements}} };
                try { change(); } catch VelaRuntimeException error { print(error.message); }
                print($"{{{changed}}.net} {{{changed}}.tax}");
            }
            fn main() -> Void { for price in [10.0, 1.0e200, 20.0] { run(Totals(0.0, 0.0), price); } }
            """);
    }

    [Fact]
    public void ALambdaOfADefaultValueKeepsWhatWasAlreadyInAStruct()
    {
        // The variables of the parameters before a default value have no name of their own.
        GeneratedProgram.RunBothWays("""
            struct Totals { var net: Double; var tax: Double; }
            interface Report { fn show(totals: Totals, change: Fn<(), Void> = fn() -> Void { print("report"); }) -> Void; }
            class Page(totals: Totals, change: Fn<(), Void> = fn() -> Void { totals.net = totals.net * 2.0; totals.tax = totals.net * totals.net; }) implements Report {
                fn run() -> Void { try { change(); } catch VelaRuntimeException error { print(error.message); } print($"{totals.net} {totals.tax}"); }
                fn show(totals: Totals, change: Fn<(), Void> = fn() -> Void { print("report"); }) -> Void { change(); print(totals.net); }
            }
            fn run(totals: Totals, change: Fn<(), Void> = fn() -> Void { totals.net = totals.net * 2.0; totals.tax = totals.net * totals.net; }) -> Void {
                try { change(); } catch VelaRuntimeException error { print(error.message); }
                print($"{totals.net} {totals.tax}");
            }
            fn main() -> Void {
                for price in [10.0, 1.0e200] {
                    let totals = Totals(price, 0.0);
                    run(totals);
                    let page = Page(Totals(price, 0.0));
                    page.run();
                    page.show(totals);
                }
            }
            """);
    }

    [Fact]
    public void ALambdaThatOnlyReadsAStructTestsItsLoopOnce()
    {
        const string source = """
            struct Rates { var tax: Double; var fixed_cost: Double; }
            fn run(numbers: List<Double>) -> Double {
                let rates = Rates(1.21, 2.0);
                let cost = fn() -> Double { var total = 0.0; for x in numbers { total += x * rates.tax + rates.fixed_cost; } return total; };
                return cost();
            }
            fn main() -> Void { print(run([1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0, 11.0, 12.0])); }
            """;
        Assert.Contains(Together, Function(source, "run"), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("let x = 1.0 + item.cost(Double(votes.length) + Double(flags.length)); print(x);")]
    [InlineData("let x = scale * Double(votes.length) + scale * Double(flags.length) * scale; let y = x * scale; print(y);")]
    [InlineData("var mean = 0.0; for x in numbers { mean += x / Double(votes.length) + Double(flags.length); } print(mean);")]
    [InlineData("var mean = 0.0; try { for x in numbers { mean += x / Double(votes.length) + Double(flags.length); } } catch VelaRuntimeException error { print(error.message); } print(mean);")]
    public void AnArrayThatNeverLeavesItsFunctionCanBeInASum(string statements)
    {
        // These arrays have a C# type of their own, which the functions that receive them have to use.
        GeneratedProgram.RunBothWays($$"""
            class Item(price: Double) { fn cost(units: Double) -> Double { return price * units; } }
            fn main() -> Void {
                let votes = Array<Int>(5);
                let flags = Array<Bool>(5000);
                let numbers = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0, 11.0, 12.0, 13.0];
                let item = Item(3.0);
                let scale = numbers[1];
                votes[0] = 2;
                flags[0] = true;
                {{statements}}
                print($"{votes[0]} {flags[0]}");
            }
            """);
    }

    [Fact]
    public void AProgramCanUseTheNamesOfTheGeneratedCode()
    {
        const string source = """
            interface Shape { fn area(scale: Double) -> Double; }
            class Square(size: Double) implements Shape {
                fn area(scale: Double) -> Double { return size * scale; }
                fn __velaUnchecked_area(scale: Double) -> Double { return 1.0; }
            }
            class Circle(size: Double) implements Shape { fn area(scale: Double) -> Double { return size * scale * 3.0; } }
            fn main() -> Void {
                let System = [1.0, 2.0, 3.0];
                var total = System[0] * 2.0 + System[1] * System[2];
                try { for x in System { total += x; } } catch VelaRuntimeException error { print(error.message); }
                let shapes: List<Shape> = [Square(2.0), Circle(total)];
                for shape in shapes { total += shape.area(2.0); }
                print(total + Square(3.0).area(2.0) + Square(3.0).__velaUnchecked_area(2.0));
            }
            """;
        Assert.Contains(Together, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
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
        Assert.Equal(4, GeneratedProgram.Generate(source, optimize: true).Split(Together).Length - 1);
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
        Assert.Contains(Together, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    /// <summary>A loop over lists of many lengths, where some elements or none are so large or so small that something fails.</summary>
    private static string Program(string loop) => Types + $$"""
        record Point { x: Double; y: Double; fn dot(k: Double) -> Double { return self.x * k + self.y * k; } fn twice(k: Double) -> Double { return self.dot(k) * 2.0; } }
        fn larger(value: Double) -> Double { return if value > 1.0 { value } else { 1.0 }; }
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
            for size in [0, 1, 11, 12, 13, 24, 300] {
                for place in [-1, 0, 10, 11, 12, 23, 299] {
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
                            run(shapes, numbers, array, wholes, points, Square(1.0), if place == 11 { 1.0e307 } else { 2.0 });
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
