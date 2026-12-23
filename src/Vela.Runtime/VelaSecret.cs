using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.Runtime;

/// <summary>A text that never shows its value by itself: a log, an interpolation, a debugger and JSON receive <c>***</c>.</summary>
[JsonConverter(typeof(VelaSecretConverter))]
public sealed class VelaSecret : IEquatable<VelaSecret>
{
    internal const string Mask = "***";

    /// <summary>A secret file has a line. The limit stops a path that points to something else.</summary>
    private const int MaximumFileSize = 1024 * 1024;

    private readonly string _value;

    /// <summary>Hides a text that the program already has.</summary>
    public VelaSecret(string value) => _value = value;

    /// <summary>Reads an environment variable.</summary>
    /// <exception cref="VelaIoException">The variable does not exist or is empty.</exception>
    public static VelaSecret FromEnvironment(string name, string sourceLocation)
    {
        // .NET accepts neither an empty name nor one with an equals sign.
        var value = name.Length == 0 || name.Contains('=', StringComparison.Ordinal) ? null : Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value)
            ? throw new VelaIoException($"The secret '{name}' is missing. Set this environment variable to its value.", sourceLocation)
            : new VelaSecret(value);
    }

    /// <summary>Reads a file, such as the ones of Docker and Kubernetes, without its last line break.</summary>
    /// <exception cref="VelaIoException">The file cannot be read, is empty or is not a secret.</exception>
    public static VelaSecret FromFile(string path, string sourceLocation)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            // A pipe has no length.
            var size = file.CanSeek && file.Length is > 0 and < MaximumFileSize ? (int)file.Length : MaximumFileSize;
            var bytes = new byte[size + 1];
            var count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            try
            {
                return new VelaSecret(ReadLine(path, bytes.AsSpan(0, count), sourceLocation));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes.AsSpan(0, count));
            }
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    private static string ReadLine(string path, ReadOnlySpan<byte> bytes, string sourceLocation)
    {
        if (bytes.StartsWith("\uFEFF"u8))
        {
            bytes = bytes[3..];
        }

        if (bytes.EndsWith("\n"u8))
        {
            bytes = bytes[..^(bytes.EndsWith("\r\n"u8) ? 2 : 1)];
        }

        if (bytes.IsEmpty || bytes.Length > MaximumFileSize)
        {
            throw new VelaIoException($"The secret file '{path}' {(bytes.IsEmpty ? "is empty" : "is larger than 1 MiB")}.", sourceLocation);
        }

        try
        {
            return VelaUtf8Buffer.Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // The .NET exception contains the bytes.
            throw new VelaIoException($"The secret file '{path}' is not UTF-8 text.", sourceLocation);
        }
    }

    /// <summary>Gives the value. This is the only way out, so a review finds every use of a secret.</summary>
    public string Reveal() => _value;

    /// <summary>Gives the UTF-8 bytes of the value, for example as the key of a signature.</summary>
    public ReadOnlyMemory<byte> Bytes(string sourceLocation)
    {
        using var bytes = new VelaUtf8Buffer(_value, stackalloc byte[256], sourceLocation);
        return bytes.Bytes.ToArray();
    }

    /// <summary>Compares two secrets in a time that depends only on their length.</summary>
    public bool Equals(VelaSecret? other) => other is not null && VelaCrypto.ConstantTimeEquals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as VelaSecret);

    /// <summary>Gives the same number for every secret, because a number of its own would say something about it.</summary>
    public override int GetHashCode() => 0;

    /// <inheritdoc />
    public override string ToString() => Mask;
}

/// <summary>Reads a secret from JSON, such as the password of a request, and writes only asterisks.</summary>
public sealed class VelaSecretConverter : JsonConverter<VelaSecret>
{
    /// <inheritdoc />
    public override VelaSecret Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? new VelaSecret(reader.GetString()!) : throw new JsonException();

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, VelaSecret value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(VelaSecret.Mask);
    }
}
