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

    public VelaDuckDatabase(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
#if VELA_NATIVE_DUCKDB
        _connection = new NativeDuckConnection(path);
#else
        var settings = new DbConnectionStringBuilder { ["Data Source"] = path };
        _connection = new DuckDBConnection(settings.ConnectionString);
#endif
        try
        {
            _connection.Open();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public bool Migrate(string directory, bool revert)
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException("Apply migrations outside a transaction.");
        }

        // DuckDB is an embedded, single-writer-process provider.
        lock (MigrationLock)
        {
            return Vela.Runtime.VelaMigrationJournal.Run(_connection, directory, revert);
        }
    }

    public void Begin()
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException("Nested transactions are not supported.");
        }

        _transaction = _connection.BeginTransaction();
    }

    public void Commit() => Finish(true);

    public void Rollback() => Finish(false);

    private void Finish(bool commit)
    {
        using var tx = Interlocked.Exchange(ref _transaction, null) ?? throw new InvalidOperationException("No transaction.");
        if (commit)
        {
            tx.Commit();
        }
        else
        {
            tx.Rollback();
        }
    }

    VelaSchemaSession IVelaSqlDatabase.Schema => new(_connection, _transaction, VelaCatalog.DuckDb);

    public int ExecuteTyped(string sql, IEnumerable<object> parameters)
    {
        using var command = Create(sql, parameters);
        return command.ExecuteNonQuery();
    }

    public T ReadRows<T>(string sql, IEnumerable<object> parameters, Func<DbDataReader, T> map)
    {
        using var command = Create(sql, parameters);
        using var reader = command.ExecuteReader();
        return map(reader);
    }

    /// <summary>Read rows asynchronously with the provider token and a scoped cursor.</summary>
    public async Task<T> ReadRowsAsync<T>(string sql, IEnumerable<object> parameters,
        Func<System.Data.Common.DbDataReader, CancellationToken, Task<T>> map, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(map);
        cancellation.ThrowIfCancellationRequested();
        await using var command = Create(sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await map(reader, cancellation).ConfigureAwait(false);
    }

    /// <summary>Use the provider's parameterized asynchronous command API.</summary>
    public async Task<int> ExecuteTypedAsync(string sql, IEnumerable<object> parameters, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        cancellation.ThrowIfCancellationRequested();
        await using var command = Create(sql, parameters);
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    private DbCommand Create(string sql, IEnumerable<object> parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        DbCommand command = _connection.CreateCommand();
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

    public void Dispose()
    {
        try
        {
            Interlocked.Exchange(ref _transaction, null)?.Dispose();
        }
        finally
        {
            _connection.Dispose();
        }
    }
}
