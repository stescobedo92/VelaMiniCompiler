using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace Vela.Runtime;

/// <summary>Inclusive wall time, including suspension for async functions. Enabled only by vela profile.</summary>
public static class VelaProfiler
{
    private static readonly ConcurrentDictionary<string, Counter> Totals = new(StringComparer.Ordinal);
    private static readonly StackTimes Stacks = new(16384);
    private static bool _memory;
    private static bool _gc;
    private static Process? _cpu;
    private static string? _foldedPath;
    private static string? _profilePath;
    [ThreadStatic] private static Frame? _frame;

    static VelaProfiler() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Report();

    /// <summary>Enables optional counters for this instrumented executable at startup.</summary>
    public static void Configure(bool memory, bool gc, bool cpu, string? foldedPath, string? profilePath)
    {
        _memory = memory;
        _gc = gc;
        if (cpu && !OperatingSystem.IsBrowser())
        {
            _cpu = Process.GetCurrentProcess();
        }

        _foldedPath = foldedPath;
        _profilePath = profilePath;
    }

    /// <summary>Start timing one synchronous invocation.</summary>
    public static Scope Enter(string function) => new(function, synchronous: true);

    /// <summary>Async invocations include wait time and may resume on another thread.</summary>
    public static Scope EnterAsync(string function) => new(function, synchronous: false);

    // Only synchronous frames have a well-defined thread-local call path and exclusive wall time.
    private sealed class Frame(string name, Frame? parent)
    {
        public readonly Frame? Parent = parent;
        public readonly string Path = parent is null ? name : parent.Path.Length >= 1024 ? parent.Path : parent.Path + ";" + name;
        public long ChildTicks;
    }

    /// <summary>The time of each call path. Recursion can make any number of them, so the ones past the limit share a line.</summary>
    internal sealed class StackTimes(int limit)
    {
        public const string Other = "[other]";

        private readonly ConcurrentDictionary<string, long> _items = new(StringComparer.Ordinal);
        private int _count;

        public IEnumerable<KeyValuePair<string, long>> Items => _items;

        public void Add(string path, long ticks)
        {
            if (!_items.ContainsKey(path) && (Volatile.Read(ref _count) >= limit || Interlocked.Increment(ref _count) > limit))
            {
                path = Other;
            }

            _items.AddOrUpdate(path, static (_, added) => added, static (_, sum, added) => sum + added, ticks);
        }
    }

    internal sealed class Counter
    {
        public long Calls;
        public long Ticks;
        public long Bytes;
        public long CpuTicks;
        public bool Synchronous;
    }

    /// <summary>Captures one call, including exceptional exits.</summary>
    public readonly struct Scope : IDisposable
    {
        private readonly long _start;
        private readonly Counter _counter;
        private readonly long _bytes;
        private readonly long _cpuStart;
        private readonly Frame? _current;

        internal Scope(string name, bool synchronous)
        {
            _counter = Totals.GetOrAdd(name, static (_, sync) => new Counter { Synchronous = sync }, synchronous);
            _current = synchronous && _foldedPath is not null ? _frame = new Frame(name, _frame) : null;
            _cpuStart = CpuTime();
            _bytes = synchronous && _memory ? GC.GetAllocatedBytesForCurrentThread() : 0;
            _start = Stopwatch.GetTimestamp();
        }

        /// <summary>Record elapsed time and call count.</summary>
        public void Dispose()
        {
            var duration = Stopwatch.GetTimestamp() - _start;
            if (_memory && _counter.Synchronous)
            {
                Interlocked.Add(ref _counter.Bytes, GC.GetAllocatedBytesForCurrentThread() - _bytes);
            }

            if (_cpu is not null)
            {
                Interlocked.Add(ref _counter.CpuTicks, CpuTime() - _cpuStart);
            }

            if (_current is not null)
            {
                _frame = _current.Parent;
                if (_frame is not null)
                {
                    _frame.ChildTicks += duration;
                }

                var own = Math.Max(0, duration - _current.ChildTicks);
                Stacks.Add(_current.Path, own);
            }

            Interlocked.Add(ref _counter.Ticks, duration);
            Interlocked.Increment(ref _counter.Calls);
        }
    }

    private static long CpuTime() => OperatingSystem.IsBrowser() ? 0 : _cpu?.TotalProcessorTime.Ticks ?? 0;

    private static void Report()
    {
        // Take one process-wide snapshot before sorting or formatting the report. Per-thread deltas
        // around individual calls would lose async continuations and count nested calls repeatedly.
        if (_gc)
        {
            var info = GC.GetGCMemoryInfo();
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            var gen0 = GC.CollectionCount(0);
            var gen1 = GC.CollectionCount(1);
            var gen2 = GC.CollectionCount(2);
            var pause = GC.GetTotalPauseDuration().TotalMilliseconds;
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"[gc] allocated_bytes={allocated} gen0={gen0} gen1={gen1} gen2={gen2} pause_ms={pause:F3} last_heap_bytes={info.HeapSizeBytes} last_fragmented_bytes={info.FragmentedBytes} committed_bytes={info.TotalCommittedBytes}"));
        }

        foreach (var (name, counter) in Totals.OrderByDescending(pair => Volatile.Read(ref pair.Value.Ticks))
            .ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var calls = Volatile.Read(ref counter.Calls);
            var milliseconds = Volatile.Read(ref counter.Ticks) * 1000.0 / Stopwatch.Frequency;
            var memory = !_memory ? "" : counter.Synchronous
                ? string.Create(CultureInfo.InvariantCulture, $" inclusive_bytes={Volatile.Read(ref counter.Bytes)}")
                : " inclusive_bytes=n/a";
            var cpu = _cpu is null ? "" : string.Create(CultureInfo.InvariantCulture,
                $" process_cpu_ms={TimeSpan.FromTicks(Volatile.Read(ref counter.CpuTicks)).TotalMilliseconds:F3}");
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"[profile] {name} calls={calls} inclusive_ms={milliseconds:F3}{memory}{cpu}"));
        }

        _cpu?.Dispose();
        if (_profilePath is not null)
        {
            Save(_profilePath, Totals.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}\t{Volatile.Read(ref pair.Value.Calls)}"))
                .Prepend("vela-calls-v1"));
        }

        if (_foldedPath is not null)
        {
            Save(_foldedPath, Stacks.Items.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key} {pair.Value}")));
        }
    }

    private static void Save(string path, IEnumerable<string> lines)
    {
        try
        {
            VelaIo.WriteReport(path, stream =>
            {
                using var writer = new StreamWriter(stream, leaveOpen: true);
                foreach (var line in lines)
                {
                    writer.WriteLine(line);
                }
            });
        }
        catch (Exception error) when (error is VelaIoException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"[profile] Cannot write '{path}': {error.Message}");
            if (Environment.ExitCode == 0)
            {
                Environment.ExitCode = 1;
            }
        }
    }
}
