using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Vela.Core.Parsing;
using Vela.Core.Source;

namespace Vela.Backend;

/// <summary>
/// Reuses parsed files within a session, and the generated code of function and method bodies within a session or, with
/// <see cref="Open"/>, between compiler processes. Bodies are found by <see cref="DeclarationFingerprints"/>, so an
/// entry never has to be invalidated: a change to anything that a body depends on gives it another key.
/// </summary>
public sealed class VelaSyntaxCache
{
    private const int HeaderLength = sizeof(ulong) + 16 + sizeof(int);
    private const int EntryLength = 16 + sizeof(int);
    private const ulong Magic = 0x3130_4344_414C_4556; // "VELADC01"
    private const char EndOfSummary = '\0';

    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private Dictionary<UInt128, Body> _previous = [];
    private Dictionary<UInt128, Body> _current = [];
    private byte[] _stored = [];
    private int _storedCount;
    private string? _path;
    private UInt128 _compiler;
    private bool _hasNewBodies;

    /// <summary>
    /// Source length from which a stored cache saves time. Reading and checking the file costs more than emitting a
    /// smaller program again.
    /// </summary>
    public const int MinimumStoredSourceLength = 128 * 1024;

    /// <summary>Number of function and method bodies reused in the last emission.</summary>
    public int ReusedFunctions { get; private set; }

    /// <summary>
    /// Opens the cache stored at <paramref name="path"/>. A missing or damaged file, or one written by another build of
    /// the compiler, gives an empty cache.
    /// </summary>
    public static VelaSyntaxCache Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var cache = new VelaSyntaxCache { _path = path, _compiler = CompilerIdentity() };
        try
        {
            if (File.Exists(path))
            {
                cache.Load(File.ReadAllBytes(path));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The cache only saves time. The program compiles in full without it.
        }

        return cache;
    }

    /// <summary>Stores the bodies of the last emission when they changed. The file is replaced atomically.</summary>
    public void Persist()
    {
        if (_path is null || (!_hasNewBodies && _current.Count == _storedCount))
        {
            return;
        }

        // The bodies that come from the stored file already have their summaries in it.
        var summaries = _current.Where(static item => item.Value.Text is not null)
            .ToDictionary(static item => item.Key, static item => item.Value.Summary!.Write() + EndOfSummary);
        var characters = summaries.Values.Sum(static summary => (long)summary.Length);
        foreach (var body in _current.Values)
        {
            characters += body.Text?.Length ?? body.Length;
        }

        // An emission that stopped early has no bodies, and the stored ones may serve the next attempt. Offsets are
        // 32-bit, so a program beyond that size is emitted from source.
        if (characters == 0 || characters > int.MaxValue / 4)
        {
            return;
        }

        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            using (var file = File.OpenHandle(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                RandomAccess.Write(file, Serialize(summaries), 0);
            }

            File.Move(temporary, _path, overwrite: true);
            _hasNewBodies = false;
            _storedCount = _current.Count;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another compiler may be reading the file. Its bodies stay valid and this run already finished.
            VelaBuildCache.InvalidateStamp(temporary);
        }
    }

    internal ParseResult? Find(SourceText source, int start, string? package) =>
        _entries.TryGetValue(source.FilePath, out var entry) && entry.Start == start && entry.Text == source.Text &&
        entry.Package == package ? entry.Result : null;

    internal void Remember(SourceText source, int start, string? package, ParseResult result) =>
        _entries[source.FilePath] = new Entry(source.Text, start, package, result);

    internal void ReplaceSyntax(VelaSyntaxCache next)
    {
        _entries = next._entries;
        ReusedFunctions = 0;
    }

    /// <summary>Starts an emission. Bodies that the previous one did not use are dropped here.</summary>
    internal void BeginEmission()
    {
        if (_current.Count != 0)
        {
            (_previous, _current) = (_current, _previous);
            _current.Clear();
        }

        _current.EnsureCapacity(_previous.Count);
    }

    /// <summary>Writes the code stored for a key and returns the summary that was saved with it, or null if there is none.</summary>
    internal BodySummary? TryReuse(UInt128 key, CodeWriter writer)
    {
        if (!_previous.TryGetValue(key, out var body))
        {
            return null;
        }

        if (body.Text is { } text)
        {
            writer.AppendGenerated(text);
        }
        else
        {
            var bytes = _stored.AsSpan(body.Offset, body.Length);
            var end = bytes.IndexOf((byte)EndOfSummary);
            body = body with { Summary = body.Summary ?? BodySummary.Read(Encoding.UTF8.GetString(bytes[..end])) };
            var characters = ArrayPool<char>.Shared.Rent(bytes.Length);
            var count = Encoding.UTF8.GetChars(bytes[(end + 1)..], characters);
            writer.AppendGenerated(characters.AsSpan(0, count));
            ArrayPool<char>.Shared.Return(characters);
        }

        _current[key] = body;
        ReusedFunctions++;
        return body.Summary;
    }

