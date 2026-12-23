using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Runtime;

#pragma warning disable CS1591 // The overload families are compiler intrinsics documented by Vela's core-module contract.

/// <summary>Provides JSON operations for the explicitly imported Vela JSON module.</summary>
public static class VelaJson
{
    /// <summary>Serializes a record using compiler-generated metadata, including when trimmed.</summary>
    public static string Serialize<T>(T value, System.Text.Json.Serialization.JsonSerializerContext context) =>
        JsonSerializer.Serialize(value, typeof(T), context);

    /// <summary>Reads zero or one row. A shape mismatch is an error, distinct from an empty result.</summary>
    public static Option<T> SingleRow<T>(string rows, System.Text.Json.Serialization.JsonSerializerContext context, Func<T, bool> validate)
        where T : class
    {
        using var document = JsonDocument.Parse(rows);
        var array = document.RootElement;
        if (array.GetArrayLength() == 0)
        {
            return Option.None<T>();
        }

        if (array.GetArrayLength() != 1 || JsonSerializer.Deserialize(array[0], typeof(T), context) is not T row || !validate(row))
        {
            throw new VelaIoException("Expected exactly one row matching the requested record.");
        }

        return Option.Some(row);
    }

    /// <summary>Returns None for malformed, missing, duplicate or incorrectly typed fields.</summary>
    public static Option<T> Deserialize<T>(string json, System.Text.Json.Serialization.JsonSerializerContext context, Func<T, bool> validate)
        where T : class
    {
        try
        {
            ArgumentNullException.ThrowIfNull(validate);
            return JsonSerializer.Deserialize(json, typeof(T), context) is T dto && validate(dto)
                ? Option.Some(dto) : Option.None<T>();
        }
        catch (JsonException)
        {
            return Option.None<T>();
        }
    }

    /// <summary>Returns one valid JSON string literal without using reflection.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var encoded = JsonEncodedText.Encode(value).EncodedUtf8Bytes;
        return "\"" + Encoding.UTF8.GetString(encoded) + "\"";
    }

    /// <summary>Returns whether the input is a complete JSON value.</summary>
    public static bool IsValid(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Returns canonical compact JSON or raises a source-aware format error.</summary>
    public static string Compact(string value, string sourceLocation) => Write(value, indented: false, sourceLocation);

    /// <summary>Returns indented JSON or raises a source-aware format error.</summary>
    public static string Pretty(string value, string sourceLocation) => Write(value, indented: true, sourceLocation);

    /// <summary>Returns a string property from a JSON object when present and string-valued.</summary>
    public static Option<string> TryGetText(string value, string property, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.String
            ? Option.Some(element.GetString() ?? string.Empty)
            : Option.None<string>();
    }

    /// <summary>Returns an Int property from a JSON object when present and representable.</summary>
    public static Option<int> TryGetInt(string value, string property, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out var number)
            ? Option.Some(number)
            : Option.None<int>();
    }

    /// <summary>Returns a Boolean property from a JSON object when present and Boolean-valued.</summary>
    public static Option<bool> TryGetBool(string value, string property, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(property, out var element)
            && element.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? Option.Some(element.GetBoolean())
            : Option.None<bool>();
    }

    private static JsonDocument Parse(string value, string sourceLocation)
    {
        try
        {
            return JsonDocument.Parse(value);
        }
        catch (JsonException exception)
        {
            throw new VelaFormatException("Invalid JSON input.", sourceLocation, exception);
        }
    }

    private static string Write(string value, bool indented, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented });
        document.RootElement.WriteTo(writer);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

/// <summary>Provides cryptographic hashes and comparisons for explicitly imported Vela code.</summary>
public static class VelaCrypto
{
    /// <summary>Computes a lower-case hexadecimal SHA-256 digest of UTF-8 text.</summary>
    public static string Sha256(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Computes a lower-case hexadecimal HMAC-SHA256 digest of UTF-8 text.</summary>
    public static string HmacSha256(string key, string value) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(value)));

    /// <summary>Compares UTF-8 text in fixed time when both encoded inputs have equal length.</summary>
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
public static class VelaTextOperations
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
public static class VelaMath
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
    public static int Clamp(int value, int minimum, int maximum) => Math.Clamp(value, minimum, maximum);
    public static uint Clamp(uint value, uint minimum, uint maximum) => Math.Clamp(value, minimum, maximum);
    public static long Clamp(long value, long minimum, long maximum) => Math.Clamp(value, minimum, maximum);
    public static float Clamp(float value, float minimum, float maximum) => Math.Clamp(value, minimum, maximum);
    public static double Clamp(double value, double minimum, double maximum) => Math.Clamp(value, minimum, maximum);
    public static decimal Clamp(decimal value, decimal minimum, decimal maximum) => Math.Clamp(value, minimum, maximum);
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
}

