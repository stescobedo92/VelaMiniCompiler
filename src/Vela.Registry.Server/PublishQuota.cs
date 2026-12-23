using System.Globalization;

namespace Vela.Registry.Server;

/// <summary>What one account may publish in a day (UTC) and keep in total.</summary>
internal sealed record PublishLimits(long VersionsPerDay, long NewPackagesPerDay, long BytesPerDay, long TotalBytes);

/// <summary>What one account published today and keeps in total.</summary>
internal readonly record struct PublishUsage(long Versions, long NewPackages, long Bytes, long TotalBytes);

/// <summary>
/// Limits how much an account publishes, and how much the registry keeps. The checks and the counters belong to the
/// transaction that publishes, so parallel uploads cannot pass a limit together.
/// </summary>
internal sealed class PublishQuota(RegistrySettings settings, TimeProvider clock)
{
    /// <summary>The row of <c>usage</c> that counts what every account keeps.</summary>
    private const long EveryAccount = 0;

    /// <summary>Refuses a version that does not fit in the limits of the account.</summary>
    /// <param name="session">The transaction that publishes.</param>
    /// <param name="account">The account that publishes.</param>
    /// <param name="bytes">What the version adds to the storage.</param>
    /// <param name="newPackage">Whether it also creates a package.</param>
    public void EnsureAccountAllows(RegistrySession session, long account, long bytes, bool newPackage)
    {
        var (limits, used) = (Limits(session, account), Usage(session, account));
        if (used.Versions >= limits.VersionsPerDay)
        {
            throw Daily($"This account published {used.Versions} versions today and may publish {limits.VersionsPerDay}.");
        }

        if (newPackage && used.NewPackages >= limits.NewPackagesPerDay)
        {
            throw Daily($"This account created {used.NewPackages} packages today and may create {limits.NewPackagesPerDay}. New versions of existing packages are still accepted.");
        }

        if (used.Bytes + bytes > limits.BytesPerDay)
        {
            throw Daily($"This version needs {Size(bytes)}, and this account published {Size(used.Bytes)} of its {Size(limits.BytesPerDay)} for today.");
        }

        if (used.TotalBytes + bytes > limits.TotalBytes)
        {
            throw RegistryProblem.Forbidden(
                "storage_quota_exceeded",
                $"This version needs {Size(bytes)}, and this account keeps {Size(used.TotalBytes)} of its {Size(limits.TotalBytes)}. This limit does not reset: ask an administrator of the registry to raise it.");
        }
    }

    /// <summary>Refuses a version, whoever publishes it, when the registry is full.</summary>
    public void EnsureSpace(RegistrySession session, long bytes)
    {
        if (Usage(session, EveryAccount).TotalBytes + bytes > settings.MaxTotalBytes)
        {
            throw Full($"its packages reached {Size(settings.MaxTotalBytes)}");
        }
    }

    /// <summary>Counts a published version.</summary>
    /// <param name="session">The transaction that publishes.</param>
    /// <param name="account">The account that publishes.</param>
    /// <param name="bytes">What the version adds to the storage.</param>
    /// <param name="newPackage">Whether it also creates a package.</param>
    /// <param name="daily">Whether it counts for today; an import by the operator does not.</param>
    public void Charge(RegistrySession session, long account, long bytes, bool newPackage, bool daily)
    {
        foreach (var row in (ReadOnlySpan<long>)[account, EveryAccount])
        {
            session.Execute(
                """
                INSERT INTO usage(user_id, day, versions, packages, bytes, total_bytes) VALUES($user, $day, $versions, $packages, $today, $bytes)
                ON CONFLICT DO UPDATE SET day = $day, total_bytes = total_bytes + $bytes,
                    versions = iif(day = $day, versions, 0) + $versions,
                    packages = iif(day = $day, packages, 0) + $packages,
                    bytes = iif(day = $day, bytes, 0) + $today
                """,
                ("$user", row), ("$day", Today()), ("$versions", daily ? 1L : 0L), ("$packages", daily && newPackage ? 1L : 0L), ("$today", daily ? bytes : 0L),
                ("$bytes", bytes));
        }
    }

    /// <summary>Gives back the storage of a removed version. What was published today stays counted.</summary>
    public static void Release(RegistrySession session, long account, long bytes) => session.Execute(
        "UPDATE usage SET total_bytes = max(0, total_bytes - $bytes) WHERE user_id IN ($user, $every)",
        ("$bytes", bytes), ("$user", account), ("$every", EveryAccount));

    public PublishLimits Limits(RegistrySession session, long account)
    {
        var own = session.First(
            "SELECT versions_per_day, packages_per_day, bytes_per_day, total_bytes FROM account_limits WHERE user_id = $user",
            static row => (Versions: Optional(row, 0), Packages: Optional(row, 1), Bytes: Optional(row, 2), Total: Optional(row, 3)), ("$user", account));
        return new PublishLimits(
            own.Versions ?? settings.MaxVersionsPerDay, own.Packages ?? settings.MaxNewPackagesPerDay, own.Bytes ?? settings.MaxBytesPerDay,
            own.Total ?? settings.MaxAccountBytes);

        static long? Optional(Microsoft.Data.Sqlite.SqliteDataReader row, int ordinal) => row.IsDBNull(ordinal) ? null : row.GetInt64(ordinal);
    }

    public PublishUsage Usage(RegistrySession session, long account)
    {
        var (day, used) = session.First(
            "SELECT day, versions, packages, bytes, total_bytes FROM usage WHERE user_id = $user",
            static row => (row.GetInt64(0), new PublishUsage(row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4))), ("$user", account));
        return day == Today() ? used : new PublishUsage(0, 0, 0, used.TotalBytes);
    }

    public static RegistryProblem Full(string reason) => new(
        StatusCodes.Status507InsufficientStorage, "registry_full",
        $"The registry does not accept more versions: {reason}. Its operator has to remove versions or raise the limit.");

    /// <summary>Writes a number of bytes as people read it.</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.#} GiB"),
        >= 1L << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 20):0.#} MiB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024d:0.#} KiB")
    };

    private long Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).DayNumber;

    private RegistryProblem Daily(string reason)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var wait = now.Date.AddDays(1) - now;
        return new RegistryProblem(
            StatusCodes.Status429TooManyRequests, "daily_quota_exceeded",
            $"{reason} The count starts again at 00:00 UTC, in {(int)wait.TotalHours} h {wait.Minutes} min. An administrator of the registry can raise the limit.")
        {
            RetryAfter = wait
        };
    }
}
