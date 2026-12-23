using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Vela.Registry.Server;

/// <summary>
/// The SQLite database (WAL). Reads run concurrently on pooled connections, each in one snapshot; writes are serialized
/// in this process and, through <c>BEGIN IMMEDIATE</c>, with administration commands running in another one.
/// </summary>
internal sealed class RegistryDatabase : IDisposable
{
    private readonly ConcurrentBag<RegistrySession> _idle = [];
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly string _connectionString;
    private volatile bool _disposed;

    // SQLite counts its allocations under one mutex of the process by default. Nothing here reads that count, and without
    // it readers on different connections do not wait for each other. It is only accepted before the first connection.
    static RegistryDatabase()
    {
        const int MemoryStatus = 9; // SQLITE_CONFIG_MEMSTATUS
        SQLitePCL.Batteries_V2.Init();
        _ = SQLitePCL.raw.sqlite3_config(MemoryStatus, 0);
    }

    public RegistryDatabase(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            DefaultTimeout = 30,
            Pooling = false
        }.ToString();
        using var session = Open();
        session.Execute("PRAGMA journal_mode = WAL");
        RegistrySchema.Migrate(session);
    }

    /// <summary>Runs <paramref name="query"/> against one consistent snapshot.</summary>
    public T Read<T>(Func<RegistrySession, T> query)
    {
        var session = Rent();
        try
        {
            session.Execute("BEGIN");
            var result = query(session);
            session.Execute("COMMIT");
            Return(session);
            return result;
        }
        catch
        {
            // Closing the connection also rolls back; a failed session is never reused.
            session.Dispose();
            throw;
        }
    }

    /// <summary>Runs <paramref name="work"/> in one exclusive write transaction, committed when it returns.</summary>
    public async Task<T> WriteAsync<T>(Func<RegistrySession, T> work, CancellationToken cancellationToken = default)
    {
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = Rent();
            try
            {
                session.Execute("BEGIN IMMEDIATE");
                var result = work(session);
                session.Execute("COMMIT");
                Return(session);
                return result;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }
        finally
        {
            _writer.Release();
        }
    }

    public Task WriteAsync(Action<RegistrySession> work, CancellationToken cancellationToken = default) =>
        WriteAsync(session =>
        {
            work(session);
            return true;
        }, cancellationToken);

    /// <summary>Copies a consistent snapshot into a new database file while the server keeps running.</summary>
    public static void Copy(string source, string target)
    {
        using var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        using var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ToString());
        from.Open();
        to.Open();
        from.BackupDatabase(to);
    }

    public void Dispose()
    {
        _disposed = true;
        while (_idle.TryTake(out var session))
        {
            session.Dispose();
        }

        _writer.Dispose();
    }

    private RegistrySession Rent() => _idle.TryTake(out var session) ? session : Open();

    private void Return(RegistrySession session)
    {
        if (_disposed || _idle.Count >= 64)
        {
            session.Dispose();
            return;
        }

        _idle.Add(session);
    }

    private RegistrySession Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        var session = new RegistrySession(connection);
        session.Execute("PRAGMA temp_store = MEMORY");
        return session;
    }
}

/// <summary>One connection with its prepared statements; used by one caller at a time.</summary>
internal sealed class RegistrySession(SqliteConnection connection) : IDisposable
{
    private readonly Dictionary<string, SqliteCommand> _commands = new(StringComparer.Ordinal);

    public SqliteConnection Connection { get; } = connection;

    public int Execute(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters) => Prepare(sql, parameters).ExecuteNonQuery();

    /// <summary>Returns the first row mapped by <paramref name="map"/>, or the default value without one.</summary>
    public T? First<T>(string sql, Func<SqliteDataReader, T> map, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using var reader = Prepare(sql, parameters).ExecuteReader();
        return reader.Read() ? map(reader) : default;
    }

    public List<T> All<T>(string sql, Func<SqliteDataReader, T> map, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using var reader = Prepare(sql, parameters).ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    /// <summary>Returns a single integer; <c>NULL</c> or no row gives zero.</summary>
    public long Number(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters) =>
        Prepare(sql, parameters).ExecuteScalar() is long value ? value : 0;

    public bool Exists(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters) =>
        Prepare(sql, parameters).ExecuteScalar() is not null;

    public long Insert(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        Execute(sql, parameters);
        return Number("SELECT last_insert_rowid()");
    }

    public void Dispose()
    {
        foreach (var command in _commands.Values)
        {
            command.Dispose();
        }

        Connection.Dispose();
    }

    // Statement texts are constants or built from a small fixed set of fragments, so the cache stays bounded. Values are
    // always bound as parameters.
    private SqliteCommand Prepare(string sql, ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        if (!_commands.TryGetValue(sql, out var command))
        {
            command = Connection.CreateCommand();
#pragma warning disable CA2100 // No statement text contains caller-supplied values; see above.
            command.CommandText = sql;
#pragma warning restore CA2100
            if (_commands.Count >= 256)
            {
                foreach (var stale in _commands.Values)
                {
                    stale.Dispose();
                }

                _commands.Clear();
            }

            _commands.Add(sql, command);
        }

        command.Parameters.Clear();
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                bool flag => flag ? 1L : 0L,
                DateTimeOffset time => time.ToUnixTimeMilliseconds(),
                _ => value
            });
        }

        return command;
    }
}

internal static class RegistryRows
{
    /// <summary>Separates list items stored in one column; manifests cannot contain control characters.</summary>
    public const char Separator = '\u001f';

    public static string? Text(this SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static DateTimeOffset Time(this SqliteDataReader reader, int ordinal) => DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(ordinal));

    public static DateTimeOffset? OptionalTime(this SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.Time(ordinal);

    public static string[] Items(this SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? [] : reader.GetString(ordinal).Split(Separator, StringSplitOptions.RemoveEmptyEntries);

    public static string Join(IEnumerable<string> items) => string.Join(Separator, items);

    public static string Date(long day) => DateOnly.FromDayNumber((int)day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