/// <summary>Provides wall-clock and monotonic timing primitives.</summary>
public static class VelaTime
{
    public static long UtcUnixMilliseconds() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static long MonotonicTicks() => Stopwatch.GetTimestamp();
    public static long ElapsedMilliseconds(long startTicks, long endTicks, string sourceLocation)
    {
        try
        {
            return checked((endTicks - startTicks) * 1000L / Stopwatch.Frequency);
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
public static class VelaIo
{
    public static bool Exists(string path) => File.Exists(path);
    public static bool DirectoryExists(string path) => Directory.Exists(path);
    public static string ReadText(string path, string sourceLocation) => Execute(() => File.ReadAllText(path, Encoding.UTF8), sourceLocation);
    public static void WriteText(string path, string value, string sourceLocation) => Execute(() => File.WriteAllText(path, value, Encoding.UTF8), sourceLocation);
    public static void AppendText(string path, string value, string sourceLocation) => Execute(() => File.AppendAllText(path, value, Encoding.UTF8), sourceLocation);
    public static VelaArray<string> ReadLines(string path, string sourceLocation) => Execute(() => new VelaArray<string>(File.ReadAllLines(path, Encoding.UTF8)), sourceLocation);
    public static void WriteLines(string path, IEnumerable<string> lines, string sourceLocation) => Execute(() => File.WriteAllLines(path, lines, Encoding.UTF8), sourceLocation);
    public static void DeleteFile(string path, string sourceLocation) => Execute(() => File.Delete(path), sourceLocation);
    public static void CopyFile(string source, string destination, bool overwrite, string sourceLocation) => Execute(() => File.Copy(source, destination, overwrite), sourceLocation);
    public static void MoveFile(string source, string destination, bool overwrite, string sourceLocation) => Execute(() => File.Move(source, destination, overwrite), sourceLocation);
    public static long FileSize(string path, string sourceLocation) => Execute(() => new FileInfo(path).Length, sourceLocation);
    public static void CreateDirectory(string path, string sourceLocation) => Execute(() => Directory.CreateDirectory(path), sourceLocation);

    public static void DeleteDirectory(string path, bool recursive, string sourceLocation)
    {
        ValidateDirectoryDeletion(path, recursive, sourceLocation);
        Execute(() => Directory.Delete(path, recursive), sourceLocation);
    }

    public static VelaArray<string> ListFiles(string path, string sourceLocation) => Execute(
        () => new VelaArray<string>(Directory.EnumerateFiles(path).Order(StringComparer.Ordinal)),
        sourceLocation);

    public static VelaArray<string> ListDirectories(string path, string sourceLocation) => Execute(
        () => new VelaArray<string>(Directory.EnumerateDirectories(path).Order(StringComparer.Ordinal)),
        sourceLocation);

    public static string Combine(string left, string right, string sourceLocation) => Execute(() => Path.Combine(left, right), sourceLocation);
    public static string FileName(string path, string sourceLocation) => Execute(() => Path.GetFileName(path), sourceLocation);
    public static string Extension(string path, string sourceLocation) => Execute(() => Path.GetExtension(path), sourceLocation);
    public static string FullPath(string path, string sourceLocation) => Execute(() => Path.GetFullPath(path), sourceLocation);

    public static string TemporaryFile(string sourceLocation) => Execute(Path.GetTempFileName, sourceLocation);

    public static string TemporaryDirectory(string sourceLocation) => Execute(
        () => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vela-" + Guid.NewGuid().ToString("N"))).FullName,
        sourceLocation);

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

        var fullPath = Execute(() => Path.GetFullPath(path), sourceLocation);
        var root = Path.GetPathRoot(fullPath);
        if (string.Equals(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new VelaIoException("Recursive deletion of a filesystem root is forbidden.", sourceLocation);
        }
    }

    private static T Execute<T>(Func<T> operation, string sourceLocation)
    {
        try
        {
            return operation();
        }
        catch (IOException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
        catch (ArgumentException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
        catch (NotSupportedException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
    }

    private static void Execute(Action operation, string sourceLocation)
    {
        try
        {
            operation();
        }
        catch (IOException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
        catch (ArgumentException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
        catch (NotSupportedException exception)
        {
            throw new VelaIoException(exception.Message, sourceLocation, exception);
        }
    }
}

/// <summary>Provides explicit text encoding utilities.</summary>
public static class VelaEncoding
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static int Utf8ByteCount(string value) => Encoding.UTF8.GetByteCount(value);
    public static string HexEncode(string value) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(value));
    public static string Base64Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    public static string HexDecode(string value, string sourceLocation) => Decode(() => Convert.FromHexString(value), sourceLocation);
    public static string Base64Decode(string value, string sourceLocation) => Decode(() => Convert.FromBase64String(value), sourceLocation);

    private static string Decode(Func<byte[]> decode, string sourceLocation)
    {
        try
        {
            return StrictUtf8.GetString(decode());
        }
        catch (FormatException exception)
        {
            throw new VelaFormatException("Invalid encoded text.", sourceLocation, exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw new VelaFormatException("Encoded bytes are not valid UTF-8 text.", sourceLocation, exception);
        }
    }
}

/// <summary>Exposes process configuration explicitly to generated Vela programs.</summary>
public static class VelaEnvironment
{
    private static string[] _arguments = [];

    /// <summary>Stores the process arguments before user code executes.</summary>
    public static void Initialize(string[] arguments) => _arguments = arguments ?? [];
    public static Option<string> Get(string name) => Environment.GetEnvironmentVariable(name) is { } value ? Option.Some(value) : Option.None<string>();
    public static string GetOr(string name, string fallback) => Environment.GetEnvironmentVariable(name) ?? fallback;
    public static int ArgumentCount() => _arguments.Length;
    public static Option<string> Argument(int index) => (uint)index < (uint)_arguments.Length ? Option.Some(_arguments[index]) : Option.None<string>();
    public static string CurrentDirectory() => Environment.CurrentDirectory;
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
