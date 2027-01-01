using System.Buffers;
using System.Text;

namespace Vela.Http.Graphql;

/// <summary>
/// Writes a response into one pooled UTF-8 buffer. An invalid value is removed again by truncating the buffer, and the
/// path of an error is known because objects and lists record their position while they are written.
/// </summary>
internal sealed class GraphqlResponse(string document) : IDisposable
{
    private const int MaximumErrors = 100;

    // Quotes, backslashes, and control characters.
    private static readonly SearchValues<char> Escaped = SearchValues.Create(
        [.. Enumerable.Range(0, 32).Select(static code => (char)code), '"', '\\']);

    private readonly record struct Segment(GraphqlPlanField? Field, int Index);

    private sealed record Error(string Message, GraphqlLocation? Location, Segment[] Path);

    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(4096);

    // Where the next check is: the end of the buffer or the limit, whichever comes first.
    private int _end = 4096;
    private int _limit = int.MaxValue;
    private Segment[] _path = new Segment[8];
    private int _depth;
    private List<Error>? _errors;

    public int Length { get; private set; }

    /// <summary>The context whose limits apply to the values.</summary>
    public GraphqlContext? Context { get; set; }

    public ReadOnlyMemory<byte> Content => _buffer.AsMemory(0, Length);
    public bool HasErrors => _errors is not null;

    public void Dispose()
    {
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
        Length = 0;
    }

    public void Truncate(int length) => Length = length;

    /// <summary>
    /// Sets the size in bytes that makes the next write fail. The client chooses the names of the fields and how many times each
    /// one is in the response, so its size can be much more than what the handlers return.
    /// </summary>
    public void Limit(int length)
    {
        _limit = length;
        _end = Math.Min(_buffer.Length, length);
    }

    /// <summary>Starts an object or a list and returns its level for <see cref="SetPath(int, int)"/>.</summary>
    public int Enter()
    {
        if (_depth == _path.Length)
        {
            Array.Resize(ref _path, _depth * 2);
        }

        return _depth++;
    }

    public void Leave() => _depth--;
    public void SetPath(int level, int index) => _path[level] = new(null, index);
    public void SetPath(int level, GraphqlPlanField field) => _path[level] = new(field, 0);

    /// <summary>Records an error at the value that is being written.</summary>
    public void AddError(string message)
    {
        if ((_errors ??= []).Count >= MaximumErrors)
        {
            return;
        }

        var path = _path.AsSpan(0, _depth).ToArray();
        var field = Array.FindLast(path, static segment => segment.Field is not null).Field;
        _errors.Add(new Error(message, field?.Location, path));
    }

    /// <summary>Records an error of the whole request.</summary>
    public void AddError(string message, GraphqlLocation? location)
    {
        if ((_errors ??= []).Count < MaximumErrors)
        {
            _errors.Add(new Error(message, location, []));
        }
    }

    public void Byte(byte value) => Reserve(1)[Length++] = value;

    public void Raw(ReadOnlySpan<byte> value)
    {
        value.CopyTo(Reserve(value.Length).AsSpan(Length));
        Length += value.Length;
    }

    public bool Number<T>(T value) where T : IUtf8SpanFormattable => Format(value, default);

    public bool Quoted<T>(T value, ReadOnlySpan<char> format = default) where T : IUtf8SpanFormattable
    {
        Byte((byte)'"');
        Format(value, format);
        Byte((byte)'"');
        return true;
    }

    private bool Format<T>(T value, ReadOnlySpan<char> format) where T : IUtf8SpanFormattable
    {
        int written;
        for (var size = 64; !value.TryFormat(Reserve(size).AsSpan(Length), out written, format, System.Globalization.CultureInfo.InvariantCulture); size *= 2)
        {
        }

        Length += written;
        return true;
    }

    public bool Base64(ReadOnlySpan<byte> value)
    {
        Byte((byte)'"');
        System.Buffers.Text.Base64.EncodeToUtf8(value, Reserve(System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(value.Length)).AsSpan(Length), out _, out var written);
        Length += written;
        Byte((byte)'"');
        return true;
    }

