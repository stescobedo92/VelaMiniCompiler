using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>One archive listed in targets metadata.</summary>
internal readonly record struct SignedTarget(string Name, string Version, long Length, string Sha256, bool Listed);

/// <summary>A P-256 signing key and the key id that its public half has in root metadata.</summary>
internal sealed class TufSigningKey : IDisposable
{
    public const string KeyType = "ecdsa-sha2-nistp256";

    private readonly ECDsa _key;

    private TufSigningKey(ECDsa key)
    {
        _key = key;
        PublicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        // As in the TUF specification: SHA-256 of the canonical JSON of the public key object.
        Id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{{\"keytype\":\"{KeyType}\",\"keyval\":{{\"public\":\"{PublicKey}\"}},\"scheme\":\"{KeyType}\"}}")));
    }

    public string Id { get; }

    public string PublicKey { get; }

    public static TufSigningKey Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public static TufSigningKey Load(string path)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(File.ReadAllText(path));
            return key.KeySize == 256
                ? new TufSigningKey(key)
                : throw new InvalidOperationException($"'{path}' is not a P-256 private key.");
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            // The message never includes file content.
            key.Dispose();
            throw new InvalidOperationException($"'{path}' is not an unencrypted PEM private key.", exception);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public void Save(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(path, options);
        stream.Write(Encoding.ASCII.GetBytes(_key.ExportPkcs8PrivateKeyPem() + "\n"));
    }

    public byte[] Sign(ReadOnlySpan<byte> canonical) => _key.SignData(canonical, HashAlgorithmName.SHA256);

    public void Dispose() => _key.Dispose();
}

/// <summary>Writes the signed metadata documents that <see cref="TufVerifier"/> accepts.</summary>
internal static class TufDocuments
{
    /// <summary>Creates a root that delegates to one root key and one targets key, signed by <paramref name="signers"/>.</summary>
    public static byte[] SignRoot(int version, DateTimeOffset expires, (string Id, string PublicKey) root, (string Id, string PublicKey) targets,
        params ReadOnlySpan<TufSigningKey> signers)
    {
        var signed = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(signed))
        {
            json.WriteStartObject();
            json.WriteString("_type", "root");
            json.WriteString("expires", FormatTime(expires));
            json.WriteStartObject("keys");
            foreach (var (id, publicKey) in new[] { root, targets }.OrderBy(static key => key.Id, StringComparer.Ordinal))
            {
                json.WriteStartObject(id);
                json.WriteString("keytype", TufSigningKey.KeyType);
                json.WriteStartObject("keyval");
                json.WriteString("public", publicKey);
                json.WriteEndObject();
                json.WriteString("scheme", TufSigningKey.KeyType);
                json.WriteEndObject();
            }

            json.WriteEndObject();
            json.WriteStartObject("roles");
            foreach (var (role, id) in new[] { ("root", root.Id), ("targets", targets.Id) })
            {
                json.WriteStartObject(role);
                json.WriteStartArray("keyids");
                json.WriteStringValue(id);
                json.WriteEndArray();
                json.WriteNumber("threshold", 1);
                json.WriteEndObject();
            }

            json.WriteEndObject();
            json.WriteString("spec_version", "1.0");
            json.WriteNumber("version", version);
            json.WriteEndObject();
        }

        // Utf8JsonWriter escapes '+' in base64, which canonical JSON does not: sign the canonical form of the element.
        using var document = JsonDocument.Parse(signed.WrittenMemory);
        var canonical = TufCanonicalJson.Encode(document.RootElement);
        return Envelope(canonical, signers);
    }

    /// <summary>
    /// Creates targets metadata. The document is written directly in canonical form (sorted members, no whitespace), so
    /// the bytes served are the bytes signed and nothing is parsed or sorted again.
    /// </summary>
    /// <param name="version">The metadata version, higher than every one published before.</param>
    /// <param name="expires">When clients stop accepting the document.</param>
    /// <param name="targets">Archives ordered by target path in ordinal order.</param>
    /// <param name="signer">The online targets key.</param>
    public static byte[] SignTargets(int version, DateTimeOffset expires, IReadOnlyCollection<SignedTarget> targets, TufSigningKey signer)
    {
        var output = new ArrayBufferWriter<byte>(256 + (targets.Count * 200));
        output.Write("{\"_type\":\"targets\",\"expires\":\""u8);
        Write(output, FormatTime(expires));
        output.Write("\",\"spec_version\":\"1.0\",\"targets\":{"u8);
        var first = true;
        foreach (var target in targets)
        {
            // Names, versions and digests are validated ASCII without quotes or backslashes, so nothing needs escaping.
            output.Write(first ? "\""u8 : ",\""u8);
            first = false;
            Write(output, target.Name);
            output.Write("/"u8);
            Write(output, target.Version);
            output.Write("/package.vlpkg\":{"u8);
            if (!target.Listed)
            {
                output.Write("\"custom\":{\"unlisted\":true},"u8);
            }

            output.Write("\"hashes\":{\"sha256\":\""u8);
            Write(output, target.Sha256);
            output.Write("\"},\"length\":"u8);
            Write(output, target.Length);
            output.Write("}"u8);
        }

        output.Write("},\"version\":"u8);
        Write(output, version);
        output.Write("}"u8);
        return Envelope(output.WrittenSpan, signer);
    }

    public static string TargetPath(string name, string version) => TufVerifier.BuildArchiveTargetPath(name, version);

    private static byte[] Envelope(ReadOnlySpan<byte> canonical, params ReadOnlySpan<TufSigningKey> signers)
    {
        var output = new ArrayBufferWriter<byte>(canonical.Length + 512);
        output.Write("{\"signatures\":["u8);
        for (var index = 0; index < signers.Length; index++)
        {
            output.Write(index == 0 ? "{\"keyid\":\""u8 : ",{\"keyid\":\""u8);
            Write(output, signers[index].Id);
            output.Write("\",\"sig\":\""u8);
            Write(output, Convert.ToBase64String(signers[index].Sign(canonical)));
            output.Write("\"}"u8);
        }

        output.Write("],\"signed\":"u8);
        output.Write(canonical);
        output.Write("}"u8);
        return output.WrittenSpan.ToArray();
    }

    private static string FormatTime(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static void Write(ArrayBufferWriter<byte> output, string ascii) =>
        output.Advance(Encoding.ASCII.GetBytes(ascii, output.GetSpan(ascii.Length)));

    private static void Write(ArrayBufferWriter<byte> output, long number)
    {
        _ = Utf8Formatter.TryFormat(number, output.GetSpan(20), out var written);
        output.Advance(written);
    }
}
