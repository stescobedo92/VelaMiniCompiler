using System.Diagnostics;
using System.Text.Json;
using Vela.Backend;
using Vela.Core.Source;
using Vela.Core.Syntax;

internal static partial class VelaCommandLine
{
    /// <summary>Returns how to compile a program for its build. The native compiler always makes an Android library small.</summary>
    internal static VelaCompileOptions CompileOptions(CommandOptions options) =>
        new() { PrefersSize = options.Optimization == NativeOptimization.Size || options.Target == "android" };

    private static VelaCompileOptions PerformanceOptions(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var settings = CompileOptions(options);
        if (options.ProfileInput is { } file)
        {
            settings = settings with { HotFunctions = ReadHotFunctions(file) };
        }

        if (!options.ReportOptimizations && options.MemoryBudget is null)
        {
            return settings;
        }

        var messages = new HashSet<string>(StringComparer.Ordinal);
        return settings with
        {
            AllocationBudget = options.MemoryBudget,
            OptimizationReport = (site, applied, text) =>
            {
                var budget = text.StartsWith("Memory budget exceeded:", StringComparison.Ordinal);
                if ((budget || (applied ? options.ReportOptimizations : options.Explain)) && messages.Add($"{site}: {text}"))
                {
                    renderer.Detail(budget ? "Budget" : applied ? "Optimized" : "Skipped", $"{site}: {text}");
                }
            }
        };
    }

    // Check the open handle and read exactly that many bytes. A growing file cannot turn a
    // small profile or benchmark into an unbounded read between validation and parsing.
    internal static byte[] ReadMeasurementFile(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var length = file.Length;
            if (length > 4 * 1024 * 1024)
            {
                throw new VelaPackageException("A profile or benchmark must be at most 4 MiB.");
            }

            var bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new VelaPackageException($"Cannot read profile or benchmark '{path}': {error.Message}");
        }
    }

    private static HashSet<string> ReadHotFunctions(string file)
    {
        using var reader = new StreamReader(new MemoryStream(ReadMeasurementFile(file)));
        if (reader.ReadLine() != "vela-calls-v1")
        {
            throw new VelaPackageException("Invalid call profile. Run 'vela profile --profile-generate file' first.");
        }

        var hot = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var separator = line.IndexOf('\t');
            if (separator < 1 || !long.TryParse(line.AsSpan(separator + 1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var calls))
            {
                throw new VelaPackageException("Invalid entry in call profile.");
            }

            if (calls >= 1000)
            {
                hot.Add(line[..separator]);
            }
        }

        return hot;
    }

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

        var full = Report("Full", coldTimes, coldBytes);
        var cached = Report("Cached", warmTimes, warmBytes);
        renderer.Detail("Reused", $"{cache.ReusedFunctions} function bodies in last pass");
        var regression = false;
        if (options.Compare is { } path)
        {
            try
            {
                using var baseline = JsonDocument.Parse(ReadMeasurementFile(path));
                var root = baseline.RootElement;
                if (root.GetProperty("format").GetString() != "vela-bench-v1")
                {
                    return Fail(renderer, "Expected a compiler benchmark saved by 'vela bench --output file'.");
                }

                Compare(root, "full", full);
                Compare(root, "cached", cached);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                return Fail(renderer, $"Cannot compare compiler benchmarks: {e.Message}");
            }
        }

        if (options.OutputDirectory is { } output)
        {
            try
            {
                Vela.Runtime.VelaIo.WriteReport(output, stream =>
                {
                    using var json = new Utf8JsonWriter(stream);
                    json.WriteStartObject();
                    json.WriteString("format", "vela-bench-v1");
                    json.WriteNumber("samples", samples);
                    full.Write(json, "full");
                    cached.Write(json, "cached");
                    json.WriteEndObject();
                });
            }
            catch (Vela.Runtime.VelaIoException error)
            {
                return Fail(renderer, $"Cannot write compiler benchmark: {error.Message}");
            }
        }

        if (regression)
        {
            return Fail(renderer, "Compiler median time or allocation regression exceeded the requested limit.");
        }

        // Allocations are deterministic enough to gate CI. Timing remains informational on shared runners.
        if (options.Check && warmBytes * 4 > coldBytes * 3)
        {
            return Fail(renderer, "Cached compilation must save at least 25% of managed allocations on the chosen workload.");
        }

        return 0;

        void Measure(VelaCompileOptions settings, double[] times, ref long allocated, int index)
        {
            cancellation.ThrowIfCancellationRequested();

            // The compiler uses the thread for deep code, and the memory is counted by thread.
            var (result, elapsed, bytes) = DeepSyntax.RunOnOwnThread(() =>
            {
                var startBytes = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                var compilation = VelaCompiler.Compile(sources, imports, settings);
                return (compilation, Stopwatch.GetElapsedTime(start), GC.GetAllocatedBytesForCurrentThread() - startBytes);
            });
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

        void Compare(JsonElement root, string name, Measurement current)
        {
            var previous = root.GetProperty(name);
            var time = previous.GetProperty("median_ms").GetDouble();
            var bytes = previous.GetProperty("bytes").GetInt64();
            if (!double.IsFinite(time) || time <= 0 || bytes <= 0)
            {
                throw new FormatException("Baseline times and allocations must be positive.");
            }

            var elapsed = 100 * (current.Median / time - 1);
            var allocated = 100 * ((double)current.Bytes / bytes - 1);
            renderer.Detail(name, $"median {elapsed:+0.00;-0.00;0}%, bytes {allocated:+0.00;-0.00;0}%");
            regression |= options.Regression is double limit && (elapsed > limit || allocated > limit);
        }

        Measurement Report(string name, double[] times, long bytes)
        {
            Array.Sort(times);
            var median = (times[samples / 2 - 1] + times[samples / 2]) / 2;
            var p95 = times[(int)Math.Ceiling(samples * 0.95) - 1];
            renderer.Detail(name, $"{samples} runs, median {median:F3} ms, p95 {p95:F3} ms, {bytes / samples:N0} bytes/run");
            return new Measurement(median, p95, bytes / samples);
        }
    }

    private readonly record struct Measurement(double Median, double P95, long Bytes)
    {
        public void Write(Utf8JsonWriter json, string name)
        {
            json.WriteStartObject(name);
            json.WriteNumber("median_ms", Median);
            json.WriteNumber("p95_ms", P95);
            json.WriteNumber("bytes", Bytes);
            json.WriteEndObject();
        }
    }
}