    /// <summary>Stores the code of a body and its summary.</summary>
    internal void Save(UInt128 key, BodySummary summary, string code)
    {
        _current[key] = new Body(code, 0, 0, summary);
        _hasNewBodies = true;
    }

    private void Load(byte[] data)
    {
        var content = data.AsSpan();
        if (content.Length < HeaderLength + sizeof(uint)
            || BinaryPrimitives.ReadUInt64LittleEndian(content) != Magic
            || BinaryPrimitives.ReadUInt128LittleEndian(content[sizeof(ulong)..]) != _compiler
            || BinaryPrimitives.ReadUInt32LittleEndian(content[^sizeof(uint)..]) != Checksum(content[..^sizeof(uint)]))
        {
            return;
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(content[(HeaderLength - sizeof(int))..]);
        var offset = HeaderLength + (long)count * EntryLength;
        if (count < 0 || offset > content.Length - sizeof(uint))
        {
            return;
        }

        var bodies = new Dictionary<UInt128, Body>(count);
        for (var index = 0; index < count; index++)
        {
            var entry = content.Slice(HeaderLength + index * EntryLength, EntryLength);
            var length = BinaryPrimitives.ReadInt32LittleEndian(entry[16..]);
            if (length < 0 || offset + length > content.Length - sizeof(uint))
            {
                return;
            }

            bodies[BinaryPrimitives.ReadUInt128LittleEndian(entry)] = new Body(null, (int)offset, length, null);
            offset += length;
        }

        _stored = data;
        _storedCount = count;
        _previous = bodies;
    }

    private byte[] Serialize(Dictionary<UInt128, string> summaries)
    {
        var length = HeaderLength + _current.Count * EntryLength + sizeof(uint);
        foreach (var (key, body) in _current)
        {
            if (body.Text is { } text)
            {
                length += Encoding.UTF8.GetByteCount(summaries[key]) + Encoding.UTF8.GetByteCount(text);
            }
            else
            {
                length += body.Length;
            }
        }

        var data = GC.AllocateUninitializedArray<byte>(length);
        BinaryPrimitives.WriteUInt64LittleEndian(data, Magic);
        BinaryPrimitives.WriteUInt128LittleEndian(data.AsSpan(sizeof(ulong)), _compiler);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(HeaderLength - sizeof(int)), _current.Count);
        var entry = HeaderLength;
        var offset = HeaderLength + _current.Count * EntryLength;
        foreach (var (key, body) in _current)
        {
            int size;
            if (body.Text is { } text)
            {
                size = Encoding.UTF8.GetBytes(summaries[key], data.AsSpan(offset));
                size += Encoding.UTF8.GetBytes(text, data.AsSpan(offset + size));
            }
            else
            {
                _stored.AsSpan(body.Offset, body.Length).CopyTo(data.AsSpan(offset));
                size = body.Length;
            }

            BinaryPrimitives.WriteUInt128LittleEndian(data.AsSpan(entry), key);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(entry + 16), size);
            entry += EntryLength;
            offset += size;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), Checksum(data.AsSpan(0, offset)));
        return data;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        var checksum = uint.MaxValue;
        foreach (var block in MemoryMarshal.Cast<byte, ulong>(data))
        {
            checksum = BitOperations.Crc32C(checksum, block);
        }

        foreach (var value in data[(data.Length & ~7)..])
        {
            checksum = BitOperations.Crc32C(checksum, value);
        }

        return checksum;
    }

    /// <summary>
    /// Identifies this build by the files that contain the compiler, because development builds keep one version. A
    /// native build has no separate assembly and is identified by its executable.
    /// </summary>
    private static UInt128 CompilerIdentity()
    {
        var assembly = Path.Combine(AppContext.BaseDirectory, "Vela.Backend.dll");
        var core = Path.Combine(AppContext.BaseDirectory, "Vela.Core.dll");
        var key = VelaBuildCache.Key(
            typeof(VelaCompiler).Assembly.FullName ?? string.Empty,
            VelaBuildCache.FileStamp(assembly) ?? VelaBuildCache.FileStamp(Environment.ProcessPath ?? assembly) ?? string.Empty,
            VelaBuildCache.FileStamp(core) ?? string.Empty);
        return UInt128.Parse(key, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed record Entry(string Text, int Start, string? Package, ParseResult Result);

    /// <summary>
    /// Generated code: a string from this session, or a range of UTF-8 in the stored file, where the summary and a null character
    /// come first. The summary is null until that range is read.
    /// </summary>
    private readonly record struct Body(string? Text, int Offset, int Length, BodySummary? Summary);
}
