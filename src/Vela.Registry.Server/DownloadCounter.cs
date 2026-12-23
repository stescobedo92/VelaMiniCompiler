using System.Runtime.InteropServices;

namespace Vela.Registry.Server;

/// <summary>Counts downloads in memory and writes them in batches, so a download never waits for a database write.</summary>
/// <remarks>A crash loses at most one interval of counts. A normal stop writes the rest.</remarks>
internal sealed partial class DownloadCounter(RegistryDatabase database, TimeProvider clock, ILogger<DownloadCounter> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private Dictionary<long, int> _pending = [];
    private Dictionary<long, int> _spare = [];

    public void Add(long versionId)
    {
        lock (_gate)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(_pending, versionId, out _)++;
        }
    }

    public async Task FlushAsync()
    {
        Dictionary<long, int> batch;
        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return;
            }

            batch = _pending;
            _pending = _spare;
            _spare = [];
        }

        var now = clock.GetUtcNow();
        try
        {
            await database.WriteAsync(session =>
            {
                long total = 0;
                long day = DateOnly.FromDateTime(now.UtcDateTime).DayNumber;
                foreach (var (version, count) in batch)
                {
                    total += count;
                    if (session.Execute("UPDATE versions SET downloads = downloads + $count WHERE id = $id", ("$count", count), ("$id", version)) == 0)
                    {
                        continue; // An operator removed the version after the download.
                    }

                    session.Execute(
                        "UPDATE packages SET downloads = downloads + $count WHERE id = (SELECT package_id FROM versions WHERE id = $id)",
                        ("$count", count), ("$id", version));
                    session.Execute(
                        """
                        INSERT INTO downloads_daily(version_id, day, count) VALUES($id, $day, $count)
                        ON CONFLICT DO UPDATE SET count = count + $count
                        """,
                        ("$id", version), ("$day", day), ("$count", count));
                }

                session.Execute(
                    "INSERT INTO downloads_hourly(hour, count) VALUES($hour, $count) ON CONFLICT DO UPDATE SET count = count + $count",
                    ("$hour", now.ToUnixTimeSeconds() / 3600), ("$count", total));
            }).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate)
            {
                foreach (var (version, count) in batch)
                {
                    CollectionsMarshal.GetValueRefOrAddDefault(_pending, version, out _) += count;
                }
            }

            throw;
        }

        batch.Clear();
        lock (_gate)
        {
            _spare = batch;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await TryFlushAsync().ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await TryFlushAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // StopAsync writes what is left.
        }
    }

    private async Task TryFlushAsync()
    {
        try
        {
            await FlushAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogFailure(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Download counts could not be written and stay in memory until the next attempt.")]
    private static partial void LogFailure(ILogger logger, Exception exception);
}
