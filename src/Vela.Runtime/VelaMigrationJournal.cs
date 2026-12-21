using System.Data.Common;
using System.Globalization;

namespace Vela.Runtime;

/// <summary>One transaction covers history inspection, schema changes and journal updates.</summary>
public static class VelaMigrationJournal
{
    /// <summary>Run pending scripts, or reverse the last applied script. The caller owns the connection.</summary>
    public static bool Run(DbConnection connection, string directory, bool revert, bool postgres = false, bool namedParameters = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var files = Directory.EnumerateFiles(directory, "*.sql", SearchOption.TopDirectoryOnly)
            .Select(path => Path.GetFileName(path))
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

                Execute(File.ReadAllText(Path.Combine(directory, Path.ChangeExtension(latest, "down.sql"))));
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
                Execute(File.ReadAllText(Path.Combine(directory, name)));
                var now = DateTime.UtcNow;
                Execute("INSERT INTO _vela_migrations (name, applied_at) VALUES ($1, $2)",
                    name, postgres ? now : now.ToString("O", CultureInfo.InvariantCulture));
                changed = true;
            }
        }

        transaction.Commit();
        return changed;

        int Execute(string sql, params object[] values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sql);
            command.CommandText = sql;
            command.Parameters.Clear();
            for (var i = 0; i < values.Length; i++)
            {
                var parameter = command.CreateParameter();
                if (namedParameters)
                {
                    parameter.ParameterName = "$" + (i + 1).ToString(CultureInfo.InvariantCulture);
                }

                parameter.Value = values[i];
                command.Parameters.Add(parameter);
            }

            return command.ExecuteNonQuery();
        }
    }
}
