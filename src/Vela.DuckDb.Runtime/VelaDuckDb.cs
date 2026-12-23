using System.Data.Common;
using DuckDB.NET.Data;
using Vela.Runtime;

namespace Vela.DuckDb;

/// <summary>Embedded analytical database. An instance owns exactly one connection.</summary>
public sealed class VelaDuckDatabase : IDisposable, IVelaSqlDatabase
{
    private static readonly Lock MigrationLock = new();
    private readonly DbConnection _connection;
    private DbTransaction? _transaction;
    private bool _isClosed;

    /// <summary>Opens a DuckDB database at <paramref name="path"/> (file path or <c>:memory:</c>).</summary>
    public VelaDuckDatabase(string path, string? sourceLocation = null)
    {
        DbConnection? connection = null;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
#if VELA_NATIVE_DUCKDB
            connection = new NativeDuckConnection(path);
#else
            var settings = new DbConnectionStringBuilder { ["Data Source"] = path };
            connection = new DuckDBConnection(settings.ConnectionString);
#endif
            connection.Open();
            _connection = connection;
        }
        catch (Exception error) when (VelaDatabaseFailure.Translate(error, sourceLocation, DuckFailure.Classify, VelaDatabaseException.Unavailable) is { } failure)
        {
            connection?.Dispose();
            throw failure;
        }
    }

    /// <summary>Runs the pending migrations of a folder, or reverts the latest one.</summary>
    public bool Migrate(string directory, bool revert, string? sourceLocation = null)
    {
        try
        {
            if (_transaction is not null)
            {
                throw VelaDatabaseFailure.MigrationInTransaction();
            }

            // DuckDB is an embedded, single-writer-process provider.
            lock (MigrationLock)
            {
                return VelaMigrationJournal.Run(GetOpenConnection(), directory, revert);
            }
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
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

    VelaSchemaSession IVelaSqlDatabase.Schema => new(GetOpenConnection(), _transaction, VelaCatalog.DuckDb);

    /// <inheritdoc />
    public VelaRuntimeException? Translate(Exception exception, string? sourceLocation) => exception is DbException && DuckFailure.IsInterruption(exception.Message)
        ? new VelaCancellationException(sourceLocation, exception)
        : VelaDatabaseFailure.Translate(exception, sourceLocation, DuckFailure.Classify);

    /// <summary>Executes a command with the original scalar parameter types.</summary>
    public int ExecuteTyped(string sql, IEnumerable<object> parameters, string? sourceLocation = null)
    {
        try
        {
            using var command = Create(sql, parameters);
            return command.ExecuteNonQuery();
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Maps a cursor inside the lifetime of its command and transaction.</summary>
    public T ReadRows<T>(string sql, IEnumerable<object> parameters, Func<DbDataReader, T> map, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        try
        {
            using var command = Create(sql, parameters);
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
        Func<DbDataReader, CancellationToken, Task<T>> map, CancellationToken cancellation, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            await using var command = Create(sql, parameters);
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
            await using var command = Create(sql, parameters);
            return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    private DbCommand Create(string sql, IEnumerable<object> parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        DbCommand command = GetOpenConnection().CreateCommand();
        try
        {
            command.Transaction = _transaction;
            command.CommandText = sql;
            foreach (var value in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }

            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    /// <summary>Closes the database connection.</summary>
    public void Close(string? sourceLocation = null)
    {
        try
        {
            Dispose();
        }
        catch (Exception error) when (Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Interlocked.Exchange(ref _transaction, null)?.Dispose();
        }
        finally
        {
            _isClosed = true;
            _connection.Dispose();
        }
    }

    private DbConnection GetOpenConnection() => _isClosed ? throw VelaDatabaseFailure.Closed("DuckDB") : _connection;
}
