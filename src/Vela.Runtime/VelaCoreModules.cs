using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Runtime;

#pragma warning disable CS1591 // The overload families are compiler intrinsics documented by Vela's core-module contract.

/// <summary>Provides cryptographic hashes and comparisons for explicitly imported Vela code.</summary>
public static partial class VelaCrypto
{
    /// <summary>Computes a lower-case hexadecimal SHA-256 digest of UTF-8 text.</summary>
    public static string Sha256(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Computes a lower-case hexadecimal HMAC-SHA256 digest of UTF-8 text.</summary>
    public static string HmacSha256(string key, string value) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(value)));

    /// <summary>
    /// Compares UTF-8 text in fixed time when both encoded inputs have equal length. The case of the letters counts, so
    /// <see cref="VerifyHmacSha256"/> is the one for a hexadecimal signature.
    /// </summary>
    public static bool ConstantTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    /// <summary>Creates a lower-case hexadecimal value from cryptographically secure random bytes.</summary>
    public static string RandomHex(int byteCount, string sourceLocation)
    {
        if (byteCount is < 1 or > 1_048_576)
        {
            throw new VelaFormatException("Crypto random byte count must be between 1 and 1048576.", sourceLocation);
        }

        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(byteCount));
    }
}

/// <summary>Provides ordinal, allocation-conscious text operations.</summary>
public static partial class VelaTextOperations
{
    /// <summary>Gets the UTF-16 code-unit length of a text value.</summary>
    public static int Length(string value) => value.Length;
    /// <summary>Returns whether text contains a value using ordinal comparison.</summary>
    public static bool Contains(string value, string search) => value.Contains(search, StringComparison.Ordinal);
    /// <summary>Returns whether text starts with a value using ordinal comparison.</summary>
    public static bool StartsWith(string value, string prefix) => value.StartsWith(prefix, StringComparison.Ordinal);
    /// <summary>Returns whether text ends with a value using ordinal comparison.</summary>
    public static bool EndsWith(string value, string suffix) => value.EndsWith(suffix, StringComparison.Ordinal);
    /// <summary>Trims Unicode whitespace from both text ends.</summary>
    public static string Trim(string value) => value.Trim();
    /// <summary>Applies invariant upper casing.</summary>
    public static string ToUpperInvariant(string value) => value.ToUpperInvariant();
    /// <summary>Applies invariant lower casing.</summary>
    public static string ToLowerInvariant(string value) => value.ToLowerInvariant();
    public static string FromInt(int value) => value.ToString(CultureInfo.InvariantCulture);
    public static string FromLong(long value) => value.ToString(CultureInfo.InvariantCulture);
    public static string FromDouble(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    public static string FromBool(bool value) => value ? "true" : "false";
    public static Option<int> TryParseInt(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? Option.Some(result) : Option.None<int>();
    public static Option<long> TryParseLong(string value) => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? Option.Some(result) : Option.None<long>();
    public static Option<double> TryParseDouble(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result) ? Option.Some(result) : Option.None<double>();
    public static Option<bool> TryParseBool(string value) => bool.TryParse(value, out var result) ? Option.Some(result) : Option.None<bool>();

    public static string FromCodePoint(int value, string sourceLocation)
    {
        try
        {
            return char.ConvertFromUtf32(value);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new VelaFormatException("Unicode code point is outside the valid range.", sourceLocation, exception);
        }
    }

    /// <summary>Returns a source-aware text slice.</summary>
    public static string Slice(string value, int start, int length, string sourceLocation)
    {
        if (start < 0 || length < 0 || start > value.Length - length)
        {
            throw new VelaIndexOutOfRangeException(start, value.Length, sourceLocation);
        }

        return value.Substring(start, length);
    }
}

/// <summary>Provides direct numeric helpers without boxing.</summary>
public static partial class VelaMath
{
    public static int Abs(int value, string location) => value < 0 ? VelaNumeric.Negate(value, location) : value;
    public static uint Abs(uint value) => value;
    public static long Abs(long value, string location) => value < 0 ? VelaNumeric.Negate(value, location) : value;
    public static float Abs(float value) => MathF.Abs(value);
    public static double Abs(double value) => Math.Abs(value);
    public static decimal Abs(decimal value) => decimal.Abs(value);
    public static int Min(int left, int right) => Math.Min(left, right);
    public static uint Min(uint left, uint right) => Math.Min(left, right);
    public static long Min(long left, long right) => Math.Min(left, right);
    public static float Min(float left, float right) => MathF.Min(left, right);
    public static double Min(double left, double right) => Math.Min(left, right);
    public static decimal Min(decimal left, decimal right) => Math.Min(left, right);
    public static int Max(int left, int right) => Math.Max(left, right);
    public static uint Max(uint left, uint right) => Math.Max(left, right);
    public static long Max(long left, long right) => Math.Max(left, right);
    public static float Max(float left, float right) => MathF.Max(left, right);
    public static double Max(double left, double right) => Math.Max(left, right);
    public static decimal Max(decimal left, decimal right) => Math.Max(left, right);
    public static int Clamp(int value, int minimum, int maximum, string location) => minimum > maximum ? throw WrongRange(location) : Math.Clamp(value, minimum, maximum);
    public static uint Clamp(uint value, uint minimum, uint maximum, string location) => minimum > maximum ? throw WrongRange(location) : Math.Clamp(value, minimum, maximum);
    public static long Clamp(long value, long minimum, long maximum, string location) => minimum > maximum ? throw WrongRange(location) : Math.Clamp(value, minimum, maximum);
    public static float Clamp(float value, float minimum, float maximum, string location) => minimum > maximum ? throw WrongRange(location) : Math.Clamp(value, minimum, maximum);
    public static double Clamp(double value, double minimum, double maximum, string location) => minimum > maximum ? throw WrongRange(location) : Math.Clamp(value, minimum, maximum);
    public static decimal Clamp(decimal value, decimal minimum, decimal maximum, string location) => minimum > maximum ? throw WrongRange(location) : Math.Clamp(value, minimum, maximum);
    public static double Sqrt(double value, string location)
    {
        // The root is not a number when the value is negative, and not finite when the value is not.
        var root = Math.Sqrt(value);
        return VelaNumeric.IsFinite(root) ? root : throw SqrtFailure(value, location);
    }

    private static VelaRuntimeException SqrtFailure(double value, string location) => value < 0d
        ? new VelaArithmeticException("square root of a negative value", location)
        : new VelaOverflowException("Double square root", location);

    public static double Pow(double left, double right, string location)
    {
        var result = Math.Pow(left, right);
        return double.IsFinite(result) ? result : throw new VelaOverflowException("Double exponentiation", location);
    }

    private static VelaArithmeticException WrongRange(string location) => new("clamp with a minimum greater than the maximum", location);
}

/// <summary>Provides wall-clock and monotonic timing primitives.</summary>
public static class VelaTime
{
    public static long UtcUnixMilliseconds() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static long MonotonicTicks() => Stopwatch.GetTimestamp();
    public static long ElapsedMilliseconds(long startTicks, long endTicks, string sourceLocation) => Elapsed(startTicks, endTicks, 1_000, sourceLocation);
    public static long ElapsedMicroseconds(long startTicks, long endTicks, string sourceLocation) => Elapsed(startTicks, endTicks, 1_000_000, sourceLocation);

    private static long Elapsed(long startTicks, long endTicks, long unitsPerSecond, string sourceLocation)
    {
        try
        {
            // Linux counts nanoseconds, so the product passes 64 bits after a few hours.
            return checked((long)(Math.BigMul(checked(endTicks - startTicks), unitsPerSecond) / Stopwatch.Frequency));
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("elapsed monotonic time", sourceLocation, exception);
        }
    }
}

/// <summary>Provides process-shared fast pseudo-random values.</summary>
public static class VelaRandom
{
    public static int NextInt(int minimum, int maximum, string sourceLocation)
    {
        if (minimum >= maximum)
        {
            throw new VelaFormatException("Random minimum must be smaller than maximum.", sourceLocation);
        }

        return Random.Shared.Next(minimum, maximum);
    }

    public static double NextDouble() => Random.Shared.NextDouble();
}

/// <summary>Provides UTF-8 text file operations with Vela-specific failures.</summary>
public static partial class VelaIo
{
    // Without the byte order mark, which many programs read as part of the text. A file that has one is read without it.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static bool Exists(string path) => File.Exists(path);
    public static bool DirectoryExists(string path) => Directory.Exists(path);
    public static string Combine(string left, string right) => Path.Combine(left, right);
    public static string FileName(string path) => Path.GetFileName(path);
    public static string Extension(string path) => Path.GetExtension(path);

    public static string ReadText(string path, string sourceLocation)
    {
        try
        {
            return File.ReadAllText(path, Utf8);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void WriteText(string path, string value, string sourceLocation)
    {
        try
        {
            File.WriteAllText(path, value, Utf8);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void AppendText(string path, string value, string sourceLocation)
    {
        try
        {
            File.AppendAllText(path, value, Utf8);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static VelaArray<string> ReadLines(string path, string sourceLocation)
    {
        try
        {
            return new VelaArray<string>(File.ReadAllLines(path, Utf8));
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void WriteLines(string path, IEnumerable<string> lines, string sourceLocation)
    {
        try
        {
            File.WriteAllLines(path, lines, Utf8);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void DeleteFile(string path, string sourceLocation)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void CopyFile(string source, string destination, bool overwrite, string sourceLocation)
    {
        try
        {
            File.Copy(source, destination, overwrite);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void MoveFile(string source, string destination, bool overwrite, string sourceLocation)
    {
        try
        {
            File.Move(source, destination, overwrite);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static long FileSize(string path, string sourceLocation)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void CreateDirectory(string path, string sourceLocation)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static void DeleteDirectory(string path, bool recursive, string sourceLocation)
    {
        try
        {
            ValidateDirectoryDeletion(path, recursive, sourceLocation);
            Directory.Delete(path, recursive);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static VelaArray<string> ListFiles(string path, string sourceLocation)
    {
        try
        {
            return new VelaArray<string>(Directory.EnumerateFiles(path).Order(StringComparer.Ordinal));
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static VelaArray<string> ListDirectories(string path, string sourceLocation)
    {
        try
        {
            return new VelaArray<string>(Directory.EnumerateDirectories(path).Order(StringComparer.Ordinal));
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static string FullPath(string path, string sourceLocation)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static string TemporaryFile(string sourceLocation)
    {
        try
        {
            return Path.GetTempFileName();
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    public static string TemporaryDirectory(string sourceLocation)
    {
        try
        {
            // Only the user of the program can read it. On Windows, the folder of temporary files already belongs to that user.
            return Directory.CreateTempSubdirectory("vela-").FullName;
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    private static void ValidateDirectoryDeletion(string path, bool recursive, string sourceLocation)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new VelaIoException("Directory deletion requires a non-empty path.", sourceLocation);
        }

        if (!recursive)
        {
            return;
        }

        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        if (string.Equals(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new VelaIoException("Recursive deletion of a filesystem root is forbidden.", sourceLocation);
        }
    }
}

/// <summary>Provides explicit text encoding utilities.</summary>
public static partial class VelaEncoding
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static int Utf8ByteCount(string value) => Encoding.UTF8.GetByteCount(value);
    public static string HexEncode(string value) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(value));
    public static string Base64Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    public static string HexDecode(string value, string sourceLocation)
    {
        try
        {
            return StrictUtf8.GetString(Convert.FromHexString(value));
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            throw WrongText(error, sourceLocation);
        }
    }

    public static string Base64Decode(string value, string sourceLocation)
    {
        try
        {
            return StrictUtf8.GetString(Convert.FromBase64String(value));
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            throw WrongText(error, sourceLocation);
        }
    }

    private static VelaFormatException WrongText(Exception error, string sourceLocation) =>
        new(error is FormatException ? "Invalid encoded text." : "Encoded bytes are not valid UTF-8 text.", sourceLocation, error);
}

/// <summary>Exposes process configuration explicitly to generated Vela programs.</summary>
public static class VelaEnvironment
{
    private static string[] _arguments = [];

    /// <summary>Stores the process arguments and prepares the console before user code executes.</summary>
    public static void Initialize(string[] arguments)
    {
        _arguments = arguments ?? [];
        VelaConsole.UseUtf8WhenRedirected();
    }

    public static Option<string> Get(string name) => Environment.GetEnvironmentVariable(name) is { } value ? Option.Some(value) : Option.None<string>();
    public static string GetOr(string name, string fallback) => Environment.GetEnvironmentVariable(name) ?? fallback;
    public static int ArgumentCount() => _arguments.Length;
    public static Option<string> Argument(int index) => (uint)index < (uint)_arguments.Length ? Option.Some(_arguments[index]) : Option.None<string>();

    public static string CurrentDirectory(string sourceLocation)
    {
        try
        {
            return Environment.CurrentDirectory;
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            // Another program deleted the folder.
            throw failure;
        }
    }
}

/// <summary>Owns a synchronous TCP connection exposed through the Vela TCP module.</summary>
public sealed class TcpConnection : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly TcpClient _client;

    // Stateful per connection: a multi-byte character split across two reads is completed by the next read.
    private readonly Decoder _decoder = StrictUtf8.GetDecoder();
    private bool _disposed;

    private TcpConnection(TcpClient client) => _client = client;

    /// <summary>Connects with a bounded timeout.</summary>
    public static TcpConnection Connect(string host, int port, int timeoutMilliseconds, string sourceLocation)
    {
        if (port is < 1 or > 65535 || timeoutMilliseconds is < 1 or > 120_000)
        {
            throw new VelaNetworkException("TCP port or timeout is outside the supported range.", sourceLocation);
        }

        var client = new TcpClient();
        try
        {
            using var cancellation = new CancellationTokenSource(timeoutMilliseconds);
            client.ConnectAsync(host, port, cancellation.Token).AsTask().GetAwaiter().GetResult();
            client.ReceiveTimeout = timeoutMilliseconds;
            client.SendTimeout = timeoutMilliseconds;
            return new TcpConnection(client);
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException or ArgumentException)
        {
            client.Dispose();
            throw new VelaNetworkException("TCP connection failed.", sourceLocation, exception);
        }
    }

    /// <summary>Connects asynchronously with timeout and explicit Vela cancellation.</summary>
    public static async Task<TcpConnection> ConnectAsync(string host, int port, int timeoutMilliseconds, VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        ValidateConnectionOptions(port, timeoutMilliseconds, sourceLocation);
        var client = new TcpClient();
        try
        {
            using var timeout = new CancellationTokenSource(timeoutMilliseconds);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, timeout.Token);
            await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            client.ReceiveTimeout = timeoutMilliseconds;
            client.SendTimeout = timeoutMilliseconds;
            return new TcpConnection(client);
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            client.Dispose();
            throw new VelaCancellationException(sourceLocation, exception);
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException or ArgumentException)
        {
            client.Dispose();
            throw new VelaNetworkException("TCP connection failed.", sourceLocation, exception);
        }
    }

    /// <summary>Sends UTF-8 text synchronously.</summary>
    public void SendText(string value, string sourceLocation)
    {
        byte[]? rented = null;
        try
        {
            ThrowIfDisposed(sourceLocation);
            rented = ArrayPool<byte>.Shared.Rent(StrictUtf8.GetMaxByteCount(value.Length));
            var length = StrictUtf8.GetBytes(value, rented);
            _client.GetStream().Write(rented, 0, length);
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or EncoderFallbackException)
        {
            throw new VelaNetworkException("TCP send failed.", sourceLocation, exception);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Sends UTF-8 text asynchronously with explicit Vela cancellation.</summary>
    public async Task SendTextAsync(string value, VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        byte[]? rented = null;
        try
        {
            ThrowIfDisposed(sourceLocation);
            rented = ArrayPool<byte>.Shared.Rent(StrictUtf8.GetMaxByteCount(value.Length));
            var length = StrictUtf8.GetBytes(value, rented);
            await _client.GetStream().WriteAsync(rented.AsMemory(0, length), cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, exception);
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or EncoderFallbackException)
        {
            throw new VelaNetworkException("TCP send failed.", sourceLocation, exception);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Reads one bounded UTF-8 chunk synchronously; an empty result means the peer closed the connection.</summary>
    public string ReceiveText(int maximumBytes, string sourceLocation)
    {
        ValidateReceiveSize(maximumBytes, sourceLocation);
        var buffer = ArrayPool<byte>.Shared.Rent(maximumBytes);
        try
        {
            ThrowIfDisposed(sourceLocation);
            var stream = _client.GetStream();
            while (true)
            {
                var count = stream.Read(buffer, 0, maximumBytes);
                if (TryDecode(buffer, count, out var text))
                {
                    return text;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or DecoderFallbackException)
        {
            throw new VelaNetworkException("TCP receive failed.", sourceLocation, exception);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads one bounded UTF-8 chunk asynchronously with explicit Vela cancellation.</summary>
    public async Task<string> ReceiveTextAsync(int maximumBytes, VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        ValidateReceiveSize(maximumBytes, sourceLocation);
        var buffer = ArrayPool<byte>.Shared.Rent(maximumBytes);
        try
        {
            ThrowIfDisposed(sourceLocation);
            var stream = _client.GetStream();
            while (true)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(0, maximumBytes), cancellation.Token).ConfigureAwait(false);
                if (TryDecode(buffer, count, out var text))
                {
                    return text;
                }
            }
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, exception);
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or DecoderFallbackException)
        {
            throw new VelaNetworkException("TCP receive failed.", sourceLocation, exception);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Decodes <paramref name="count"/> received bytes directly into the result string. Returns false when the
    /// bytes only started a multi-byte character, so the caller reads again instead of reporting an empty
    /// chunk, which Vela programs treat as end of stream. At end of stream the decoder is flushed, and a
    /// truncated trailing character is reported as invalid UTF-8.
    /// </summary>
    private bool TryDecode(byte[] buffer, int count, out string text)
    {
        var flush = count == 0;
        var bytes = new ReadOnlySpan<byte>(buffer, 0, count);
        // GetCharCount only measures; the bytes must still be fed to the decoder so a partial character is kept.
        var charCount = _decoder.GetCharCount(bytes, flush);
        if (charCount == 0)
        {
            _ = _decoder.GetChars(bytes, Span<char>.Empty, flush);
            text = string.Empty;
            return flush;
        }

        text = string.Create(charCount, (Decoder: _decoder, Buffer: buffer, Count: count, Flush: flush), static (chars, state) =>
            _ = state.Decoder.GetChars(new ReadOnlySpan<byte>(state.Buffer, 0, state.Count), chars, state.Flush));
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
    }

    private void ThrowIfDisposed(string sourceLocation)
    {
        if (_disposed)
        {
            throw new VelaNetworkException("TCP connection is closed.", sourceLocation);
        }
    }

    private static void ValidateConnectionOptions(int port, int timeoutMilliseconds, string sourceLocation)
    {
        if (port is < 1 or > 65535 || timeoutMilliseconds is < 1 or > 120_000)
        {
            throw new VelaNetworkException("TCP port or timeout is outside the supported range.", sourceLocation);
        }
    }

    private static void ValidateReceiveSize(int maximumBytes, string sourceLocation)
    {
        if (maximumBytes is < 1 or > 1_048_576)
        {
            throw new VelaNetworkException("TCP receive size must be between 1 and 1048576 bytes.", sourceLocation);
        }
    }
}

#pragma warning restore CS1591
