namespace Vela.Runtime;

/// <summary>
/// Provides mutual exclusion for generated Vela programs. The lock is not owned by a thread, so it may be
/// released from a different task than the one that acquired it; pairing lock with unlock (typically through
/// <c>defer</c>) remains the caller's responsibility and an unbalanced unlock is a Vela concurrency failure.
/// </summary>
public sealed class VelaMutex : IDisposable
{
    private readonly SemaphoreSlim _gate = new(initialCount: 1, maxCount: 1);

    /// <summary>Creates an unlocked mutex.</summary>
    public static VelaMutex Create() => new();

    /// <summary>Blocks until the mutex is acquired.</summary>
    public void Lock() => _gate.Wait();

    /// <summary>Attempts to acquire the mutex without blocking.</summary>
    /// <returns><see langword="true"/> when the mutex was acquired.</returns>
    public bool TryLock() => _gate.Wait(0);

    /// <summary>Releases the mutex.</summary>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void Unlock(string sourceLocation)
    {
        try
        {
            _gate.Release();
        }
        catch (SemaphoreFullException exception)
        {
            throw new VelaConcurrencyException("Mutex unlocked more times than it was locked.", sourceLocation, exception);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}

/// <summary>
/// Provides a reader/writer lock for generated Vela programs. Unlike <see cref="VelaMutex"/>, read and write
/// locks are thread-affine: the acquiring thread must release them, so hold them only for synchronous work.
/// </summary>
public sealed class VelaRwLock : IDisposable
{
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);

    /// <summary>Creates an unlocked reader/writer lock.</summary>
    public static VelaRwLock Create() => new();

    /// <summary>Blocks until a shared read lock is acquired.</summary>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void ReadLock(string sourceLocation)
    {
        try
        {
            _lock.EnterReadLock();
        }
        catch (LockRecursionException exception)
        {
            throw new VelaConcurrencyException("This thread already holds the lock.", sourceLocation, exception);
        }
    }

    /// <summary>Releases one shared read lock held by the current thread.</summary>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void ReadUnlock(string sourceLocation)
    {
        try
        {
            _lock.ExitReadLock();
        }
        catch (SynchronizationLockException exception)
        {
            throw new VelaConcurrencyException("Read lock released without being held by this thread.", sourceLocation, exception);
        }
    }

    /// <summary>Blocks until the exclusive write lock is acquired.</summary>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void WriteLock(string sourceLocation)
    {
        try
        {
            _lock.EnterWriteLock();
        }
        catch (LockRecursionException exception)
        {
            throw new VelaConcurrencyException("This thread already holds the lock.", sourceLocation, exception);
        }
    }

    /// <summary>Releases the exclusive write lock held by the current thread.</summary>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void WriteUnlock(string sourceLocation)
    {
        try
        {
            _lock.ExitWriteLock();
        }
        catch (SynchronizationLockException exception)
        {
            throw new VelaConcurrencyException("Write lock released without being held by this thread.", sourceLocation, exception);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();
}

/// <summary>
/// Provides structured concurrency for generated Vela programs: work spawned into a group runs on the thread
/// pool, the group's cancellation handle is cancelled when the parent handle is cancelled or when any spawned
/// work fails, and joining waits for every spawned item so nothing outlives the group unnoticed.
/// </summary>
public sealed class VelaTaskGroup : IDisposable
{
    private readonly List<Task> _tasks = [];
    private readonly Lock _gate = new();
    private readonly CancellationTokenRegistration _parentRegistration;
    private bool _joining;

    private VelaTaskGroup(VelaCancellation parent)
    {
        Cancellation = VelaCancellation.Create();
        _parentRegistration = parent.Token.Register(static state => ((VelaCancellation)state!).Cancel(), Cancellation);
    }

    /// <summary>Gets the handle cancelled when the parent cancels or when any spawned work fails.</summary>
    public VelaCancellation Cancellation { get; }

    /// <summary>Creates a task group linked to <paramref name="parent"/> cancellation.</summary>
    /// <param name="parent">The parent cooperative cancellation handle.</param>
    /// <returns>An empty task group.</returns>
    public static VelaTaskGroup Create(VelaCancellation parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return new VelaTaskGroup(parent);
    }

    /// <summary>Runs <paramref name="work"/> on the thread pool as part of this group.</summary>
    /// <param name="work">The synchronous work to run; observe the group cancellation handle cooperatively.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void Spawn(Action work, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(work);
        var token = Cancellation.Token;
        lock (_gate)
        {
            if (_joining)
            {
                throw new VelaConcurrencyException("Cannot spawn into a task group that is already being joined.", sourceLocation);
            }

            _tasks.Add(Task.Run(
                () =>
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        work();
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // The first failure cancels the siblings; the failure itself surfaces from JoinAsync.
                        Cancellation.Cancel();
                        throw;
                    }
                },
                CancellationToken.None));
        }
    }

    /// <summary>Waits for every spawned item, propagating the first failure once all of them have finished.</summary>
    /// <param name="cancellation">Cancels the wait itself (spawned work keeps running under the group handle).</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>A task that completes when the group is empty.</returns>
    public async Task JoinAsync(VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        Task[] tasks;
        lock (_gate)
        {
            _joining = true;
            tasks = [.. _tasks];
        }

        if (tasks.Length == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(tasks).WaitAsync(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, exception);
        }
        catch (Exception)
        {
            // WhenAll aggregates; surface the first real failure, preserving a Vela source location when present.
            Exception? failure = null;
            foreach (var task in tasks)
            {
                if (task.IsFaulted && task.Exception?.InnerException is { } inner && inner is not OperationCanceledException)
                {
                    failure = inner;
                    break;
                }
            }

            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            throw new VelaCancellationException(sourceLocation);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _parentRegistration.Dispose();
        Cancellation.Dispose();
    }
}

/// <summary>Provides the asynchronous waiting primitive used by <c>vela.concurrent</c>.</summary>
public static class VelaConcurrency
{
    /// <summary>Waits asynchronously for <paramref name="milliseconds"/> unless cancellation is requested first.</summary>
    /// <param name="milliseconds">The non-negative wait duration in milliseconds.</param>
    /// <param name="cancellation">The cooperative cancellation handle.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>A task that completes after the wait.</returns>
    public static async Task SleepAsync(int milliseconds, VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        if (milliseconds < 0)
        {
            throw new VelaConcurrencyException("The time to wait cannot be negative.", sourceLocation);
        }

        try
        {
            await Task.Delay(milliseconds, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, exception);
        }
    }
}
