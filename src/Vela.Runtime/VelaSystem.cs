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
    private const int TerminationMilliseconds = 1_000;

    /// <summary>
    /// Executes a child process with bounded time and captured output without invoking a shell. A name without a folder is
    /// the program that <see cref="Which"/> finds, never one of the current folder.
    /// </summary>
    /// <param name="program">The executable name or path.</param>
    /// <param name="arguments">
    /// The arguments passed directly to the executable. Windows runs a batch file with its command interpreter, so the
    /// arguments of one cannot have quotation marks, percent signs or line breaks.
    /// </param>
    /// <param name="timeoutMilliseconds">
    /// The maximum time, which includes the output, because a process that the program leaves in the background can keep it
    /// open. Then the result says so and has what was written until then. Ending the program can take one second more.
    /// </param>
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

        // The other program can write to the same place.
        VelaConsole.Flush();
        try
        {
            return Run(CreateStartInfo(file, [.. arguments], sourceLocation), timeoutMilliseconds, maximumOutputBytes);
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

    private static VelaProcessResult Run(ProcessStartInfo startInfo, int timeoutMilliseconds, int maximumOutputBytes)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Process '{startInfo.FileName}' did not start.");
        }

        using var stop = new CancellationTokenSource();
        var output = new CapturedText(maximumOutputBytes);
        var error = new CapturedText(maximumOutputBytes);

        // The limit includes the output, because a process that this one leaves in the background can keep it open.
        var end = Task.WhenAll(
            process.WaitForExitAsync(stop.Token),
            output.ReadAsync(process.StandardOutput, stop.Token),
            error.ReadAsync(process.StandardError, stop.Token));
        bool timedOut;
        try
        {
            // This thread measures the time, because a timer needs a free thread of the pool and a busy server can have none.
            timedOut = !Wait(end, timeoutMilliseconds);
            if (timedOut)
            {
                End(process, end);
            }
            else
            {
                end.GetAwaiter().GetResult();
            }
        }
        finally
        {
            stop.Cancel();
        }

        var (outputText, isOutputTruncated) = output.Result;
        var (errorText, isErrorTruncated) = error.Result;
        return new VelaProcessResult(timedOut ? -1 : process.ExitCode, outputText, errorText, timedOut, isOutputTruncated || isErrorTruncated);
    }

    private static void End(Process process, Task end)
    {
        var isRunning = !process.HasExited;
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process exited between the timeout and termination request.
        }

        if (isRunning)
        {
            // What the process wrote before the limit can still be on its way.
            _ = Wait(end, TerminationMilliseconds);
        }
    }

    /// <summary>Returns whether the task ended before the limit, also with an error, which it does not throw.</summary>
    private static bool Wait(Task task, int milliseconds) => Task.WaitAny([task], milliseconds) >= 0;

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

    /// <summary>The start of an output. It can be read while the output is still open.</summary>
    private sealed class CapturedText(int maximumBytes)
    {
        private readonly Lock _lock = new();
        private readonly StringBuilder _text = new(Math.Min(maximumBytes, 4096));
        private int _bytes;
        private bool _isTruncated;

        internal (string Text, bool IsTruncated) Result
        {
            get
            {
                lock (_lock)
                {
                    return (_text.ToString(), _isTruncated);
                }
            }
        }

        /// <summary>Reads until the end, so that the process never waits for somebody to read its output.</summary>
        internal async Task ReadAsync(StreamReader reader, CancellationToken cancellation)
        {
            const int BlockSize = 4096;
            using var text = new StreamReader(
                new PartialReads(reader.BaseStream), reader.CurrentEncoding, detectEncodingFromByteOrderMarks: true, BlockSize);

            // There is room for each block, so the two halves of a character are never in different ones.
            var buffer = new char[BlockSize];
            int count;
            while ((count = await text.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false)) > 0)
            {
                Append(buffer.AsSpan(0, count));
            }
        }

        private void Append(ReadOnlySpan<char> text)
        {
            lock (_lock)
            {
                if (_isTruncated)
                {
                    // The result is the start of the output, without gaps.
                    return;
                }

                var available = maximumBytes - _bytes;
                var bytes = Encoding.UTF8.GetByteCount(text);
                if (bytes > available)
                {
                    _isTruncated = true;
                    text = text[..FindFittingCharacterCount(text, available)];
                    bytes = Encoding.UTF8.GetByteCount(text);
                }

                _text.Append(text);
                _bytes += bytes;
            }
        }
    }

    /// <summary>
    /// Leaves room in the buffer of a <see cref="StreamReader"/>. With a full buffer it waits for more before it returns the
    /// text that it already has, and that text would be lost when the wait is cancelled.
    /// </summary>
    private sealed class PartialReads(Stream source) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            source.ReadAsync(buffer[..^1], cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, count - 1);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                source.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
