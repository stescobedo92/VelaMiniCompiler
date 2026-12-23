using System.Buffers;
using System.Buffers.Text;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>One archive listed in targets metadata.</summary>
internal readonly record struct SignedTarget(string Name, string Version, long Length, string Sha256, bool Listed)
{
    public string Path => TufVerifier.BuildArchiveTargetPath(Name, Version);
}

internal enum TargetChangeKind
{
    Add,
    Update,
    Remove
}

/// <summary>What one publication, listing change or removal does to the signed list.</summary>
internal readonly record struct TargetChange(TargetChangeKind Kind, SignedTarget Target);

/// <summary>
/// The signed list of every published version, as the exact bytes that clients receive.
/// </summary>
/// <remarks>
/// The document is written directly in canonical form (sorted members, no whitespace), so the bytes served are the bytes
/// signed. The next document copies the entries of this one around what changed: only the copy and the hash of the signature
/// grow with the registry, and no version is read from the database again. Everything but the signature follows from the
/// database rows, so another process can rebuild the same bytes with <see cref="Restore"/>.
/// </remarks>
internal sealed class TargetsDocument
{
    // Names, versions and digests are validated ASCII without quotes or backslashes, so nothing needs escaping, and a quote
    // in the entries always belongs to the structure.
    private static ReadOnlySpan<byte> LastMember => "\"length\":"u8;

    private const int SignatureLength = 88; // 64 bytes in base64
    private const int MaxEntryOverhead = 170;
    private const int MaxFrameLength = 512;

    private readonly int _entriesStart;
    private readonly int _entriesLength;
    private readonly Lazy<byte[]> _compressed;

    private TargetsDocument(
        ReadOnlyMemory<byte> content, int entriesStart, int entriesLength, int version, DateTimeOffset expires, string keyId, string signature)
    {
        Content = content;
        _entriesStart = entriesStart;
        _entriesLength = entriesLength;
        Version = version;
        Expires = expires;
        KeyId = keyId;
        Signature = signature;
        // Every signature has a random part, so it identifies the document without hashing the content once more.
        ETag = $"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(signature)))}\"";
        _compressed = new Lazy<byte[]>(Compress);
    }

    public ReadOnlyMemory<byte> Content { get; }

    /// <summary>Gets the content compressed with gzip, once for every client that accepts it.</summary>
    public byte[] Compressed => _compressed.Value;

    public int Version { get; }

    public DateTimeOffset Expires { get; }

    public string KeyId { get; }

    /// <summary>Gets the signature in base64; it names this document in the database.</summary>
    public string Signature { get; }

    public string ETag { get; }

    private ReadOnlySpan<byte> Entries => Content.Span.Slice(_entriesStart, _entriesLength);

    /// <summary>Signs a complete list, ordered by target path in ordinal order.</summary>
    public static TargetsDocument Sign(IReadOnlyCollection<SignedTarget> targets, int version, DateTimeOffset expires, TufSigningKey key) =>
        Write(MaxLength(targets), version, expires, key.Id, key, null, output => WriteAll(output, targets));

    /// <summary>Rebuilds a document that was signed before from its rows and its stored signature.</summary>
    public static TargetsDocument Restore(IReadOnlyCollection<SignedTarget> targets, int version, DateTimeOffset expires, string keyId, string signature) =>
        Write(MaxLength(targets), version, expires, keyId, null, signature, output => WriteAll(output, targets));

    /// <summary>Signs the entries of this document after <paramref name="changes"/>.</summary>
    public TargetsDocument With(IReadOnlyCollection<TargetChange> changes, int version, DateTimeOffset expires, TufSigningKey key) =>
        Write(_entriesLength + MaxLength(changes.Select(static change => change.Target)), version, expires, key.Id, key, null, output => Splice(output, changes));

    /// <summary>The most bytes that <paramref name="target"/> adds to the document.</summary>
    public static int MaxLength(SignedTarget target) => target.Name.Length + target.Version.Length + MaxEntryOverhead;

    private static int MaxLength(IEnumerable<SignedTarget> targets) => targets.Sum(static target => MaxLength(target));

