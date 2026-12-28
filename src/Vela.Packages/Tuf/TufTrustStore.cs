using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Packages.Tuf;

/// <summary>Trusted TUF state persisted for one registry source.</summary>
/// <param name="Source">The normalized registry source the record belongs to.</param>
/// <param name="Anchor">Fingerprint of the root this chain of trust started from (first use or explicit root).</param>
/// <param name="RootVersion">Version of the currently trusted root.</param>
/// <param name="TargetsVersion">Highest targets metadata version accepted so far.</param>
/// <param name="Root">The currently trusted root metadata envelope.</param>
/// <param name="TargetsDigest">Lowercase SHA-256 of the accepted targets document, when recorded.</param>
internal sealed record TufTrustRecord(
    string Source,
    string Anchor,
    int RootVersion,
    int TargetsVersion,
    JsonElement Root,
    string? TargetsDigest = null);

/// <summary>Stores one <see cref="TufTrustRecord"/> per registry source in a per-user directory.</summary>
internal sealed class TufTrustStore
{
    private const long MaxRecordBytes = 16L * 1024 * 1024;
    private const int MaxAttempts = 5;

    public TufTrustStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        RootDirectory = Path.GetFullPath(directory);
    }

    public string RootDirectory { get; }

    /// <summary>Gets how long a command waits for another one that uses the same registry.</summary>
    internal TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Normalizes a registry URI so equivalent spellings share one trust record.</summary>
    public static string NormalizeSource(Uri registryUri)
    {
        ArgumentNullException.ThrowIfNull(registryUri);
        if (registryUri.IsFile)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(registryUri.LocalPath)).Replace('\\', '/');
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            {
                // Case-insensitive file systems: "C:\Reg" and "c:\reg" are the same registry.
                path = path.ToLowerInvariant();
            }

            return path.StartsWith('/') ? $"file://{path}/" : $"file:///{path}/";
        }

        // Scheme, host, non-default port and path only: user info, query and fragment never select a trust root.
        var port = registryUri.IsDefaultPort ? string.Empty : ":" + registryUri.Port.ToString(CultureInfo.InvariantCulture);
        // A registry's base URL and the URL of its service index name the same registry, so they share one trust record.
        const string Index = "/index.json";
        var absolutePath = registryUri.AbsolutePath;
        absolutePath = absolutePath.EndsWith(Index, StringComparison.Ordinal) ? absolutePath[..^(Index.Length - 1)]
            : absolutePath.EndsWith('/') ? absolutePath
            : absolutePath + "/";
        return $"{registryUri.Scheme}://{registryUri.IdnHost.ToLowerInvariant()}{port}{absolutePath}";
    }

    public string GetRecordPath(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(source), hash);
        return Path.Combine(RootDirectory, Convert.ToHexStringLower(hash) + ".json");
    }

    /// <summary>
    /// Acquires the cross-process update lock for one normalized source. The returned stream must be held for the
    /// entire load-verify-save sequence so concurrent restores cannot lose a root rotation or targets floor.
    /// </summary>
    /// <exception cref="VelaRegistryRestoreException">Another process kept the lock for <see cref="LockTimeout"/>.</exception>
    public async Task<FileStream> AcquireLockAsync(string source, CancellationToken cancellationToken)
    {
        var lockDirectory = Path.Combine(RootDirectory, "locks");
        var lockPath = Path.Combine(lockDirectory, Path.GetFileName(GetRecordPath(source)) + ".lock");
        CreateOwnerOnlyDirectory(RootDirectory);
        CreateOwnerOnlyDirectory(lockDirectory);
        var waiting = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                return new FileStream(lockPath, options);
            }
            catch (IOException) when (waiting.Elapsed < LockTimeout)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                throw new VelaRegistryRestoreException(
                    $"The trust of registry '{source}' is still in use after {LockTimeout.TotalSeconds:0} seconds. Another vela command is probably restoring from it: "
                    + $"wait until it ends and try again. ('{lockPath}': {ex.Message})",
                    ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new TufVerificationException($"TUF trust lock '{lockPath}' could not be opened: {ex.Message}", ex);
            }
        }
    }

    /// <summary>Loads the record for <paramref name="source"/>, or <see langword="null"/> when none is pinned.</summary>
    /// <exception cref="TufVerificationException">The record exists but cannot be read or is malformed.</exception>
    public TufTrustRecord? TryLoad(string source)
    {
        var path = GetRecordPath(source);
        TufTrustRecord? record;
        try
        {
            using var stream = Retry(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
            if (stream.Length > MaxRecordBytes)
            {
                throw Corrupted(path, null);
            }

            record = JsonSerializer.Deserialize(stream, TufJsonContext.Default.TufTrustRecord);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (JsonException ex)
        {
            throw Corrupted(path, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TufVerificationException($"TUF trust record '{path}' could not be read: {ex.Message}", ex);
        }

        if (record is null
            || !string.Equals(record.Source, source, StringComparison.Ordinal)
            || string.IsNullOrEmpty(record.Anchor)
            || record.RootVersion < 1
            || record.TargetsVersion < 0
            || record.Root.ValueKind != JsonValueKind.Object
            || record.TargetsDigest is not null && !IsSha256Hex(record.TargetsDigest))
        {
            throw Corrupted(path, null);
        }

        return record;
    }

    /// <summary>Atomically replaces the record for <see cref="TufTrustRecord.Source"/>; the file is owner-only on Unix.</summary>
    public void Save(TufTrustRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var path = GetRecordPath(record.Source);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            CreateOwnerOnlyDirectory(RootDirectory);
            var content = JsonSerializer.SerializeToUtf8Bytes(record, TufJsonContext.Default.TufTrustRecord);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(tempPath, options))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            Retry(() =>
            {
                File.Move(tempPath, path, overwrite: true);
                return path;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TufVerificationException($"TUF trust record '{path}' could not be written: {ex.Message}", ex);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    /// <summary>
    /// Windows does not replace a file while another command reads it, nor open one that is being replaced. The lock does not
    /// prevent it, because who only looks at the trust does not take it.
    /// </summary>
    private static T Retry<T>(Func<T> open)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return open();
            }
            catch (Exception exception) when (OperatingSystem.IsWindows() && attempt < MaxAttempts
                && exception is IOException and not FileNotFoundException and not DirectoryNotFoundException or UnauthorizedAccessException)
            {
                Thread.Sleep(10 << attempt);
            }
        }
    }

    private static bool IsSha256Hex(string value) =>
        value.Length == 64 && value.All(static character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void CreateOwnerOnlyDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static TufVerificationException Corrupted(string path, Exception? inner)
    {
        var message = $"TUF trust record '{path}' is corrupted. Delete it to trust the registry's current root again.";
        return inner is null ? new TufVerificationException(message) : new TufVerificationException(message, inner);
    }
}
