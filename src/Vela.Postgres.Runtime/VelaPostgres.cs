using System.Globalization;
using System.Text;
using Npgsql;
using Vela.Runtime;

namespace Vela.Postgres;

/// <summary>PostgreSQL database handle for Vela programs.</summary>
public sealed class VelaPostgresDatabase : IDisposable
{
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;

    /// <summary>Starts one transaction on this connection.</summary>
    public void Begin()
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException("Nested transactions are not supported.");
        }

        _transaction = GetOpenConnection().BeginTransaction();
    }

    /// <summary>Commits the active transaction.</summary>
    public void Commit() => Finish(commit: true);

    /// <summary>Rolls back the active transaction.</summary>
    public void Rollback() => Finish(commit: false);

    private void Finish(bool commit)
    {
        using var transaction = Interlocked.Exchange(ref _transaction, null)
            ?? throw new InvalidOperationException("No active transaction.");
        if (commit)
        {
            transaction.Commit();
        }
        else
        {
            transaction.Rollback();
        }
    }

    private VelaPostgresDatabase(NpgsqlConnection connection) => _connection = connection;

    /// <summary>Opens a PostgreSQL database using <paramref name="connectionString"/>.</summary>
    public static VelaPostgresDatabase Open(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        return new VelaPostgresDatabase(connection);
    }

    /// <summary>Executes non-query SQL and returns the number of rows affected.</summary>
    public int Execute(string sql)
    {
        var connection = GetOpenConnection();
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        using var command = connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    /// <summary>Executes a query and returns rows as a JSON array of objects.</summary>
    public string Query(string sql)
    {
        var connection = GetOpenConnection();
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        using var command = connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        return VelaDbJson.FormatRows(reader);
    }

    /// <summary>
    /// Executes non-query SQL with positional placeholders (<c>$1</c>, <c>$2</c>, …) bound from
    /// <paramref name="parameters"/>, in order. Bound values are never interpolated into the SQL text.
    /// </summary>
    public int ExecuteParams(string sql, IEnumerable<string> parameters) => ExecuteTyped(sql, parameters);

    /// <summary>
    /// Executes a query with positional placeholders (<c>$1</c>, <c>$2</c>, …) bound from
    /// <paramref name="parameters"/>, in order, and returns rows as a JSON array of objects.
    /// </summary>
    public string QueryParams(string sql, IEnumerable<string> parameters) =>
        ReadRows(sql, parameters, VelaDbJson.FormatRows);

    /// <summary>Maps a cursor inside the lifetime of its command and transaction.</summary>
    public T ReadRows<T>(string sql, IEnumerable<object> parameters, Func<System.Data.Common.DbDataReader, T> map)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(map);
        using var command = GetOpenConnection().CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        Bind(command, parameters);
        using var reader = command.ExecuteReader();
        return map(reader);
    }

    /// <summary>Executes a command with the original scalar parameter types.</summary>
    public int ExecuteTyped(string sql, IEnumerable<object> parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        using var command = GetOpenConnection().CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        Bind(command, parameters);
        return command.ExecuteNonQuery();
    }

    private static void Bind(NpgsqlCommand command, IEnumerable<object> parameters)
    {
        foreach (var value in parameters)
        {
            // Unnamed parameters bind positionally to $1, $2, … in order of addition.
            command.Parameters.Add(new NpgsqlParameter { Value = (object?)value ?? DBNull.Value });
        }
    }

    /// <summary>Applies <c>*.sql</c> files from <paramref name="migrationsDirectory"/> in sorted file-name order.</summary>
    public void Migrate(string migrationsDirectory)
    {
        var connection = GetOpenConnection();
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationsDirectory);
        if (_transaction is not null)
        {
            throw new InvalidOperationException("Apply migrations outside a transaction.");
        }

        VelaDbMigrations.Apply(connection, migrationsDirectory);
    }

    /// <summary>Reverts the latest applied migration using its paired .down.sql file.</summary>
    public bool Revert(string directory)
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException("Revert migrations outside a transaction.");
        }

        return VelaDbMigrations.Revert(GetOpenConnection(), directory);
    }

    /// <summary>Closes the database connection.</summary>
    public void Close()
    {
        using var connection = Interlocked.Exchange(ref _connection, null);
        Interlocked.Exchange(ref _transaction, null)?.Dispose();
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    private NpgsqlConnection GetOpenConnection() => _connection
        ?? throw new VelaIoException("PostgreSQL database is closed.");
}

/// <summary>Static helpers emitted by the Vela PostgreSQL core module.</summary>
public static class VelaPostgres
{
    /// <summary>Opens a PostgreSQL database.</summary>
    public static VelaPostgresDatabase Open(string connectionString) => VelaPostgresDatabase.Open(connectionString);

