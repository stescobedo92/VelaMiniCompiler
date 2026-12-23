using System.Text.Json.Serialization;

namespace Vela.Packages;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(VelaPackageManifest))]
[JsonSerializable(typeof(VelaPackageKind))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class VelaPackageJsonContext : JsonSerializerContext;

/// <summary>The <c>vpkg.json</c> document that <c>vela package pack</c> writes.</summary>
internal sealed record VelaArchiveFileList(int FormatVersion, string? Name, string? Version, string? Kind, IReadOnlyList<VelaArchiveFileEntry?>? Files);

internal sealed record VelaArchiveFileEntry(string? Path, string? Sha256);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(VelaArchiveFileList))]
internal sealed partial class VelaArchiveJsonContext : JsonSerializerContext;
