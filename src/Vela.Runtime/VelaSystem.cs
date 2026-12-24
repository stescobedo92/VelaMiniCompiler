using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Vela.Runtime;

/// <summary>Contains the bounded result of a child process.</summary>
public sealed record VelaProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool Truncated);

/// <summary>Provides safe process and host-system primitives without invoking a shell.</summary>
public static class VelaSystem
{
    private const int MaximumTimeoutMilliseconds = 600_000;
    private const int MaximumCaptureBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Executes a child process with bounded time and captured output without invoking a shell. A name without a folder is
    /// the program that <see cref="Which"/> finds, never one of the current folder.
    /// </summary>
    /// <param name="program">The executable name or path.</param>
    /// <param name="arguments">
    /// The arguments passed directly to the executable. Windows runs a batch file with its command interpreter, so the
    /// arguments of one cannot have quotation marks, percent signs or line breaks.
    /// </param>
    /// <param name="timeoutMilliseconds">The maximum execution time.</param>
    /// <param name="maximumOutputBytes">The maximum UTF-8 byte count captured from each output stream.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The process exit status and bounded output.</returns>
    /// <exception cref="VelaProcessException">The options are invalid or the process cannot be started or terminated.</exception>
    public static VelaProcessResult Exec(
        string program,
        IEnumerable<string> arguments,
        int timeoutMilliseconds,
        int maximumOutputBytes,
        string sourceLocation)
    {
        if (string.IsNullOrWhiteSpace(program))
        {
            throw new VelaProcessException("Process program cannot be empty.", sourceLocation);
        }

        ArgumentNullException.ThrowIfNull(arguments);
        if (timeoutMilliseconds is < 1 or > MaximumTimeoutMilliseconds)
        {
            throw new VelaProcessException($"Process timeout must be between 1 and {MaximumTimeoutMilliseconds} milliseconds.", sourceLocation);
        }

        if (maximumOutputBytes is < 1 or > MaximumCaptureBytes)
        {
            throw new VelaProcessException($"Process output limit must be between 1 and {MaximumCaptureBytes} bytes.", sourceLocation);
        }

        var file = program;
        if (!HasFolder(program))
        {
            var found = Which(program);
            file = found.HasValue ? found.Value : throw new VelaProcessException($"Program '{program}' is not in the folders of PATH.", sourceLocation);
        }

        try
        {
            return ExecAsync(CreateStartInfo(file, [.. arguments], sourceLocation), timeoutMilliseconds, maximumOutputBytes).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException or AggregateException)
        {
            // An AggregateException says that part of the processes did not end after the time limit.
            throw new VelaProcessException($"Unable to execute process '{program}'.", sourceLocation, exception);
        }
    }

    private static bool HasFolder(string program) => program.Contains(Path.DirectorySeparatorChar) || program.Contains(Path.AltDirectorySeparatorChar);

    private static ProcessStartInfo CreateStartInfo(string file, string[] arguments, string sourceLocation)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = file,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Windows ignores final points and spaces, which GetFullPath removes.
        if (!OperatingSystem.IsWindows() || !IsBatchFile(Path.GetFullPath(file)))
        {
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            return startInfo;
        }

        // Windows passes a batch file to cmd.exe, which reads the arguments as part of a command. Between quotation marks it
        // only gives a meaning to the characters that are refused here.
        var command = new StringBuilder("/e:ON /v:OFF /d /c \"");
        AppendBatchArgument(command, Path.GetFullPath(file), "The path of a batch file", sourceLocation);
        foreach (var argument in arguments)
        {
            command.Append(' ');
            AppendBatchArgument(command, argument, "An argument of a batch file", sourceLocation);
        }

