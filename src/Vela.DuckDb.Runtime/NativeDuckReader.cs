#if VELA_NATIVE_DUCKDB
using System.Collections;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Buffers.Binary;
using System.Text;
using static DuckDB.NET.Native.NativeMethods.DataChunks;
using static DuckDB.NET.Native.NativeMethods.LogicalType;
using static DuckDB.NET.Native.NativeMethods.Vectors;
using DuckDB.NET.Native;
using Vela.Runtime;
using static DuckDB.NET.Native.NativeMethods.Query;

[assembly: System.Runtime.CompilerServices.DisableRuntimeMarshalling]

namespace Vela.DuckDb;

// A cursor owns one result and at most one materialized chunk. No vector or
// string pointer may escape the current row. Mixing legacy value APIs with the
// chunk API can silently lose UUID, decimal or binary columns.
internal sealed class NativeDuckReader : DbDataReader
{
    private DuckDBResult _result;
    private DuckDBDataChunk? _chunk;
    private int _row = -1;
    private int _size;
    private bool _closed;

    internal NativeDuckReader(DuckDBResult result)
    {
        _result = result;
        FieldCount = checked((int)DuckDBColumnCount(ref _result));
        RecordsAffected = checked((int)DuckDBRowsChanged(ref _result));
        HasRows = Advance();
    }

    private bool Advance()
    {
        _chunk?.Dispose();
        _chunk = DuckDBFetchChunk(_result);
        _size = _chunk.IsInvalid ? 0 : checked((int)DuckDBDataChunkGetSize(_chunk));
        return _size > 0;
    }

