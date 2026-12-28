using Vela.Packages;

namespace Vela.Backend;

/// <summary>Combines the version ranges that several packages ask for.</summary>
internal static class VelaVersionRanges
{
    // Whoever publishes a package writes its ranges, so the combinations have a limit.
    private const int MaxAlternatives = 64;

    /// <summary>Writes a range for the versions that all of <paramref name="ranges"/> accept.</summary>
    /// <remarks>
    /// The one case that is wider is a prerelease that only some of them accept, because a range opts in to them as a whole.
    /// Whoever uses the result has to ask each range about the version that was chosen.
    /// </remarks>
    /// <param name="ranges">The ranges; at least one.</param>
    /// <returns>
    /// The range, or <see langword="null"/> when the exact versions that they name already exclude each other, or when they have
    /// too many alternatives. A range that comes back may have no version.
    /// </returns>
    public static string? Intersect(IEnumerable<string> ranges)
    {
        var distinct = ranges.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length == 1)
        {
            return distinct[0];
        }

        List<string> combined = ["*"];
        foreach (var range in distinct)
        {
            var alternatives = range.Split("||", StringSplitOptions.TrimEntries);
            var next = new List<string>();
            foreach (var left in combined)
            {
                foreach (var right in alternatives)
                {
                    if (IntersectAlternatives(left, right) is { } both)
                    {
                        next.Add(both);
                        if (next.Count > MaxAlternatives)
                        {
                            return null;
                        }
                    }
                }
            }

            combined = next;
        }

        return combined.Count == 0 ? null : string.Join(" || ", combined);
    }

    private static string? IntersectAlternatives(string left, string right)
    {
        // An exact version stays alone: only then does it also find one that its author unlisted.
        if (SemVer.TryParse(left, out var exact))
        {
            return SemVer.Satisfies(exact, right) ? left : null;
        }

        if (SemVer.TryParse(right, out exact))
        {
            return SemVer.Satisfies(exact, left) ? right : null;
        }

        return left == "*" ? WithoutHyphen(right) : $"{left} {WithoutHyphen(right)}";
    }

    // "1.0.0 - 2.0.0" cannot have other clauses next to it.
    private static string WithoutHyphen(string alternative) =>
        alternative.IndexOf(" - ", StringComparison.Ordinal) is var hyphen and >= 0
            ? $">={alternative[..hyphen].Trim()} <={alternative[(hyphen + 3)..].Trim()}"
            : alternative;
}
