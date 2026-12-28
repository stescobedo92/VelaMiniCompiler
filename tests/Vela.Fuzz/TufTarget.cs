using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Packages.Tuf;

namespace Vela.Fuzz;

/// <summary>The signed metadata that a registry, or anyone between it and the client, can send.</summary>
/// <remarks>
/// The first byte selects what the rest is. <c>r</c> and <c>t</c> take a whole envelope, which can never carry a good
/// signature. <c>R</c> and <c>T</c> take only the signed part and sign it, which reaches the code after the
/// signature check: a registry whose keys were stolen can send that. <c>@KEY@</c> stands for the public key.
/// </remarks>
internal sealed class TufTarget : FuzzTarget
{
    private const string KeyPlaceholder = "@KEY@";
    private const string RootBody =
        """{"_type":"root","expires":"2999-01-01T00:00:00Z","keys":{"k":{"keytype":"ecdsa-sha2-nistp256","keyval":{"public":"@KEY@"},"scheme":"ecdsa-sha2-nistp256"}},"roles":{"root":{"keyids":["k"],"threshold":1},"targets":{"keyids":["k"],"threshold":1}},"spec_version":"1.0","version":2}""";
    private const string TargetsBody =
        """{"_type":"targets","expires":"2999-01-01T00:00:00Z","spec_version":"1.0","targets":{"packages/demo/1.0.0/demo-1.0.0.vlpkg":{"custom":{"unlisted":true},"hashes":{"sha256":"e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"},"length":0}},"version":3}""";

    // Created in each process: a key that is never stored cannot leak and needs no exception in the secret scan.
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _publicKey;
    private readonly TufTrustedRoot _root;

    public TufTarget()
    {
        _publicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
        _root = TufVerifier.LoadTrustedRoot(Sign(RootBody)!);
    }

    public override void Run(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        var text = Encoding.UTF8.GetString(data[1..]);
        var signed = data[0] is (byte)'R' or (byte)'T';
        var isRoot = data[0] is (byte)'r' or (byte)'R';
        var envelope = signed ? Sign(text) : text;

        // An empty body is an argument error of the caller, not metadata.
        if (string.IsNullOrWhiteSpace(envelope))
        {
            return;
        }

        try
        {
            if (isRoot)
            {
                _ = TufVerifier.LoadTrustedRoot(envelope);
                _ = TufVerifier.UpdateRoot(_root, envelope);
            }
            else
            {
                foreach (var path in TufVerifier.VerifyTargets(_root, envelope, minimumVersion: 1).Targets.Keys)
                {
                    _ = TufVerifier.TryGetArchiveTargetVersion(path, "demo", out _);
                }
            }

            Require(signed, "metadata that the trusted key did not sign was accepted");
        }
        catch (TufVerificationException)
        {
        }
    }

    public override IEnumerable<byte[]> Seeds(string repository)
    {
        yield return Bytes("R" + RootBody);
        yield return Bytes("T" + TargetsBody);
        yield return Bytes("r" + $$"""{"signatures":[{"keyid":"k","sig":"AAAA"}],"signed":{{RootBody}}}""");
        yield return Bytes("t" + $$"""{"signatures":[{"keyid":"k","sig":"AAAA"}],"signed":{{TargetsBody}}}""");
    }

    /// <returns>The signed envelope, or <see langword="null"/> when <paramref name="body"/> cannot be signed.</returns>
    private string? Sign(string body)
    {
        var signed = body.Replace(KeyPlaceholder, _publicKey, StringComparison.Ordinal);
        byte[] canonical;
        try
        {
            using var document = JsonDocument.Parse(signed);
            canonical = TufCanonicalJson.Encode(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or TufVerificationException)
        {
            return null;
        }

        var signature = Convert.ToBase64String(_key.SignData(canonical, HashAlgorithmName.SHA256));
        return $$"""{"signatures":[{"keyid":"k","sig":"{{signature}}"}],"signed":{{signed}}}""";
    }
}
