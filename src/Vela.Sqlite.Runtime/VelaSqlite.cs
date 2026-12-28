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

    private const int MaximumCachedSqlLength = 2048;
    private const int MaximumCachedParameters = 16;
    // Only idle commands live here. A nested query (even with the same SQL) must get a different statement.
    private readonly SqliteCommand?[] _queries = new SqliteCommand?[16];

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

    /// <summary>Processes a query one JSON object at a time, stopping when the callback returns false.</summary>
    public int EachRow(string sql, IEnumerable<string> parameters, Func<string, bool> visit, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(visit);
        return ReadRows(sql, parameters, reader => VelaDbJson.Each(reader, visit), sourceLocation);
    }

    /// <summary>Executes one parameterized command for each row in a single transaction.</summary>
    public int ExecuteBatch(string sql, VelaVector<VelaVector<string>> rows, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Begin(sourceLocation);
        try
        {
            var total = 0;
            if (rows.Count > 0)
            {
                using var command = CreateCommand(sql, rows[0]);
                foreach (var row in rows.Items)
                {
                    if (row.Count != command.Parameters.Count)
                    {
                        throw new VelaFormatException("Every batch row must have the same number of parameters.", sourceLocation);
                    }

                    for (var i = 0; i < row.Count; i++)
                    {
                        command.Parameters[i].Value = row[i];
                    }

                    total = VelaNumeric.Add(total, command.ExecuteNonQuery(), sourceLocation ?? "");
                }
            }

            Commit(sourceLocation);
            return total;
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
        finally
        {
            if (_transaction is not null)
            {
                Rollback(sourceLocation);
            }
        }
    }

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
        SqliteCommand? command = null;
        try
        {
            command = CreateCommand(sql, parameters, query: true);
            T result;
            using (var reader = command.ExecuteReader())
            {
                result = map(reader);
            }

            KeepQuery(ref command);
            return result;
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
        finally
        {
            command?.Dispose();
        }
    }

    /// <summary>Read rows asynchronously with the provider token and a scoped cursor.</summary>
    public async Task<T> ReadRowsAsync<T>(string sql, IEnumerable<object> parameters,
        Func<System.Data.Common.DbDataReader, CancellationToken, Task<T>> map, CancellationToken cancellation, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        SqliteCommand? command = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            command = CreateCommand(sql, parameters, query: true);
            T result;
            await using (var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false))
            {
                result = await map(reader, cancellation).ConfigureAwait(false);
            }

            KeepQuery(ref command);
            return result;
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
        finally
        {
            command?.Dispose();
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

    private SqliteCommand CreateCommand(string sql, IEnumerable<object> parameters, bool query = false)
    {
        var connection = GetOpenConnection();
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        var command = (query ? TakeQuery(sql) : null) ?? connection.CreateCommand();
        try
        {
            command.Transaction = _transaction;
            command.CommandText = sql;
            var index = 0;
            var bindings = command.Parameters;
            foreach (var value in parameters)
            {
                if (index < bindings.Count)
                {
                    bindings[index].Value = value ?? DBNull.Value;
                }
                else
                {
                    // Microsoft.Data.Sqlite binds named parameters only, so positional values map to $1, $2, …
                    var name = "$" + (index + 1).ToString(CultureInfo.InvariantCulture);
                    bindings.Add(new SqliteParameter(name, value ?? DBNull.Value));
                }

                index++;
            }

            // A missing parameter must still fail provider validation, never reuse a previous binding.
            while (bindings.Count > index)
            {
                bindings.RemoveAt(bindings.Count - 1);
            }

            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private int Slot(string sql) => sql.GetHashCode(StringComparison.Ordinal) & (_queries.Length - 1);

    private SqliteCommand? TakeQuery(string sql)
    {
        if (sql.Length > MaximumCachedSqlLength)
        {
            return null;
        }

        lock (_queries)
        {
            ref var slot = ref _queries[Slot(sql)];
            if (slot?.CommandText != sql)
            {
                return null;
            }

            var command = slot;
            slot = null;
            return command;
        }
    }

    // The provider prepares on first execution. Reader disposal finishes that preparation and resets the statement.
    // Never cache scripts, failed reads or arbitrary payloads: SQLite's reset can retain native bound values.
    private void KeepQuery(ref SqliteCommand? command)
    {
        if (command is null || command.CommandText.Length > MaximumCachedSqlLength || command.Parameters.Count > MaximumCachedParameters)
        {
            return;
        }

        var sql = command.CommandText.AsSpan().Trim();
        if (!sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) || sql[..^1].Contains(';') || sql.Contains('?'))
        {
            return;
        }

        var bindings = command.Parameters;
        for (var i = 0; i < bindings.Count; i++)
        {
            if (bindings[i].Value is not (int or long or double or float or bool or DBNull))
            {
                return;
            }

            bindings[i].Value = DBNull.Value;
        }

        command.Transaction = null;
        lock (_queries)
        {
            if (_connection is not null)
            {
                // The caller disposes the displaced entry, if any.
                ref var slot = ref _queries[Slot(command.CommandText)];
                (command, slot) = (slot, command);
            }
        }
    }

    private void ClearQueries()
    {
        lock (_queries)
        {
            for (var i = 0; i < _queries.Length; i++)
            {
                _queries[i]?.Dispose();
                _queries[i] = null;
            }
        }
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
            ClearQueries();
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
            ClearQueries();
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
    internal static string FormatRows(System.Data.Common.DbDataReader reader) => Format(reader, null, out _);

    internal static int Each(System.Data.Common.DbDataReader reader, Func<string, bool> visit)
    {
        _ = Format(reader, visit, out var count);
        return count;
    }

    private static string Format(System.Data.Common.DbDataReader reader, Func<string, bool>? visit, out int count)
    {
        var builder = new StringBuilder();
        var columns = new string[reader.FieldCount];
        for (var index = 0; index < columns.Length; index++)
        {
            // Quote each name once, not once per row.
            AppendString(builder, reader.GetName(index));
            columns[index] = builder.Append(':').ToString();
            builder.Clear();
        }

        count = 0;
        if (visit is null)
        {
            builder.Append('[');
        }

        while (reader.Read())
        {
            if (visit is null && count != 0)
            {
                builder.Append(',');
            }

            count++;
            builder.Append('{');
            for (var index = 0; index < columns.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(',');
                }

                builder.Append(columns[index]);
                AppendValue(builder, reader.GetValue(index));
            }

            builder.Append('}');
            if (visit is not null)
            {
                if (!visit(builder.ToString()))
                {
                    break;
                }

                builder.Clear();
            }
        }

        if (visit is not null)
        {
            return "";
        }

        builder.Append(']');
        return builder.ToString();
    }

    // SQLite returns NULL, INTEGER, REAL, TEXT or BLOB. Append directly instead of allocating a string for each cell.
    private static void AppendValue(StringBuilder builder, object value)
    {
        switch (value)
        {
            case DBNull:
                builder.Append("null");
                break;
            case long integer:
                builder.Append(CultureInfo.InvariantCulture, $"{integer}");
                break;
            case double number:
                builder.Append(CultureInfo.InvariantCulture, $"{number}");
                break;
            case byte[] bytes:
                builder.Append('"').Append(Convert.ToBase64String(bytes)).Append('"');
                break;
            default:
                AppendString(builder, (string)value);
                break;
        }
    }

    private static void AppendString(StringBuilder builder, string value)
    {
        builder.Append('"');
        var start = 0;
        for (var index = 0; index < value.Length; index++)
        {
            var ch = value[index];
            if (ch is not ('\\' or '"') && !char.IsControl(ch))
            {
                continue;
            }

            builder.Append(value, start, index - start);
            start = index + 1;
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
                    builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)ch:x4}");
                    break;
            }
        }

        builder.Append(value, start, value.Length - start).Append('"');
    }
}
