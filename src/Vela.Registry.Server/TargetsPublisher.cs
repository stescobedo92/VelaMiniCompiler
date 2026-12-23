using System.IO.Compression;
using System.Security.Cryptography;

namespace Vela.Registry.Server;

/// <summary>The current targets document, also compressed once for every client that accepts it, with its strong ETag.</summary>
internal sealed record TargetsSnapshot(long Version, DateTimeOffset Expires, byte[] Content, byte[] Compressed, string ETag);

/// <summary>
/// Signs targets metadata. The document is stored in the database by the same transaction that changes a version, so a
/// published version and its signature become visible together, also when several processes write.
/// </summary>
internal sealed class TargetsPublisher(RegistryDatabase database, RegistryTrust trust, RegistrySettings settings, TimeProvider clock)
{
    private static readonly DateTimeOffset VersionEpoch = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private TargetsSnapshot? _current;

    /// <summary>
    /// Clients refuse a version lower than one they have seen. Counting seconds keeps versions increasing even after the
    /// database is restored from an older backup, and fits in the 32-bit version clients read until 2088.
    /// </summary>
    public static int VersionAt(DateTimeOffset now) => checked((int)(now - VersionEpoch).TotalSeconds);

    /// <summary>Returns the current document, re-reading it only when another process signed a newer one.</summary>
    public TargetsSnapshot Current()
    {
        var cached = Volatile.Read(ref _current);
        var version = database.Read(static session => session.Number("SELECT version FROM tuf_targets"));
        if (cached is not null && cached.Version == version)
        {
            return cached;
        }

        var loaded = database.Read(static session => session.First(
            "SELECT version, expires_at, content FROM tuf_targets",
            static row => (Version: row.GetInt64(0), Expires: row.Time(1), Content: row.GetFieldValue<byte[]>(2))));
        var snapshot = new TargetsSnapshot(loaded.Version, loaded.Expires, loaded.Content, Compress(loaded.Content), $"\"{Convert.ToHexStringLower(SHA256.HashData(loaded.Content))}\"");
        Volatile.Write(ref _current, snapshot);
        return snapshot;
    }

    private static byte[] Compress(byte[] content)
    {
        using var output = new MemoryStream(content.Length / 2);
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
        {
            gzip.Write(content);
        }

        return output.ToArray();
    }

    /// <summary>Signs the state that <paramref name="session"/>'s write transaction is about to commit.</summary>
    public void Sign(RegistrySession session)
    {
        var targets = session.All(
            """
            SELECT p.name, v.version, v.size, v.sha256, v.listed FROM versions v JOIN packages p ON p.id = v.package_id
            ORDER BY p.name || '/' || v.version || '/'
            """,
            static row => new SignedTarget(row.GetString(0), row.GetString(1), row.GetInt64(2), row.GetString(3), row.GetBoolean(4)));
        var now = clock.GetUtcNow();

        var version = Math.Max(session.Number("SELECT version FROM tuf_targets") + 1, VersionAt(now));
        var expires = now + settings.TargetsLifetime;
        var content = TufDocuments.SignTargets(checked((int)version), expires, targets, trust.TargetsKey);
        session.Execute(
            """
            INSERT INTO tuf_targets(id, version, expires_at, key_id, content) VALUES(1, $version, $expires, $key, $content)
            ON CONFLICT(id) DO UPDATE SET version = $version, expires_at = $expires, key_id = $key, content = $content
            """,
            ("$version", version), ("$expires", expires), ("$key", trust.TargetsKey.Id), ("$content", content));
    }

    /// <summary>
    /// Signs again, whatever is stored. A server does it when it starts: its data may come from a backup or a disk snapshot,
    /// and clients that saw a later version would refuse the restored document until the next publication.
    /// </summary>
    public Task RenewAsync(CancellationToken cancellationToken) => database.WriteAsync(Sign, cancellationToken);

    /// <summary>Signs again when there is no document, the key changed or less than half of the lifetime is left.</summary>
    public Task<bool> RenewIfNeededAsync(CancellationToken cancellationToken) => database.WriteAsync(session =>
    {
        var renewAt = clock.GetUtcNow() + (settings.TargetsLifetime / 2);
        if (session.Exists(
            "SELECT 1 FROM tuf_targets WHERE expires_at > $renew AND key_id = $key",
            ("$renew", renewAt), ("$key", trust.TargetsKey.Id)))
        {
            return false;
        }

        Sign(session);
        return true;
    }, cancellationToken);
}

/// <summary>Keeps the targets metadata fresh, warns before the offline root expires and removes stale rows.</summary>
internal sealed partial class RegistryMaintenance(
    RegistryDatabase database,
    TargetsPublisher targets,
    RegistryTrust trust,
    TimeProvider clock,
    ILogger<RegistryMaintenance> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        var lastWarning = DateTimeOffset.MinValue;
        do
        {
            try
            {
                if (await targets.RenewIfNeededAsync(stoppingToken).ConfigureAwait(false))
                {
                    LogRenewed(logger);
                }

                var now = clock.GetUtcNow();
                await database.WriteAsync(session =>
                {
                    session.Execute("DELETE FROM sessions WHERE expires_at <= $now", ("$now", now));
                    session.Execute("DELETE FROM downloads_hourly WHERE hour < $hour", ("$hour", now.ToUnixTimeSeconds() / 3600 - (24 * 400)));
                }, stoppingToken).ConfigureAwait(false);
                if (trust.Root.Expires - now < TimeSpan.FromDays(60) && now - lastWarning >= TimeSpan.FromDays(1))
                {
                    lastWarning = now;
                    LogRootExpiry(logger, trust.Root.Expires);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The next pass retries; half of the lifetime is left to notice the error.
                LogFailure(logger, exception);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Signed the TUF targets metadata again before its expiry.")]
    private static partial void LogRenewed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The TUF root metadata expires on {Expires:u}; restores fail after that. Run 'vela-registry renew-trust' where the root key is stored.")]
    private static partial void LogRootExpiry(ILogger logger, DateTimeOffset expires);

    [LoggerMessage(Level = LogLevel.Error, Message = "Registry maintenance failed and will be retried.")]
    private static partial void LogFailure(ILogger logger, Exception exception);
}
