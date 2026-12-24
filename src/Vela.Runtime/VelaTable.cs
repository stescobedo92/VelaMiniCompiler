using System.Data.Common;
using System.Globalization;

namespace Vela.Runtime;

/// <summary>Database catalog used by a generated table contract.</summary>
public enum VelaCatalog
{
    /// <summary>SQLite table_xinfo, including generated columns.</summary>
    Sqlite,
    /// <summary>PostgreSQL relation visible in the current search path.</summary>
    Postgres,
    /// <summary>DuckDB columns in the current catalog.</summary>
    DuckDb
}

/// <summary>Expected database column name and store type.</summary>
public readonly record struct VelaColumn(string Name, string Type, bool IsOptional = false);

/// <summary>Compiler-generated columns for one table in a checked statement.</summary>
public sealed record VelaTable(string Name, VelaColumn[] Columns)
{
    /// <summary>Check metadata on the caller's connection and in its current transaction.</summary>
    public bool Matches(DbConnection connection, DbTransaction? transaction, VelaCatalog catalog)
    {
        using var command = Inspect(connection, transaction, catalog);
        using var reader = command.ExecuteReader();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            if (!Accept(reader, seen))
            {
                return false;
            }
        }

        return seen.Count == Columns.Length && seen.Count > 0;
    }

    /// <summary>Validate immediately before a synchronous operation.</summary>
    public static void Require(DbConnection connection, DbTransaction? transaction, VelaCatalog catalog, VelaTable[] tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        foreach (var table in tables)
        {
            if (!table.Matches(connection, transaction, catalog))
            {
                throw table.Drift();
            }
        }
    }

    /// <summary>Validate immediately before an asynchronous operation using the same cancellation token.</summary>
    public static async Task RequireAsync(DbConnection connection, DbTransaction? transaction, VelaCatalog catalog,
        VelaTable[] tables, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(tables);
        cancellation.ThrowIfCancellationRequested();
        foreach (var table in tables)
        {
            await using var command = table.Inspect(connection, transaction, catalog);
            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                if (!table.Accept(reader, seen))
                {
                    throw table.Drift();
                }
            }

            if (seen.Count == 0 || seen.Count != table.Columns.Length)
            {
                throw table.Drift();
            }
        }
    }

    private VelaIoException Drift() => new($"Database schema does not match @table '{Name}'. Check column names, types and NOT NULL constraints.");

    private bool Accept(DbDataReader reader, HashSet<string> seen)
    {
        var name = reader.GetString(0);
        var actual = Normalize(reader.GetString(1));
        var kind = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
        return seen.Add(name) && Columns.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            && Normalize(c.Type) == actual && kind == (c.IsOptional ? AcceptsNull : RefusesNull));
    }

    // The third column of each query. A generated or hidden column has another number, because a program cannot write it.
    private const int AcceptsNull = 0;
    private const int RefusesNull = 1;

    private static string Normalize(string type) => type.Trim().ToUpperInvariant() switch
    {
        "INT" or "INT4" => "INTEGER",
        "INT8" => "BIGINT",
        "BOOL" => "BOOLEAN",
        "FLOAT" or "FLOAT4" => "REAL",
        "FLOAT8" or "DOUBLE" => "DOUBLE PRECISION",
        "VARCHAR" or "CHARACTER VARYING" => "TEXT",
        "TIMESTAMP WITH TIME ZONE" => "TIMESTAMPTZ",
        var value => value
    };

    private DbCommand Inspect(DbConnection connection, DbTransaction? transaction, VelaCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var sql = catalog switch
        {
            VelaCatalog.Sqlite => """
                SELECT name, type, CASE WHEN hidden <> 0 THEN 2 WHEN "notnull" OR (pk = 1 AND upper(type) = 'INTEGER'
                   AND (SELECT count(*) FROM pragma_table_xinfo($1) WHERE pk > 0) = 1) THEN 1 ELSE 0 END
                FROM pragma_table_xinfo($1)
                """,
            VelaCatalog.Postgres => """
                SELECT a.attname::text, pg_catalog.format_type(a.atttypid, a.atttypmod),
                   CASE WHEN a.attgenerated <> '' THEN 2 WHEN a.attnotnull THEN 1 ELSE 0 END
                FROM pg_catalog.pg_attribute AS a
                JOIN pg_catalog.pg_class AS c ON a.attrelid = c.oid
                WHERE a.attrelid = pg_catalog.to_regclass($1) AND a.attnum > 0 AND NOT a.attisdropped AND c.relkind IN ('r','p')
                """,
            VelaCatalog.DuckDb => """
                SELECT column_name, data_type, CASE WHEN is_nullable THEN 0 ELSE 1 END
                FROM duckdb_columns()
                WHERE lower(table_name) = lower($1) AND schema_name = current_schema()
                  AND database_name IN (current_database(), 'temp')
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(catalog))
        };
        var command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            var parameter = command.CreateParameter();
            if (catalog == VelaCatalog.Sqlite)
            {
                parameter.ParameterName = "$1";
            }

            parameter.Value = Name;
            command.Parameters.Add(parameter);
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }
}