        startInfo.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        startInfo.Arguments = command.Append('"').ToString();
        return startInfo;
    }

    private static bool IsBatchFile(string path) =>
        Path.GetExtension(path.AsSpan()) is var extension
        && (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase));

    private static void AppendBatchArgument(StringBuilder command, string value, string name, string sourceLocation)
    {
        if (value.AsSpan().IndexOfAny("\"%\r\n\0") >= 0)
        {
            throw new VelaProcessException($"{name} cannot have quotation marks, percent signs or line breaks, because Windows would run them as commands.", sourceLocation);
        }

        command.Append('"').Append(value);

        // The programs that the batch file calls read a final \" as a quotation mark of the value.
        command.Append('\\', value.Length - value.AsSpan().TrimEnd('\\').Length).Append('"');
    }

    /// <summary>
    /// Finds an executable in the folder of this program, on Windows, and then in the folders of <c>PATH</c>. The current
    /// folder is not one of them, because a program can work in a folder that somebody else writes.
    /// </summary>
    /// <param name="program">The executable name or path.</param>
    /// <returns>The absolute executable path when found; otherwise, an empty option.</returns>
    public static Option<string> Which(string program)
    {
        if (string.IsNullOrWhiteSpace(program))
        {
            return Option.None<string>();
        }

        if (HasFolder(program))
        {
            return File.Exists(program) ? Option.Some(Path.GetFullPath(program)) : Option.None<string>();
        }

        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [string.Empty];
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified);
        foreach (var directory in OperatingSystem.IsWindows() ? folders.Prepend(AppContext.BaseDirectory) : folders)
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory, OperatingSystem.IsWindows() && Path.GetExtension(program).Length == 0 ? program + extension : program);
                if (IsExecutable(candidate))
                {
                    return Option.Some(Path.GetFullPath(candidate));
                }
            }
        }

        return Option.None<string>();
    }

    private static bool IsExecutable(string path) => File.Exists(path)
        && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);

    /// <summary>Returns the identifier of the current Vela process.</summary>
    /// <returns>The current process identifier.</returns>
    public static int ProcessId() => Environment.ProcessId;

    /// <summary>Returns the host temporary-directory root.</summary>
    /// <returns>The host temporary-directory path.</returns>
    public static string TemporaryDirectory() => Path.GetTempPath();

    private static async Task<VelaProcessResult> ExecAsync(ProcessStartInfo startInfo, int timeoutMilliseconds, int maximumOutputBytes)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Process '{startInfo.FileName}' did not start.");
        }

        var outputTask = CaptureAsync(process.StandardOutput, maximumOutputBytes);
        var errorTask = CaptureAsync(process.StandardError, maximumOutputBytes);
        var timedOut = false;
        using var timeout = new CancellationTokenSource(timeoutMilliseconds);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            timedOut = true;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process exited between the timeout and termination request.
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
        }

        var output = await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        return new VelaProcessResult(
            timedOut ? -1 : process.ExitCode,
            output.Text,
            error.Text,
            timedOut,
            output.Truncated || error.Truncated);
    }

    private static async Task<CapturedText> CaptureAsync(StreamReader reader, int maximumBytes)
    {
        var builder = new StringBuilder(Math.Min(maximumBytes, 4096));
        var buffer = new char[4096];
        var capturedBytes = 0;
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            if (capturedBytes >= maximumBytes)
            {
                truncated = true;
                continue;
            }

            var available = maximumBytes - capturedBytes;
            var span = buffer.AsSpan(0, count);
            var bytes = Encoding.UTF8.GetByteCount(span);
            if (bytes <= available)
            {
                builder.Append(span);
                capturedBytes += bytes;
                continue;
            }

            var length = FindFittingCharacterCount(span, available);
            builder.Append(span[..length]);
            capturedBytes += Encoding.UTF8.GetByteCount(span[..length]);
            truncated = true;
        }

        return new CapturedText(builder.ToString(), truncated);
    }

    private static int FindFittingCharacterCount(ReadOnlySpan<char> value, int maximumBytes)
    {
        var low = 0;
        var high = value.Length;
        while (low < high)
        {
            var middle = low + (high - low + 1) / 2;
            if (Encoding.UTF8.GetByteCount(value[..middle]) <= maximumBytes)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        if (low > 0 && low < value.Length && char.IsHighSurrogate(value[low - 1]) && char.IsLowSurrogate(value[low]))
        {
            low--;
        }

        return low;
    }

    private sealed record CapturedText(string Text, bool Truncated);
}
