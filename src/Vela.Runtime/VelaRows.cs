using System.Data.Common;
using System.Globalization;

namespace Vela.Runtime;

/// <summary>Materializes a statically selected record directly from a database cursor.</summary>
public sealed class VelaRow
{
    private readonly DbDataReader _reader;
    private readonly int[] _ordinals;

    private VelaRow(DbDataReader reader, string[] columns)
    {
        _reader = reader;
        if (reader.FieldCount != columns.Length)
        {
            throw new VelaIoException("Query column count does not match the record.");
        }

        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            if (!names.TryAdd(reader.GetName(i), i))
            {
                throw new VelaIoException("Duplicate column in a typed query.");
            }
        }

        _ordinals = columns.Select(name => names.TryGetValue(name, out var i)
            ? i : throw new VelaIoException($"Missing column '{name}'.")).ToArray();
    }

    /// <summary>Read a column that can be null.</summary>
    public Option<T> ReadOptional<T>(int index) => _reader.IsDBNull(_ordinals[index]) ? default : new Option<T>(Read<T>(index));

    /// <summary>Read one scalar with lossless integral range checks. SQLite stores booleans as integers.</summary>
    public T Read<T>(int index)
    {
        var value = _reader.GetValue(_ordinals[index]);
        if (value is T typed)
        {
            return typed;
        }

        // SQLite exposes dates and identifiers as text. PostgreSQL exposes native
        // values and may map DATE to DateTime depending on the provider version.
        if (typeof(T) == typeof(ReadOnlyMemory<byte>) && value is byte[] bytes)
        {
            return (T)(object)new ReadOnlyMemory<byte>(bytes);
        }

        if (typeof(T) == typeof(DateOnly) && value is DateTime dateTime &&
            _reader.GetDataTypeName(_ordinals[index]).Equals("date", StringComparison.OrdinalIgnoreCase))
        {
            return (T)(object)DateOnly.FromDateTime(dateTime);
        }

        // A column without time zone has the same .NET type, but it does not say which moment it is. PostgreSQL marks the
        // moments as UTC, and DuckDB only has the name of the type.
        if (typeof(T) == typeof(VelaInstant) && value is DateTime moment &&
            (moment.Kind == DateTimeKind.Utc || _reader.GetDataTypeName(_ordinals[index]) == "TimestampTz"))
        {
            return (T)(object)VelaInstant.FromUtc(moment);
        }

        if (value is string text)
        {
            if (typeof(T) == typeof(VelaInstant) && VelaInstant.Parse(text) is { HasValue: true, Value: var instant })
            {
                return (T)(object)instant;
            }

            if (typeof(T) == typeof(Guid) && Guid.TryParseExact(text, "D", out var guid))
            {
                return (T)(object)guid;
            }

            if (typeof(T) == typeof(DateOnly) && DateOnly.TryParseExact(text, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return (T)(object)date;
            }

            if (typeof(T) == typeof(decimal) && decimal.TryParse(text,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            {
                return (T)(object)amount;
            }
        }

        try
        {
            if (value is int or long or short or byte)
            {
                if (typeof(T) == typeof(bool) && value is 0L or 1L)
                {
                    return (T)(object)((long)value == 1);
                }

                if (typeof(T) == typeof(int) || typeof(T) == typeof(uint) || typeof(T) == typeof(long) || typeof(T) == typeof(decimal))
                {
                    return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
                }
            }

            if (typeof(T) == typeof(double) && value is float number)
            {
                return (T)(object)(double)number;
            }

            if (typeof(T) == typeof(float) && value is double real && double.IsFinite(real) && (double)(float)real == real)
            {
                return (T)(object)(float)real;
            }
        }
        catch (OverflowException ex)
        {
            throw new VelaIoException("Numeric column outside the requested range.", innerException: ex);
        }

        throw new VelaIoException($"Incompatible or null column '{_reader.GetName(_ordinals[index])}'.");
    }

    /// <summary>Bind a record once in declaration order without reflecting over its properties.</summary>
    public static object[] Bind<T>(T record, Func<T, object[]> project) => project(record);

    /// <summary>Read a bounded-cardinality result without buffering JSON.</summary>
    public static Option<T> One<T>(DbDataReader reader, string[] columns, Func<VelaRow, T> map, Func<T, bool> validate)
    {
        var row = new VelaRow(reader, columns);
        if (!reader.Read())
        {
            return Option.None<T>();
        }

        var value = map(row);
        if (!validate(value) || reader.Read())
        {
            throw new VelaIoException("Expected one valid record.");
        }

        return Option.Some(value);
    }

    /// <summary>Validate each row before returning the complete list.</summary>
    public static VelaVector<T> Many<T>(DbDataReader reader, string[] columns, Func<VelaRow, T> map, Func<T, bool> validate)
    {
        var row = new VelaRow(reader, columns);
        var result = new VelaVector<T>();
        while (reader.Read())
        {
            var value = map(row);
            if (!validate(value))
            {
                throw new VelaIoException("Invalid record in query result.");
            }

            result.Append(value);
        }

        return result;
    }

    /// <summary>Validate each row before returning the complete list.</summary>
    public static async Task<VelaVector<T>> ManyAsync<T>(DbDataReader reader, string[] columns, Func<VelaRow, T> map, Func<T, bool> validate, CancellationToken cancellation)
    {
        var row = new VelaRow(reader, columns);
        var result = new VelaVector<T>();
        while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
        {
            var value = map(row);
            if (!validate(value))
            {
                throw new VelaIoException("Invalid record in query result.");
            }

            result.Append(value);
        }

        return result;
    }
}
