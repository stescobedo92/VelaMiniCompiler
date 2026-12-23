using System.Buffers.Binary;
using System.Text;

namespace Vela.App;

/// <summary>One change of the screen. The numbers are part of the format that every host reads.</summary>
internal enum PatchOperation : byte
{
    /// <summary><c>id, kind</c>: creates a view that is not on the screen yet.</summary>
    Create = 1,

    /// <summary><c>id, text</c></summary>
    Text = 2,

    /// <summary><c>id, text</c></summary>
    Value = 3,

    /// <summary><c>id, number</c></summary>
    Number = 4,

    /// <summary><c>id, flags</c></summary>
    Style = 5,

    /// <summary><c>id, count, text…</c></summary>
    Options = 6,

    /// <summary><c>parent, id, index</c>: the view is not inside another one at that moment.</summary>
    Insert = 7,

    /// <summary><c>id</c>: takes the view out of its parent to insert it again.</summary>
    Detach = 8,

    /// <summary><c>id</c>: removes the view and everything inside it for good.</summary>
    Remove = 9
}

/// <summary>Writes changes as little-endian integers of 32 bits and UTF-8 texts with their length first.</summary>
internal sealed class PatchWriter
{
    private byte[] _buffer = new byte[1024];
    private int _length;

    public Span<byte> Written => _buffer.AsSpan(0, _length);

    public void Clear() => _length = 0;

    public void Write(PatchOperation operation, int id)
    {
        var target = Reserve(5);
        target[0] = (byte)operation;
        BinaryPrimitives.WriteInt32LittleEndian(target[1..], id);
    }

    public void Write(PatchOperation operation, int id, ViewKind kind)
    {
        Write(operation, id);
        Reserve(1)[0] = (byte)kind;
    }

    public void Write(PatchOperation operation, int id, int number)
    {
        Write(operation, id);
        Write(number);
    }

    public void Write(PatchOperation operation, int id, string text)
    {
        Write(operation, id);
        Write(text);
    }

    public void Write(int number) => BinaryPrimitives.WriteInt32LittleEndian(Reserve(4), number);

    public void Write(string text)
    {
        var length = Encoding.UTF8.GetByteCount(text);
        Write(length);
        Encoding.UTF8.GetBytes(text, Reserve(length));
    }

    private Span<byte> Reserve(int count)
    {
        var start = _length;
        var end = checked(start + count);
        if (end > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(end, _buffer.Length * 2));
        }

        _length = end;
        return _buffer.AsSpan(start, count);
    }
}
