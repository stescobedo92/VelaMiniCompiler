using System.Buffers;
using System.Text;
using System.Text.Unicode;
using Vela.Runtime;

namespace Vela.Http;

/// <summary>A request or response can escape its handler. Only owned bytes, never the pool or the connection, escape with it.</summary>
internal struct HttpBody : IEquatable<HttpBody>
{
    private string? _text;
    internal byte[]? Utf8Bytes { get; }

    internal HttpBody(string text) => _text = text;
    internal HttpBody(byte[] bytes) => Utf8Bytes = bytes;

    internal string Text => _text ??= Encoding.UTF8.GetString(Utf8Bytes!);

    // A response is a value in Vela. Its representation and whether anyone read its text are not part of its identity.
    public bool Equals(HttpBody other) => Text == other.Text;
    public override bool Equals(object? obj) => obj is HttpBody other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Text);

    internal Option<T> Deserialize<T, TFormat>() where TFormat : struct, IVelaJson<T> =>
        Utf8Bytes is null ? VelaJson.Deserialize<T, TFormat>(Text)
            : VelaJson.TryRead<T, TFormat>(Utf8Bytes, out var value) ? Option.Some(value) : default;

    internal Result<T, string> Read<T, TFormat>(bool isPartial) where TFormat : struct, IVelaJson<T> =>
        Utf8Bytes is null ? VelaJson.Read<T, TFormat>(Text, isPartial) : VelaJson.ReadUtf8<T, TFormat>(Utf8Bytes, isPartial);

    /// <summary>Returns null on overflow. The cap counts actual bytes after decompression, not the untrusted Content-Length.</summary>
    internal static async ValueTask<HttpBody?> ReadAsync(Stream stream, long? declared, int limit, bool request, bool keepUtf8,
        CancellationToken cancellation)
    {
        // Start small even when the sender claims the body is large.
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(declared ?? 4096, 4096) + 1);
        var length = 0;
        try
        {
            while (length < limit)
            {
                if (length == buffer.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent(Math.Min(length * 2, limit));
                    buffer.CopyTo(larger, 0);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    buffer = larger;
                }

                var available = Math.Min(buffer.Length, limit) - length;
                var read = await stream.ReadAsync(buffer.AsMemory(length, available), cancellation).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                length += read;
            }

            // At the limit, probe for EOF without doubling a potentially 64 MiB buffer.
            if (length == limit && await stream.ReadAsync(new byte[1], cancellation).ConfigureAwait(false) != 0)
            {
                return null;
            }

            var bytes = buffer.AsSpan(0, length);
            if (request && bytes.StartsWith(Encoding.UTF8.Preamble))
            {
                bytes = bytes[Encoding.UTF8.Preamble.Length..];
            }

            // The historical text path replaces malformed bytes, even inside a field skipped by read_partial.
            return keepUtf8 && Utf8.IsValid(bytes) ? new HttpBody(bytes.ToArray()) : new HttpBody(Encoding.UTF8.GetString(bytes));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
