using System.Data.Common;

namespace Vela.Runtime;

/// <summary>Common typed statement surface for compiler-supplied database adapters.</summary>
public interface IVelaSqlDatabase
{
    /// <summary>The adapter's current catalog and transaction.</summary>
    VelaSchemaSession Schema { get; }

    /// <summary>Run a parameterized command.</summary>
    int ExecuteTyped(string sql, IEnumerable<object> parameters, string? sourceLocation = null);

    /// <summary>Run a cancellable parameterized command.</summary>
    Task<int> ExecuteTypedAsync(string sql, IEnumerable<object> parameters, CancellationToken cancellation, string? sourceLocation = null);

    /// <summary>Consume rows within the lifetime of a reader.</summary>
    T ReadRows<T>(string sql, IEnumerable<object> parameters, Func<DbDataReader, T> map, string? sourceLocation = null);

    /// <summary>Consume rows asynchronously within the lifetime of a reader.</summary>
    Task<T> ReadRowsAsync<T>(string sql, IEnumerable<object> parameters,
        Func<DbDataReader, CancellationToken, Task<T>> map, CancellationToken cancellation, string? sourceLocation = null);

    /// <summary>Creates the Vela failure for an exception of the provider, or returns null when it must continue as it is.</summary>
    VelaRuntimeException? Translate(Exception exception, string? sourceLocation);
}

/// <summary>Short-lived catalog view. The adapter retains ownership of the underlying transaction.</summary>
public readonly struct VelaSchemaSession(DbConnection connection, DbTransaction? transaction, VelaCatalog catalog)
{
    internal bool Matches(VelaTable table) => table.Matches(connection, transaction, catalog);
    internal void Require(VelaTable[] tables) => VelaTable.Require(connection, transaction, catalog, tables);
    internal Task RequireAsync(VelaTable[] tables, CancellationToken token) =>
        VelaTable.RequireAsync(connection, transaction, catalog, tables, token);
}

/// <summary>Enforces the same schema contract on all three database adapters.</summary>
public static class VelaCheckedSql
{
    /// <summary>Check the catalog visible to the current transaction.</summary>
    public static bool Matches(this IVelaSqlDatabase database, VelaTable table, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(table);
        try
        {
            return database.Schema.Matches(table);
        }
        catch (Exception error) when (database.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Verify the catalog even when CREATE IF NOT EXISTS found a pre-existing table.</summary>
    public static int CreateChecked(this IVelaSqlDatabase database, string sql, VelaTable table, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(table);
        var result = database.ExecuteTyped(sql, [], sourceLocation);
        Require(database, [table], sourceLocation);
        return result;
    }

    /// <summary>Reject schema drift before a mutation.</summary>
    public static int ExecuteChecked(this IVelaSqlDatabase database, string sql, IEnumerable<object> parameters, VelaTable[] tables,
        string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        Require(database, tables, sourceLocation);
        return database.ExecuteTyped(sql, parameters, sourceLocation);
    }

    /// <summary>Reject schema drift before a read.</summary>
    public static T ReadChecked<T>(this IVelaSqlDatabase database, string sql, IEnumerable<object> parameters,
        VelaTable[] tables, Func<DbDataReader, T> map, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        Require(database, tables, sourceLocation);
        return database.ReadRows(sql, parameters, map, sourceLocation);
    }

    /// <summary>Reject schema drift before a cancellable read.</summary>
    public static async Task<T> ReadCheckedAsync<T>(this IVelaSqlDatabase database, string sql, IEnumerable<object> parameters,
        VelaTable[] tables, Func<DbDataReader, CancellationToken, Task<T>> map, CancellationToken cancellation, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        try
        {
            await database.Schema.RequireAsync(tables, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (database.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }

        return await database.ReadRowsAsync(sql, parameters, map, cancellation, sourceLocation).ConfigureAwait(false);
    }

    /// <summary>Reject schema drift before a cancellable mutation.</summary>
    public static async Task<int> ExecuteCheckedAsync(this IVelaSqlDatabase database, string sql, IEnumerable<object> parameters,
        VelaTable[] tables, CancellationToken cancellation, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        try
        {
            await database.Schema.RequireAsync(tables, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (database.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }

        return await database.ExecuteTypedAsync(sql, parameters, cancellation, sourceLocation).ConfigureAwait(false);
    }

    private static void Require(IVelaSqlDatabase database, VelaTable[] tables, string? sourceLocation)
    {
        try
        {
            database.Schema.Require(tables);
        }
        catch (Exception error) when (database.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }
}
