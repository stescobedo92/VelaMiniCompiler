using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Vela.Packages;

/// <summary>SemVer major.minor.patch with comparison and range matching.</summary>
public sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    /// <summary>Major version component.</summary>
    public int Major { get; }

    /// <summary>Minor version component.</summary>
    public int Minor { get; }

    /// <summary>Patch version component.</summary>
    public int Patch { get; }

    /// <summary>Initializes a new SemVer instance.</summary>
    public SemVer(int major, int minor, int patch)
    {
        if (major < 0 || minor < 0 || patch < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(major), "Version components must be non-negative.");
        }

        Major = major;
        Minor = minor;
        Patch = patch;
    }

    /// <summary>Parses a <c>major.minor.patch</c> version string.</summary>
    public static SemVer Parse(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return TryParse(text, out var version)
            ? version
            : throw new FormatException($"Version '{text}' is not a valid SemVer major.minor.patch value.");
    }

    /// <summary>Tries to parse a version string; never throws, including for components that overflow <see cref="int"/>.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out SemVer? version)
    {
        version = null;
        if (text is null || !TryParseCore(text, out var core))
        {
            return false;
        }

        version = new SemVer(core.Major, core.Minor, core.Patch);
        return true;
    }

    /// <summary>Returns whether <paramref name="version"/> satisfies <paramref name="range"/>.</summary>
    /// <remarks>
    /// Supports <c>*</c>, <c>latest</c>, exact versions, <c>&gt;</c>, <c>&gt;=</c>, <c>&lt;</c>, <c>&lt;=</c>,
    /// space-separated AND clauses, <c>a - b</c> hyphen ranges and <c>||</c> alternatives. Caret and tilde follow
    /// npm/Cargo: <c>^1.2.3</c> is <c>&gt;=1.2.3 &lt;2.0.0</c>, <c>^0.2.3</c> is <c>&gt;=0.2.3 &lt;0.3.0</c>,
    /// <c>^0.0.3</c> is <c>&gt;=0.0.3 &lt;0.0.4</c> and <c>~1.2.3</c> is <c>&gt;=1.2.3 &lt;1.3.0</c>.
    /// </remarks>
    public static bool Satisfies(SemVer version, string range)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(range);
        return Satisfies(new VersionCore(version.Major, version.Minor, version.Patch), range);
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

    /// <inheritdoc />
    public int CompareTo(SemVer? other)
    {
        if (other is null)
        {
            return 1;
        }

        return Compare(this, other);
    }

    /// <inheritdoc />
    public bool Equals(SemVer? other) =>
        other is not null
        && Major == other.Major
        && Minor == other.Minor
        && Patch == other.Patch;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SemVer other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch);

    /// <inheritdoc />
    public override string ToString() => $"{Major}.{Minor}.{Patch}";

    /// <summary>Compares two SemVer values.</summary>
    public static int Compare(SemVer left, SemVer right)
    {
        var major = left.Major.CompareTo(right.Major);
        if (major != 0)
        {
            return major;
        }

        var minor = left.Minor.CompareTo(right.Minor);
        return minor != 0 ? minor : left.Patch.CompareTo(right.Patch);
    }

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

    private static bool SatisfiesAndGroup(VersionCore version, ReadOnlySpan<char> group)
    {
        // A hyphen range ("1.2.0 - 1.3.0") is a single clause; otherwise space-separated clauses are ANDed.
        var hyphen = group.IndexOf(" - ", StringComparison.Ordinal);
        if (hyphen >= 0)
        {
            var lower = ParseCore(group[..hyphen].Trim());
            var upper = ParseCore(group[(hyphen + 3)..].Trim());
            return version.CompareTo(lower) >= 0 && version.CompareTo(upper) <= 0;
        }

        while (!group.IsEmpty)
        {
            var space = group.IndexOf(' ');
            if (!SatisfiesClause(version, space >= 0 ? group[..space] : group))
            {
                return false;
            }

            if (space < 0)
            {
                break;
            }

            group = group[(space + 1)..];
        }

        return true;
    }

    private static bool SatisfiesClause(VersionCore version, ReadOnlySpan<char> clause)
    {
        clause = clause.Trim();
        if (clause.IsEmpty || clause is "*" or "latest")
        {
            return true;
        }

        return clause[0] switch
        {
            '^' => SatisfiesCaret(version, ParseCore(clause[1..])),
            '~' => SatisfiesTilde(version, ParseCore(clause[1..])),
            '>' when clause.Length > 1 && clause[1] == '=' => version.CompareTo(ParseCore(clause[2..])) >= 0,
            '>' => version.CompareTo(ParseCore(clause[1..])) > 0,
            '<' when clause.Length > 1 && clause[1] == '=' => version.CompareTo(ParseCore(clause[2..])) <= 0,
            '<' => version.CompareTo(ParseCore(clause[1..])) < 0,
            _ => version.CompareTo(ParseCore(clause)) == 0
        };
    }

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
            : throw new FormatException($"Version '{text.ToString()}' is not a valid SemVer major.minor.patch value.");

    /// <summary>
    /// Parses exactly <c>major.minor.patch</c>. Pre-release and build suffixes are rejected, so accepted text is the
    /// version's <see cref="ToString"/> form and names the same path segment.
    /// </summary>
    internal static bool TryParseCanonical(ReadOnlySpan<char> text, out VersionCore core)
    {
        if (text.ContainsAny('-', '+'))
        {
            core = default;
            return false;
        }

        return TryParseCore(text, out core);
    }

    internal static SemVer FromCore(VersionCore core) => new(core.Major, core.Minor, core.Patch);

    private static bool TryParseCore(ReadOnlySpan<char> text, out VersionCore core)
    {
        core = default;

        // Pre-release and build suffixes are accepted but ignored: only the numeric core takes part in matching.
        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            text = text[..plus];
        }

        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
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

        core = new VersionCore(major, minor, patch);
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

    internal readonly record struct VersionCore(int Major, int Minor, int Patch)
    {
        public int CompareTo(VersionCore other)
        {
            var major = Major.CompareTo(other.Major);
            if (major != 0)
            {
                return major;
            }

            var minor = Minor.CompareTo(other.Minor);
            return minor != 0 ? minor : Patch.CompareTo(other.Patch);
        }
    }
}
