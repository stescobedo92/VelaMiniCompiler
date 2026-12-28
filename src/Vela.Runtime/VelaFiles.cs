using System.Buffers;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Security.Cryptography;

namespace Vela.Runtime;

public static partial class VelaIo
{
    /// <summary>The links that a path can go through. A longer chain is a loop.</summary>
    private const int MaximumLinks = 40;

    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    // A colon starts a drive or an alternate data stream.
    private static readonly SearchValues<char> ForbiddenOnWindows = SearchValues.Create("<>:\"|?*");

    /// <summary>Reads a whole file.</summary>
    public static ReadOnlyMemory<byte> ReadBytes(string path, string sourceLocation)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Creates or replaces a file.</summary>
    public static void WriteBytes(string path, ReadOnlyMemory<byte> bytes, string sourceLocation)
    {
        try
        {
            File.WriteAllBytes(path, bytes.Span);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Creates or replaces a file at once: another program sees the old text or the new one, never a part.</summary>
    public static void WriteTextAtomic(string path, string value, string sourceLocation) =>
        WriteAtomic(path, sourceLocation, value, static (stream, text) =>
        {
            using var writer = new StreamWriter(stream, Utf8, leaveOpen: true);
            writer.Write(text);
        });

    /// <summary>Creates or replaces a file at once, like <see cref="WriteTextAtomic"/>.</summary>
    public static void WriteBytesAtomic(string path, ReadOnlyMemory<byte> bytes, string sourceLocation) =>
        WriteAtomic(path, sourceLocation, bytes, static (stream, data) => stream.Write(data.Span));

    /// <summary>Publishes a complete measurement file without writing through a link to another file.</summary>
    public static void WriteReport(string path, Action<Stream> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        WriteAtomic(path, path, write, static (stream, save) => save(stream), followLink: false);
    }

    private static void WriteAtomic<T>(string path, string sourceLocation, T value, Action<FileStream, T> write, bool followLink = true)
    {
        string? temporary = null;
        try
        {
            // A normal write also goes through a link. Replacing the link would leave its file with the old content.
            var target = Path.GetFullPath(path);
            if (new FileInfo(target).LinkTarget is not null)
            {
                if (!followLink)
                {
                    throw new VelaIoException("Choose a report file that is not a symbolic link.", sourceLocation);
                }

                target = File.ResolveLinkTarget(target, returnFinalTarget: true)!.FullName;
            }
            if (Directory.Exists(target))
            {
                throw new VelaIoException($"The path '{path}' is a folder.", sourceLocation);
            }

            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            UnixFileMode? mode = null;
            if (!OperatingSystem.IsWindows() && File.Exists(target))
            {
                // The new file has the permissions of the old one, and nobody else reads it before that.
                mode = File.GetUnixFileMode(target);
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            var name = Path.Join(Path.GetDirectoryName(target), $".vela-{RandomNumberGenerator.GetHexString(16, lowercase: true)}.tmp");
            using (var stream = new FileStream(name, options))
            {
                temporary = name;
                write(stream, value);
                if (mode is { } permissions && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(stream.SafeFileHandle, permissions);
                }

                stream.Flush(flushToDisk: true);
            }

            Replace(name, target);
            temporary = null;
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
        finally
        {
            if (temporary is not null)
            {
                Discard(temporary);
            }
        }
    }

    /// <summary>
    /// Renames a file over another one. Windows refuses while a program has the old file open, which an antivirus or a
    /// reader does for a moment, so this tries again for one second. The waits are short, because a file that somebody
    /// reads all the time is free only between two readings.
    /// </summary>
    private static void Replace(string source, string target)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                File.Move(source, target, overwrite: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && OperatingSystem.IsWindows()
                && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1))
            {
                Thread.Sleep(1);
            }
        }
    }

    private static void Discard(string temporary)
    {
        try
        {
            File.Delete(temporary);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The failure of the write says more than this one.
        }
    }

    /// <summary>
    /// Joins a folder with a name that somebody else wrote, such as the one of an uploaded file. Gives None when the name
    /// leads outside the folder, or when Windows gives it another meaning.
    /// </summary>
    public static Option<string> Child(string folder, string name, string sourceLocation)
    {
        try
        {
            return IsChildName(name) && !LeavesThroughLink(folder, name) ? Option.Some(Path.Join(folder, name)) : Option.None<string>();
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    private static bool IsChildName(ReadOnlySpan<char> name)
    {
        if (name.Contains('\0'))
        {
            return false;
        }

        // Both separators count on every system, so that a program gives the same answer where it is tested and where it runs.
        foreach (var range in name.SplitAny('/', '\\'))
        {
            var part = name[range];
            if (part.IsEmpty || part is "." or ".." || (OperatingSystem.IsWindows() && !IsWindowsName(part)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Tells whether Windows creates a file with exactly this name.</summary>
    private static bool IsWindowsName(ReadOnlySpan<char> name)
    {
        // Windows removes the points and spaces at the end.
        if (name[^1] is '.' or ' ' || name.ContainsAny(ForbiddenOnWindows) || name.ContainsAnyInRange('\0', '\u001F'))
        {
            return false;
        }

        // A device keeps its meaning with an extension, such as NUL.txt.
        var point = name.IndexOf('.');
        Span<char> device = stackalloc char[7];
        var length = (point < 0 ? name : name[..point]).TrimEnd(' ').ToUpperInvariant(device);
        return length < 0 || !(device[..length] is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && device[3] is (>= '0' and <= '9') or '¹' or '²' or '³'));
    }

    /// <summary>Tells whether a link inside the folder takes the name to a place outside it.</summary>
    private static bool LeavesThroughLink(string folder, string name)
    {
        var root = Path.GetFullPath(folder.Length == 0 ? "." : folder);
        var path = root;
        foreach (var part in name.Split(Separators))
        {
            path = Path.Join(path, part);
            if (LinkTarget(path) is not null)
            {
                // Only now, because this looks at every folder from the root of the disk.
                var place = RealPath(Path.Join(root, name));
                var inside = Path.TrimEndingDirectorySeparator(RealPath(root)!) + Path.DirectorySeparatorChar;
                return place?.StartsWith(inside, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) != true;
            }
        }

        return false;
    }

    /// <summary>Follows every link of a full path. Gives null for a loop.</summary>
    private static string? RealPath(string path)
    {
        for (var links = 0; links <= MaximumLinks; links++)
        {
            if (!FollowFirstLink(ref path))
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>
    /// Puts the target of the first link of a path in its place. The parts of a target can be <c>..</c>, which means the
    /// folder above the place where the links before it lead, so the text alone does not say which one it is.
    /// </summary>
    /// <returns>False without links. The path then has no <c>..</c> either.</returns>
    private static bool FollowFirstLink(ref string path)
    {
        var current = Path.GetPathRoot(path)!;
        var rest = path.AsSpan(current.Length);
        while (!rest.IsEmpty)
        {
            var end = rest.IndexOfAny(Separators);
            var part = end < 0 ? rest : rest[..end];
            rest = end < 0 ? default : rest[(end + 1)..];
            if (part.IsEmpty || part is ".")
            {
                continue;
            }

            if (part is "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Join(current, part);
            if (LinkTarget(next) is { } target)
            {
                path = Path.Join(Path.Combine(current, target), rest);
                return true;
            }

            current = next;
        }

        path = current;
        return false;
    }

    /// <summary>Gives the target of a link as it is written, or null for anything else and for a path that does not exist.</summary>
    private static string? LinkTarget(string path)
    {
        try
        {
            // Asking for the target opens the file on Windows, so ask first whether there can be one.
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 ? null : new FileInfo(path).LinkTarget;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Gives the moment of the last change of a file or a folder.</summary>
    public static VelaInstant ModifiedAt(string path, string sourceLocation)
    {
        try
        {
            // This one fails for a path that does not exist. The other one gives the year 1601.
            _ = File.GetAttributes(path);
            return VelaInstant.FromUtc(File.GetLastWriteTimeUtc(path));
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Lists the files of a folder and of every folder inside it, sorted. It does not go into a linked folder.</summary>
    public static VelaArray<string> ListAllFiles(string path, string sourceLocation)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };
            var files = new List<string>(new FileSystemEnumerable<string>(path, static (ref FileSystemEntry entry) => entry.ToSpecifiedFullPath(), options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
                // A linked folder can contain itself. OneDrive marks its folders as links too, but they have no target.
                ShouldRecursePredicate = static (ref FileSystemEntry entry) =>
                    (entry.Attributes & FileAttributes.ReparsePoint) == 0 || entry.ToFileSystemInfo().LinkTarget is null
            });
            files.Sort(StringComparer.Ordinal);
            return new VelaArray<string>(files);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }
}
