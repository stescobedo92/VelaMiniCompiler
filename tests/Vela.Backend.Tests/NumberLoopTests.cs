using System.Diagnostics;
using Vela.Backend.Optimization;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Runtime;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Loops over numbers that compute several iterations at a time.</summary>
public sealed class NumberLoopTests
{
    private const string Functions = """
        include vela.core.math as math;
        fn pick(v: Array<Double>, i: Int) -> Double { return v[i]; }
        fn square(x: Double) -> Double { return x * x; }
        fn cell(i: Int, j: Int) -> Double { return 1.0 / Double((i + j) * (i + j + 1) / 2 + i + 1); }
        fn reals(count: Int, scale: Double) -> Array<Double> {
            let result = Array<Double>(count);
            for i in 0..count { result[i] = Double(i * 7 % 11 - 3) * scale; }
            return result;
        }
        fn show(a: Array<Double>) -> Void { for x in a { print(x); } }

        """;

    [Fact]
    public void AProductOfMatricesGivesTheSameNumbers()
    {
        const string Source = Functions + """
            fn product(a: Array<Double>, b: Array<Double>, c: Array<Double>, n: Int) -> Void {
                for i in 0..n {
                    for k in 0..n {
                        let x = a[i * n + k];
                        for j in 0..n { c[i * n + j] += x * b[k * n + j]; }
                    }
                }
            }
            fn attempt(n: Int, place: Int, value: Double, inFirst: Bool) -> Void {
                let a = reals(n * n, 0.5);
                let b = reals(n * n, 0.25);
                let c = Array<Double>(n * n);
                if place >= 0 && inFirst { a[place] = value; }
                if place >= 0 && !inFirst { b[place] = value; }
                try { product(a, b, c, n); } catch VelaRuntimeException error { print(error.message); }
                show(c);
            }
            fn main() -> Void {
                for n in [1, 4, 7, 8, 9, 11, 16, 17, 23] { attempt(n, -1, 0.0, true); }
                for place in 0..81 { attempt(17, place * 3, 1.7e308, place % 2 == 0); }
                attempt(70, 4000, 1.7e308, false);
                let same = reals(400, 1.0e-3);
                product(same, same, same, 20);
                show(same);
            }
            """;
        Assert.Contains("VelaLoops.CanJoin", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Contains("Double ", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Fact]
    public void SmallMatricesUseALoopOfTheirOwn()
    {
        const string Source = Functions + """
            fn product(a: Array<Double>, b: Array<Double>, c: Array<Double>, n: Int) -> Void {
                for i in 0..n {
                    for k in 0..n {
                        let x = a[i * n + k];
                        for j in 0..n { c[i * n + j] += x * b[k * n + j]; }
                    }
                }
            }
            fn attempt(a: Array<Double>, b: Array<Double>, c: Array<Double>, n: Int) -> Void {
                try { product(a, b, c, n); } catch VelaRuntimeException error { print(error.message); }
                show(c);
            }
            fn main() -> Void {
                for n in 0..10 {
                    let size = n * n;
                    attempt(reals(size, 0.5), reals(size, 0.25), Array<Double>(size), n);
                    let same = reals(size, 0.125);
                    attempt(same, same, same, n);
                    for place in 0..size {
                        for value in [1.7e308, -1.7e308] {
                            let a = reals(size, 3.0);
                            let b = reals(size, 5.0);
                            a[place] = value;
                            attempt(a, reals(size, 5.0), reals(size, 1.0), n);
                            b[place] = value;
                            attempt(reals(size, 3.0), b, reals(size, 1.0), n);
                        }
                        // One of the arrays is too short, so an index is wrong in the middle of the work.
                        attempt(reals(place, 3.0), reals(size, 5.0), reals(size, 1.0), n);
                        attempt(reals(size, 3.0), reals(place, 5.0), reals(size, 1.0), n);
                        attempt(reals(size, 3.0), reals(size, 5.0), reals(place, 1.0), n);
                    }
                }
            }
            """;
        Assert.Contains("VelaLoops.HasRows<", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Contains("Index", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let x = a[i * w + k];", "c[i * w + j] += x * b[k * w + j]", true)]
    [InlineData("let x = a[i * w + k];", "c[i * w + j] -= b[k * w + j] / x", true)]
    [InlineData("let x = 1.0 / a[i * w + k]; let r = k + 1;", "c[i * w + j] += x * b[(r - 1) * w + j]", true)]
    [InlineData("let x = Double(k) * y;", "c[i * w + j] += (x + a[k * w + j]) * 0.5", true)]
    [InlineData("let x = a[i * w + k] * 1.0e10;", "c[i * w + j] += b[k * w + j] / x", true)]
    [InlineData("let x = 1.0 / (a[i * w + k] * 1.0e10);", "c[i * w + j] += b[k * w + j] * x", true)]
    [InlineData("let x = a[i * w + k] * 1.0e10; let _r = k + 2147483640;", "c[i * w + j] += b[k * w + j]", true)]
    [InlineData("let x = a[i * w + k];", "let at = k * w + j; c[i * w + j] += x * b[at]", true)]
    [InlineData("let row = k * w;", "let at = row + j; let to = i * w + j; c[to] -= b[at] * 0.5", true)]
    [InlineData("let far = k + 2147483617;", "let _at = far + j; c[i * w + j] += b[k * w + j]", true)]
    [InlineData("", "c[i * w + j] += 2.0", true)]
    [InlineData("let _r = k + 1;", "c[i * w + j] -= y", true)]
    [InlineData("let x = 0.1 * Double(k);", "c[i * w + j] += x * pick(b, k * w + j)", false)]
    [InlineData("let x = pick(c, i * w + k);", "c[i * w + j] += x * b[k * w + j]", false)]
    [InlineData("let x = pick(a, k);", "c[i * w + j] += x * b[k * w + j]", false)]
    [InlineData("let x = a[i * w + k];", "c[k * w + j] += x * b[i * w + j]", false)]
    [InlineData("let x = a[i * w + k];", "c[i * w + j] *= x + b[k * w + j]", false)]
    [InlineData("let x = a[i * w + k];", "c[i * w + j] = x * b[k * w + j]", false)]
    [InlineData("let x = a[i * w + k];", "c[i * w + j] += x * c[k * w + j + 1]", true)]
    [InlineData("let x = a[i * w + k];", "c[i * w + j] += x * c[i * w + j + 1]", false)]
    public void LoopsThatAddToTheSameElementsJoinTheirIterations(string declarations, string statement, bool expected)
    {
        var source = Functions + $$"""
            fn work(a: Array<Double>, b: Array<Double>, c: Array<Double>, w: Int, h: Int, y: Double) -> Void {
                for i in 0..h {
                    for k in 0..h {
                        {{declarations}}
                        for j in 0..w { {{statement}}; }
                    }
                }
            }
            fn attempt(a: Array<Double>, b: Array<Double>, c: Array<Double>, w: Int, h: Int, y: Double) -> Void {
                try { work(a, b, c, w, h, y); } catch VelaRuntimeException error { print(error.message); }
                show(c);
            }
            fn main() -> Void {
                let large = Array<Double>(230);
                for i in 0..230 { large[i] = 1.0e307; }
                // Eight iterations leave none for the normal loop, which would report the failure too.
                attempt(large, reals(230, 0.5), reals(230, 1.0), 23, 8, 0.5);
                for scale in [0.1, 1.0e153, 1.0e307] {
                    // The fast loop needs rows of 16 numbers when a vector has four.
                    for length in [230, 229, 130] {
                        attempt(reals(230, scale), reals(length, scale), reals(230, 1.0), 23, 10, 0.5);
                        attempt(reals(length, scale), reals(230, scale), reals(230, 1.0), 23, 10, 0.5);
                        attempt(reals(230, scale), reals(230, scale), reals(length, 1.0), 23, 10, 1.0e308);
                    }
                    let same = reals(230, scale);
                    attempt(same, reals(230, scale), same, 23, 10, 0.5);
                    attempt(reals(230, scale), same, same, 23, 10, 0.5);
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaLoops.CanJoin", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sum += v[j] / Double(j + 1)", true)]
    [InlineData("sum = sum - 1.0 / Double(j * j * m + 1)", true)]
    [InlineData("sum += cell(m, j) * v[j]", true)]
    [InlineData("sum += math.sqrt(v[j + m]) * 2.0", true)]
    [InlineData("let x = Double(j) + 0.5; sum += 4.0 / (1.0 + x * x)", true)]
    [InlineData("let k = j - m; let x = v[k] * v[k]; sum -= y / (x + 1.0)", true)]
    [InlineData("let x = v[j]; sum += 1.0 / square(x)", true)]
    [InlineData("sum += v[j * 2] / y", true)]
    [InlineData("sum += v[j] / (y * y)", true)]
    [InlineData("sum += v[j] * v[j]", false)]
    [InlineData("sum *= 1.0 / v[j]", false)]
    [InlineData("sum += sum / Double(j + 1)", false)]
    [InlineData("sum += v[j * 2] * y", false)]
    public void SumsOfDivisionsComputeTwoAtATime(string statements, bool expected)
    {
        foreach (var limit in new[] { "from..to", "from..=to" })
        {
            var source = Functions + $$"""
                fn work(v: Array<Double>, from: Int, to: Int, m: Int, y: Double) -> Double {
                    var sum = 0.0;
                    for j in {{limit}} { {{statements}}; }
                    return sum;
                }
                fn attempt(v: Array<Double>, from: Int, to: Int, m: Int, y: Double) -> Void {
                    try { print(work(v, from, to, m, y)); } catch VelaRuntimeException error { print(error.message); }
                }
                fn main() -> Void {
                    for scale in [1.0, 0.1, 1.0e154, 1.0e307] {
                        for to in [0, 7, 8, 9, 20, 39] { attempt(reals(40, scale), 0, to, 1, scale); }
                    }
                    for place in 0..12 {
                        for value in [0.0, -1.0, 1.7e308] {
                            let v = Array<Double>(20);
                            for i in 0..20 { v[i] = 1.5 + Double(i); }
                            v[place] = value;
                            attempt(v, 0, 12, 0, 1.0e10);
                        }
                    }
                    let v = reals(40, 0.5);
                    attempt(v, -1, 20, 1, 2.0);
                    attempt(v, 0, 20, 46341, 2.0);
                    attempt(v, 46320, 46360, 1, 2.0);
                    attempt(v, 2147483600, 2147483647, 1, 2.0);
                }
                """;
            _ = GeneratedProgram.RunBothWays(source);
            Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaPairs.Next", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ASumThatFailsAfterManyIterationsFailsInTheSamePlace()
    {
        const string Source = Functions + """
            fn work(n: Int, y: Double) -> Double {
                var sum = 0.0;
                for j in 0..n { sum += 1.0e303 / (y - Double(j)); }
                return sum;
            }
            fn main() -> Void {
                for y in [0.5, 65535.0, 65536.0, 65537.0, 150000.0, 150001.0, 300000.5] {
                    try { print(work(200000, y)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        Assert.Contains("VelaPairs.Next", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Contains("Double division by zero", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var x = p[j - 1] + cost[j]; if p[j] + 1 < x { x = p[j] + 1; } if c[j - 1] + 1 < x { x = c[j - 1] + 1; } c[j] = x", true)]
    [InlineData("let k = if cost[j] == 2 { 0 } else { 1 }; c[j] = math.min(math.min(p[j] + 1, c[j - 1] + 1), p[j - 1] + k)", true)]
    [InlineData("var x = p[j]; if cost[j] != 1 && p[j - 1] >= 2 { x = math.max(x, p[j - 1] + 5); } c[j] = math.max(x, c[j - 1] - gap)", true)]
    [InlineData("var x = p[j]; if cost[j] > 1 { x += cost[j]; } else { x -= gap; } c[j] = math.min(x, c[j - 1] + gap)", true)]
    [InlineData("var x = p[j]; if x > cost[j] + 1 { x = cost[j] + 1; } c[j] = math.min(c[j - 1] + 1, x)", true)]
    [InlineData("var x = p[j]; if x <= cost[j] { x = cost[j]; } if c[j - 1] - 1 >= x { x = c[j - 1] - 1; } c[j] = x", true)]
    [InlineData("let a = p[j] + p[j]; let b = a + a; let d = b + b; let e = d + d; c[j] = math.min(e, c[j - 1] + 1)", false)]
    [InlineData("c[j] = c[j - 1] + p[j]", false)]
    [InlineData("c[j] = math.min(p[j] * 2, c[j - 1] + 1)", false)]
    [InlineData("c[j] = math.min(p[j], c[j - 2] + 1)", false)]
    [InlineData("c[j] = math.min(p[j], c[j - 1] + cost[j])", false)]
    public void RowsThatUseTheElementBeforeComputeFourAtATime(string statements, bool expected)
    {
        var source = $$"""
            include vela.core.math as math;
            fn work(p: Array<Int>, c: Array<Int>, cost: Array<Int>, n: Int, gap: Int) -> Void {
                for j in 1..n { {{statements}}; }
            }
            fn ints(count: Int, first: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = first + i * 7919 % 13; }
                return result;
            }
            fn attempt(p: Array<Int>, c: Array<Int>, cost: Array<Int>, n: Int, gap: Int) -> Void {
                try { work(p, c, cost, n, gap); } catch VelaRuntimeException error { print(error.message); }
                for x in c { print(x); }
            }
            fn main() -> Void {
                for n in [2, 16, 17, 18, 21, 40, 41] { attempt(ints(40, 0), ints(40, 3), ints(40, -5), n, 1); }
                for first in [268435440, -268435460, 2147483630, -2147483640] {
                    attempt(ints(40, first), ints(40, 0), ints(40, 0), 40, 1);
                    attempt(ints(40, 0), ints(40, first), ints(40, 0), 40, 1);
                    attempt(ints(40, 0), ints(40, 0), ints(40, first), 40, 1);
                }
                for gap in [0, -1, 1048576, 1048577, -1048577, 2147483647] { attempt(ints(40, 0), ints(40, 0), ints(40, 0), 40, gap); }
                for place in 0..40 {
                    let p = ints(40, 0);
                    p[place] = if place % 2 == 0 { 2147483647 } else { -2147483647 };
                    attempt(p, ints(40, 0), ints(40, 0), 40, 1);
                }
                let same = ints(40, 0);
                attempt(same, same, ints(40, 0), 40, 1);
                attempt(ints(40, 0), same, same, 40, 1);
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaRowLoops.IsLong", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("i < limit && a * a + b * b <= 4.0", "let t = a * a - b * b + c; b = 2.0 * a * b + y; a = t; i += 1;", "steps += i;", true)]
    [InlineData("i < limit && math.abs(a * a - c) > 0.001", "a = 0.5 * (a + c / a); i += 1;", "v[x] = a;", true)]
    [InlineData("limit > i", "a = a * c; i = i + 1;", "if i > 3 { continue; } steps += 1;", true)]
    [InlineData("i < limit && b < 1.0e100", "i += 1; a += b; b *= c;", "if a > 1.0e9 { return a; }", true)]
    [InlineData("i < limit && a < 1.0e10", "a = square(a) + c; i += 1;", "steps += i;", true)]
    [InlineData("i < limit", "a = 1.0 / (a + c); b = b + Double(i * 200000000); i += 1;", "steps += i;", true)]
    [InlineData("i < limit && a * a > 0.001", "a = 0.5 / (a + c) + y; i += 1;", "steps += i;", true)]
    [InlineData("i < limit && a * a - b > -50.0", "a = a / (b + 1.0e200); i += 1;", "steps += i;", true)]
    [InlineData("i < limit && a < 1.0e10", "a = a * a + pick(v, 0); i += 1;", "v[0] = a * 0.5;", false)]
    [InlineData("i < limit && a < 1.0e10", "a = a * a + v[0]; i += 1;", "v[0] = a * 0.5;", false)]
    [InlineData("i < limit && a < 1.0e10", "a = a * a + Double(steps); i += 1;", "steps += i;", false)]
    [InlineData("i < limit && a < 1.0e10", "a = a * a + c; i += 1;", "if i == 5 { break; }", false)]
    [InlineData("a < 1.0e10", "a = a * 2.0 + 1.0; i += 1;", "steps += i;", false)]
    [InlineData("i < limit", "if a > 2.0 { a = 0.5; } a = a * c; i += 1;", "steps += i;", false)]
    public void RepeatedOperationsAdvanceTwoIterations(string condition, string operations, string rest, bool expected)
    {
        var source = Functions + $$"""
            fn work(v: Array<Double>, n: Int, limit: Int, y: Double) -> Double {
                var total = 0.0;
                var steps = 0;
                for x in 0..n {
                    let c = Double(x) * y + 0.5;
                    var a = 1.0;
                    var b = 0.25;
                    var i = 0;
                    while {{condition}} { {{operations}} }
                    v[x + 1] = b;
                    total += a;
                    {{rest}}
                }
                return total + Double(steps);
            }
            fn attempt(n: Int, limit: Int, y: Double) -> Void {
                let v = reals(20, 0.1);
                try { print(work(v, n, limit, y)); } catch VelaRuntimeException error { print(error.message); }
                show(v);
            }
            fn main() -> Void {
                for y in [0.1, -0.1, 0.0, 3.0, -0.25, 1.0e10, 1.0e200, 1.0e307] {
                    for n in [0, 1, 7, 8, 9, 15, 25] { for limit in [0, 1, 8, 30] { attempt(n, limit, y); } }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("Lane = 0;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("return x * 0.5;", true)]
    [InlineData("return twice(x) * 0.25;", true)]
    [InlineData("let y = x * 0.5; return y;", false)]
    [InlineData("if k <= 0 { return x; } var y = x; for i in 0..k { y = y * 0.5; } return y;", false)]
    [InlineData("return if k <= 0 { x } else { half(k - 1, x * 0.5) };", false)]
    [InlineData("return if k <= 0 { x } else { other(k - 1, x * 0.5) };", false)]
    [InlineData("return x * 0.5 + 0.0 * other(k - 1, x);", false)]
    public void RepeatedOperationsCanCallAnyFunction(string body, bool expected)
    {
        var source = $$"""
            fn twice(x: Double) -> Double { return x * 2.0; }
            fn other(k: Int, x: Double) -> Double { return if k <= 0 { x } else { half(k - 1, x * 0.25) }; }
            fn half(k: Int, x: Double) -> Double { {{body}} }
            fn largest(limit: Int) -> Int { if limit > 20 { return 20; } return limit; }
            fn changed(n: Int, limit: Int) -> Double {
                var total = 0.0;
                for x in 0..n { var a = Double(x); var i = 0; while i < limit && a < 1.0e6 { a = half(2, a) + 1.5; i += 1; } total += a; }
                return total;
            }
            fn tested(n: Int, limit: Int) -> Double {
                var total = 0.0;
                for x in 0..n { var a = Double(x); var i = 0; while i < limit && half(1, a) < 1.0e6 { a = a * 1.5 + 1.0; i += 1; } total += a; }
                return total;
            }
            fn limited(n: Int, limit: Int) -> Double {
                var total = 0.0;
                for x in 0..n { var a = Double(x); var i = 0; while i < largest(limit) && a < 1.0e6 { a = a * 1.5 + 1.0; i += 1; } total += a; }
                return total;
            }
            fn main() -> Void { for limit in [0, 3, 40] { for n in [1, 8, 9, 40] { print(changed(n, limit)); print(tested(n, limit)); print(limited(n, limit)); } } }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("Lane = 0;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("limit", true)]
    [InlineData("x", false)]
    [InlineData("limit - x", false)]
    public void IterationsThatAdvanceTogetherCountFromTheSameNumber(string first, bool expected)
    {
        var source = $$"""
            fn work(n: Int, limit: Int) -> Double {
                var total = 0.0;
                for x in 0..n {
                    var a = Double(x);
                    var i = {{first}};
                    while i < 30 { a = a * 0.75 + 1.0; i += 1; }
                    total += a * Double(i);
                }
                return total;
            }
            fn main() -> Void { for limit in [0, 3, 29, 40] { for n in [8, 9, 40] { print(work(n, limit)); } } }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("Lane = 0;", StringComparison.Ordinal));
    }

    [Fact]
    public void ALongRepetitionReportsAFailureSoon()
    {
        const string Source = """
            fn work(n: Int, limit: Int) -> Double {
                var total = 0.0;
                for x in 0..n {
                    var a = Double(x) + 1.0;
                    var i = 0;
                    while i < limit { a = a * 2.0; i += 1; }
                    total += a;
                }
                return total;
            }
            fn main() -> Void { try { print(work(10, 2147483647)); } catch VelaRuntimeException error { print(error.message); } }
            """;
        Assert.Contains("Lane = 0;", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        var program = GeneratedProgram.Prepare(Source, optimize: true);
        var start = Stopwatch.GetTimestamp();
        Assert.Contains("(program.vela:6:33)", program(), StringComparison.Ordinal);
        Assert.InRange(Stopwatch.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    // With the scale of 1.0e307 the loop fails after some iterations, and with 1.0e308 in the first one, before it changes anything.
    [Theory]
    [InlineData("for i in 0..n { b[i] = a[i] * k; }", "VelaLoops.Window(")]
    [InlineData("for i in 0..n { b[i] = a[i]; }", "VelaLoops.Window(")]
    [InlineData("for i in 0..n { b[i] -= math.max(a[i], 1.0) * k; }", "VelaLoops.Window(")]
    [InlineData("var i = 0; while i < n { b[i] += a[i] * k; i += 1; }", "while")]
    [InlineData("for i in 0..n { rows[0][i] = a[i] * k; }", "VelaLoops.Window(")]
    [InlineData("for r in 0..9 { for i in 0..n { b[i] += a[r + i] * k; } }", "VelaLoops.CanJoin")]
    [InlineData("for r in 0..9 { let x = a[r] * k; for i in 0..n { rows[0][i] -= x + a[i]; } }", "VelaLoops.CanJoin")]
    public void AListNoticesTheLoopsThatChangeIt(string loop, string vectors)
    {
        var source = $$"""
            include vela.core.math as math;
            fn work(a: List<Double>, b: List<Double>, rows: List<List<Double>>, n: Int, k: Double) -> Void { {{loop}} }
            fn main() -> Void {
                for n in [0, 1, 7, 64, 86] {
                    for k in [0.0, 2.0, 1.0e307, 1.0e308] {
                        for list in 0..2 {
                            let a = List<Double>();
                            let b = List<Double>();
                            for i in 0..96 { a.append(Double(i + 1)); b.append(1.0); }
                            if k == 1.0e308 { a[0] = 1.0e10; }
                            let rows = [b];
                            var steps = 0;
                            try {
                                for _x in if list == 0 { a } else { b } {
                                    steps += 1;
                                    try { work(a, b, rows, n, k); } catch VelaRuntimeException error { print(error.message); }
                                    if steps == 3 { break; }
                                }
                            } catch VelaRuntimeException error { print(error.message); }
                            print((n, k, list, steps, b[0], b[63], b[95]));
                        }
                    }
                }
            }
            """;
        Assert.Contains(vectors, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        var output = GeneratedProgram.RunBothWays(source);
        Assert.Contains("The list changed while a loop was reading it.", output, StringComparison.Ordinal);
        Assert.Equal(loop.Contains('k', StringComparison.Ordinal), output.Contains("Arithmetic overflow", StringComparison.Ordinal));
    }

    // An index has the code of the variables that it uses, up to a limit. After it, the loop finds its elements in another way.
    [Theory]
    [InlineData("for i in 0..100 { @i b[$] = a[$] * 2.0; }", "VelaLoops.Window(")]
    [InlineData("for i in 0..100 { @i s += 1.0 / (a[$] + 1.0); }", "VelaLoops.Window(")]
    [InlineData("for r in 0..9 { @r for i in 0..100 { b[i] += a[$] * a[i]; } }", "VelaLoops.CanJoin")]
    [InlineData("for r in 0..9 { let x = a[r]; for i in 0..100 { @i b[i] += x * a[$]; } }", "VelaLoops.CanJoin")]
    [InlineData("for r in 0..9 { @r for i in 0..100 { let c = $ + i; let d = c + 1; b[i] += a[d - 1] * 2.0; } }", "VelaLoops.CanJoin")]
    [InlineData("for i in 0..100 { @i if a[$] > b[$] { b[$] = a[$]; } }", "VelaChoices.")]
    public void TheCodeOfALoopHasALimitForTheVariablesOfItsIndexes(string loop, string vectors)
    {
        string Create(int lines)
        {
            string Declare(string name) => $"let k0 = {name}; " + string.Concat(Enumerable.Range(1, lines).Select(static line => $"let k{line} = k{line - 1} + k{line - 1} - k{line - 1}; "));
            var statements = loop.Replace("@i", Declare("i"), StringComparison.Ordinal).Replace("@r", Declare("r"), StringComparison.Ordinal).Replace("$", $"k{lines}", StringComparison.Ordinal);
            return $$"""
                fn work(a: Array<Double>, b: Array<Double>) -> Void { var s = 0.0; {{statements}} print(s); }
                fn main() -> Void {
                    let a = Array<Double>(130);
                    let b = Array<Double>(130);
                    for i in 0..130 { a[i] = Double(i * 37 % 11); b[i] = 5.0; }
                    work(a, b);
                    for x in b { print(x); }
                }
                """;
        }

        var few = GeneratedProgram.Generate(Create(2), optimize: true);
        Assert.Contains(vectors, few, StringComparison.Ordinal);
        Assert.InRange(GeneratedProgram.Generate(Create(8), optimize: true).Length, 1, few.Length * 3 / 2);
        Assert.Equal(GeneratedProgram.RunBothWays(Create(2)), GeneratedProgram.RunBothWays(Create(8)));
    }

    [Theory]
    [InlineData("q + i", true)]
    [InlineData("q + q - q + i", false)]
    public void TheLimitOfAnIndexCountsTheVariablesOfTheLoopAround(string index, bool expected)
    {
        var source = $$"""
            fn main() -> Void {
                let a = Array<Double>(130);
                let b = Array<Double>(130);
                for i in 0..130 { a[i] = Double(i); }
                for r in 0..9 { let p = r + r - r; let q = p + p - p; for i in 0..100 { let c = {{index}}; b[i] += a[c] * 2.0; } }
                for x in b { print(x); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaLoops.CanJoin", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("let _k = i + big;", "Int addition")]
    [InlineData("let k = i + big; let _m = k - 1;", "Int addition")]
    public void AVectorLoopReportsTheOverflowOfAnIntThatNothingUses(string declarations, string operation)
    {
        var source = $$"""
            fn work(a: Array<Double>, b: Array<Double>, big: Int) -> Void { for i in 0..96 { {{declarations}} a[i] = b[i] * 2.0; } }
            fn main() -> Void {
                let a = Array<Double>(96);
                let b = Array<Double>(96);
                for i in 0..96 { b[i] = Double(i); }
                for big in [1, 2147483600] {
                    try { work(a, b, big); } catch VelaRuntimeException error { print(error.message); }
                    for x in a { print(x); }
                }
            }
            """;
        Assert.Contains("VelaLoops.Window", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.Contains($"Arithmetic overflow during '{operation}'", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for j in 0..n { let unused = j; a[j] += b[j] * 2.0; }", "VelaLoops.Window")]
    [InlineData("for j in 0..n { var same = 2.0; var x = 1.0; var i = 0; while i < n { x = x * 0.5 + same; i += 1; } a[j] = x; }", "Lane = 0;")]
    public void AWarningInALoopDoesNotMakeItSlow(string loop, string expected)
    {
        var source = $$"""
            fn work(a: Array<Double>, b: Array<Double>, n: Int) -> Void { {{loop}} }
            fn main() -> Void { let a = Array<Double>(30); work(a, a, 20); for x in a { print(x); } }
            """;
        Assert.Contains(expected, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
        _ = Assert.Single(VelaCompiler.Compile(new SourceText(source, "program.vela")).Diagnostics);
    }

    [Fact]
    public void AProductOfTwoLongsFailsInItsPlaceOnlyWhenItDoesNotFit()
    {
        const string Source = """
            fn times(a: Long, b: Long) -> Long {
                return a * b;
            }
            fn main() -> Void {
                let edge = 4611686018427387904L;
                for (a, b) in [(3037000499L, 3037000499L), (3037000500L, 3037000500L), (0L - edge, 2L), (edge, 2L), (4294967296L, 4294967296L)] {
                    try { print(times(a, b)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        const string Failure = "Arithmetic overflow during 'Long multiplication'. (program.vela:2:14)";
        Assert.Equal(
            ["9223372030926249001", Failure, "-9223372036854775808", Failure, Failure],
            GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public void AnElementWithAComputedIndexCanChangeWithTheResultOfAFunction()
    {
        const string Source = """
            fn pick(v: Array<Double>, i: Int) -> Double { return v[i]; }
            fn work(b: Array<Double>, c: Array<Double>, w: Int, from: Int, n: Int) -> Void {
                for i in from..n {
                    for j in 1..10 { c[i * w + j] *= pick(b, i * w + j); c[i * w - j + w] += pick(b, j) + 1.0; }
                }
            }
            fn main() -> Void {
                for (w, from) in [(10, 0), (60, 0), (1073741824, 0), (1073741824, 2), (2147483647, 1), (-2147483647, 1)] {
                    let b = Array<Double>(100);
                    let c = Array<Double>(100);
                    for i in 0..100 { b[i] = Double(i); c[i] = 1.0; }
                    try { work(b, c, w, from, 3); } catch VelaRuntimeException error { print(error.message); }
                    for x in c { print(x); }
                }
            }
            """;
        Assert.Contains("Arithmetic overflow during 'Int addition'", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
    }

    // The operations after the one that overflows would give the index of an element, with 64 bits or with a wrong test.
    [Theory]
    [InlineData("1..500", "(j + u - 57 + 57) * 4096 * 4096 + j")]
    [InlineData("-500..0", "(1000 - (j - u)) + i * k")]
    [InlineData("-500..0", "i * k + (1000 - (j - u))")]
    [InlineData("first..=last", "(j + 1 - 1) - first")]
    [InlineData("first..=last", "(j + 50 - 50) - first")]
    [InlineData("first..=last", "(j + 50 - 10 - 40) - first")]
    [InlineData("first..=last", "(j + u - 1) * k + 5")]
    [InlineData("first..=last", "5 + k * (j + u - 1)")]
    public void AnIndexWithAnOverflowIsNeverTheOneOfAnElement(string range, string index)
    {
        var source = $$"""
            fn mark(first: Int, last: Int, u: Int, i: Int, k: Int) -> Void {
                let a = Array<Bool>(3000);
                if u >= 0 && i >= 0 && k >= 0 {
                    try { for j in {{range}} { a[{{index}}] = true; } } catch VelaRuntimeException error { print(error.message); }
                }
                for j in 0..a.length { if a[j] { print(j); } }
            }
            fn work(b: Array<Double>, c: Array<Double>, first: Int, last: Int, u: Int, i: Int, k: Int) -> Void {
                var sum = 0.0;
                if u >= 0 && i >= 0 && k >= 0 {
                    try { for j in {{range}} { sum += b[{{index}}]; } } catch VelaRuntimeException error { print(error.message); }
                    print(sum);
                    try { for j in {{range}} { c[{{index}}] = b[{{index}}] * 2.0; } } catch VelaRuntimeException error { print(error.message); }
                }
                for x in c { sum += x; }
                print(sum);
            }
            fn all(first: Int, last: Int, u: Int, i: Int, k: Int) -> Void {
                mark(first, last, u, i, k);
                let b = Array<Double>(3000);
                for j in 0..3000 { b[j] = Double(j); }
                work(b, Array<Double>(3000), first, last, u, i, k);
            }
            fn main() -> Void {
                all(0, 100, 2147483647, 1048576, 1048576);
                all(2147483580, 2147483647, 1, 1, 1);
                all(2147483580, 2147483646, 1, 1, 1);
                all(2147483500, 2147483597, 1, 1, 1);
                all(2147483580, 2147483646, 2, 1, 0);
            }
            """;
        Assert.Contains("Arithmetic overflow", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    // The factor is zero, one or minus one, so the product of a number that overflowed could be the index of an element.
    [Theory]
    [InlineData("(y + top - 1 + shift - 1) * w + x - from")]
    [InlineData("w * (y + top - 1 + shift - 1) + x - from")]
    [InlineData("(y + top - 1) * w + x - from")]
    [InlineData("((y + top - 1 + shift - 1) * w + x - from) * 2 + 1")]
    [InlineData("((y + top - 1 + shift - 1) * w + x - from) * 2 * w + 1")]
    public void AnUnknownFactorDoesNotHideAnOverflow(string index)
    {
        var source = $$"""
            fn marks(y: Int, top: Int, shift: Int, from: Int, w: Int) -> Int {
                let a = Array<Bool>(3000);
                if y >= 0 && top >= 0 && shift >= 0 {
                    try { for x in 1000..1256 { a[{{index}}] = true; } } catch VelaRuntimeException error { print(error.message); }
                }
                var count = 0;
                for i in 0..a.length { if a[i] { count += i; } }
                return count;
            }
            fn total(b: Array<Int>, y: Int, top: Int, shift: Int, from: Int, w: Int) -> Int {
                var sum = 0;
                if y >= 0 && top >= 0 && shift >= 0 { for x in 1000..1256 { sum += b[{{index}}]; } }
                return sum;
            }
            fn work(b: Array<Double>, c: Array<Double>, y: Int, top: Int, shift: Int, from: Int, w: Int) -> Double {
                var sum = 0.0;
                if y >= 0 && top >= 0 && shift >= 0 {
                    try { for x in 1000..1256 { sum += b[{{index}}]; } } catch VelaRuntimeException error { print(error.message); }
                    print(sum);
                    try { for x in 1000..1256 { c[x] = b[{{index}}] * 2.0; } } catch VelaRuntimeException error { print(error.message); }
                    try { for x in 1000..1256 { c[{{index}}] += 2.0; } } catch VelaRuntimeException error { print(error.message); }
                }
                for x in c { sum += x; }
                return sum;
            }
            fn all(y: Int, top: Int, shift: Int, from: Int, w: Int) -> Void {
                let numbers = Array<Int>(3000);
                let b = Array<Double>(3000);
                for i in 0..3000 { numbers[i] = i; b[i] = Double(i); }
                print(marks(y, top, shift, from, w));
                try { print(total(numbers, y, top, shift, from, w)); } catch VelaRuntimeException error { print(error.message); }
                print(work(b, Array<Double>(3000), y, top, shift, from, w));
            }
            fn main() -> Void {
                for w in [0, 1, 0 - 1] {
                    for (y, top, shift) in [(2147483000, 100, 549), (2147483000, 100, 548), (2147483000, 648, 1), (2147483000, 647, 2), (100, 10, 1)] {
                        all(y, top, shift, 2147483647 * w, w);
                        all(y, top, shift, 2147483000 * w, w);
                        all(y, top, shift, 0, w);
                    }
                }
            }
            """;
        Assert.Contains("Arithmetic overflow during 'Int addition'", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
        Assert.Contains("VelaElements.Multiply(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    // The number that replaces an overflow is 2^40, or 512 times the largest Int and 512 more. The rule is tested without a
    // program because the C# compiler has no space for such a long sum in every system.
    [Fact]
    public void ALongSumDoesNotBringBackAnOverflow()
    {
        var term = new WideIndex("m", ValueRange.Count, null);
        var overflow = WideIndex.Combine(TokenKind.Plus, "+", new WideIndex("j", ValueRange.Count, null), term)!;
        var index = WideIndex.Combine(TokenKind.Minus, "-", new WideIndex("x", ValueRange.Count, null), overflow)!;
        Assert.Equal("(x - VelaElements.Exact((j + m)))", index.Code);
        var value = 1000 - VelaElements.Exact((long)int.MaxValue + int.MaxValue);
        for (var additions = 1; additions <= 1500; additions++)
        {
            index = WideIndex.Combine(TokenKind.Plus, "+", index, term)!;
            value = (index.Code.StartsWith("(VelaElements.Exact(", StringComparison.Ordinal) ? VelaElements.Exact(value) : value) + int.MaxValue;
            Assert.False(value >= 0 && value < Array.MaxLength, $"The sum is the index of an element after {additions} additions.");
        }
    }

    [Fact]
    public void AnIndexWithASmallNegativeTermKeepsTheFastRead()
    {
        const string Source = """
            fn mark(w: Int, h: Int, z: Int, k: Int) -> Void {
                let a = Array<Bool>(3000);
                if w >= 1 && z >= 1 && k >= 0 {
                    try { for y in 1..=h { for x in 0..w { a[(y + z - 1) * w + (x + k - 1)] = true; } } } catch VelaRuntimeException error { print(error.message); }
                }
                for i in 0..a.length { if a[i] { print(i); } }
            }
            fn total(b: Array<Double>, w: Int, h: Int, z: Int, k: Int) -> Double {
                var sum = 0.0;
                if w >= 1 && z >= 1 && k >= 0 { for y in 1..=h { for x in 0..w { sum += b[(y + z - 1) * w + (x + k - 1)]; } } }
                return sum;
            }
            fn main() -> Void {
                let b = Array<Double>(3000);
                for i in 0..3000 { b[i] = Double(i); }
                for (w, h, z, k) in [(20, 10, 1, 1), (20, 10, 2, 0), (1, 2, 1, 0), (1, 3, 2147483646, 0), (1, 2, 2147483647, 1), (20, 2, 1, 2147483647)] {
                    mark(w, h, z, k);
                    try { print(total(b, w, h, z, k)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        Assert.Contains("Arithmetic overflow during 'Int addition'", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
        var generated = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Contains("VelaElements.Read(", generated, StringComparison.Ordinal);
        Assert.Contains(".TryFill(", generated, StringComparison.Ordinal);
    }

    // A loop that uses what the iteration before wrote can never use vectors, so it should not look for them in each row. One that
    // uses what a later iteration writes can read a whole block before it writes it.
    [Theory]
    [InlineData("", "y * w + x", "y * w + x - 1", false)]
    [InlineData("", "y * (w + 1) + x", "y * (w + 1) + x - 1", false)]
    [InlineData("", "(y + z) * (w + 1) + x", "(y + z) * (w + 1) + x + 3", true)]
    [InlineData("", "(y + z) * (w + 1) + x", "(y + z) * (w + 1) + x", true)]
    [InlineData("", "(y + z) * (w + 1) + x", "(y + z) * (w + 1) + x + 4", true)]
    [InlineData("", "(y + z) * (w + 1) + x", "(y + z - 1) * (w + 1) + x", true)]
    [InlineData("let here = y * (w + 1) + x; let left = here - 1;", "here", "left", false)]
    [InlineData("let left = y * (w + 1) + x - 1;", "y * (w + 1) + x", "left", false)]
    [InlineData("let row = y * w; let left = row + x - 1; let next = left + 2;", "next - 1", "left + 2", true)]
    [InlineData("let row = y * w; let left = row + x - 1; let next = left + 2;", "left + 2", "next - 1", false)]
    [InlineData("let row = y * w; let left = row + x - 1; let next = left + 2;", "next - 1", "left + 1", true)]
    [InlineData("let here = y * w + x; let up = here - w;", "here", "up", true)]
    [InlineData("let here = y * (w + 1) + x; let far = here + 4;", "here", "far", true)]
    public void ATableThatReadsWhatItWritesHasNoVectors(string values, string target, string index, bool hasVectors)
    {
        var source = $$"""
            fn work(c: Array<Double>, w: Int, h: Int, z: Int) -> Void {
                for y in 1..h { for x in 1..w { {{values}} c[{{target}}] = c[{{index}}] * 0.5 + 1.0; } }
            }
            fn main() -> Void {
                for (w, h, z) in [(40, 20, 1), (3, 20, 1), (5, 200, 2), (40, 200, 1)] {
                    let c = Array<Double>(3000);
                    for i in 0..3000 { c[i] = Double(i); }
                    try { work(c, w, h, z); } catch VelaRuntimeException error { print(error.message); }
                    var sum = 0.0;
                    for i in 0..3000 { sum = sum * 0.75 + c[i]; }
                    print(sum);
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(hasVectors, GeneratedProgram.Generate(source, optimize: true).Contains("VelaLoops.Window(", StringComparison.Ordinal));
    }

    // The distance says that a row cannot use vectors before the loop looks for its elements.
    [Theory]
    [InlineData("Array", "c[y * w + x] = c[y * w + x - k] * 0.5 + 1.0;")]
    [InlineData("List", "let here = (y + z) * w + x; let far = here - k; c[here] -= c[far] * 0.5 + b[here];")]
    [InlineData("Array", "c[(y + z) * w + x] = c[(y + z) * w + x - k] * 0.25 + c[(y + z - 1) * w + x] * 0.5;")]
    public void ATableThatReadsItselfTestsTheDistanceFirst(string collection, string statements)
    {
        var source = $$"""
            fn work(b: {{collection}}<Double>, c: {{collection}}<Double>, w: Int, h: Int, z: Int, k: Int) -> Void {
                for y in 2..h { for x in 0..w { {{statements}} } }
            }
            fn numbers() -> {{collection}}<Double> {
                let made = {{(collection == "List" ? "List<Double>()" : "Array<Double>(900)")}};
                for i in 0..900 { {{(collection == "List" ? "made.append(Double(i % 70));" : "made[i] = Double(i % 70);")}} }
                return made;
            }
            fn main() -> Void {
                for (w, h, z) in [(33, 20, 1), (16, 40, 0), (3, 90, 2), (33, 28, 0)] {
                    for k in -w - 2..=w + 2 {
                        let c = numbers();
                        if k == 5 { c[400] = 1.7e308; c[401] = 1.7e308; }
                        try { work(numbers(), c, w, h, z, k); } catch VelaRuntimeException error { print(error.message); }
                        var sum = 0.0;
                        for i in 0..900 { sum = sum * 0.75 + c[i] / 4.0; }
                        print(sum);
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.InRange(generated.IndexOf("if (VelaLoops.AreIndependent(", StringComparison.Ordinal), 0, generated.IndexOf("VelaLoops.Window(", StringComparison.Ordinal));
    }

    // An Int just below the largest one is valid in the middle of an index, although no array has an element there.
    [Theory]
    [InlineData("(j + u - 1 + 1) - first", 0, 0, "VelaElements.Read(")]
    [InlineData("(j + u - r) - first", 0, 0, "VelaElements.Read(")]
    [InlineData("(j + u - r - r + r) - first", 0, 0, "VelaElements.Read(")]
    [InlineData("(r * u - 50 + j) - first", 1, 50, "VelaElements.Read(")]
    [InlineData("j * (u + 1) - first", 0, 0, "VelaElements.Multiply(")]
    [InlineData("(j + u - r) * (u + 1) - first", 0, 0, "VelaElements.Multiply(")]
    public void AnIndexKeepsTheValuesNearTheLargestInt(string index, int u, int r, string call)
    {
        var source = $$"""
            fn mark(first: Int, last: Int, u: Int, r: Int) -> Void {
                let a = Array<Bool>(3000);
                if first >= 0 && u >= 0 && r >= 0 && r <= 50 { for j in first..=last { a[{{index}}] = true; } }
                for j in 0..a.length { if a[j] { print(j); } }
            }
            fn work(b: Array<Double>, c: Array<Double>, first: Int, last: Int, u: Int, r: Int) -> Void {
                var sum = 0.0;
                if first >= 0 && u >= 0 && r >= 0 && r <= 50 {
                    for j in first..=last { sum += b[{{index}}]; }
                    print(sum);
                    for j in first..=last { c[{{index}}] = b[{{index}}] * 2.0; }
                    for j in first..=last { c[{{index}}] += 2.0; }
                    for j in first..=last { let x = b[{{index}}]; sum += x * x; }
                }
                for x in c { sum += x; }
                print(sum);
            }
            fn main() -> Void {
                let b = Array<Double>(3000);
                for j in 0..3000 { b[j] = Double(j); }
                mark(2147483500, 2147483647, {{u}}, {{r}});
                work(b, Array<Double>(3000), 2147483500, 2147483647, {{u}}, {{r}});
            }
            """;
        Assert.DoesNotContain("overflow", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains(call, generated, StringComparison.Ordinal);
        Assert.Contains(".TryFill(", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("y * w + (x - k)", "VelaLoops.Window(")]
    [InlineData("y * w + w - 1 - x", "VelaElements.Read(")]
    [InlineData("(y + z - 1) * w + x - 1", "VelaLoops.Window(")]
    [InlineData("(y + z - 1) * w + x + k - 1", "VelaLoops.Window(")]
    [InlineData("((y - k) * w + x - k) * 3 + z", "VelaElements.Multiply(")]
    [InlineData("(w - 1 - x) * w + y", "VelaElements.Read(")]
    public void AnIndexOfATableKeepsTheFastLoop(string index, string call)
    {
        var source = $$"""
            fn mark(w: Int, h: Int, z: Int, k: Int) -> Void {
                let a = Array<Bool>(3000);
                for y in 1..h { for x in 1..w { a[{{index}}] = true; } }
                for i in 0..a.length { if a[i] { print(i); } }
            }
            fn total(b: Array<Double>, w: Int, h: Int, z: Int, k: Int) -> Double {
                var sum = 0.0;
                for y in 1..h { for x in 1..w { sum += b[{{index}}]; } }
                return sum;
            }
            fn copy(b: Array<Double>, w: Int, h: Int, z: Int, k: Int) -> Double {
                let row = Array<Double>(w);
                var sum = 0.0;
                for y in 1..h {
                    for x in 1..w { row[x] = b[{{index}}] * 0.5; }
                    sum += row[w - 1];
                }
                return sum;
            }
            fn main() -> Void {
                let b = Array<Double>(3000);
                for i in 0..3000 { b[i] = Double(i); }
                mark(20, 10, 1, 1);
                for (w, h, z, k) in [(20, 10, 1, 1), (20, 10, 2, 0), (20, 200, 1, 1), (65536, 32769, 1, 1), (2, 2147483647, 1, 1)] {
                    try { print(total(b, w, h, z, k)); } catch VelaRuntimeException error { print(error.message); }
                    try { print(copy(b, w, h, z, k)); } catch VelaRuntimeException error { print(error.message); }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains(call, generated, StringComparison.Ordinal);
        Assert.Contains(".TryFill(", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomNumberLoops.Create(seed));
}