    /// <summary>Executes non-query SQL.</summary>
    public static int Execute(VelaPostgresDatabase database, string sql)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Execute(sql);
    }

    /// <summary>Executes a query and returns JSON rows.</summary>
    public static string Query(VelaPostgresDatabase database, string sql)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Query(sql);
    }

    /// <summary>Executes non-query SQL with <c>$1…$n</c> placeholders bound from <paramref name="parameters"/>.</summary>
    public static int ExecuteParams(VelaPostgresDatabase database, string sql, IEnumerable<string> parameters)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.ExecuteParams(sql, parameters);
    }

    /// <summary>Executes a query with <c>$1…$n</c> placeholders bound from <paramref name="parameters"/> and returns JSON rows.</summary>
    public static string QueryParams(VelaPostgresDatabase database, string sql, IEnumerable<string> parameters)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.QueryParams(sql, parameters);
    }

    /// <summary>Applies SQL migrations from a directory.</summary>
    public static void Migrate(VelaPostgresDatabase database, string migrationsDirectory)
    {
        ArgumentNullException.ThrowIfNull(database);
        database.Migrate(migrationsDirectory);
    }

    /// <summary>Closes the database.</summary>
    public static void Close(VelaPostgresDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        database.Close();
    }
}

internal static class VelaDbMigrations
{
    internal const string TableName = "_vela_migrations";

    internal static IReadOnlyList<string> ListMigrationFiles(string migrationsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationsDirectory);
        if (!Directory.Exists(migrationsDirectory))
        {
            throw new DirectoryNotFoundException($"Migration directory not found: {migrationsDirectory}");
        }

        return Directory.GetFiles(migrationsDirectory, "*.sql", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(static name => name is not null)
            .Cast<string>()
            .Where(static name => !name.EndsWith(".down.sql", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
    }

    internal static bool Revert(NpgsqlConnection connection, string directory)
    {
        var files = ListMigrationFiles(directory);
        EnsureTable(connection);
        var latest = LoadApplied(connection).Max(StringComparer.Ordinal);
        if (latest is null)
        {
            return false;
        }

        if (!files.Contains(latest, StringComparer.Ordinal))
        {
            throw new VelaIoException("The latest applied migration is missing from the migration directory.");
        }

        var sql = File.ReadAllText(Path.Combine(directory, Path.ChangeExtension(latest, "down.sql")));
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
        command.CommandText = $"DELETE FROM {TableName} WHERE name = @name;";
        command.Parameters.AddWithValue("name", latest);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new VelaIoException("Migration history changed during rollback.");
        }

        transaction.Commit();
        return true;
    }

    internal static void Apply(NpgsqlConnection connection, string migrationsDirectory)
    {
        EnsureTable(connection);
        var applied = LoadApplied(connection);
        foreach (var fileName in ListMigrationFiles(migrationsDirectory))
        {
            if (applied.Contains(fileName))
            {
                continue;
            }

            var sql = File.ReadAllText(Path.Combine(migrationsDirectory, fileName));
            using var transaction = connection.BeginTransaction();
            try
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = sql;
                    command.ExecuteNonQuery();
                }

                using (var record = connection.CreateCommand())
                {
                    record.Transaction = transaction;
                    record.CommandText =
                        $"INSERT INTO {TableName} (name, applied_at) VALUES (@name, @applied_at);";
                    record.Parameters.AddWithValue("name", fileName);
                    record.Parameters.AddWithValue("applied_at", DateTimeOffset.UtcNow);
                    record.ExecuteNonQuery();
                }

                transaction.Commit();
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
    }

    private static void EnsureTable(NpgsqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
             CREATE TABLE IF NOT EXISTS {TableName} (
                 name TEXT PRIMARY KEY NOT NULL,
                 applied_at TIMESTAMPTZ NOT NULL
             );
             """;
        command.ExecuteNonQuery();
    }

    private static HashSet<string> LoadApplied(NpgsqlConnection connection)
    {
        var applied = new HashSet<string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM {TableName};";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            applied.Add(reader.GetString(0));
        }

        return applied;
    }
}

internal static class VelaDbJson
{
    internal static string FormatRows(System.Data.Common.DbDataReader reader)
    {
        var columns = Enumerable.Range(0, reader.FieldCount)
            .Select(reader.GetName)
            .ToArray();

        var builder = new StringBuilder();
        builder.Append('[');
        var firstRow = true;
        while (reader.Read())
        {
            if (!firstRow)
            {
                builder.Append(',');
            }

            firstRow = false;
            builder.Append('{');
            for (var index = 0; index < columns.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(',');
                }

                builder.Append('"');
                builder.Append(EscapeJsonString(columns[index]));
                builder.Append("\":");
                builder.Append(FormatValue(reader.IsDBNull(index) ? null : reader.GetValue(index)));
            }

            builder.Append('}');
        }

        builder.Append(']');
        return builder.ToString();
    }

    private static string FormatValue(object? value) => value switch
    {
        null => "null",
        bool boolean => boolean ? "true" : "false",
        byte or sbyte or short or ushort or int or uint or long or ulong =>
            Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        float or double =>
            Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        byte[] bytes => $"\"{Convert.ToBase64String(bytes)}\"",
        string text => $"\"{EscapeJsonString(text)}\"",
        DateTime dateTime => $"\"{dateTime.ToUniversalTime():O}\"",
        DateTimeOffset dateTimeOffset => $"\"{dateTimeOffset.ToUniversalTime():O}\"",
        Guid guid => $"\"{guid}\"",
        _ => $"\"{EscapeJsonString(value.ToString() ?? string.Empty)}\""
    };

    private static string EscapeJsonString(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (char.IsControl(ch))
                    {
                        builder.Append("\\u");
                        builder.Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.ToString();
    }
}