    private static TargetsDocument Write(
        int entriesCapacity, int version, DateTimeOffset expires, string keyId, TufSigningKey? key, string? signature, Action<ArrayBufferWriter<byte>> writeEntries)
    {
        var output = new ArrayBufferWriter<byte>(MaxFrameLength + entriesCapacity);
        output.Write("{\"signatures\":[{\"keyid\":\""u8);
        Write(output, keyId);
        output.Write("\",\"sig\":\""u8);
        var signatureStart = output.WrittenCount;
        Write(output, signature ?? new string('=', SignatureLength));
        output.Write("\"}],\"signed\":"u8);
        var signedStart = output.WrittenCount;
        output.Write("{\"_type\":\"targets\",\"expires\":\""u8);
        Write(output, TufDocuments.FormatTime(expires));
        output.Write("\",\"spec_version\":\"1.0\",\"targets\":{"u8);
        var entriesStart = output.WrittenCount;
        writeEntries(output);
        var entriesLength = output.WrittenCount - entriesStart;
        output.Write("},\"version\":"u8);
        Write(output, version);
        output.Write("}"u8);
        if (key is not null)
        {
            signature = Convert.ToBase64String(key.Sign(output.WrittenSpan[signedStart..]));
            Encoding.ASCII.GetBytes(signature, MemoryMarshal.AsMemory(output.WrittenMemory).Span.Slice(signatureStart, SignatureLength));
        }

        output.Write("}"u8);
        return new TargetsDocument(output.WrittenMemory, entriesStart, entriesLength, version, expires, keyId, signature!);
    }

    private static void WriteAll(ArrayBufferWriter<byte> output, IReadOnlyCollection<SignedTarget> targets)
    {
        var first = true;
        foreach (var target in targets)
        {
            WriteEntry(output, target, first);
            first = false;
        }
    }

    private void Splice(ArrayBufferWriter<byte> output, IReadOnlyCollection<TargetChange> changes)
    {
        var entries = Entries;
        var start = output.WrittenCount;
        var copied = 0;
        foreach (var (path, change) in changes.Select(static change => (change.Target.Path, change)).OrderBy(static item => item.Path, StringComparer.Ordinal))
        {
            var (from, to) = Find(entries, Encoding.ASCII.GetBytes(path));
            Copy(output, entries[copied..from], start);
            copied = to;
            if (change.Kind != TargetChangeKind.Remove)
            {
                WriteEntry(output, change.Target, output.WrittenCount == start);
            }
        }

        Copy(output, entries[copied..], start);
    }

    /// <summary>Copies whole entries, without the comma that separated them from what is not copied.</summary>
    private static void Copy(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> entries, int start)
    {
        entries = entries.TrimEnd((byte)',');
        if (entries.Length != 0)
        {
            if (output.WrittenCount != start)
            {
                output.Write(","u8);
            }

            output.Write(entries);
        }
    }

    private static void WriteEntry(ArrayBufferWriter<byte> output, SignedTarget target, bool first)
    {
        output.Write(first ? "\""u8 : ",\""u8);
        Write(output, target.Path);
        output.Write("\":{"u8);
        if (!target.Listed)
        {
            output.Write("\"custom\":{\"unlisted\":true},"u8);
        }

        output.Write("\"hashes\":{\"sha256\":\""u8);
        Write(output, target.Sha256);
        output.Write("\"},"u8);
        output.Write(LastMember);
        Write(output, target.Length);
        output.Write("}"u8);
    }

    /// <summary>Finds the bytes of the entry for <paramref name="path"/>, or the empty range where it belongs, by bisection.</summary>
    private static (int From, int To) Find(ReadOnlySpan<byte> entries, ReadOnlySpan<byte> path)
    {
        var (low, high) = (0, entries.Length);
        while (low < high)
        {
            var from = EntryAt(entries, low, low + ((high - low) / 2));
            var to = from + entries[from..].IndexOf(LastMember);
            to += entries[to..].IndexOf((byte)'}') + 1;
            to = Math.Min(to + 1, entries.Length); // the comma
            var key = entries[(from + 1)..to];
            var order = key[..key.IndexOf((byte)'"')].SequenceCompareTo(path);
            if (order == 0)
            {
                return (from, to);
            }

            (low, high) = order < 0 ? (to, high) : (low, from);
        }

        return (low, low);
    }

    /// <summary>Finds where the entry that contains <paramref name="position"/> starts; <paramref name="low"/> is the start of one.</summary>
    private static int EntryAt(ReadOnlySpan<byte> entries, int low, int position)
    {
        var before = entries[low..position];
        for (var last = before.LastIndexOf(LastMember); last >= 0; last = before[..last].LastIndexOf(LastMember))
        {
            var next = low + last + entries[(low + last)..].IndexOf((byte)'}') + 2;
            if (next <= position)
            {
                return next;
            }
        }

        return low;
    }

    private byte[] Compress()
    {
        using var output = new MemoryStream(Content.Length / 4);
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
        {
            gzip.Write(Content.Span);
        }

        return output.ToArray();
    }

    private static void Write(ArrayBufferWriter<byte> output, string ascii) =>
        output.Advance(Encoding.ASCII.GetBytes(ascii, output.GetSpan(ascii.Length)));

    private static void Write(ArrayBufferWriter<byte> output, long number)
    {
        _ = Utf8Formatter.TryFormat(number, output.GetSpan(20), out var written);
        output.Advance(written);
    }
}
