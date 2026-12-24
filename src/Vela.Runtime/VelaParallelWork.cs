using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Vela.Runtime;

/// <summary>A part of the iterations of a loop.</summary>
internal interface IVelaPart
{
    /// <summary>Runs the iterations from <paramref name="start"/> to the one before <paramref name="end"/>.</summary>
    void Run(int part, long start, long end);
}

/// <summary>
/// Divides the iterations of a loop into parts, which several threads take one after another. The thread that calls it works
/// too, so a loop always advances, even when every other thread of the program is busy.
/// </summary>
/// <remarks>
/// The parts depend only on the number of iterations. A result that is made of one value for each part, in order, is then the
/// same one with any number of cores.
/// </remarks>
internal static class VelaParallelWork
{
    /// <summary>The most parts of a loop. There are many for each core, because some of them take longer than others.</summary>
    internal const int MaximumParts = 1024;

    // Waking up a thread takes some microseconds, so a loop with less work than this does not ask for another one.
    private static readonly long WorkForThread = Stopwatch.Frequency / 100_000;

    // A thread takes several short parts at a time, up to this time.
    private static readonly long WorkForBatch = Stopwatch.Frequency / 200_000;

    // The threads that are working in any loop of the program.
    private static int s_busyThreads;

    /// <summary>Returns how many iterations has each part, except the last one.</summary>
    internal static long PartLength(long count) => (count + MaximumParts - 1) / MaximumParts;

    /// <summary>Returns the number of parts.</summary>
    internal static int PartsOf(long count) => count == 0 ? 0 : (int)(((count - 1) / PartLength(count)) + 1);

    /// <summary>Runs all the iterations. It fails like the loop in order would: with the first iteration that fails.</summary>
    internal static void Run<TPart>(long count, TPart work, VelaCancellation? cancellation, string sourceLocation)
        where TPart : struct, IVelaPart
    {
        if (cancellation is { IsCancellationRequested: true })
        {
            throw new VelaCancellationException(sourceLocation);
        }

        if (count > 0)
        {
            new Loop<TPart>(work, count, cancellation).Run(sourceLocation);
        }
    }

    private sealed class Loop<TPart>(TPart work, long count, VelaCancellation? cancellation) : IThreadPoolWorkItem
        where TPart : struct, IVelaPart
    {
        private readonly long _length = PartLength(count);
        private readonly int _parts = PartsOf(count);
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly object _gate = new();
        private ExceptionDispatchInfo? _failure;

        // The next part that nobody has taken. It only grows, and it passes the last part.
        private int _next;

        // The parts from this one on do not run any more. It only gets smaller.
        private int _limit = int.MaxValue;
        private bool _isCancelled;
        private int _requested;
        private int _working;

        public void Run(string sourceLocation)
        {
            // The first part can take a second, so another thread comes before anybody knows how long it takes.
            Request(_parts > 1 ? 1 : 0);
            _ = Interlocked.Increment(ref s_busyThreads);
            Work();
            _ = Interlocked.Decrement(ref s_busyThreads);

            // Every part has an owner now. A thread that comes later finds none.
            var wait = new SpinWait();
            while (Volatile.Read(ref _working) > 0 && !wait.NextSpinWillYield)
            {
                wait.SpinOnce();
            }

            lock (_gate)
            {
                while (_working > 0)
                {
                    _ = Monitor.Wait(_gate);
                }
            }

            _failure?.Throw();
            if (_isCancelled)
            {
                throw new VelaCancellationException(sourceLocation);
            }
        }

        void IThreadPoolWorkItem.Execute()
        {
            Enter();
            Work();
            Leave();
        }

        private void Enter()
        {
            _ = Interlocked.Increment(ref s_busyThreads);
            lock (_gate)
            {
                _working++;
            }
        }

        private void Leave()
        {
            _ = Interlocked.Decrement(ref s_busyThreads);
            lock (_gate)
            {
                if (--_working == 0)
                {
                    Monitor.PulseAll(_gate);
                }
            }
        }

        private void Work()
        {
            var batch = 1;
            RequestMore();
            while (true)
            {
                var first = Interlocked.Add(ref _next, batch) - batch;
                if (first >= _parts || first >= Volatile.Read(ref _limit))
                {
                    return;
                }

                var before = Stopwatch.GetTimestamp();
                Run(first, Math.Min(first + batch, _parts));
                RequestMore();
                if (Stopwatch.GetTimestamp() - before < WorkForBatch && batch < 1 + (_parts / (8 * Environment.ProcessorCount)))
                {
                    batch *= 2;
                }
            }
        }

        private void Run(int first, int end)
        {
            for (var part = first; part < end && part < Volatile.Read(ref _limit); part++)
            {
                if (cancellation is { IsCancellationRequested: true })
                {
                    lock (_gate)
                    {
                        _isCancelled = true;
                        _limit = Math.Min(_limit, part);
                    }

                    return;
                }

                try
                {
                    work.Run(part, part * _length, Math.Min((part + 1) * _length, count));
                }
                catch (Exception error)
                {
                    // The parts before this one still run, because one of them can fail too, and that failure comes first.
                    lock (_gate)
                    {
                        if (part < _limit)
                        {
                            _limit = part;
                            _failure = ExceptionDispatchInfo.Capture(error);
                        }
                    }

                    return;
                }
            }
        }

        /// <summary>Asks for as many threads as the rest of the loop is worth, according to the parts that were taken.</summary>
        private void RequestMore()
        {
            if (Volatile.Read(ref _requested) >= Math.Min(Environment.ProcessorCount, _parts) - 1)
            {
                return;
            }

            var taken = Math.Min(Volatile.Read(ref _next), _parts);
            var time = Stopwatch.GetTimestamp() - _started;
            var rest = (double)time / Math.Max(taken, 1) * (_parts - taken);
            Request((int)Math.Min(rest / WorkForThread, _parts - taken));
        }

        private void Request(int threads)
        {
            var free = Environment.ProcessorCount - Volatile.Read(ref s_busyThreads);
            var wanted = Math.Min(Math.Min(threads, free), Math.Min(Environment.ProcessorCount, _parts) - 1);
            while (true)
            {
                var requested = Volatile.Read(ref _requested);
                if (requested >= wanted)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _requested, requested + 1, requested) == requested)
                {
                    _ = ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
                }
            }
        }
    }
}
