using System.Text.Json.Serialization;

namespace Vela.Packages.Tuf;

/// <summary>Provides trim-safe JSON metadata for TUF root/targets envelopes and the local trust store.</summary>
/// <remarks>
/// Member names are matched exactly (TUF uses lowercase names) and duplicates are rejected, so the
/// deserialized view cannot bind a member that differs from the signed bytes.
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    WriteIndented = true)]
[JsonSerializable(typeof(TufRootMetadata))]
[JsonSerializable(typeof(TufTargetsMetadata))]
[JsonSerializable(typeof(TufRootSigned))]
[JsonSerializable(typeof(TufTargetsSigned))]
[JsonSerializable(typeof(Dictionary<string, TufPublicKey>))]
[JsonSerializable(typeof(Dictionary<string, TufRoleDefinition>))]
[JsonSerializable(typeof(Dictionary<string, TufTargetFile>))]
[JsonSerializable(typeof(IReadOnlyList<TufSignature>))]
[JsonSerializable(typeof(TufTrustRecord))]
internal sealed partial class TufJsonContext : JsonSerializerContext;
