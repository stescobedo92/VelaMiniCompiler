using System.Runtime.CompilerServices;

namespace Vela.Packages;

/// <summary>Validates package names and versions before they become file-system paths or registry URLs.</summary>
public static class VelaPackageName
{
    /// <summary>The maximum number of characters in a package name.</summary>
    public const int MaxLength = 128;

    /// <summary>The maximum number of characters in a version path segment.</summary>
    public const int MaxVersionLength = 128;

    /// <summary>Returns whether <paramref name="name"/> is a valid package name.</summary>
    /// <param name="name">The candidate package name.</param>
    /// <returns><see langword="true"/> when the name is one safe, portable path and URL segment.</returns>
    /// <remarks>
    /// Valid names match <c>^[A-Za-z][A-Za-z0-9._-]{0,127}$</c> and contain no <c>..</c>. They also must not
    /// end with <c>.</c> (Windows strips trailing dots, so two names would share one directory) or be a
    /// Windows device name such as <c>con</c> or <c>com1</c>, which would open a device instead of a directory.
    /// </remarks>
    public static bool IsValid(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || name.Length > MaxLength || !char.IsAsciiLetter(name[0]) || name[^1] == '.')
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            var c = name[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_') && (c != '.' || name[i - 1] == '.'))
            {
                return false;
            }
        }

        return !IsWindowsDeviceName(name);
    }

    /// <summary>Returns whether <paramref name="version"/> is safe to use as a path and URL segment.</summary>
    /// <param name="version">The candidate version text.</param>
    /// <returns><see langword="true"/> when the version is one safe path and URL segment.</returns>
    /// <remarks>
    /// A version segment starts with a digit, uses only <c>[0-9A-Za-z.+-]</c>, contains no <c>..</c> and does
    /// not end with <c>.</c>. This is a path-safety check, not a full SemVer grammar check.
    /// </remarks>
    public static bool IsValidVersion(ReadOnlySpan<char> version)
    {
        if (version.IsEmpty || version.Length > MaxVersionLength || !char.IsAsciiDigit(version[0]) || version[^1] == '.')
        {
            return false;
        }

        for (var i = 1; i < version.Length; i++)
        {
            var c = version[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '+') && (c != '.' || version[i - 1] == '.'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Throws an <see cref="ArgumentException"/> when <paramref name="name"/> is not a valid package name.</summary>
    /// <param name="name">The package name to validate.</param>
    /// <param name="paramName">The caller's parameter name, captured automatically.</param>
    public static void ThrowIfInvalid(string name, [CallerArgumentExpression(nameof(name))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(name, paramName);
        if (!IsValid(name))
        {
            throw new ArgumentException(DescribeInvalidName(name), paramName);
        }
    }

    /// <summary>Throws an <see cref="ArgumentException"/> when <paramref name="version"/> is not a safe version segment.</summary>
    /// <param name="version">The version text to validate.</param>
    /// <param name="paramName">The caller's parameter name, captured automatically.</param>
    public static void ThrowIfInvalidVersion(string version, [CallerArgumentExpression(nameof(version))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(version, paramName);
        if (!IsValidVersion(version))
        {
            throw new ArgumentException(DescribeInvalidVersion(version), paramName);
        }
    }

    internal static string DescribeInvalidName(string name) =>
        $"Package name '{name}' is invalid: a name starts with an ASCII letter, uses only letters, digits, '.', '_' and '-', "
        + $"is at most {MaxLength} characters, contains no '..', does not end with '.' and is not a reserved device name.";

    internal static string DescribeInvalidVersion(string version) =>
        $"Package version '{version}' is invalid: a version starts with a digit, uses only letters, digits, '.', '+' and '-', "
        + $"is at most {MaxVersionLength} characters, contains no '..' and does not end with '.'.";

    private static bool IsWindowsDeviceName(ReadOnlySpan<char> name)
    {
        // Windows resolves "con", "con.txt", "COM1.lib", ... to devices regardless of the extension.
        var dot = name.IndexOf('.');
        var stem = dot >= 0 ? name[..dot] : name;
        return stem.Length switch
        {
            3 => stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase),
            4 => (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                    || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && char.IsAsciiDigit(stem[3]),
            _ => false
        };
    }
}
