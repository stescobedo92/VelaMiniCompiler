using System.Diagnostics;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A loop that changes the real numbers of objects and checks many iterations at once.</summary>
public sealed class BatchTests
{
    private const string Bodies = """
        include vela.core.math as math;
        class Body(px: Double, py: Double, pz: Double, wx: Double, mass: Double) {
            var x: Double = px;
            var y: Double = py;
            var z: Double = pz;
            var vx: Double = wx;
            var vy: Double = 0.02;
            var vz: Double = 0.03;
            m: Double = mass;
            var hits: Int = 0;
        }
        class Point(a: Double) { var x: Double = a; var y: Double = a + 1.0; }
        fn bodies(count: Int) -> List<Body> {
            let result = List<Body>();
            for i in 0..count {
                let f = Double(i);
                result.append(Body(f * 1.5 + 1.0, f * 0.7, f * 0.3, 0.01 * f, 1.0 + f));
            }
            return result;
        }
        fn show(b: List<Body>) -> Void { for p in b { print($"{p.x} {p.y} {p.z} {p.vx} {p.vy} {p.vz}"); } }
        fn attempt(b: List<Body>, work: Fn<(), Void>) -> Void {
            try { work(); } catch VelaRuntimeException error { print(error.message); }
            show(b);
        }

        """;

    private const string Simulation = """
        fn run(b: List<Body>, n: Int, steps: Int, dt: Double) -> Void {
            for _s in 0..steps {
                for i in 0..n {
                    let p = b[i];
                    for j in i + 1..n {
                        let q = b[j];
                        let dx = p.x - q.x;
                        let dy = p.y - q.y;
                        let dz = p.z - q.z;
                        let d = dx * dx + dy * dy + dz * dz;
                        let g = dt / (d * math.sqrt(d));
                        p.vx -= dx * q.m * g;
                        p.vy -= dy * q.m * g;
                        p.vz -= dz * q.m * g;
                        q.vx += dx * p.m * g;
                        q.vy += dy * p.m * g;
                        q.vz += dz * p.m * g;
                    }
                }
                for p in b { p.x += dt * p.vx; p.y += dt * p.vy; p.z += dt * p.vz; }
            }
        }

        """;

