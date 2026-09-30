using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Vela.LanguageServer;

/// <summary>Outcome of reading one Content-Length framed message.</summary>
internal enum LspFrameKind
{
    /// <summary>A complete body is available in <see cref="LspFrame.Body"/>.</summary>
    Message,

    /// <summary>The input ended (possibly mid-frame); no further frames follow.</summary>
    EndOfStream,

    /// <summary>The header block had no usable Content-Length; nothing past the headers was consumed.</summary>
    InvalidContentLength,

    /// <summary>The Content-Length exceeded the limit; the body was skipped without being buffered.</summary>
    ContentTooLarge,
}

/// <summary>One framed message; <see cref="Body"/> is only valid until the reader is used again.</summary>
internal readonly record struct LspFrame(LspFrameKind Kind, ReadOnlyMemory<byte> Body, long ContentLength);

/// <summary>
/// Reads LSP base-protocol frames with buffered async I/O. Headers are parsed in place from a pooled read buffer,
/// bodies that fit are sliced from that buffer and larger ones are read into an array rented per message.
/// </summary>
internal sealed class LspMessageReader : IDisposable
{
    /// <summary>Largest Content-Length accepted by default (64 MiB).</summary>
    public const int DefaultMaxContentLength = 64 * 1024 * 1024;

    /// <summary>Size of the pooled read buffer; also the longest header line that is not discarded.</summary>
    internal const int ReadBufferSize = 8 * 1024;

    private readonly Stream _stream;
    private readonly int _maxContentLength;
    private byte[] _buffer;
    private byte[]? _rentedBody;
    private int _start;
    private int _end;
    private bool _endOfStream;

    public LspMessageReader(Stream stream, int maxContentLength = DefaultMaxContentLength)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(maxContentLength);
        _stream = stream;
        _maxContentLength = maxContentLength;
        _buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
    }

    private static ReadOnlySpan<byte> ContentLengthName => "Content-Length"u8;

    /// <summary>Reads the next frame, releasing the body of the previous one.</summary>
    /// <remarks>The pooling builder keeps the per-message await on the input from allocating a state machine.</remarks>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<LspFrame> ReadAsync(CancellationToken cancellationToken)
    {
        ReleaseBody();

        var header = default(HeaderState);
        while (!TryReadHeaders(ref header))
        {
            if (!await FillAsync(cancellationToken).ConfigureAwait(false))
            {
                return new LspFrame(LspFrameKind.EndOfStream, default, 0);
            }
        }

        if (!header.HasContentLength)
        {
            return new LspFrame(LspFrameKind.InvalidContentLength, default, -1);
        }

        var contentLength = header.ContentLength;
        if (contentLength > _maxContentLength)
        {
            await SkipAsync(contentLength, cancellationToken).ConfigureAwait(false);
            return new LspFrame(LspFrameKind.ContentTooLarge, default, contentLength);
        }

        var length = (int)contentLength;
        if (length <= _buffer.Length)
        {
            while (_end - _start < length)
            {
                if (!await FillAsync(cancellationToken).ConfigureAwait(false))
                {
                    return new LspFrame(LspFrameKind.EndOfStream, default, 0);
                }
            }

            var body = _buffer.AsMemory(_start, length);
            _start += length;
            return new LspFrame(LspFrameKind.Message, body, contentLength);
        }

        var rented = ArrayPool<byte>.Shared.Rent(length);
        _rentedBody = rented;
        var buffered = _end - _start;
        _buffer.AsSpan(_start, buffered).CopyTo(rented);
        _start = 0;
        _end = 0;

        var remaining = length - buffered;
        var read = await _stream.ReadAtLeastAsync(
            rented.AsMemory(buffered, remaining),
            remaining,
            throwOnEndOfStream: false,
            cancellationToken).ConfigureAwait(false);
        if (read < remaining)
        {
            _endOfStream = true;
            return new LspFrame(LspFrameKind.EndOfStream, default, 0);
        }

        return new LspFrame(LspFrameKind.Message, rented.AsMemory(0, length), contentLength);
    }

    /// <summary>Returns the rented body of the last frame, if any, to the pool.</summary>
    public void ReleaseBody()
    {
        if (_rentedBody is { } body)
        {
            _rentedBody = null;
            ArrayPool<byte>.Shared.Return(body);
        }
    }

    public void Dispose()
    {
        ReleaseBody();
        var buffer = _buffer;
        _buffer = [];
        _start = 0;
        _end = 0;
        if (buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Consumes buffered header lines; returns <see langword="true"/> once the blank line ending the block is seen.</summary>
    private bool TryReadHeaders(ref HeaderState header)
    {
        while (true)
        {
            var pending = _buffer.AsSpan(_start, _end - _start);
            var newline = pending.IndexOf((byte)'\n');
            if (newline < 0)
            {
                if (pending.Length == _buffer.Length)
                {
                    // No valid header line is this long: drop it and resume after the next line break.
                    header.SawHeader = true;
                    header.SkippingLine = true;
                    _start = 0;
                    _end = 0;
                }

                return false;
            }

            var line = pending[..newline];
            _start += newline + 1;
            if (header.SkippingLine)
            {
                header.SkippingLine = false;
                continue;
            }

            if (!line.IsEmpty && line[^1] == (byte)'\r')
            {
                line = line[..^1];
            }

            if (line.IsEmpty)
            {
                // Blank lines before the first header are tolerated rather than reported as empty frames.
                if (header.SawHeader)
                {
                    return true;
                }

                continue;
            }

            header.SawHeader = true;
            ParseHeaderLine(line, ref header);
        }
    }

    private static void ParseHeaderLine(ReadOnlySpan<byte> line, ref HeaderState header)
    {
        var colon = line.LastIndexOf((byte)':');
        if (colon < 0)
        {
            return;
        }

        // The name is matched as a suffix so the reader resynchronises when an unframed body (left behind by an
        // invalid Content-Length) runs straight into the next header on the same line, e.g. `{...}Content-Length: 5`.
        var name = line[..colon].TrimEnd(" \t"u8);
        var nameStart = name.Length - ContentLengthName.Length;
        if (nameStart < 0
            || !Ascii.EqualsIgnoreCase(name[nameStart..], ContentLengthName)
            || (nameStart > 0 && IsTokenByte(name[nameStart - 1])))
        {
            return;
        }

        var value = line[(colon + 1)..].Trim(" \t"u8);
        header.HasContentLength = long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var length);
        header.ContentLength = length;
    }

    private static bool IsTokenByte(byte value) => value is (byte)'-' or (byte)'_' || char.IsAsciiLetterOrDigit((char)value);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        if (_endOfStream)
        {
            return false;
        }

        if (_start > 0)
        {
            _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
            _end -= _start;
            _start = 0;
        }

        var read = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            _endOfStream = true;
            return false;
        }

        _end += read;
        return true;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask SkipAsync(long count, CancellationToken cancellationToken)
    {
        var buffered = (int)Math.Min(count, _end - _start);
        _start += buffered;
        var remaining = count - buffered;
        if (remaining > 0)
        {
            _start = 0;
            _end = 0;
        }

        while (remaining > 0)
        {
            var read = await _stream.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                _endOfStream = true;
                return;
            }

            if (read > remaining)
            {
                // Keep the bytes that belong to the next frame.
                _start = (int)remaining;
                _end = read;
                return;
            }

            remaining -= read;
        }
    }

    private struct HeaderState
    {
        public bool SawHeader;
        public bool SkippingLine;
        public bool HasContentLength;
        public long ContentLength;
    }
}
