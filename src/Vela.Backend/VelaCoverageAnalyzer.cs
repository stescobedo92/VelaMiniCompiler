using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vela.Backend;

/// <summary>Statement coverage of one source file: how many statements ran and which lines never did.</summary>
/// <param name="FilePath">The source file path as recorded in coverage locations.</param>
/// <param name="TotalStatements">The number of coverable statements in the file.</param>
/// <param name="CoveredStatements">The number of statements observed during the test run.</param>
/// <param name="UncoveredLines">The distinct 1-based lines holding statements that never ran.</param>
public sealed record VelaFileCoverage(string FilePath, int TotalStatements, int CoveredStatements, IReadOnlyList<int> UncoveredLines)
{
    /// <summary>Gets the covered percentage, or 100 when the file has no statements.</summary>
    public double Percent => TotalStatements == 0 ? 100 : 100.0 * CoveredStatements / TotalStatements;
}

/// <summary>Statement coverage of a whole test run, per file and in total.</summary>
/// <param name="Files">Per-file coverage ordered by file path.</param>
public sealed record VelaCoverageReport(IReadOnlyList<VelaFileCoverage> Files)
{
    /// <summary>Gets the total number of coverable statements.</summary>
    public int TotalStatements => Files.Sum(static file => file.TotalStatements);

    /// <summary>Gets the total number of covered statements.</summary>
    public int CoveredStatements => Files.Sum(static file => file.CoveredStatements);

    /// <summary>Gets the overall covered percentage, or 100 when there are no statements.</summary>
    public double Percent => TotalStatements == 0 ? 100 : 100.0 * CoveredStatements / TotalStatements;

    /// <summary>Renders the report as indented JSON without reflection, so it stays Native-AOT safe.</summary>
    /// <returns>The JSON document.</returns>
    public string ToJson()
    {
        var builder = new StringBuilder();
        builder.AppendLine("{");
        builder.Append("  \"totalStatements\": ").Append(TotalStatements.ToString(CultureInfo.InvariantCulture)).AppendLine(",");
        builder.Append("  \"coveredStatements\": ").Append(CoveredStatements.ToString(CultureInfo.InvariantCulture)).AppendLine(",");
        builder.Append("  \"percent\": ").Append(Percent.ToString("0.00", CultureInfo.InvariantCulture)).AppendLine(",");
        builder.AppendLine("  \"files\": [");
        for (var index = 0; index < Files.Count; index++)
        {
            var file = Files[index];
            builder.Append("    { \"path\": \"").Append(JsonEncodedText.Encode(file.FilePath)).Append('"');
            builder.Append(", \"totalStatements\": ").Append(file.TotalStatements.ToString(CultureInfo.InvariantCulture));
            builder.Append(", \"coveredStatements\": ").Append(file.CoveredStatements.ToString(CultureInfo.InvariantCulture));
            builder.Append(", \"percent\": ").Append(file.Percent.ToString("0.00", CultureInfo.InvariantCulture));
            builder.Append(", \"uncoveredLines\": [").Append(string.Join(", ", file.UncoveredLines.Select(static line => line.ToString(CultureInfo.InvariantCulture)))).Append("] }");
            builder.AppendLine(index + 1 < Files.Count ? "," : string.Empty);
        }

        builder.AppendLine("  ]");
        builder.AppendLine("}");
        return builder.ToString();
    }
}

/// <summary>
/// Computes statement coverage for a coverage-instrumented test run. The denominator is exact by
/// construction: it is the set of <c>VelaCoverage.Hit("file:line:column")</c> calls the compiler emitted
/// into the generated source, and the numerator is the subset a run actually recorded.
/// </summary>
public static class VelaCoverageAnalyzer
{
    private const string HitPrefix = "VelaCoverage.Hit(\"";

    /// <summary>Extracts every coverable statement location emitted into <paramref name="generatedSource"/>.</summary>
    /// <param name="generatedSource">The C# source produced with the coverage compile option.</param>
    /// <returns>The distinct statement locations in ordinal order.</returns>
    public static string[] ExtractStatementLocations(string generatedSource)
    {
        ArgumentNullException.ThrowIfNull(generatedSource);
        var locations = new SortedSet<string>(StringComparer.Ordinal);
        var span = generatedSource.AsSpan();
        var index = 0;
        while (index < span.Length)
        {
            var found = span[index..].IndexOf(HitPrefix, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }

            var start = index + found + HitPrefix.Length;
            var end = start;
            while (end < span.Length && span[end] != '"')
            {
                end += span[end] == '\\' ? 2 : 1;
            }

            if (end >= span.Length)
            {
                break;
            }

            locations.Add(Unescape(span[start..end]));
            index = end + 1;
        }

        return [.. locations];
    }

    /// <summary>Analyzes a coverage-instrumented generated source against the executed <paramref name="hits"/>.</summary>
    /// <param name="generatedSource">The C# source produced with the coverage compile option.</param>
    /// <param name="hits">The executed statement locations recorded by the run.</param>
    /// <returns>The per-file coverage report.</returns>
    public static VelaCoverageReport Analyze(string generatedSource, IReadOnlySet<string> hits)
    {
        ArgumentNullException.ThrowIfNull(hits);
        var byFile = new Dictionary<string, (int Total, int Covered, SortedSet<int> Uncovered)>(StringComparer.Ordinal);
        foreach (var location in ExtractStatementLocations(generatedSource))
        {
            if (!TrySplit(location, out var path, out var line))
            {
                continue;
            }

            if (!byFile.TryGetValue(path, out var entry))
            {
                entry = (0, 0, []);
                byFile.Add(path, entry);
            }

            if (hits.Contains(location))
            {
                entry.Covered++;
            }
            else
            {
                entry.Uncovered.Add(line);
            }

            entry.Total++;
            byFile[path] = entry;
        }

        var files = byFile
            .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => new VelaFileCoverage(pair.Key, pair.Value.Total, pair.Value.Covered, [.. pair.Value.Uncovered]))
            .ToArray();
        return new VelaCoverageReport(files);
    }

    private static bool TrySplit(string location, out string path, out int line)
    {
        path = string.Empty;
        line = 0;
        var lastColon = location.LastIndexOf(':');
        var lineColon = lastColon > 0 ? location.LastIndexOf(':', lastColon - 1) : -1;
        if (lineColon <= 0
            || !int.TryParse(location.AsSpan(lineColon + 1, lastColon - lineColon - 1), NumberStyles.None, CultureInfo.InvariantCulture, out line))
        {
            return false;
        }

        path = location[..lineColon];
        return path.Length > 0 && line > 0;
    }

    /// <summary>Undoes <see cref="CSharpEmitter.EscapeText"/>, whose escapes mean the same in a regular expression.</summary>
    private static string Unescape(ReadOnlySpan<char> value) => value.Contains('\\') ? Regex.Unescape(value.ToString()) : value.ToString();
}
