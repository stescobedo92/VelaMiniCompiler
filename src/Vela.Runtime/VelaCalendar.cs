using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>Provides the operations of an instant and a date that depend on a calendar or a time zone.</summary>
public static class VelaCalendar
{
    private const int MaximumZoneLength = 64;

    // Only zones that exist, so the program cannot fill it with other names.
    private static readonly ConcurrentDictionary<string, TimeZoneInfo> Zones = new(StringComparer.Ordinal);

    /// <summary>Writes an instant as the clock of a time zone shows it, with a pattern such as <c>yyyy-MM-dd HH:mm</c>.</summary>
    /// <exception cref="VelaFormatException">The time zone does not exist or the pattern is not valid.</exception>
    public static string Format(VelaInstant instant, string pattern, string zone, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var local = InZone(instant, zone, sourceLocation);
        try
        {
            // .NET takes a single letter as the name of a whole format, which depends on it and not on the pattern.
            return pattern.Length == 0 ? throw new FormatException()
                : local.ToString(pattern.Length == 1 ? "%" + pattern : pattern, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            throw new VelaFormatException($"'{pattern}' is not a pattern of a date, such as 'yyyy-MM-dd HH:mm'.", sourceLocation);
        }
    }

    /// <summary>Gives the date that the calendar of a time zone shows now.</summary>
    public static DateOnly Today(string zone, string sourceLocation) =>
        DateOnly.FromDateTime(InZone(VelaInstant.Now(), zone, sourceLocation).DateTime);

    private static DateTimeOffset InZone(VelaInstant instant, string zone, string sourceLocation)
    {
        var utc = instant.ToUtc();
        var offset = FindZone(zone, sourceLocation).GetUtcOffset(utc);
        try
        {
            return new DateTimeOffset(DateTime.SpecifyKind(utc + offset, DateTimeKind.Unspecified), offset);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new VelaOverflowException("time zone conversion", sourceLocation, error);
        }
    }

    private static TimeZoneInfo FindZone(string name, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Zones.TryGetValue(name, out var zone))
        {
            return zone;
        }

        try
        {
            // Linux and macOS look for a file with this name, so a name with another form must not get there.
            if (IsZoneName(name) && SystemZone(name) is { } id)
            {
                // .NET also accepts the names of Windows there, such as UTC-11, and a program would work on one system only.
                var found = TimeZoneInfo.FindSystemTimeZoneById(id);
                if (OperatingSystem.IsWindows() || found.HasIanaId)
                {
                    return Zones.GetOrAdd(name, found);
                }
            }
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or System.Security.SecurityException
            or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
        }

        throw new VelaFormatException(
            $"The time zone '{name}' does not exist here. Use a name such as 'America/Mexico_City' or 'UTC'."
            + (OperatingSystem.IsLinux() ? " A Linux container also needs the package tzdata." : ""), sourceLocation);
    }

    private static bool IsZoneName(string name)
    {
        if (name.Length is 0 or > MaximumZoneLength || !char.IsAsciiLetter(name[0]))
        {
            return false;
        }

        foreach (var character in name)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('/' or '_' or '-' or '+'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Gives the name that the system uses. Windows has names of its own. .NET translates them, but not in a program with
    /// invariant globalization, which is how Vela publishes, so this asks the ICU library of Windows.
    /// </summary>
    private static string? SystemZone(string name)
    {
        if (!OperatingSystem.IsWindows() || name == "UTC")
        {
            return name;
        }

        var buffer = new char[128];
        int status;
        int length;
        try
        {
            length = GetWindowsZone(name, name.Length, buffer, buffer.Length, out status);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows before the version 1903. One without this library either has no zone except UTC.
            length = GetWindowsZoneOld(name, name.Length, buffer, buffer.Length, out status);
        }

        return status <= 0 && length > 0 && length <= buffer.Length ? new string(buffer, 0, length) : null;
    }

#pragma warning disable SYSLIB1054 // The generated code of LibraryImport needs unsafe code, which this project does not have.
    [DllImport("icu.dll", EntryPoint = "ucal_getWindowsTimeZoneID", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetWindowsZone(string id, int length, [Out] char[] windowsId, int capacity, out int status);

    [DllImport("icuin.dll", EntryPoint = "ucal_getWindowsTimeZoneID", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetWindowsZoneOld(string id, int length, [Out] char[] windowsId, int capacity, out int status);
#pragma warning restore SYSLIB1054

    /// <summary>Makes a date of its three numbers.</summary>
    /// <exception cref="VelaFormatException">The calendar has no such day.</exception>
    public static DateOnly FromParts(int year, int month, int day, string sourceLocation) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : throw new VelaFormatException(
                string.Create(CultureInfo.InvariantCulture, $"There is no day {day} of the month {month} of the year {year}."), sourceLocation);

    /// <summary>Gives the day of the week of ISO 8601: 1 is Monday and 7 is Sunday.</summary>
    public static int Weekday(DateOnly date) => date.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)date.DayOfWeek;

    /// <summary>Gives the days from a date to a later one. It is negative for an earlier one.</summary>
    public static int DaysBetween(DateOnly start, DateOnly end) => end.DayNumber - start.DayNumber;

    /// <summary>Adds months. A day that the month does not have becomes the last one of that month.</summary>
    public static DateOnly AddMonths(DateOnly date, int months, string sourceLocation)
    {
        try
        {
            return date.AddMonths(months);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new VelaOverflowException("Date addition", sourceLocation, error);
        }
    }
}
