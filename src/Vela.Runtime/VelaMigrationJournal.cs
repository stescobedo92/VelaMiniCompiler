using System.Data.Common;
using System.Globalization;

namespace Vela.Runtime;

/// <summary>One transaction covers history inspection, schema changes and journal updates.</summary>
public static class VelaMigrationJournal
{
    /// <summary>Run pending scripts, or reverse the last applied script. The caller owns the connection.</summary>
    public static bool Run(DbConnection connection, string directory, bool revert, bool postgres = false, bool namedParameters = false)
        => RunCore(connection, directory, revert, postgres, namedParameters, null, null, null);

    /// <summary>Snapshot scripts once. An operation ID can safely resume after a lost PostgreSQL commit acknowledgement.</summary>
    public static bool RecoverPostgres(Func<DbConnection> open, string directory, bool revert, string operation,
        Func<Exception, bool> transient)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(transient);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (operation.Length > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        var scripts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.sql", SearchOption.TopDirectoryOnly))
        {
            scripts.Add(Path.GetFileName(file), File.ReadAllText(file));
        }

        using var content = new MemoryStream();
        using (var writer = new BinaryWriter(content, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(revert);
            foreach (var (name, sql) in scripts)
            {
                writer.Write(name);
                writer.Write(sql);
            }
        }

        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content.GetBuffer().AsSpan(0, checked((int)content.Length))));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var connection = open();
                return RunCore(connection, directory, revert, true, false, scripts, operation, hash);
            }
            catch (Exception error) when (attempt < 2 && transient(error))
            {
                Thread.Sleep((100 << attempt) + Random.Shared.Next(100));
            }
        }
    }

    private static bool RunCore(DbConnection connection, string directory, bool revert, bool postgres, bool namedParameters,
        SortedDictionary<string, string>? scripts, string? operation, string? hash)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var names = scripts is null
            ? Directory.EnumerateFiles(directory, "*.sql", SearchOption.TopDirectoryOnly).Select(path => Path.GetFileName(path))
            : scripts.Keys.AsEnumerable();
        var files = names
            .Where(name => !name.EndsWith(".down.sql", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).ToArray();

        // SQLite starts an immediate write transaction. PostgreSQL needs a transaction-scoped lock
        // before the first CREATE, when a journal table may not yet exist.
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (postgres)
        {
            Execute("SELECT pg_catalog.pg_advisory_xact_lock(1447382081, 1)");
        }

        if (operation is not null)
        {
            Execute("CREATE TABLE IF NOT EXISTS _vela_operations (operation TEXT PRIMARY KEY, fingerprint TEXT NOT NULL, changed BOOLEAN NOT NULL)");
            command.CommandText = "SELECT fingerprint, changed FROM _vela_operations WHERE operation = $1";
            AddValue(operation);
            using var receipt = command.ExecuteReader();
            if (receipt.Read())
            {
                if (receipt.GetString(0) != hash)
                {
                    throw new VelaIoException("Migration operation ID reused for a different batch or direction.");
                }

                // No writes since the lock. Disposing the read transaction also releases it.
                return receipt.GetBoolean(1);
            }
        }

        var dateType = postgres ? "TIMESTAMPTZ" : "TEXT";
        Execute($"CREATE TABLE IF NOT EXISTS _vela_migrations (name TEXT PRIMARY KEY NOT NULL, applied_at {dateType} NOT NULL)");
        var applied = new HashSet<string>(StringComparer.Ordinal);
        command.CommandText = "SELECT name FROM _vela_migrations";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                applied.Add(reader.GetString(0));
            }
        }

        var changed = false;
        if (revert)
        {
            if (applied.Max(StringComparer.Ordinal) is { } latest)
            {
                if (!files.Contains(latest, StringComparer.Ordinal))
                {
                    throw new VelaIoException("The latest applied migration is missing from the migration directory.");
                }

                Execute(Read(Path.ChangeExtension(latest, "down.sql")));
                if (Execute("DELETE FROM _vela_migrations WHERE name = $1", latest) != 1)
                {
                    throw new VelaIoException("Migration history changed during rollback.");
                }

                changed = true;
            }
        }
        else
        {
            foreach (var name in files.Where(name => !applied.Contains(name)))
            {
                Execute(Read(name));
                var now = DateTime.UtcNow;
                Execute("INSERT INTO _vela_migrations (name, applied_at) VALUES ($1, $2)",
                    name, postgres ? now : now.ToString("O", CultureInfo.InvariantCulture));
                changed = true;
            }
        }

        if (operation is not null)
        {
            Execute("INSERT INTO _vela_operations (operation, fingerprint, changed) VALUES ($1, $2, $3)", operation, hash!, changed);
        }

        transaction.Commit();
        return changed;

        string Read(string file) => scripts is null ? File.ReadAllText(Path.Combine(directory, file))
            : scripts.TryGetValue(file, out var sql) ? sql : throw new VelaIoException($"Missing migration script '{file}'.");

        void AddValue(object value)
        {
            var parameter = command.CreateParameter();
            if (namedParameters)
            {
                parameter.ParameterName = "$" + (command.Parameters.Count + 1).ToString(CultureInfo.InvariantCulture);
            }

            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        int Execute(string sql, params object[] values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sql);
            command.CommandText = sql;
            command.Parameters.Clear();
            foreach (var value in values)
            {
                AddValue(value);
            }

            return command.ExecuteNonQuery();
        }
    }
}
