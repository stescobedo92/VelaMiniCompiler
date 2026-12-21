using System.Diagnostics;
using Vela.Backend;
using Vela.Core.Source;

internal static partial class VelaCommandLine
{
    private static int Benchmark(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellation)
    {
        var input = ResolveInput(options, renderer, out var package);
        if (input is null)
        {
            return 2;
        }

        var imports = package is null ? [] : CreateCheckImports(package, BuildTargetResolver.Resolve(BuildTargetResolver.Auto).RuntimeIdentifier);
        IReadOnlyList<VelaSourceDocument> sources = package is null
            ? [new VelaSourceDocument(new SourceText(File.ReadAllText(input), input))]
            : VelaProjectSources.Read(package);
        var cache = new VelaSyntaxCache();
        var clean = new VelaCompileOptions { NuGet = package?.Root.NuGet ?? [] };
        var warm = clean with { SyntaxCache = cache };
        var reference = VelaCompiler.Compile(sources, imports, warm);
        renderer.PrintDiagnostics(reference);
        if (reference.HasErrors)
        {
            return 1;
        }

        // Alternate the two paths on identical input, excluding disk I/O and SDK builds.
        const int samples = 20;
        var coldTimes = new double[samples];
        var warmTimes = new double[samples];
        long coldBytes = 0, warmBytes = 0;
        for (var i = -1; i < samples; i++)
        {
            Measure(clean, coldTimes, ref coldBytes, i);
            Measure(warm, warmTimes, ref warmBytes, i);
        }

        Report("Full", coldTimes, coldBytes);
        Report("Cached", warmTimes, warmBytes);
        renderer.Detail("Reused", $"{cache.ReusedFunctions} function bodies in last pass");
        // Allocations are deterministic enough to gate CI. Timing remains informational on shared runners.
        if (options.Check && warmBytes * 4 > coldBytes * 3)
        {
            return Fail(renderer, "Cached compilation must save at least 25% of managed allocations on the chosen workload.");
        }

        return 0;

        void Measure(VelaCompileOptions settings, double[] times, ref long allocated, int index)
        {
            cancellation.ThrowIfCancellationRequested();
            var startBytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            var result = VelaCompiler.Compile(sources, imports, settings);
            var elapsed = Stopwatch.GetElapsedTime(start);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            if (result.HasErrors || result.GeneratedSource != reference.GeneratedSource)
            {
                throw new InvalidOperationException("Repeated compilation produced different output.");
            }

            if (index >= 0)
            {
                times[index] = elapsed.TotalMilliseconds;
                allocated += bytes;
            }
        }

        void Report(string name, double[] times, long bytes)
        {
            Array.Sort(times);
            var median = (times[samples / 2 - 1] + times[samples / 2]) / 2;
            var p95 = times[(int)Math.Ceiling(samples * 0.95) - 1];
            renderer.Detail(name, $"{samples} runs, median {median:F3} ms, p95 {p95:F3} ms, {bytes / samples:N0} bytes/run");
        }
    }
}
