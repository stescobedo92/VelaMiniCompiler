using System.Text.Json;

namespace Vela.Backend.Abi;

/// <summary>Checks whether existing clients can continue to use the declared native library surface.</summary>
public static class VelaAbiCompatibility
{
    private static readonly VelaJsonSerializerContext StrictManifest = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    });

    /// <summary>Read a manifest and verify its structural invariants and canonical digest.</summary>
    public static VelaAbiManifest Read(string path)
    {
        using var file = File.OpenRead(path);
        var data = JsonSerializer.Deserialize(file, StrictManifest.VelaAbiManifest);
        if (data is null || data.AbiVersion is < 1 or > 3 || string.IsNullOrWhiteSpace(data.Package) ||
            string.IsNullOrWhiteSpace(data.Version) || string.IsNullOrWhiteSpace(data.RuntimeIdentifier) ||
            string.IsNullOrWhiteSpace(data.LibraryFileName) || data.Exports is null || data.Exports.Any(e =>
                e is null || string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Symbol) ||
                string.IsNullOrWhiteSpace(e.ReturnType) || e.Parameters is null || e.Parameters.Any(string.IsNullOrWhiteSpace)) ||
            (data.AbiVersion < 3 && VelaAbiManifest.RequiredVersion(data.Exports) == 3) ||
            data.Exports.DistinctBy(e => e.Name, StringComparer.Ordinal).Count() != data.Exports.Count ||
            data.Exports.DistinctBy(e => e.Symbol, StringComparer.Ordinal).Count() != data.Exports.Count)
        {
            throw new InvalidDataException("Malformed or ambiguous native ABI manifest.");
        }

        var canonical = VelaAbiManifest.Create(data.Package, data.Version, data.RuntimeIdentifier, data.LibraryFileName,
            data.Exports, data.AbiVersion);
        if (!string.Equals(data.ContractHash, canonical.ContractHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("ABI manifest digest mismatch.");
        }

        return canonical;
    }

    /// <summary>Allow additive exports and package version changes. Preserve the target, protocol and existing symbols.</summary>
    public static IReadOnlyList<string> BreakingChanges(VelaAbiManifest baseline, VelaAbiManifest candidate)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        var changes = new List<string>();
        if (baseline.Package != candidate.Package)
        {
            changes.Add("Package identity changed.");
        }

        if (baseline.RuntimeIdentifier != candidate.RuntimeIdentifier || baseline.LibraryFileName != candidate.LibraryFileName)
        {
            changes.Add("Target or library filename changed.");
        }

        if (baseline.AbiVersion != candidate.AbiVersion)
        {
            changes.Add("Native ABI protocol changed.");
        }

        var current = candidate.Exports.ToDictionary(e => e.Symbol, StringComparer.Ordinal);
        foreach (var old in baseline.Exports.OrderBy(e => e.Symbol, StringComparer.Ordinal))
        {
            if (!current.TryGetValue(old.Symbol, out var next))
            {
                changes.Add($"Removed symbol '{old.Symbol}'.");
            }
            else if (old.Name != next.Name || old.ReturnType != next.ReturnType ||
                !old.Parameters.SequenceEqual(next.Parameters, StringComparer.Ordinal))
            {
                changes.Add($"Changed signature of '{old.Symbol}'.");
            }
        }

        return changes;
    }
}
