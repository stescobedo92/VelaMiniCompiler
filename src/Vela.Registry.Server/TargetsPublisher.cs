using Microsoft.Data.Sqlite;

namespace Vela.Registry.Server;

/// <summary>
/// Signs targets metadata. The transaction that changes a version also stores the signature of the list that contains the
/// change, so a published version and its signature become visible together, also when several processes write.
/// </summary>
/// <remarks>
/// Building and signing the list takes longer the more versions there are, so it happens before the transaction, from a
/// snapshot. The transaction starts by checking that the list is still the one the new one was made from.
/// </remarks>
internal sealed class TargetsPublisher(RegistryDatabase database, RegistryTrust trust, RegistrySettings settings, TimeProvider clock) : IDisposable
{
    /// <summary>Selects what <see cref="ReadTarget"/> reads; the caller adds a condition or the order.</summary>
    public const string SelectTargets =
        "SELECT p.name, v.version, v.size, v.sha256, v.listed FROM versions v JOIN packages p ON p.id = v.package_id";

    private static readonly DateTimeOffset VersionEpoch = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly Lock _loading = new();
    private TargetsDocument? _current;
    private TargetsDocument? _next;

    /// <summary>
    /// Clients refuse a version lower than one they have seen. Counting seconds keeps versions increasing even after the
    /// database is restored from an older backup, and fits in the 32-bit version clients read until 2088.
    /// </summary>
    public static int VersionAt(DateTimeOffset now) => checked((int)(now - VersionEpoch).TotalSeconds);

    public static SignedTarget ReadTarget(SqliteDataReader row) =>
        new(row.GetString(0), row.GetString(1), row.GetInt64(2), row.GetString(3), row.GetBoolean(4));

    /// <summary>Returns the current document. It is built from the rows only when another process signed it.</summary>
    public TargetsDocument Current()
    {
        if (Find(database.Read(StoredSignature)) is { } known)
        {
            return known;
        }

        lock (_loading)
        {
            return database.Read(Load);
        }
    }

    /// <summary>Changes published versions and signs the new list in one transaction.</summary>
    /// <param name="plan">Reads from a snapshot what will change, and refuses what is not allowed before the work of signing.</param>
    /// <param name="apply">
    /// Makes the change. The versions are still those that <paramref name="plan"/> read, but everything else may have changed,
    /// so it repeats the checks.
    /// </param>
    public async Task<T> ChangeAsync<T>(
        Func<RegistrySession, IReadOnlyCollection<TargetChange>> plan, Func<RegistrySession, T> apply, CancellationToken cancellationToken, bool renew = false)
    {
        await _changes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var (changes, basis) = database.Read(session => (plan(session), Load(session)));
                var next = changes.Count == 0 && !renew ? basis : Sign(basis, changes);

                // A request can ask for the new list between the commit and the end of this method.
                Volatile.Write(ref _next, next);
                var (done, result) = await database.WriteAsync(session =>
                {
                    if (StoredSignature(session) != basis.Signature)
                    {
                        return (false, default(T)!);
                    }

                    var value = apply(session);
                    if (next != basis)
                    {
                        Store(session, next);
                    }

                    return (true, value);
                }, cancellationToken).ConfigureAwait(false);
                if (done)
                {
                    Volatile.Write(ref _current, next);
                    return result;
                }

                // An administration command signed in the meantime. Start again from its list.
            }
        }
        finally
        {
            _changes.Release();
        }
    }

    /// <summary>
    /// Signs again, whatever is stored. A server does it when it starts: its data may come from a backup or a disk snapshot,
    /// and clients that saw a later version would refuse the restored document until the next publication.
    /// </summary>
    public Task RenewAsync(CancellationToken cancellationToken) =>
        ChangeAsync(static _ => [], static _ => true, cancellationToken, renew: true);

    /// <summary>Signs again when there is no document, the key changed or less than half of the lifetime is left.</summary>
    public async Task<bool> RenewIfNeededAsync(CancellationToken cancellationToken)
    {
        var renewAt = clock.GetUtcNow() + (settings.TargetsLifetime / 2);
        if (database.Read(session => session.Exists(
            "SELECT 1 FROM tuf_targets WHERE expires_at > $renew AND key_id = $key", ("$renew", renewAt), ("$key", trust.TargetsKey.Id))))
        {
            return false;
        }

        await RenewAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public void Dispose() => _changes.Dispose();

    private static string StoredSignature(RegistrySession session) =>
        session.First("SELECT signature FROM tuf_targets", static row => row.GetString(0)) ?? string.Empty;

    private static void Store(RegistrySession session, TargetsDocument document) => session.Execute(
        """
        INSERT INTO tuf_targets(id, version, expires_at, key_id, signature) VALUES(1, $version, $expires, $key, $signature)
        ON CONFLICT(id) DO UPDATE SET version = $version, expires_at = $expires, key_id = $key, signature = $signature
        """,
        ("$version", document.Version), ("$expires", document.Expires), ("$key", document.KeyId), ("$signature", document.Signature));

    private TargetsDocument? Find(string signature)
    {
        var current = Volatile.Read(ref _current);
        if (current is null || current.Signature != signature)
        {
            current = Volatile.Read(ref _next);
        }

        return current?.Signature == signature ? current : null;
    }

    /// <summary>Returns the document of the snapshot that <paramref name="session"/> reads.</summary>
    private TargetsDocument Load(RegistrySession session)
    {
        var stored = session.First(
            "SELECT version, expires_at, key_id, signature FROM tuf_targets",
            static row => (Version: row.GetInt32(0), Expires: row.Time(1), KeyId: row.GetString(2), Signature: row.GetString(3)));
        if (stored.Signature is null)
        {
            return TargetsDocument.Restore([], 0, default, string.Empty, string.Empty);
        }

        if (Find(stored.Signature) is { } known)
        {
            return known;
        }

        var targets = session.All(SelectTargets + " ORDER BY p.name || '/' || v.version || '/'", ReadTarget);
        var document = TargetsDocument.Restore(targets, stored.Version, stored.Expires, stored.KeyId, stored.Signature);
        Volatile.Write(ref _current, document);
        return document;
    }

    private TargetsDocument Sign(TargetsDocument basis, IReadOnlyCollection<TargetChange> changes)
    {
        var added = changes.Where(static change => change.Kind == TargetChangeKind.Add).Sum(static change => (long)TargetsDocument.MaxLength(change.Target));
        if (added != 0 && basis.Content.Length + added > settings.MaxSignedListBytes)
        {
            // Clients stop reading a list that is too long, and then no package of the registry can be restored.
            throw PublishQuota.Full($"its signed list of versions reached {PublishQuota.Size(settings.MaxSignedListBytes)}");
        }

        var now = clock.GetUtcNow();
        return basis.With(changes, Math.Max(checked(basis.Version + 1), VersionAt(now)), now + settings.TargetsLifetime, trust.TargetsKey);
    }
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
                    session.Execute("DELETE FROM reports WHERE created_at < $old", ("$old", now - PackageManager.ReportLifetime));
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
