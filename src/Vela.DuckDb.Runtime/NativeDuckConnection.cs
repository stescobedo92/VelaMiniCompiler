#if VELA_NATIVE_DUCKDB
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Vela.Runtime;
using static DuckDB.NET.Native.NativeMethods.Configuration;
using static DuckDB.NET.Native.NativeMethods.PreparedStatements;
using static DuckDB.NET.Native.NativeMethods.Query;
using static DuckDB.NET.Native.NativeMethods.Startup;

namespace Vela.DuckDb;

// AOT only. Use DuckDB's SafeHandles and C prepared statements instead of the dynamic
// CLR map/struct materializers. Reuse Vela's existing transaction, schema and row contracts.
internal sealed class NativeDuckConnection(string path) : DbConnection
{
    private DuckDBDatabase? _database;
    private DuckDBNativeConnection? _handle;
    internal DuckDBNativeConnection Handle => _handle ?? throw VelaDatabaseFailure.Closed("DuckDB");

    [AllowNull]
    public override string ConnectionString { get => path; set => throw new NotSupportedException(); }
    public override string Database => path;
    public override string DataSource => path;
    public override string ServerVersion => throw new NotSupportedException();
    public override ConnectionState State => _handle is null ? ConnectionState.Closed : ConnectionState.Open;
    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
    public override void Open()
    {
        if (path.Contains('\0', StringComparison.Ordinal) || _handle is not null)
        {
            throw new ArgumentException("The path of the DuckDB database is not valid.");
        }

        string? reason = null;
        using var settings = CreateSettings();
        if (DuckDBOpen(path, out _database, settings, out reason) != DuckDBState.Success ||
            DuckDBConnect(_database, out _handle) != DuckDBState.Success)
        {
            Close();
            throw new VelaDatabaseException(string.IsNullOrWhiteSpace(reason) ? "DuckDB could not open the database." : reason.TrimEnd(), VelaDatabaseException.Unavailable, "IO");
        }

        static DuckDBConfig CreateSettings() => DuckDBCreateConfig(out var settings) == DuckDBState.Success
            ? settings : throw new InvalidOperationException("DuckDB could not create its settings.");
    }

    public override void Close()
    {
        Interlocked.Exchange(ref _handle, null)?.Dispose();
        Interlocked.Exchange(ref _database, null)?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }

    protected override DbCommand CreateDbCommand() => new NativeDuckCommand(this);

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        Execute("BEGIN TRANSACTION");
        return new Transaction(this);
    }

    private void Execute(string sql)
    {
        using var command = CreateDbCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class Transaction(NativeDuckConnection connection) : DbTransaction
    {
        private bool _finished;
        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => IsolationLevel.Snapshot;
        public override void Commit() => Finish("COMMIT");
        public override void Rollback() => Finish("ROLLBACK");

        private void Finish(string sql)
        {
            if (_finished) throw new InvalidOperationException("DuckDB transaction already finished.");
            connection.Execute(sql);
            _finished = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_finished && connection.State == ConnectionState.Open) Rollback();
            base.Dispose(disposing);
        }
    }
}

internal sealed partial class NativeDuckCommand(NativeDuckConnection connection) : DbCommand
{
    [AllowNull]
    public override string CommandText { get; set; } = "";
    public override int CommandTimeout { get; set; }
    public override CommandType CommandType { get; set; } = CommandType.Text;
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    protected override DbConnection? DbConnection { get => connection; set => throw new NotSupportedException(); }
    protected override DbTransaction? DbTransaction { get; set; }
    protected override DbParameterCollection DbParameterCollection { get; } = new DuckDBParameterCollection();
    protected override DbParameter CreateDbParameter() => new DuckDBParameter();
    public override void Cancel() => DuckDBInterrupt(connection.Handle);
    public override void Prepare() => throw new NotSupportedException();
    public override object? ExecuteScalar() => throw new NotSupportedException();

    public override int ExecuteNonQuery()
    {
        using var result = Execute();
        return result.RecordsAffected;
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => Execute();

    protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken token) =>
        RunAsync<DbDataReader>(Execute, token);

    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) =>
        RunAsync(ExecuteNonQuery, cancellationToken);

    private Task<T> RunAsync<T>(Func<T> run, CancellationToken token) => Task.Run(() =>
    {
        using var registration = token.Register(Cancel);
        token.ThrowIfCancellationRequested();
        try
        {
            return run();
        }
        catch (VelaDatabaseException failure) when (token.IsCancellationRequested && DuckFailure.IsInterruption(failure.Message))
        {
            throw new OperationCanceledException(token);
        }
    }, token);

    private NativeDuckReader Execute()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(CommandText);
        if (CommandText.Contains('\0', StringComparison.Ordinal)) throw new ArgumentException("SQL text cannot contain a zero character.");
        DuckDBResult result = default;
        try
        {
            DuckDBState status;
            if (Parameters.Count == 0)
            {
                status = DuckDBQuery(connection.Handle, CommandText, out result);
            }
            else
            {
                status = DuckDBPrepare(connection.Handle, CommandText, out var statement);
                using (statement)
                {
                    if (status != DuckDBState.Success) throw DuckFailure.Create(DuckDBPrepareError(statement));
                    if (DuckDBParams(statement) != Parameters.Count) throw new InvalidOperationException($"The statement needs {DuckDBParams(statement)} parameters, but received {Parameters.Count}.");
                    for (var i = 0; i < Parameters.Count; ++i)
                    {
                        if (Bind(statement, i + 1, Parameters[i].Value) != DuckDBState.Success)
                        {
                            throw new InvalidOperationException($"DuckDB did not accept the parameter ${i + 1}.");
                        }
                    }

                    status = DuckDBExecutePrepared(statement, out result);
                }
            }

            if (status != DuckDBState.Success) throw DuckFailure.Create(DuckDBResultError(ref result));
            return new NativeDuckReader(result);
        }
        catch
        {
            DuckDBDestroyResult(ref result);
            throw;
        }
    }

    [LibraryImport("duckdb", EntryPoint = "duckdb_bind_varchar_length", StringMarshalling = StringMarshalling.Utf8)]
    private static partial DuckDBState BindString(DuckDBPreparedStatement statement, long index, string value, long length);

    private static DuckDBState Bind(DuckDBPreparedStatement statement, long index, object? value) => value switch
    {
        null or DBNull => DuckDBBindNull(statement, index),
        bool v => DuckDBBindBoolean(statement, index, v),
        int v => DuckDBBindInt32(statement, index, v),
        uint v => DuckDBBindUInt32(statement, index, v),
        long v => DuckDBBindInt64(statement, index, v),
        float v => DuckDBBindFloat(statement, index, v),
        double v => DuckDBBindDouble(statement, index, v),
        string v => BindString(statement, index, v, Encoding.UTF8.GetByteCount(v)),
        byte[] v => DuckDBBindBlob(statement, index, v, v.Length),
        ReadOnlyMemory<byte> v => DuckDBBindBlob(statement, index, v.ToArray(), v.Length),
        DateOnly v => DuckDBBindVarchar(statement, index, v.ToString("O", CultureInfo.InvariantCulture)),
        Guid v => DuckDBBindVarchar(statement, index, v.ToString("D")),
        decimal v => DuckDBBindVarchar(statement, index, v.ToString(CultureInfo.InvariantCulture)),
        _ => throw new NotSupportedException("DuckDB does not support this type of parameter.")
    };
}
#endif
