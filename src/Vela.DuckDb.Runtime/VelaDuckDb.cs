using System.Data.Common;
using DuckDB.NET.Data;

namespace Vela.DuckDb;

/// <summary>Embedded analytical database. An instance owns exactly one connection.</summary>
public sealed class VelaDuckDatabase : IDisposable
{
    private readonly DuckDBConnection _connection;
    private DbTransaction? _transaction;

    public VelaDuckDatabase(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var settings = new DbConnectionStringBuilder { ["Data Source"] = path };
        _connection = new DuckDBConnection(settings.ConnectionString);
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
