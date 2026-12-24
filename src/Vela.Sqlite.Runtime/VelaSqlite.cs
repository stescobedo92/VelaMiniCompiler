using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Vela.Runtime;

namespace Vela.Sqlite;

/// <summary>SQLite database handle for Vela programs.</summary>
public sealed class VelaSqliteDatabase : IDisposable, IVelaSqlDatabase
{
    private SqliteConnection? _connection;
    private SqliteTransaction? _transaction;

    private VelaSqliteDatabase(SqliteConnection connection) => _connection = connection;

    /// <summary>Opens a SQLite database at <paramref name="path"/> (file path, <c>:memory:</c> or connection string).</summary>
    public static VelaSqliteDatabase Open(string path, string? sourceLocation = null)
    {
        SqliteConnection? connection = null;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var settings = IsConnectionString(path) ? new SqliteConnectionStringBuilder(path) : new SqliteConnectionStringBuilder { DataSource = path };
            if (!settings.ShouldSerialize("Pooling"))
            {
                // A pool keeps the file open after the program closes the database, and Windows then does not let anybody delete it.
                settings.Pooling = false;
            }

            connection = new SqliteConnection(settings.ConnectionString);
            connection.Open();
            return new VelaSqliteDatabase(connection);
        }
        catch (Exception error) when (VelaDatabaseFailure.Translate(error, sourceLocation, Classify, VelaDatabaseException.Unavailable) is { } failure)
        {
            connection?.Dispose();
            throw failure;
        }
    }

    // The name of a file can have an equals sign too, such as "/data/a=1.db". A connection string starts with the name of a
    // setting, which has no folder. A name such as "a=1.db" alone is still an error, because it can be a setting with a typing mistake.
    private static bool IsConnectionString(string path)
    {
        var end = path.IndexOf('=');
        return end >= 0 && path.AsSpan(0, end).IndexOfAny('/', '\\') < 0;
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
    /// <paramref name="parameters"/>, in order. Bound values are never interpolated into the SQL text,
    /// so untrusted input cannot alter the statement.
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

    VelaSchemaSession IVelaSqlDatabase.Schema => new(GetOpenConnection(), _transaction, VelaCatalog.Sqlite);

    /// <inheritdoc />
    public VelaRuntimeException? Translate(Exception exception, string? sourceLocation) => VelaDatabaseFailure.Translate(exception, sourceLocation, Classify);

    /// <summary>Reads the result codes of SQLite: https://www.sqlite.org/rescode.html.</summary>
    private static (string Kind, string Code) Classify(System.Data.Common.DbException error)
    {
        if (error is not SqliteException { SqliteErrorCode: var primary, SqliteExtendedErrorCode: var code })
        {
            return (VelaDatabaseException.Other, "");
        }

        var kind = code switch
        {
            1555 or 2067 or 2579 => VelaDatabaseException.Unique,
            787 => VelaDatabaseException.ForeignKey,
            1299 => VelaDatabaseException.NotNull,
            275 or 3091 => VelaDatabaseException.Check,
            _ => primary switch
            {
                1 => VelaDatabaseException.Syntax,
                5 or 6 => VelaDatabaseException.Busy,
                // A disk error, a damaged file, a file that cannot be opened, and one that is not a database.
                10 or 11 or 14 or 26 => VelaDatabaseException.Unavailable,
                _ => VelaDatabaseException.Other
            }
        };
        return (kind, code.ToString(CultureInfo.InvariantCulture));
    }

    private SqliteCommand CreateCommand(string sql, IEnumerable<object> parameters)
    {
        var connection = GetOpenConnection();
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        var command = connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        var index = 0;
        foreach (var value in parameters)
        {
            // Microsoft.Data.Sqlite binds named parameters only, so positional values map to $1, $2, …
            var name = "$" + (++index).ToString(CultureInfo.InvariantCulture);
            command.Parameters.Add(new SqliteParameter(name, (object?)value ?? DBNull.Value));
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
                ? VelaMigrationJournal.Run(connection, directory, revert, namedParameters: true)
                : throw VelaDatabaseFailure.MigrationInTransaction();
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Closes the database connection and releases its file.</summary>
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

    private SqliteConnection GetOpenConnection() => _connection ?? throw VelaDatabaseFailure.Closed("SQLite");
}

/// <summary>Static helpers emitted by the Vela SQLite core module.</summary>
public static class VelaSqlite
{
    /// <summary>Opens a SQLite database.</summary>
    public static VelaSqliteDatabase Open(string path, string? sourceLocation = null) => VelaSqliteDatabase.Open(path, sourceLocation);

    /// <summary>Executes non-query SQL.</summary>
    public static int Execute(VelaSqliteDatabase database, string sql, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Execute(sql, sourceLocation);
    }

    /// <summary>Executes a query and returns JSON rows.</summary>
    public static string Query(VelaSqliteDatabase database, string sql, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.Query(sql, sourceLocation);
    }

    /// <summary>Executes non-query SQL with <c>$1…$n</c> placeholders bound from <paramref name="parameters"/>.</summary>
    public static int ExecuteParams(VelaSqliteDatabase database, string sql, IEnumerable<string> parameters, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.ExecuteParams(sql, parameters, sourceLocation);
    }

    /// <summary>Executes a query with <c>$1…$n</c> placeholders bound from <paramref name="parameters"/> and returns JSON rows.</summary>
    public static string QueryParams(VelaSqliteDatabase database, string sql, IEnumerable<string> parameters, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.QueryParams(sql, parameters, sourceLocation);
    }

    /// <summary>Applies SQL migrations from a directory.</summary>
    public static void Migrate(VelaSqliteDatabase database, string migrationsDirectory, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        database.Migrate(migrationsDirectory, sourceLocation);
    }

    /// <summary>Closes the database.</summary>
    public static void Close(VelaSqliteDatabase database, string? sourceLocation = null)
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