    public override int FieldCount { get; }
    public override int RecordsAffected { get; }
    public override int Depth => 0;
    public override bool HasRows { get; }
    public override bool IsClosed => _closed;
    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));
    public override bool NextResult() => false;

    public override void Close()
    {
        if (!_closed)
        {
            _closed = true;
            _chunk?.Dispose();
            _chunk = null;
            DuckDBDestroyResult(ref _result);
        }
    }

    public override bool Read()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_size == 0) return false;
        if (++_row < _size) return true;
        _row = 0;
        return Advance();
    }

    private int Check(int ordinal)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ordinal, FieldCount);
        return ordinal;
    }

    public override unsafe bool IsDBNull(int ordinal)
    {
        Check(ordinal);
        if (_row < 0 || _row >= _size) throw new InvalidOperationException("No current row.");
        var mask = DuckDBVectorGetValidity(DuckDBDataChunkGetVector(_chunk!, ordinal));
        var missing = mask != null && (mask[_row >> 6] & (1UL << (_row & 63))) == 0;
        GC.KeepAlive(_chunk);
        return missing;
    }

    public override string GetName(int ordinal) => DuckDBColumnName(ref _result, Check(ordinal));
    public override int GetOrdinal(string name)
    {
        for (var i = 0; i < FieldCount; ++i)
        {
            if (GetName(i) == name) return i;
        }

        throw new ArgumentException("Unknown DuckDB column.", nameof(name));
    }

    public override string GetDataTypeName(int ordinal) => DuckDBColumnType(ref _result, Check(ordinal)).ToString();

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    public override Type GetFieldType(int ordinal) => DuckDBColumnType(ref _result, Check(ordinal)) switch
    {
        DuckDBType.Boolean => typeof(bool),
        DuckDBType.TinyInt or DuckDBType.SmallInt or DuckDBType.Integer => typeof(int),
        DuckDBType.UnsignedTinyInt or DuckDBType.UnsignedSmallInt or DuckDBType.UnsignedInteger => typeof(uint),
        DuckDBType.BigInt => typeof(long),
        DuckDBType.Float => typeof(float),
        DuckDBType.Double => typeof(double),
        DuckDBType.Blob => typeof(byte[]),
        DuckDBType.Uuid => typeof(Guid),
        DuckDBType.Date => typeof(DateOnly),
        DuckDBType.TimestampTz => typeof(DateTime),
        DuckDBType.Decimal => typeof(decimal),
        _ => typeof(string)
    };

    public override unsafe object GetValue(int ordinal)
    {
        if (IsDBNull(ordinal)) return DBNull.Value;
        var vector = DuckDBDataChunkGetVector(_chunk!, ordinal);
        var data = DuckDBVectorGetData(vector);
        if (data == null) throw new VelaIoException("Missing DuckDB vector.");
        try
        {
            return DuckDBColumnType(ref _result, ordinal) switch
            {
                DuckDBType.Boolean => ((byte*)data)[_row] != 0,
                DuckDBType.TinyInt => (int)((sbyte*)data)[_row],
                DuckDBType.SmallInt => (int)((short*)data)[_row],
                DuckDBType.Integer => ((int*)data)[_row],
                DuckDBType.UnsignedTinyInt => (uint)((byte*)data)[_row],
                DuckDBType.UnsignedSmallInt => (uint)((ushort*)data)[_row],
                DuckDBType.UnsignedInteger => ((uint*)data)[_row],
                DuckDBType.BigInt => ((long*)data)[_row],
                DuckDBType.Float => ((float*)data)[_row],
                DuckDBType.Double => ((double*)data)[_row],
                DuckDBType.Blob => Bytes(data).ToArray(),
                DuckDBType.Varchar => Encoding.UTF8.GetString(Bytes(data)),
                DuckDBType.Date => DateOnly.FromDayNumber(checked(((DuckDBDate*)data)[_row].Days + DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber)),
                DuckDBType.TimestampTz => VelaInstant.FromMicroseconds(((long*)data)[_row]) is { HasValue: true, Value: var instant }
                    ? instant.ToUtc() : throw new VelaIoException("Instant outside the years 1 to 9999."),
                DuckDBType.Uuid => ReadUuid(((DuckDBHugeInt*)data)[_row]),
                DuckDBType.Decimal => ReadDecimal(vector, data),
                _ => throw new VelaIoException($"Unsupported DuckDB column type '{GetDataTypeName(ordinal)}'.")
            };
        }
        finally
        {
            GC.KeepAlive(_chunk);
        }
    }

    private unsafe ReadOnlySpan<byte> Bytes(void* data)
    {
        // Short strings are inlined, so take a reference to the vector slot, never a copy.
        ref var value = ref ((DuckDBString*)data)[_row];
        return new ReadOnlySpan<byte>(value.Data, value.Length);
    }

    private static Guid ReadUuid(DuckDBHugeInt value)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value.Upper ^ long.MinValue);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], value.Lower);
        return new Guid(bytes, bigEndian: true);
    }

    private unsafe decimal ReadDecimal(nint vector, void* data)
    {
        using var type = DuckDBVectorGetColumnType(vector);
        var scale = DuckDBDecimalScale(type);
        Int128 units = DuckDBDecimalInternalType(type) switch
        {
            DuckDBType.SmallInt => ((short*)data)[_row],
            DuckDBType.Integer => ((int*)data)[_row],
            DuckDBType.BigInt => ((long*)data)[_row],
            DuckDBType.HugeInt => ((DuckDBHugeInt*)data)[_row].ToInt128(),
            _ => throw new VelaIoException("Unsupported decimal precision.")
        };
        var magnitude = Int128.Abs(units);
        while (scale > 28 || magnitude >> 96 != 0)
        {
            if (scale == 0 || magnitude % 10 != 0) throw new VelaIoException("Lossy decimal conversion.");
            magnitude /= 10;
            --scale;
        }

        return new decimal((int)magnitude, (int)(magnitude >> 32), (int)(magnitude >> 64), units < 0, scale);
    }

    public override int GetValues(object[] values)
    {
        var count = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < count; ++i) values[i] = GetValue(i);
        return count;
    }

    public override string GetString(int ordinal) => (string)GetValue(ordinal);
    public override int GetInt32(int ordinal) => (int)GetValue(ordinal);
    public override long GetInt64(int ordinal) => (long)GetValue(ordinal);
    public override double GetDouble(int ordinal) => (double)GetValue(ordinal);
    public override float GetFloat(int ordinal) => (float)GetValue(ordinal);
    public override bool GetBoolean(int ordinal) => (bool)GetValue(ordinal);
    public override short GetInt16(int ordinal) => checked((short)GetInt32(ordinal));
    public override byte GetByte(int ordinal) => checked((byte)GetInt32(ordinal));
    public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal);
    public override decimal GetDecimal(int ordinal) => (decimal)GetValue(ordinal);
    public override DateTime GetDateTime(int ordinal) => ((DateOnly)GetValue(ordinal)).ToDateTime(TimeOnly.MinValue);
    public override IEnumerator GetEnumerator() => new DbEnumerator(this, false);
    public override char GetChar(int ordinal) => throw new NotSupportedException();
    public override long GetBytes(int ordinal, long offset, byte[]? buffer, int start, int count) => throw new NotSupportedException();
    public override long GetChars(int ordinal, long offset, char[]? buffer, int start, int count) => throw new NotSupportedException();
}
#endif
