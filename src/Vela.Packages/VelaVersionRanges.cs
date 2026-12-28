namespace Vela.Packages;

/// <summary>The version ranges that several packages ask for. A version has to satisfy each of them on its own.</summary>
/// <remarks>
/// One text with all the ranges would not be the same: a prerelease that only one of them names would count for all.
/// </remarks>
public sealed class VelaVersionRanges : IEquatable<VelaVersionRanges>
{
    private readonly string[] _ranges;

    /// <summary>Creates the condition from one or more ranges with the syntax of <see cref="SemVer.Satisfies(SemVer, string)"/>.</summary>
    /// <param name="ranges">The ranges. A repeated one counts once.</param>
    public VelaVersionRanges(params IEnumerable<string> ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        _ranges = [.. ranges.Distinct(StringComparer.Ordinal)];
        ArgumentOutOfRangeException.ThrowIfZero(_ranges.Length, nameof(ranges));
        foreach (var range in _ranges)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(range, nameof(ranges));
        }
    }

    /// <summary>Returns whether <paramref name="version"/> satisfies every range.</summary>
    public bool Accept(SemVer version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return Array.TrueForAll(_ranges, range => SemVer.Satisfies(version, range));
    }

    /// <summary>
    /// Returns whether one of the ranges names exactly <paramref name="version"/>, also as one of its alternatives. That is what
    /// an unlisted version needs to be chosen.
    /// </summary>
    public bool NameExactly(SemVer version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return Array.Exists(_ranges, range => SemVer.NamesExactly(version, range));
    }

    /// <summary>Allocation-free <see cref="Accept(SemVer)"/>. An unlisted version also needs a range that names it.</summary>
    internal bool Accept(SemVer.VersionCore version, bool unlisted)
    {
        var named = !unlisted;
        foreach (var range in _ranges)
        {
            if (!SemVer.Satisfies(version, range))
            {
                return false;
            }

            named = named || SemVer.NamesExactly(version, range);
        }

        return named;
    }

    /// <summary>Returns the version when one of the ranges is only that version.</summary>
    internal SemVer? FindExact()
    {
        foreach (var range in _ranges)
        {
            if (SemVer.TryParse(range.Trim(), out var version))
            {
                return version;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(VelaVersionRanges? other) => other is not null && _ranges.AsSpan().SequenceEqual(other._ranges);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as VelaVersionRanges);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var range in _ranges)
        {
            hash.Add(range, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    /// <summary>Returns the ranges for a message, such as <c>'^1.0.0' and '~1.2.0'</c>.</summary>
    public override string ToString() => string.Join(" and ", _ranges.Select(static range => $"'{range}'"));
}
