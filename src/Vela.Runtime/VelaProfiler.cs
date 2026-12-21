using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace Vela.Runtime;

/// <summary>Inclusive wall time, including suspension for async functions. Enabled only by vela profile.</summary>
public static class VelaProfiler
{
    private static readonly ConcurrentDictionary<string, Counter> Totals = new(StringComparer.Ordinal);

    static VelaProfiler() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Report();

    /// <summary>Start timing one invocation.</summary>
    public static Scope Enter(string function) => new(Totals.GetOrAdd(function, static _ => new Counter()));

    internal sealed class Counter
    {
        public long Calls;
        public long Ticks;
    }

    /// <summary>Captures one call, including exceptional exits.</summary>
    public readonly struct Scope : IDisposable
    {
        private readonly long _start;
        private readonly Counter _counter;

        internal Scope(Counter counter)
        {
            _counter = counter;
            _start = Stopwatch.GetTimestamp();
        }

        /// <summary>Record elapsed time and call count.</summary>
        public void Dispose()
        {
            var duration = Stopwatch.GetTimestamp() - _start;
            Interlocked.Add(ref _counter.Ticks, duration);
            Interlocked.Increment(ref _counter.Calls);
        }
    }

    private static void Report()
    {
        foreach (var (name, counter) in Totals.OrderByDescending(pair => Volatile.Read(ref pair.Value.Ticks))
            .ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var calls = Volatile.Read(ref counter.Calls);
            var milliseconds = Volatile.Read(ref counter.Ticks) * 1000.0 / Stopwatch.Frequency;
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"[profile] {name} calls={calls} inclusive_ms={milliseconds:F3}"));
        }
    }
}
