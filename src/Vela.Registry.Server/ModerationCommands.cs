using System.Globalization;

namespace Vela.Registry.Server;

/// <summary>The commands that limit an account and remove what should not have been published.</summary>
internal static class ModerationCommands
{
    public const string Usage =
        """
        vela-registry set-limits HANDLE [--versions-per-day N] [--new-packages-per-day N] [--bytes-per-day N] [--total-bytes N] [--defaults]
                                                           show or change what one account may publish
        vela-registry remove-version NAME VERSION [--reason TEXT] [--yes]
                                                           remove a published version; without --yes it only shows what it would do
        vela-registry remove-package NAME [--reason TEXT] [--yes]
                                                           remove every version of a package and block its name
        vela-registry disable-account HANDLE [--reason TEXT] [--yes]
                                                           close an account for good and remove every version that it published
        vela-registry audit                                list what the commands above changed
        """;

    private static readonly (string Option, string Column)[] LimitOptions =
    [
        ("--versions-per-day", "versions_per_day"), ("--new-packages-per-day", "packages_per_day"), ("--bytes-per-day", "bytes_per_day"), ("--total-bytes", "total_bytes")
    ];

    /// <summary>Runs one of the commands of <see cref="Usage"/>.</summary>
    /// <returns><see langword="false"/> when the arguments do not have its form.</returns>
    public static async Task<bool> RunAsync(IServiceProvider services, string command, IReadOnlyList<string> args, TextWriter output)
    {
        var names = args.TakeWhile(static argument => !argument.StartsWith("--", StringComparison.Ordinal)).ToArray();
        var options = args.Skip(names.Length).ToArray();
        if (command == "set-limits")
        {
            return names.Length == 1 && await SetLimitsAsync(services, names[0], options, output).ConfigureAwait(false);
        }

        if (command == "audit")
        {
            return args.Count == 0 && await AuditAsync(services, output).ConfigureAwait(false);
        }

        if (names.Length != (command == "remove-version" ? 2 : 1) || !ReadConfirmation(options, out var reason, out var confirmed))
        {
            return false;
        }

        var remover = services.GetRequiredService<PackageRemover>();
        var removal = await (command switch
        {
            "remove-version" => remover.RemoveVersionAsync(names[0], names[1], reason, confirmed),
            "remove-package" => remover.RemovePackageAsync(names[0], reason, confirmed),
            _ => remover.DisableAccountAsync(names[0], reason, confirmed)
        }).ConfigureAwait(false);
        await DescribeAsync(removal, command, confirmed, output).ConfigureAwait(false);
        return true;
    }

    private static async Task DescribeAsync(Removal removal, string command, bool confirmed, TextWriter output)
    {
        await output.WriteLineAsync($"{command} {removal.Subject}{(confirmed ? string.Empty : " (nothing is changed yet)")}").ConfigureAwait(false);
        foreach (var version in removal.Versions)
        {
            await output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"  removes {version.Target.Name} {version.Target.Version}, {PublishQuota.Size(version.StoredBytes)}, published by '{version.Publisher}' on {version.PublishedAt:yyyy-MM-dd}, sha256 {version.Target.Sha256}")).ConfigureAwait(false);
        }

        foreach (var (_, name) in removal.Blocked)
        {
            await output.WriteLineAsync($"  blocks the name '{name}'").ConfigureAwait(false);
        }

        foreach (var note in removal.Notes)
        {
            await output.WriteLineAsync("  " + note).ConfigureAwait(false);
        }

        var total = string.Create(CultureInfo.InvariantCulture, $"{removal.Versions.Count} versions, {PublishQuota.Size(removal.Versions.Sum(static version => version.StoredBytes))}");
        await output.WriteLineAsync(confirmed
            ? $"Done: {total}. The list was signed again and the removed numbers cannot be published again. Projects that restored a removed version keep their copy, so tell their authors. Backups made before today still contain it."
            : $"{total}. Run the command again with --yes to do it. Only an import of the same archives undoes it.").ConfigureAwait(false);
    }

    private static async Task<bool> SetLimitsAsync(IServiceProvider services, string handle, string[] options, TextWriter output)
    {
        var changes = new List<(string Column, long? Value)>();
        for (var index = 0; index < options.Length; index++)
        {
            if (options[index] == "--defaults")
            {
                changes.AddRange(LimitOptions.Select(static limit => (limit.Column, (long?)null)));
                continue;
            }

            var column = Array.Find(LimitOptions, limit => limit.Option == options[index]).Column;
            if (column is null || ++index == options.Length
                || !long.TryParse(options[index], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > long.MaxValue / 2)
            {
                return false;
            }

            changes.Add((column, value));
        }

        var (database, quota, now) = (services.GetRequiredService<RegistryDatabase>(), services.GetRequiredService<PublishQuota>(), services.GetRequiredService<TimeProvider>().GetUtcNow());
        handle = handle.Trim().ToLowerInvariant();
        var (limits, used) = await database.WriteAsync(session =>
        {
            var account = session.Number("SELECT id FROM users WHERE handle = $handle", ("$handle", handle)) is var found and > 0
                ? found
                : throw RegistryProblem.NotFound($"There is no account '{handle}'.");
            foreach (var (column, value) in changes)
            {
                // The column is one of the four names above.
                session.Execute($"INSERT INTO account_limits(user_id, {column}) VALUES($user, $value) ON CONFLICT DO UPDATE SET {column} = $value", ("$user", account), ("$value", value));
            }

            var limits = quota.Limits(session, account);
            if (changes.Count != 0)
            {
                PackageRemover.Record(
                    session, now, "set-limits", handle,
                    string.Create(CultureInfo.InvariantCulture, $"{limits.VersionsPerDay} versions, {limits.NewPackagesPerDay} new packages and {limits.BytesPerDay} bytes a day; {limits.TotalBytes} bytes in total"));
            }

            return (limits, quota.Usage(session, account));
        }).ConfigureAwait(false);
        await output.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"""
            Limits of '{handle}' (days start at 00:00 UTC):
              versions a day      {limits.VersionsPerDay} ({used.Versions} used today)
              new packages a day  {limits.NewPackagesPerDay} ({used.NewPackages} used today)
              bytes a day         {limits.BytesPerDay} = {PublishQuota.Size(limits.BytesPerDay)} ({PublishQuota.Size(used.Bytes)} used today)
              bytes in total      {limits.TotalBytes} = {PublishQuota.Size(limits.TotalBytes)} ({PublishQuota.Size(used.TotalBytes)} used)
            """)).ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> AuditAsync(IServiceProvider services, TextWriter output)
    {
        foreach (var entry in services.GetRequiredService<PackageRemover>().Audit())
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{entry.At:u}  {entry.Action}  {entry.Subject}  {entry.Detail}")).ConfigureAwait(false);
        }

        return true;
    }

    private static bool ReadConfirmation(string[] options, out string? reason, out bool confirmed)
    {
        (reason, confirmed) = (null, false);
        for (var index = 0; index < options.Length; index++)
        {
            if (options[index] == "--yes")
            {
                confirmed = true;
            }
            else if (options[index] == "--reason" && ++index < options.Length)
            {
                reason = options[index];
            }
            else
            {
                return false;
            }
        }

        return true;
    }
}
