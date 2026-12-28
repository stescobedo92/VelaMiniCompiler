using System.Globalization;
using System.Text;
using Npgsql;
using Vela.Runtime;

namespace Vela.Postgres;

/// <summary>PostgreSQL database handle for Vela programs.</summary>
public sealed class VelaPostgresDatabase : IDisposable, IVelaSqlDatabase
{
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;

    private VelaPostgresDatabase(NpgsqlConnection connection) => _connection = connection;

    /// <summary>
    /// Opens a PostgreSQL database using <paramref name="connectionString"/>. Without <c>SSL Mode</c>, a server on another
    /// computer needs TLS and a valid certificate.
    /// </summary>
    public static VelaPostgresDatabase Open(string connectionString, string? sourceLocation = null)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
            return new VelaPostgresDatabase(OpenConnection(connectionString));
        }
        catch (Exception error) when (VelaDatabaseFailure.Translate(error, sourceLocation, Classify, VelaDatabaseException.Unavailable) is { } failure)
        {
            throw failure;
        }
    }

    internal static NpgsqlConnection OpenConnection(string connectionString)
    {
        var connection = new NpgsqlConnection(VelaPostgresTls.Apply(connectionString, out var isDefault));
        try
        {
            connection.Open();
            return connection;
        }
        catch (Exception error)
        {
            connection.Dispose();
            if (isDefault && VelaPostgresTls.Explain(error) is { } failure)
            {
                throw failure;
            }

            throw;
        }
    }

    /// <summary>Starts one transaction on this connection.</summary>
    public void Begin(string? sourceLocation = null)
    {
        try
        {
            _transaction = _transaction is null ? GetOpenConnection().BeginTransaction() : throw VelaDatabaseFailure.Nested();
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Commits the active transaction.</summary>
    public void Commit(string? sourceLocation = null) => Finish(commit: true, sourceLocation);

    /// <summary>Rolls back the active transaction.</summary>
    public void Rollback(string? sourceLocation = null) => Finish(commit: false, sourceLocation);

    private void Finish(bool commit, string? sourceLocation)
    {
        try
        {
            using var transaction = Interlocked.Exchange(ref _transaction, null) ?? throw VelaDatabaseFailure.NoTransaction();
            if (commit)
            {
                transaction.Commit();
            }
            else
            {
                transaction.Rollback();
            }
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Executes non-query SQL and returns the number of rows affected.</summary>
    public int Execute(string sql, string? sourceLocation = null) => ExecuteTyped(sql, [], sourceLocation);

    /// <summary>Executes a query and returns rows as a JSON array of objects.</summary>
    public string Query(string sql, string? sourceLocation = null) => ReadRows(sql, [], VelaDbJson.FormatRows, sourceLocation);

    /// <summary>
    /// Executes non-query SQL with positional placeholders (<c>$1</c>, <c>$2</c>, …) bound from
    /// <paramref name="parameters"/>, in order. Bound values are never interpolated into the SQL text.
    /// </summary>
    public int ExecuteParams(string sql, IEnumerable<string> parameters, string? sourceLocation = null) => ExecuteTyped(sql, parameters, sourceLocation);

    /// <summary>
    /// Executes a query with positional placeholders (<c>$1</c>, <c>$2</c>, …) bound from
    /// <paramref name="parameters"/>, in order, and returns rows as a JSON array of objects.
    /// </summary>
    public string QueryParams(string sql, IEnumerable<string> parameters, string? sourceLocation = null) =>
        ReadRows(sql, parameters, VelaDbJson.FormatRows, sourceLocation);

    /// <summary>Executes a command with the original scalar parameter types.</summary>
    public int ExecuteTyped(string sql, IEnumerable<object> parameters, string? sourceLocation = null)
    {
        try
        {
            using var command = CreateCommand(sql, parameters);
            return command.ExecuteNonQuery();
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Maps a cursor inside the lifetime of its command and transaction.</summary>
    public T ReadRows<T>(string sql, IEnumerable<object> parameters, Func<System.Data.Common.DbDataReader, T> map, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        try
        {
            using var command = CreateCommand(sql, parameters);
            using var reader = command.ExecuteReader();
            return map(reader);
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Read rows asynchronously with the provider token and a scoped cursor.</summary>
    public async Task<T> ReadRowsAsync<T>(string sql, IEnumerable<object> parameters,
        Func<System.Data.Common.DbDataReader, CancellationToken, Task<T>> map, CancellationToken cancellation, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            await using var command = CreateCommand(sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            return await map(reader, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Use the provider's parameterized asynchronous command API.</summary>
    public async Task<int> ExecuteTypedAsync(string sql, IEnumerable<object> parameters, CancellationToken cancellation, string? sourceLocation = null)
    {
        try
        {
            cancellation.ThrowIfCancellationRequested();
            await using var command = CreateCommand(sql, parameters);
            return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    VelaSchemaSession IVelaSqlDatabase.Schema => new(GetOpenConnection(), _transaction, VelaCatalog.Postgres);

    /// <inheritdoc />
    public VelaRuntimeException? Translate(Exception exception, string? sourceLocation) => VelaDatabaseFailure.Translate(exception, sourceLocation, Classify);

    /// <summary>Reads a SQLSTATE: https://www.postgresql.org/docs/current/errcodes-appendix.html.</summary>
    internal static (string Kind, string Code) Classify(System.Data.Common.DbException error)
    {
        if (error is not PostgresException { SqlState: var state })
        {
            // The server did not answer. A connection that already runs a command is a mistake of the program.
            return (error is NpgsqlOperationInProgressException ? VelaDatabaseException.Other : VelaDatabaseException.Unavailable, "");
        }

        var kind = state switch
        {
            PostgresErrorCodes.UniqueViolation => VelaDatabaseException.Unique,
            PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation => VelaDatabaseException.ForeignKey,
            PostgresErrorCodes.NotNullViolation => VelaDatabaseException.NotNull,
            PostgresErrorCodes.CheckViolation => VelaDatabaseException.Check,
            PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
                or PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.ObjectInUse => VelaDatabaseException.Busy,
            PostgresErrorCodes.InsufficientPrivilege => VelaDatabaseException.Other,
            PostgresErrorCodes.TooManyConnections or PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown
                or PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.DatabaseDropped => VelaDatabaseException.Unavailable,
            // A connection, a user, or a database that the server does not accept, and a statement that it does not understand.
            _ when state.StartsWith("08", StringComparison.Ordinal) || state.StartsWith("28", StringComparison.Ordinal)
                || state.StartsWith("3D", StringComparison.Ordinal) => VelaDatabaseException.Unavailable,
            _ when state.StartsWith("42", StringComparison.Ordinal) => VelaDatabaseException.Syntax,
            _ => VelaDatabaseException.Other
        };
        return (kind, state);
    }

    private NpgsqlCommand CreateCommand(string sql, IEnumerable<object> parameters)
    {
        var connection = GetOpenConnection();
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        var command = connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        foreach (var value in parameters)
        {
            // Unnamed parameters bind positionally to $1, $2, … in order of addition.
            command.Parameters.Add(new NpgsqlParameter { Value = (object?)value ?? DBNull.Value });
        }

        return command;
    }

    /// <summary>Applies <c>*.sql</c> files from <paramref name="migrationsDirectory"/> in sorted file-name order.</summary>
    public void Migrate(string migrationsDirectory, string? sourceLocation = null) => RunMigrations(migrationsDirectory, revert: false, sourceLocation);

    /// <summary>Reverts the latest applied migration using its paired .down.sql file.</summary>
    public bool Revert(string directory, string? sourceLocation = null) => RunMigrations(directory, revert: true, sourceLocation);

    private bool RunMigrations(string directory, bool revert, string? sourceLocation)
    {
        try
        {
            var connection = GetOpenConnection();
            return _transaction is null
                ? VelaMigrationJournal.Run(connection, directory, revert, postgres: true)
                : throw VelaDatabaseFailure.MigrationInTransaction();
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Closes the database connection.</summary>
    public void Close(string? sourceLocation = null)
    {
        try
        {
            using var connection = Interlocked.Exchange(ref _connection, null);
            Interlocked.Exchange(ref _transaction, null)?.Dispose();
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    private NpgsqlConnection GetOpenConnection() => _connection ?? throw VelaDatabaseFailure.Closed("PostgreSQL");
}

/// <summary>Static helpers emitted by the Vela PostgreSQL core module.</summary>
public static class VelaPostgres
{
    /// <summary>Resume one durable operation on a writable server, using a fresh connection on transient failures.</summary>
    public static bool Recover(string connectionString, string directory, string operation, bool revert, string? sourceLocation = null)
    {
        try
        {
            var options = new NpgsqlConnectionStringBuilder(connectionString);
            if (options.Host?.Contains(',', StringComparison.Ordinal) == true)
            {
                options.TargetSessionAttributes = "read-write";
            }

            var target = options.ConnectionString;
            return VelaMigrationJournal.RecoverPostgres(() => VelaPostgresDatabase.OpenConnection(target), directory, revert, operation,
                static error => error is NpgsqlException { IsTransient: true } or TimeoutException);
        }
        catch (Exception error) when (VelaDatabaseFailure.Translate(error, sourceLocation, VelaPostgresDatabase.Classify) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Opens a PostgreSQL database.</summary>
    public static VelaPostgresDatabase Open(string connectionString, string? sourceLocation = null) => VelaPostgresDatabase.Open(connectionString, sourceLocation);

    /// <summary>Executes non-query SQL.</summary>
    public static int Execute(VelaPostgresDatabase database, string sql, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Execute(sql, sourceLocation);
    }

    /// <summary>Executes a query and returns JSON rows.</summary>
    public static string Query(VelaPostgresDatabase database, string sql, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Query(sql, sourceLocation);
    }

    /// <summary>Executes non-query SQL with <c>$1…$n</c> placeholders bound from <paramref name="parameters"/>.</summary>
    public static int ExecuteParams(VelaPostgresDatabase database, string sql, IEnumerable<string> parameters, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.ExecuteParams(sql, parameters, sourceLocation);
    }

    /// <summary>Executes a query with <c>$1…$n</c> placeholders bound from <paramref name="parameters"/> and returns JSON rows.</summary>
    public static string QueryParams(VelaPostgresDatabase database, string sql, IEnumerable<string> parameters, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.QueryParams(sql, parameters, sourceLocation);
    }

    /// <summary>Applies SQL migrations from a directory.</summary>
    public static void Migrate(VelaPostgresDatabase database, string migrationsDirectory, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        database.Migrate(migrationsDirectory, sourceLocation);
    }

    /// <summary>Closes the database.</summary>
    public static void Close(VelaPostgresDatabase database, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        database.Close(sourceLocation);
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