    [Fact]
    public void ASimulationGivesTheSameNumbers()
    {
        const string Source = Bodies + Simulation + """
            fn main() -> Void {
                for steps in [0, 1, 31, 32, 33, 64, 65, 200, 1000] { let b = bodies(5); run(b, 5, steps, 0.001); show(b); }
            }
            """;
        var code = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Contains("VelaBatch.Store(ref ", code, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaBatch", GeneratedProgram.Generate(Source, optimize: false), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(Source);
    }

    [Theory]
    [InlineData("b.append(b[1]);", "6", "0.001")] // The same object twice: their distance is zero.
    [InlineData("b[2].x = b[0].x; b[2].y = b[0].y; b[2].z = b[0].z;", "5", "0.001")]
    [InlineData("b[3].vx = 1.0e306;", "5", "1.0")]
    [InlineData("b[3].vy = 1.7e308;", "5", "0.01")]
    [InlineData("b[4].x = 1.0e160;", "5", "0.001")]
    [InlineData("", "6", "0.001")] // An index after the end.
    [InlineData("", "5", "1.0e308")]
    [InlineData("b[0].x = 1.0e103;", "5", "0.001")]
    public void AFailureLeavesTheObjectsAsTheChecksDo(string before, string count, string step)
    {
        var output = GeneratedProgram.RunBothWays(Bodies + Simulation + $$"""
            fn main() -> Void {
                let b = bodies(5);
                {{before}}
                attempt(b, fn() -> Void { run(b, {{count}}, 500, {{step}}); });
            }
            """);
        Assert.Contains("program.vela:", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("for p in b { p.x *= 1.05; }")] // It overflows after 14,000 iterations, far from the start of a batch.
    [InlineData("for p in b { p.x += p.x; p.x = 1.0; }")]
    [InlineData("for p in b { p.vx = p.x * 1.0e308; p.vx = 0.0; }")]
    [InlineData("for p in b { p.vx = p.x * 1.0e308 * 10.0; p.vy = p.y; p.vx = 0.0; p.vy = 0.0; }")]
    [InlineData("for p in b { let a = p.x * 1.0e200 * 1.0e200; p.y += 1.0; }")]
    [InlineData("for p in b { let a = p.x * 1.0e200 * 1.0e200; p.y += 1.0 / a; }")]
    [InlineData("for p in b { p.y /= p.x * 1.0e200 * 1.0e200; }")]
    [InlineData("for p in b { p.y += math.sqrt(p.z - 0.5); }")]
    [InlineData("for p in b { p.y += math.abs(-p.x) / (p.x - 1.0); }")]
    [InlineData("let big = 1.0e200; for i in 0..4 { let p = b[i]; let a = big * big; p.y += 1.0; }")]
    [InlineData("for i in 0..4 { let p = b[i]; let a = p.x * 1.0e308 * 9.0; for j in 0..0 { let q = b[j]; q.y += a; } }")]
    [InlineData("for i in 0..4 { let p = b[i]; p.y += math.min(p.x * 1.0e308 * 9.0, 1.0); }")]
    [InlineData("for p in b { p.x += p.y; p.y += p.x; }")]
    [InlineData("for p in b { p.x = p.y; p.y = p.x; }")]
    [InlineData("for p in b { p.x += p.y; p.vx = p.vx; }")]
    [InlineData("for p in b { p.x = -p.y; p.y = -p.z; p.vx -= p.x; p.vy -= p.y; }")]
    public void ALostResultStillFails(string body)
    {
        var source = Bodies + $$"""
            fn run(b: List<Body>, steps: Int) -> Void { for s in 0..steps { {{body}} } }
            fn main() -> Void {
                let b = bodies(4);
                for steps in [40, 100, 20000] { attempt(b, fn() -> Void { run(b, steps); }); }
            }
            """;
        Assert.Contains("VelaBatch.IsLong", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("for p in b { p.x += 1.0; print(p.x); }")]
    [InlineData("for p in b { p.x += 1.0; p.hits += 1; }")]
    [InlineData("for p in b { if p.x > 3.0 { p.x -= 1.0; } }")]
    [InlineData("for p in b { p.x += 1.0; break; }")]
    [InlineData("for p in b { p.x += 1.0; total += p.x; }")]
    [InlineData("for i in 0..3 { let p = b[i]; p.x += 1.0; } for i in 0..3 { let p = c[i]; p.x += 1.0; }")] // They can share objects.
    [InlineData("let p = b[0]; p.x += 1.0;")] // It has no inner loop, so a batch would save as much as it does.
    [InlineData("for p in b { let a = p.x; }")]
    [InlineData("for i in 0..2 { let p = b[i]; p.x += 1.0; }")] // The checks of two steps cost less than a batch.
    [InlineData("let p = b[s % 4]; for i in 0..5 { p.x += 1.0; }")]
    public void ALoopThatDoesSomethingElseIsNotChanged(string body)
    {
        var source = Bodies + $$"""
            fn run(b: List<Body>, c: List<Body>, steps: Int) -> Double {
                var total = 0.0;
                for s in 0..steps { {{body}} }
                return total;
            }
            fn main() -> Void { let b = bodies(4); print(run(b, b, 50)); show(b); }
            """;
        Assert.DoesNotContain("VelaBatch", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("p.z += h * p.y; p.vx += h * -p.y; p.x -= h * p.vy; p.y -= h * p.vz;")] // One of the two fields is also used alone.
    [InlineData("p.vx = p.y * h; p.x -= p.vx * h; p.y -= p.vy * h; p.vy += p.y * 0.5;")]
    [InlineData("p.y += h; p.vx += p.x * h; p.vy += p.y * h; p.y -= p.vy * h;")]
    [InlineData("let a = p.x * h; let b = p.y * h; p.y = b + 1.0; let c = p.x * h; let d = p.y * h; p.vx += a + c; p.vy += b + d;")]
    public void WritingTwoFieldsAtOnceChangesBoth(string body)
    {
        // .NET takes the address of a field as a promise that only that field changes, and moves the reads of the next one.
        var source = Bodies + $$"""
            fn run(b: List<Body>, h: Double, steps: Int) -> Void { for s in 0..steps { let p = b[1]; for i in 0..7 { {{body}} } } }
            fn main() -> Void { for h in [0.5, 0.01, -0.1, 0.001] { for steps in [33, 100] { let b = bodies(3); attempt(b, fn() -> Void { run(b, h, steps); }); } } }
            """;
        Assert.Contains("VelaBatch.Store(ref ", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFailureDoesNotWaitForAVeryLongLoop()
    {
        const string Source = Bodies + """
            fn run(b: List<Body>, steps: Int, n: Int) -> Void { for s in 0..steps { let p = b[1]; p.y += 1.0; for i in 0..n { p.x *= 1.0e200; } } }
            fn main() -> Void { let b = bodies(3); attempt(b, fn() -> Void { run(b, 100, 2000000000); }); }
            """;
        Assert.Contains("VelaBatch.LargestWork", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        var run = GeneratedProgram.Prepare(Source, optimize: true);
        var started = Stopwatch.GetTimestamp();
        var output = run();
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1.5), "The failure arrived after the whole loop.");
        Assert.Equal(GeneratedProgram.Run(Source, optimize: false), output);
    }

    [Fact]
    public void OnlyTheObjectsOfTheLoopAreRestored()
    {
        // Another iteration of a parallel loop can be changing the rest of the list.
        const string Source = Bodies + """
            fn run(b: List<Body>, n: Int, steps: Int) -> Void {
                for s in 0..steps { for i in 0..n { let p = b[i]; let q = b[3]; p.x += q.x * 2.0; } }
            }
            fn main() -> Void { let b = bodies(4); attempt(b, fn() -> Void { run(b, 3, 5000); }); attempt(b, fn() -> Void { run(b, 5, 100); }); }
            """;
        var code = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Equal(1, code.Split("VelaBatch.IsNew").Length - 1);
        _ = GeneratedProgram.RunBothWays(Source);
    }

    [Fact]
    public void AListInsideAnObjectAndOtherTypesWork()
    {
        const string Source = Bodies + """
            class World(count: Int) {
                var items: List<Body> = bodies(count);
                var points: List<Point> = List<Point>();
                pull: Double = 0.25;
                fn advance(steps: Long, weights: Array<Double>) -> Void {
                    for s in 0..steps {
                        for i in 0..self.items.count {
                            let p = self.items[i];
                            let w = weights[i];
                            for o in self.points { p.vx += (o.x - p.x) * w * self.pull; p.vy += (o.y - p.y) * w * self.pull; }
                        }
                        for o in self.points { o.x += 0.5; o.y *= 1.001; }
                        for p in self.items { p.x += p.vx * 0.01; p.y += p.vy * 0.01; }
                    }
                }
            }
            fn main() -> Void {
                let world = World(4);
                for i in 0..3 { world.points.append(Point(Double(i))); }
                let weights = Array<Double>(4);
                for i in 0..4 { weights[i] = 0.1 * Double(i + 1); }
                world.advance(100L, weights);
                show(world.items);
                attempt(world.items, fn() -> Void { world.advance(100L, Array<Double>(3)); });
                attempt(world.items, fn() -> Void { world.advance(2000000L, weights); });
                for o in world.points { print($"{o.x} {o.y}"); }
            }
            """;
        Assert.Contains("VelaBatch.IsLong(long", GeneratedProgram.Generate(Source, optimize: true).Replace("VelaBatch.IsLong(__velaRangeStart", "VelaBatch.IsLong(long", StringComparison.Ordinal), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(Source);
    }

    [Fact]
    public void LoopsOfOtherKindsOfFunctionsWork()
    {
        const string Loop = "for s in 0..60 { for i in 0..4 { let p = b[i]; let q = b[3 - i]; p.x += q.y * h; p.y += q.x * h; } }";
        const string Source = "include vela.core.parallel as parallel;\n" + Bodies + $$"""
            async fn one() -> Double { return 1.0; }
            async fn wait(b: List<Body>, h: Double) -> Double { let a = await one(); {{Loop}} return b[0].x + a + await one(); }
            async fn main() -> Void {
                let b = bodies(4);
                print(await wait(b, 0.5));
                attempt(b, fn() -> Void { let h = 1.0e9; {{Loop}} });
                let results = Array<Double>(5);
                parallel.for_each(0..5, fn(k: Int) -> Void { let b = bodies(4); let h = 0.1 * Double(k); {{Loop}} results[k] = b[1].x; });
                for result in results { print(result); }
                for h in [0.1, 0.2] { {{Loop}} }
                show(b);
            }
            """;
        Assert.Equal(4, GeneratedProgram.Generate(Source, optimize: true).Split("VelaBatch.IsLong").Length - 1);
        _ = GeneratedProgram.RunBothWays(Source);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomBatches.Create(seed));
}
