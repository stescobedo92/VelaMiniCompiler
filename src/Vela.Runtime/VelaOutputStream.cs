using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>
/// Writes to standard output or standard error on Linux and macOS. The stream of .NET holds the lock of
/// <see cref="Console.Out"/> while it writes. A thread that prints holds that lock too and waits for the one of
/// <see cref="VelaOutputWriter"/>, so both would wait for each other.
/// </summary>
/// <param name="descriptor">1 for standard output or 2 for standard error.</param>
internal sealed partial class VelaOutputStream(int descriptor) : Stream
{
    private const int Interrupted = 4;
    private const int BrokenPipe = 32;

    private static readonly int WouldBlock = OperatingSystem.IsLinux() ? 11 : 35;

    // The value of PIPE_BUF. The system can put the text of another program in the middle of a longer write to a pipe.
    private static readonly int WholeWrite = OperatingSystem.IsLinux() ? 4096 : 512;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    /// <summary>
    /// Writes every byte. A line reaches the reader in one piece, unless it is very long, also when several programs share
    /// the pipe. As in .NET, a reader that left is not a failure, because it has what it wanted.
    /// </summary>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            var written = Write(descriptor, buffer, (nuint)LengthOfWholeLines(buffer));
            if (written >= 0)
            {
                buffer = buffer[(int)written..];
                continue;
            }

            var error = Marshal.GetLastPInvokeError();
            if (error == BrokenPipe)
            {
                return;
            }

            if (error == WouldBlock)
            {
                // The program that started this one can share a pipe that does not wait for its reader.
                Thread.Sleep(1);
            }
            else if (error != Interrupted)
            {
                throw new IOException(Marshal.GetPInvokeErrorMessage(error), error);
            }
        }
    }

    private static int LengthOfWholeLines(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length <= WholeWrite)
        {
            return buffer.Length;
        }

        var end = buffer[..WholeWrite].LastIndexOf((byte)'\n');
        if (end < 0)
        {
            // The first line is longer than that, and the next ones do not depend on it.
            end = buffer.IndexOf((byte)'\n');
        }

        return end < 0 ? buffer.Length : end + 1;
    }

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Write(int descriptor, ReadOnlySpan<byte> bytes, nuint count);
}
