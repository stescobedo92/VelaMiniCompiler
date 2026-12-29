using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Vela.Packages;

/// <summary>A SemVer 2.0 version with precedence comparison and range matching.</summary>
/// <remarks>Build metadata is validated while parsing and then dropped: it never takes part in precedence or identity.</remarks>
public sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    /// <summary>Major version component.</summary>
    public int Major { get; }

    /// <summary>Minor version component.</summary>
    public int Minor { get; }

    /// <summary>Patch version component.</summary>
    public int Patch { get; }

    /// <summary>Dot-separated prerelease identifiers without the leading hyphen; empty for a stable version.</summary>
    public string Prerelease { get; }

    /// <summary>Gets whether this version carries prerelease identifiers.</summary>
    public bool IsPrerelease => Prerelease.Length != 0;

    /// <summary>Initializes a stable version.</summary>
    public SemVer(int major, int minor, int patch)
        : this(major, minor, patch, string.Empty)
    {
    }

    /// <summary>Initializes a version with prerelease identifiers.</summary>
    public SemVer(int major, int minor, int patch, string prerelease)
    {
        ArgumentNullException.ThrowIfNull(prerelease);
        if (major < 0 || minor < 0 || patch < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(major), "Version components must be non-negative.");
        }

        if (prerelease.Length != 0 && !AreValidIdentifiers(prerelease, rejectLeadingZeros: true))
        {
            throw new ArgumentException($"'{prerelease}' is not a valid SemVer prerelease.", nameof(prerelease));
        }

        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = prerelease;
    }

    /// <summary>Parses a SemVer 2.0 version string.</summary>
    public static SemVer Parse(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return TryParse(text, out var version)
            ? version
            : throw new FormatException($"Version '{text}' is not a valid SemVer 2.0 value (expected e.g. 1.0.0 or 1.2.3-beta.1).");
    }

    /// <summary>Tries to parse a version string; never throws, including for components that overflow <see cref="int"/>.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out SemVer? version)
    {
        version = null;
        if (text is null || !TryParseCore(text, out var core))
        {
            return false;
        }

        version = FromCore(core);
        return true;
    }

    /// <summary>Returns whether <paramref name="version"/> satisfies <paramref name="range"/>.</summary>
    /// <remarks>
    /// Supports <c>*</c>, <c>latest</c>, exact versions, <c>&gt;</c>, <c>&gt;=</c>, <c>&lt;</c>, <c>&lt;=</c>,
    /// space-separated AND clauses, <c>a - b</c> hyphen ranges and <c>||</c> alternatives. Caret and tilde follow
    /// npm/Cargo: <c>^1.2.3</c> is <c>&gt;=1.2.3 &lt;2.0.0</c>, <c>^0.2.3</c> is <c>&gt;=0.2.3 &lt;0.3.0</c>,
    /// <c>^0.0.3</c> is <c>&gt;=0.0.3 &lt;0.0.4</c> and <c>~1.2.3</c> is <c>&gt;=1.2.3 &lt;1.3.0</c>.
    /// A prerelease only satisfies a range that names a prerelease of the same major.minor.patch, so
    /// <c>^1.0.0-beta.1</c> accepts <c>1.0.0-beta.2</c> and <c>1.1.0</c> but not <c>1.1.0-beta.1</c>.
    /// </remarks>
    public static bool Satisfies(SemVer version, string range)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(range);
        return Satisfies(version.ToCore(), range);
    }

    /// <summary>Allocation-free <see cref="Satisfies(SemVer, string)"/> for callers that scan many candidate versions.</summary>
    internal static bool Satisfies(VersionCore candidate, ReadOnlySpan<char> range)
    {
        var remaining = range;
        while (true)
        {
            var separator = remaining.IndexOf("||", StringComparison.Ordinal);
            var group = separator >= 0 ? remaining[..separator] : remaining;
            if (SatisfiesAndGroup(candidate, group.Trim()))
            {
                return true;
            }

            if (separator < 0)
            {
                return false;
            }

            remaining = remaining[(separator + 2)..];
        }
    }

    /// <summary>Returns whether every part of <paramref name="range"/> has the syntax of <see cref="Satisfies(SemVer, string)"/>.</summary>
    /// <remarks><see cref="Satisfies(SemVer, string)"/> stops at the first part that decides, so it does not see an error after it.</remarks>
    internal static bool IsRange(string range)
    {
        foreach (var alternative in range.Split("||", StringSplitOptions.TrimEntries))
        {
            var hyphen = alternative.IndexOf(" - ", StringComparison.Ordinal);
            string[] versions = hyphen >= 0 ? [alternative[..hyphen].Trim(), alternative[(hyphen + 3)..].Trim()] : alternative.Split(' ');
            foreach (var version in versions)
            {
                var clause = version.AsSpan().Trim();
                if (!(hyphen < 0 && clause is "" or "*" or "latest") && !TryParseCore(hyphen < 0 ? clause[OperatorLength(clause)..] : clause, out _))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Returns whether one alternative of <paramref name="range"/> is exactly <paramref name="candidate"/>.</summary>
    /// <remarks>Unlisted versions resolve only this way, never through an operator or a wildcard.</remarks>
    internal static bool NamesExactly(VersionCore candidate, ReadOnlySpan<char> range)
    {
        while (true)
        {
            var separator = range.IndexOf("||", StringComparison.Ordinal);
            var alternative = (separator >= 0 ? range[..separator] : range).Trim();
            if (TryParseCore(alternative, out var exact) && candidate.CompareTo(exact) == 0)
            {
                return true;
            }

            if (separator < 0)
            {
                return false;
            }

            range = range[(separator + 2)..];
        }
    }

    /// <summary>Whether an alternative of a range is only this version.</summary>
    internal static bool NamesExactly(SemVer version, string range) => NamesExactly(version.ToCore(), range);

    /// <inheritdoc />
    public int CompareTo(SemVer? other) => other is null ? 1 : Compare(this, other);

    /// <inheritdoc />
    public bool Equals(SemVer? other) =>
        other is not null
        && Major == other.Major
        && Minor == other.Minor
        && Patch == other.Patch
        && string.Equals(Prerelease, other.Prerelease, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SemVer other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease);

    /// <inheritdoc />
    public override string ToString() => Prerelease.Length == 0
        ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}")
        : string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}-{Prerelease}");

    /// <summary>Compares two versions by SemVer 2.0 precedence.</summary>
    public static int Compare(SemVer left, SemVer right) => left.ToCore().CompareTo(right.ToCore());

    /// <summary>Determines whether two versions are equal.</summary>
    public static bool operator ==(SemVer? left, SemVer? right) =>
        left is null ? right is null : left.Equals(right);

    /// <summary>Determines whether two versions are not equal.</summary>
    public static bool operator !=(SemVer? left, SemVer? right) => !(left == right);

    /// <summary>Determines whether <paramref name="left"/> is less than <paramref name="right"/>.</summary>
    public static bool operator <(SemVer left, SemVer right) => Compare(left, right) < 0;

    /// <summary>Determines whether <paramref name="left"/> is greater than <paramref name="right"/>.</summary>
    public static bool operator >(SemVer left, SemVer right) => Compare(left, right) > 0;

    /// <summary>Determines whether <paramref name="left"/> is less than or equal to <paramref name="right"/>.</summary>
    public static bool operator <=(SemVer left, SemVer right) => Compare(left, right) <= 0;

    /// <summary>Determines whether <paramref name="left"/> is greater than or equal to <paramref name="right"/>.</summary>
    public static bool operator >=(SemVer left, SemVer right) => Compare(left, right) >= 0;

    private VersionCore ToCore() => new(Major, Minor, Patch, Prerelease);

    private static bool SatisfiesAndGroup(VersionCore version, ReadOnlySpan<char> group)
    {
        // A prerelease needs one clause that opts in to prereleases of exactly this major.minor.patch.
        var allowed = version.Prerelease.IsEmpty;

        // A hyphen range ("1.2.0 - 1.3.0") is a single clause; otherwise space-separated clauses are ANDed.
        var hyphen = group.IndexOf(" - ", StringComparison.Ordinal);
        if (hyphen >= 0)
        {
            var lower = ParseCore(group[..hyphen].Trim());
            var upper = ParseCore(group[(hyphen + 3)..].Trim());
            return (allowed || version.IsPrereleaseOf(lower) || version.IsPrereleaseOf(upper))
                && version.CompareTo(lower) >= 0 && version.CompareTo(upper) <= 0;
        }

        while (!group.IsEmpty)
        {
            var space = group.IndexOf(' ');
            if (!SatisfiesClause(version, (space >= 0 ? group[..space] : group).Trim(), ref allowed))
            {
                return false;
            }

            if (space < 0)
            {
                break;
            }

            group = group[(space + 1)..];
        }

        return allowed;
    }

    private static bool SatisfiesClause(VersionCore version, ReadOnlySpan<char> clause, ref bool allowed)
    {
        if (clause.IsEmpty || clause is "*" or "latest")
        {
            return true;
        }

        var length = OperatorLength(clause);
        var baseline = ParseCore(clause[length..]);
        allowed |= version.IsPrereleaseOf(baseline);
        return clause[..length] switch
        {
            "^" => SatisfiesCaret(version, baseline),
            "~" => SatisfiesTilde(version, baseline),
            ">=" => version.CompareTo(baseline) >= 0,
            ">" => version.CompareTo(baseline) > 0,
            "<=" => version.CompareTo(baseline) <= 0,
            "<" => version.CompareTo(baseline) < 0,
            _ => version.CompareTo(baseline) == 0
        };
    }

    private static int OperatorLength(ReadOnlySpan<char> clause) => clause[0] switch
    {
        '^' or '~' => 1,
        '>' or '<' => clause.Length > 1 && clause[1] == '=' ? 2 : 1,
        _ => 0
    };

    // The left-most non-zero component is fixed: ^1.2.3 := >=1.2.3 <2.0.0, ^0.2.3 := >=0.2.3 <0.3.0 and
    // ^0.0.3 := >=0.0.3 <0.0.4. Comparing components instead of computing the exclusive bound avoids overflow.
    private static bool SatisfiesCaret(VersionCore version, VersionCore baseline)
    {
        if (version.CompareTo(baseline) < 0)
        {
            return false;
        }

        if (baseline.Major != 0)
        {
            return version.Major == baseline.Major;
        }

        return baseline.Minor != 0
            ? version.Major == 0 && version.Minor == baseline.Minor
            : version.Major == 0 && version.Minor == 0 && version.Patch == baseline.Patch;
    }

    // ~1.2.3 := >=1.2.3 <1.3.0 and ~0.2.3 := >=0.2.3 <0.3.0.
    private static bool SatisfiesTilde(VersionCore version, VersionCore baseline) =>
        version.CompareTo(baseline) >= 0
        && version.Major == baseline.Major
        && version.Minor == baseline.Minor;

    private static VersionCore ParseCore(ReadOnlySpan<char> text) =>
        TryParseCore(text, out var core)
            ? core
            : throw new FormatException($"Version '{text.ToString()}' is not a valid SemVer 2.0 value.");

    /// <summary>
    /// Parses a version whose text is already its <see cref="ToString"/> form (no build metadata), so accepted text
    /// names the same path segment.
    /// </summary>
    internal static bool TryParseCanonical(ReadOnlySpan<char> text, out VersionCore core)
    {
        if (text.Contains('+'))
        {
            core = default;
            return false;
        }

        return TryParseCore(text, out core);
    }

    internal static SemVer FromCore(VersionCore core) =>
        new(core.Major, core.Minor, core.Patch, core.Prerelease.IsEmpty ? string.Empty : core.Prerelease.ToString());

    private static bool TryParseCore(ReadOnlySpan<char> text, out VersionCore core)
    {
        core = default;
        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            if (!AreValidIdentifiers(text[(plus + 1)..], rejectLeadingZeros: false))
            {
                return false;
            }

            text = text[..plus];
        }

        var prerelease = ReadOnlySpan<char>.Empty;
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = text[(dash + 1)..];
            if (!AreValidIdentifiers(prerelease, rejectLeadingZeros: true))
            {
                return false;
            }

            text = text[..dash];
        }

        if (!TryReadComponent(ref text, out var major)
            || !TryReadDot(ref text)
            || !TryReadComponent(ref text, out var minor)
            || !TryReadDot(ref text)
            || !TryReadComponent(ref text, out var patch)
            || !text.IsEmpty)
        {
            return false;
        }

        core = new VersionCore(major, minor, patch, prerelease);
        return true;
    }

    private static bool AreValidIdentifiers(ReadOnlySpan<char> text, bool rejectLeadingZeros)
    {
        foreach (var range in text.Split('.'))
        {
            var identifier = text[range];
            if (identifier.IsEmpty)
            {
                return false;
            }

            var numeric = true;
            foreach (var character in identifier)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character != '-')
                {
                    return false;
                }

                numeric &= char.IsAsciiDigit(character);
            }

            if (rejectLeadingZeros && numeric && identifier.Length > 1 && identifier[0] == '0')
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadComponent(ref ReadOnlySpan<char> text, out int value)
    {
        var length = 0;
        while (length < text.Length && char.IsAsciiDigit(text[length]))
        {
            length++;
        }

        // SemVer forbids leading zeros; int.TryParse rejects components that overflow Int32.
        if (length == 0
            || (length > 1 && text[0] == '0')
            || !int.TryParse(text[..length], NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            value = 0;
            return false;
        }

        text = text[length..];
        return true;
    }

    private static bool TryReadDot(ref ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[0] != '.')
        {
            return false;
        }

        text = text[1..];
        return true;
    }

    /// <summary>A parsed version over its source text, so scanning thousands of signed targets allocates nothing.</summary>
    internal readonly ref struct VersionCore(int major, int minor, int patch, ReadOnlySpan<char> prerelease)
    {
        public int Major { get; } = major;

        public int Minor { get; } = minor;

        public int Patch { get; } = patch;

        public ReadOnlySpan<char> Prerelease { get; } = prerelease;

        /// <summary>Whether both are prereleases of the same major.minor.patch.</summary>
        public bool IsPrereleaseOf(VersionCore other) =>
            !Prerelease.IsEmpty && !other.Prerelease.IsEmpty
            && Major == other.Major && Minor == other.Minor && Patch == other.Patch;

        public int CompareTo(VersionCore other)
        {
            var order = Major.CompareTo(other.Major);
            order = order != 0 ? order : Minor.CompareTo(other.Minor);
            order = order != 0 ? order : Patch.CompareTo(other.Patch);
            if (order != 0)
            {
                return order;
            }

            // A stable version has higher precedence than any of its prereleases.
            return Prerelease.IsEmpty || other.Prerelease.IsEmpty
                ? Prerelease.IsEmpty.CompareTo(other.Prerelease.IsEmpty)
                : ComparePrerelease(Prerelease, other.Prerelease);
        }

        private static int ComparePrerelease(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
        {
            while (true)
            {
                var leftEnd = left.IndexOf('.');
                var rightEnd = right.IndexOf('.');
                var order = CompareIdentifier(leftEnd >= 0 ? left[..leftEnd] : left, rightEnd >= 0 ? right[..rightEnd] : right);
                if (order != 0 || leftEnd < 0 || rightEnd < 0)
                {
                    // Equal so far: the version with more identifiers has higher precedence.
                    return order != 0 ? order : (leftEnd >= 0).CompareTo(rightEnd >= 0);
                }

                left = left[(leftEnd + 1)..];
                right = right[(rightEnd + 1)..];
            }
        }

        private static int CompareIdentifier(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
        {
            var leftNumeric = !left.ContainsAnyExceptInRange('0', '9');
            var rightNumeric = !right.ContainsAnyExceptInRange('0', '9');
            if (leftNumeric != rightNumeric)
            {
                return leftNumeric ? -1 : 1;
            }

            // Without leading zeros a longer number is larger, so arbitrarily long identifiers compare without parsing.
            return leftNumeric && left.Length != right.Length
                ? left.Length.CompareTo(right.Length)
                : Math.Sign(left.SequenceCompareTo(right));
        }
    }
}
