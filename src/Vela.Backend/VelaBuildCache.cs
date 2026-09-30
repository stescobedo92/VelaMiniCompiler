using System.Buffers;
using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Backend;

/// <summary>
/// Bookkeeping for incremental builds: stable work-directory keys, content fingerprints, stamp files,
/// and a cross-process workspace lock. Everything here runs on every <c>vela run</c>/<c>vela build</c>,
/// so hashing uses pooled buffers and runtime-tree scanning avoids per-file allocations.
/// </summary>
internal static class VelaBuildCache
{
    private const int HashHexLength = 32;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Returns a stable, filesystem-safe key for the given identity parts.</summary>
    public static string Key(params ReadOnlySpan<string> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts)
        {
            AppendText(hash, part);
            // A separator that cannot occur in paths keeps ("ab", "c") and ("a", "bc") distinct.
            hash.AppendData("\0"u8);
        }

        return ToHex(hash);
    }

    /// <summary>Returns the SHA-256 of <paramref name="text"/> encoded as UTF-8, without allocating an encoded copy.</summary>
    public static string HashText(string text)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendText(hash, text);
        return ToHex(hash);
    }

    /// <summary>
    /// Summarizes the source trees of the runtime projects a generated program links against. A change to
    /// any runtime source file (development checkouts) invalidates cached outputs; installed releases never
    /// change these trees, so the scan is the only cost.
    /// </summary>
    public static string RuntimeStamp(IEnumerable<string> projectPaths)
    {
        long count = 0;
        long latestTicks = 0;
        long totalLength = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var projectPath in projectPaths)
        {
            var directory = Path.GetDirectoryName(projectPath);
            if (directory is null || !Directory.Exists(directory))
            {
                continue;
            }

            var entries = new FileSystemEnumerable<(long Ticks, long Length)>(
                directory,
                static (ref FileSystemEntry entry) => (entry.LastWriteTimeUtc.UtcTicks, entry.Length),
                options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
                ShouldRecursePredicate = static (ref FileSystemEntry entry) =>
                    !entry.FileName.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    && !entry.FileName.Equals("obj", StringComparison.OrdinalIgnoreCase)
            };
            foreach (var (ticks, length) in entries)
            {
                count++;
                totalLength += length;
                latestTicks = Math.Max(latestTicks, ticks);
            }
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{count}:{latestTicks}:{totalLength}");
    }

    /// <summary>Describes a file by length and write time, or returns null when it does not exist.</summary>
    public static string? FileStamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{info.Length}:{info.LastWriteTimeUtc.Ticks}")
            : null;
    }

    /// <summary>Reads a <c>key=value</c> stamp file; a missing or unreadable stamp is empty.</summary>
    public static Dictionary<string, string> ReadStamp(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var separator = line.IndexOf('=', StringComparison.Ordinal);
                if (separator > 0)
                {
                    values[line[..separator]] = line[(separator + 1)..];
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            values.Clear();
        }

        return values;
    }

    /// <summary>Writes a stamp atomically so an interrupted build never leaves a stamp that claims success.</summary>
    public static void WriteStamp(string path, IReadOnlyDictionary<string, string> values)
    {
        var builder = new StringBuilder();
        foreach (var (key, value) in values.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append(key).Append('=').Append(value).Append('\n');
        }

        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporaryPath, builder.ToString(), Utf8);
        File.Move(temporaryPath, path, overwrite: true);
    }

    /// <summary>Deletes a stamp so a build that fails or is cancelled halfway is never treated as current.</summary>
    public static void InvalidateStamp(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next build compares fingerprints and rebuilds anyway.
        }
    }

    /// <summary>
    /// Takes an exclusive, process-wide lock on <paramref name="directory"/>. Returns null when another
    /// Vela process holds it, so the caller can fall back to a private throwaway directory.
    /// </summary>
    public static IDisposable? TryLock(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            return new FileStream(
                Path.Combine(directory, ".vela.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void AppendText(IncrementalHash hash, string text)
    {
        const int ChunkCharacters = 16 * 1024;
        var buffer = ArrayPool<byte>.Shared.Rent(Utf8.GetMaxByteCount(Math.Min(text.Length, ChunkCharacters)));
        try
        {
            var remaining = text.AsSpan();
            while (!remaining.IsEmpty)
            {
                var length = Math.Min(remaining.Length, ChunkCharacters);
                // Never split a surrogate pair across chunks: the encoder would replace each half.
                if (length < remaining.Length && char.IsHighSurrogate(remaining[length - 1]))
                {
                    length--;
                }

                var written = Utf8.GetBytes(remaining[..length], buffer);
                hash.AppendData(buffer, 0, written);
                remaining = remaining[length..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ToHex(IncrementalHash hash)
    {
        Span<byte> digest = stackalloc byte[32];
        _ = hash.GetHashAndReset(digest);
        return Convert.ToHexStringLower(digest[..(HashHexLength / 2)]);
    }
}