    public bool String(ReadOnlySpan<char> value)
    {
        Byte((byte)'"');
        while (true)
        {
            var next = value.IndexOfAny(Escaped);
            var plain = next < 0 ? value : value[..next];
            Length += Encoding.UTF8.GetBytes(plain, Reserve(Encoding.UTF8.GetMaxByteCount(plain.Length)).AsSpan(Length));
            if (next < 0)
            {
                break;
            }

            Escape(value[next]);
            value = value[(next + 1)..];
        }

        Byte((byte)'"');
        return true;
    }

    private void Escape(char value)
    {
        switch (value)
        {
            case '"': Raw("\\\""u8); break;
            case '\\': Raw("\\\\"u8); break;
            case '\n': Raw("\\n"u8); break;
            case '\r': Raw("\\r"u8); break;
            case '\t': Raw("\\t"u8); break;
            default:
                Raw("\\u00"u8);
                Raw([(byte)(value < 16 ? '0' : '1'), "0123456789abcdef"u8[value & 15]]);
                break;
        }
    }

    /// <summary>Writes <c>"errors":[...]</c>.</summary>
    public void WriteErrors()
    {
        var places = FindPlaces();
        Raw("\"errors\":["u8);
        for (var index = 0; index < _errors!.Count; index++)
        {
            var error = _errors[index];
            Raw(index == 0 ? "{\"message\":"u8 : ",{\"message\":"u8);
            String(error.Message);
            if (error.Location is { } location)
            {
                var (line, column) = places[location.Offset];
                Raw(",\"locations\":[{\"line\":"u8);
                Number(line);
                Raw(",\"column\":"u8);
                Number(column);
                Raw("}]"u8);
            }

            if (error.Path.Length != 0)
            {
                Raw(",\"path\":["u8);
                for (var segment = 0; segment < error.Path.Length; segment++)
                {
                    if (segment != 0)
                    {
                        Byte((byte)',');
                    }

                    if (error.Path[segment].Field is { } field)
                    {
                        String(field.Name);
                    }
                    else
                    {
                        Number(error.Path[segment].Index);
                    }
                }

                Byte((byte)']');
            }

            Byte((byte)'}');
        }

        Byte((byte)']');
    }

    /// <summary>Finds the line and the column of every error. It reads the document once, because many errors can be in a long one.</summary>
    private Dictionary<int, (int Line, int Column)> FindPlaces()
    {
        var places = new Dictionary<int, (int Line, int Column)>();
        var line = 1;
        var start = 0;
        var position = 0;
        foreach (var offset in _errors!.Where(static error => error.Location is not null).Select(static error => error.Location!.Value.Offset).Distinct().Order())
        {
            var end = Math.Min(offset, document.Length);
            while (document.AsSpan(position, end - position).IndexOfAny('\r', '\n') is >= 0 and var length)
            {
                position += length + 1;
                if (document.AsSpan(position - 1).StartsWith("\r\n"))
                {
                    // The line ends after both characters.
                    continue;
                }

                line++;
                start = position;
            }

            position = end;
            places.Add(offset, (line, end - start + 1));
        }

        return places;
    }

    private byte[] Reserve(int count)
    {
        if (_end - Length < count)
        {
            Grow(count);
        }

        return _buffer;
    }

    private void Grow(int count)
    {
        if (Length >= _limit)
        {
            throw new GraphqlLimitException($"The response has more than {_limit} bytes. Request fewer fields or items.");
        }

        if (_buffer.Length - Length < count)
        {
            var larger = ArrayPool<byte>.Shared.Rent(Math.Max(checked(Length + count), (int)Math.Min(_buffer.Length * 2L, Array.MaxLength)));
            _buffer.AsSpan(0, Length).CopyTo(larger);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = larger;
            _end = Math.Min(larger.Length, _limit);
        }
    }
}
