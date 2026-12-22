using System.Diagnostics;
using System.Globalization;

namespace Vela.Registry.Benchmarks;

/// <summary>Measures latency and throughput over loopback, client included.</summary>
internal static class LoadTest
{
    private const int Clients = 16;
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);

    public static async Task<int> RunAsync(Uri server)
    {
        using var handler = new SocketsHttpHandler { MaxConnectionsPerServer = Clients };
        using var client = new HttpClient(handler) { BaseAddress = server };
        string[] words = ["http", "json client", "math", "acme", "retry tools", "tag:demo csv", "owner:acme", "id:crypto", "gra", "yaml testing"];
        var name = SeedData.Name(0);
        (string Label, Func<int, string> Path)[] cases =
        [
            ("search, text", index => $"api/v1/packages?q={Uri.EscapeDataString(words[index % words.Length])}&take=20"),
            ("search, no text", static index => $"api/v1/packages?sort=downloads&skip={index % 10 * 20}&take=20"),
            ("autocomplete", index => $"api/v1/packages/autocomplete?q={words[index % 4][..3]}"),
            ("package detail", static index => $"api/v1/packages/{SeedData.Name(index % 50)}"),
            ("restore index", static index => $"v3/packages/{SeedData.Name(index % 50)}/index.json"),
            ("signed targets", static _ => "v3/tuf/targets.json"),
            ("archive download", _ => $"v3/packages/{name}/1.0.0/package.vlpkg")
        ];
        Console.WriteLine($"{Clients} clients, {Duration.TotalSeconds:0} s each, over loopback");
        Console.WriteLine($"{"case",-18}{"req/s",10}{"p50 ms",10}{"p95 ms",10}{"p99 ms",10}{"KiB",10}");
        foreach (var (label, path) in cases)
        {
            await MeasureAsync(client, path, TimeSpan.FromSeconds(1));
            var (samples, bytes, elapsed) = await MeasureAsync(client, path, Duration);
            Array.Sort(samples);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label,-18}{samples.Length / elapsed.TotalSeconds,10:0}{At(0.50),10:0.00}{At(0.95),10:0.00}{At(0.99),10:0.00}{bytes / 1024.0,10:0.0}"));

            double At(double quantile) => Stopwatch.GetElapsedTime(0, samples[(int)(quantile * (samples.Length - 1))]).TotalMilliseconds;
        }

        return 0;
    }

    private static async Task<(long[] Samples, long Bytes, TimeSpan Elapsed)> MeasureAsync(HttpClient client, Func<int, string> path, TimeSpan duration)
    {
        var start = Stopwatch.GetTimestamp();
        long size = 0;
        var runs = await Task.WhenAll(Enumerable.Range(0, Clients).Select(async worker =>
        {
            var samples = new List<long>(100_000);
            for (var index = worker; Stopwatch.GetElapsedTime(start) < duration; index += Clients)
            {
                var begin = Stopwatch.GetTimestamp();
                using var response = await client.GetAsync(new Uri(path(index), UriKind.Relative));
                response.EnsureSuccessStatusCode();
                Interlocked.Exchange(ref size, (await response.Content.ReadAsByteArrayAsync()).Length);
                samples.Add(Stopwatch.GetTimestamp() - begin);
            }

            return samples;
        }));
        return (runs.SelectMany(static samples => samples).ToArray(), size, Stopwatch.GetElapsedTime(start));
    }
}
