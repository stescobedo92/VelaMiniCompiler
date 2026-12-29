using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Vela.Runtime;

/// <summary>
/// Writes the text of a program to a file or to another program. Asking the system to write costs much more than preparing
/// a line, so the lines that come together share a write. A line waits about a millisecond, also when the program prints
/// nothing more, and only after many others: a program with a few lines writes each one at once.
/// </summary>
internal sealed class VelaOutputWriter : TextWriter
{
    /// <summary>The texts of each period of <see cref="PeriodMilliseconds"/> that do not wait.</summary>
    internal const int ImmediateWrites = 32;

    /// <summary>The characters that a write has at most.</summary>
    internal const int Capacity = 16 * 1024;

    private const int PeriodMilliseconds = 10;

    private readonly Lock _gate;
    private readonly Stream _stream;
    private readonly Encoding _encoding;
    private readonly Encoder _encoder;
    private readonly VelaOutputWriter? _earlier;
    private char[] _characters = [];
    private byte[] _bytes = [];
    private int _count;
    private ulong _writers;
    private Exception? _failure;
    private ulong _untold;
    private Exception? _failureInPool;
    private long _periodStart;
    private int _periodWrites;
    private volatile bool _immediate;
    private int _endedWrites;
    private int _fullWrites;
    private int _stalledWrite = -1;
    private bool _isWatched;
    private AutoResetEvent? _work;
    private PosixSignalRegistration[] _signals = [];

    /// <summary>Creates the writer of standard output.</summary>
    /// <param name="stream">Receives the bytes.</param>
    /// <param name="encoding">The encoding of the text. Its byte order mark is not written.</param>
    internal VelaOutputWriter(Stream stream, Encoding encoding)
    {
        _gate = new Lock();
        _stream = stream;
        _encoding = encoding;

        // A character outside the basic plane can come in two texts, and the encoder keeps its first half.
        _encoder = encoding.GetEncoder();
    }

    /// <summary>
    /// Creates the writer of standard error. Nothing waits in it, and what waits in <paramref name="earlier"/> goes out
    /// before each text, so a file that receives both has them in order.
    /// </summary>
    /// <param name="stream">Receives the bytes.</param>
    /// <param name="encoding">The encoding of the text. Its byte order mark is not written.</param>
    /// <param name="earlier">The writer of standard output, if it is this class.</param>
    /// <param name="isTerminal">Whether the errors go to a terminal, and so to another place than <paramref name="earlier"/>.</param>
    internal VelaOutputWriter(Stream stream, Encoding encoding, VelaOutputWriter? earlier, bool isTerminal = false)
        : this(stream, encoding)
    {
        if (earlier is not null && !isTerminal)
        {
            // Both can go to the same pipe, which can mix two long writes. For a terminal, .NET takes the lock of
            // Console.Out to write, and a thread that prints takes it before this one.
            _gate = earlier._gate;
        }

        _earlier = earlier;
        _immediate = true;
    }

    /// <summary>
    /// How long a line waits for the next ones, and up to half as much again if it comes just after a full buffer. A native
    /// program that runs out of stack ends without running anything more, so this is short.
    /// </summary>
    internal int DelayMilliseconds { get; init; } = 1;

    /// <summary>
    /// The program that reads the output may have stopped reading. This is how long a signal waits before it ends this
    /// program, and how long <see cref="Flush"/> waits for the texts of other threads.
    /// </summary>
    internal int StalledMilliseconds { get; init; } = 500;

    public override Encoding Encoding => _encoding;

    // Two threads can share a bit. One of them then waits for the other as for itself, or takes its failure.
    private static ulong CurrentWriter => 1UL << Environment.CurrentManagedThreadId;

    public override void Write(char value) => Append(new ReadOnlySpan<char>(in value), endsLine: false);

    public override void Write(char[] buffer, int index, int count) => Append(buffer.AsSpan(index, count), endsLine: false);

    public override void Write(ReadOnlySpan<char> buffer) => Append(buffer, endsLine: false);

    public override void Write(string? value) => Append(value, endsLine: false);

    public override void WriteLine() => Append(default, endsLine: true);

    public override void WriteLine(ReadOnlySpan<char> buffer) => Append(buffer, endsLine: true);

    public override void WriteLine(string? value) => Append(value, endsLine: true);

    // The base class writes the value and the end of the line in two steps, and standard error could go between them.
    public override void WriteLine(bool value) => WriteLine(value ? bool.TrueString : bool.FalseString);

    public override void WriteLine(char value) => Append(new ReadOnlySpan<char>(in value), endsLine: true);

    public override void WriteLine(int value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(uint value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(long value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(ulong value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(float value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(double value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(decimal value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(char[]? buffer) => Append(buffer, endsLine: true);

    public override void WriteLine(char[] buffer, int index, int count) => Append(buffer.AsSpan(index, count), endsLine: true);

    public override void WriteLine(StringBuilder? value) => WriteLine(value?.ToString());

    /// <summary>
    /// Writes what waits. A write that failed while the program did something else fails here. If the reader stopped
    /// reading, a thread that printed nothing of what waits goes on without it.
    /// </summary>
    public override void Flush()
    {
        // The text of this thread is still counted while another thread writes it.
        if ((Volatile.Read(ref _count) == 0 && Volatile.Read(ref _failure) is null) || !TryEnter())
        {
            return;
        }

        try
        {
            ThrowFailure();
            WriteWaiting();
        }
        finally
        {
            _gate.Exit();
        }
    }

    /// <summary>Writes what waits, for a caller that cannot fail. A thread that lost text hears of a failure in its next one.</summary>
    internal void Settle()
    {
        if (Volatile.Read(ref _count) == 0)
        {
            return;
        }

        lock (_gate)
        {
            SettleLocked();
        }
    }

    /// <summary>
    /// Writes what waits because the program ends, however long its reader takes: nothing that the program printed is lost.
    /// From here on nothing waits.
    /// </summary>
    /// <returns>The failure that no text told, or that perhaps the wrong task heard of, or null.</returns>
    internal Exception? Finish()
    {
        _immediate = true;

        // From here on, a thread that prints sees the change, or this one sees its text.
        Interlocked.MemoryBarrierProcessWide();
        if (Volatile.Read(ref _count) == 0 && Volatile.Read(ref _failure) is null && Volatile.Read(ref _failureInPool) is null)
        {
            // Another thread can still be writing an error that nobody reads.
            return null;
        }

        lock (_gate)
        {
            SettleLocked();
            var failure = _failure ?? _failureInPool;
            _failure = null;
            _failureInPool = null;
            _untold = 0;
            return failure;
        }
    }

    /// <summary>
    /// Takes the lock to write what waits. A thread that printed nothing of it does not depend on a reader that stopped
    /// reading, so it waits for each write of the others once.
    /// </summary>
    private bool TryEnter()
    {
        if ((Volatile.Read(ref _writers) & CurrentWriter) != 0)
        {
            _gate.Enter();
            return true;
        }

        while (true)
        {
            var write = Volatile.Read(ref _endedWrites);
            if (_gate.TryEnter(write == Volatile.Read(ref _stalledWrite) ? 0 : StalledMilliseconds))
            {
                return true;
            }

            // A reader that is only slow let a write end.
            if (write == Volatile.Read(ref _endedWrites))
            {
                Volatile.Write(ref _stalledWrite, write);
                return false;
            }
        }
    }

    private void Append(ReadOnlySpan<char> text, bool endsLine)
    {
        lock (_gate)
        {
            _earlier?.Settle();
            ThrowFailure();
            if (text.IsEmpty && !endsLine)
            {
                return;
            }

            if (_characters.Length == 0)
            {
                _characters = GC.AllocateUninitializedArray<char>(Capacity);
                _bytes = GC.AllocateUninitializedArray<byte>(_encoding.GetMaxByteCount(Capacity));
            }

            if (_count > 0 && text.Length + (endsLine ? CoreNewLine.Length : 0) > Capacity - _count)
            {
                // Each write has whole lines, because another program can write to the same place.
                WriteWaiting();
                Volatile.Write(ref _fullWrites, _fullWrites + 1);
            }

            var isFirst = _count == 0;
            Copy(text);
            if (endsLine)
            {
                Copy(CoreNewLine);
            }

            // A recursion without end stops the process at once, so the lines that it prints near its end do not wait.
            if (_immediate || (isFirst && !CanWait()) || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                WriteWaiting();
                return;
            }

            _writers |= CurrentWriter;
        }
    }

    private void Copy(ReadOnlySpan<char> text)
    {
        while (text.Length > Capacity - _count)
        {
            var part = Capacity - _count;
            text[..part].CopyTo(_characters.AsSpan(_count));
            _count = Capacity;
            WriteWaiting();
            text = text[part..];
        }

        text.CopyTo(_characters.AsSpan(_count));
        _count += text.Length;
    }

    private void WriteWaiting()
    {
        if (_count == 0)
        {
            return;
        }

        try
        {
            WriteBytes();
        }
        catch (Exception error)
        {
            // This thread hears of it now, and the others that printed something of it later.
            KeepFailure(error, _writers & ~CurrentWriter);
            if ((_writers & CurrentWriter) != 0)
            {
                KeepFailureInPool(error);
            }

            throw;
        }
        finally
        {
            EndWrite();
        }
    }

    private void WriteBytes() => _stream.Write(_bytes.AsSpan(0, _encoder.GetBytes(_characters.AsSpan(0, _count), _bytes, flush: false)));

    /// <summary>Nobody knows which part a failed write wrote, and writing it again could repeat lines.</summary>
    private void EndWrite()
    {
        _writers = 0;
        Volatile.Write(ref _endedWrites, _endedWrites + 1);
        Volatile.Write(ref _count, 0);
    }

    private void SettleLocked()
    {
        if (_count == 0)
        {
            return;
        }

        try
        {
            WriteBytes();
        }
        catch (Exception error)
        {
            KeepFailure(error, _writers);
        }
        finally
        {
            // A thread that sees that nothing waits has to see the failure too.
            EndWrite();
        }
    }

    /// <summary>Keeps a failure for the threads whose text was lost. The end of the program tells it for those that print no more.</summary>
    private void KeepFailure(Exception error, ulong threads)
    {
        if (threads != 0)
        {
            _untold |= threads;
            Volatile.Write(ref _failure, error);
        }
    }

    private void ThrowFailure()
    {
        if (_failure is { } failure && (_untold & CurrentWriter) != 0)
        {
            // First of all, because the end of the program looks at both without the lock.
            KeepFailureInPool(failure);
            _untold &= ~CurrentWriter;
            if (_untold == 0)
            {
                Volatile.Write(ref _failure, null);
            }

            ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>
    /// Tasks share the threads of the pool, so the task that hears of a failure there can be another one than the task that
    /// printed the lost text. The end of the program tells it too.
    /// </summary>
    private void KeepFailureInPool(Exception error)
    {
        if (Thread.CurrentThread.IsThreadPoolThread)
        {
            Volatile.Write(ref _failureInPool, error);
        }
    }

    private bool CanWait()
    {
        var now = Environment.TickCount64;
        if (now - _periodStart >= PeriodMilliseconds)
        {
            _periodStart = now;
            _periodWrites = 0;
        }

        if (_periodWrites < ImmediateWrites)
        {
            _periodWrites++;
            return false;
        }

        if (!_isWatched)
        {
            try
            {
                Watch();
            }
            catch (Exception)
            {
                // Without the thread or the signals a line could wait for ever or be lost.
                _immediate = true;
                return false;
            }
        }

        return true;
    }

    /// <summary>Makes sure that what waits goes out in time, also when a signal ends the program.</summary>
    private void Watch()
    {
        if (_work is null)
        {
            _signals = [Handle(PosixSignal.SIGINT), Handle(PosixSignal.SIGTERM), Handle(PosixSignal.SIGQUIT)];
            if (OperatingSystem.IsWindows())
            {
                // On the other systems .NET handles this one in a thread of the pool. If the tasks of the program keep
                // all of them busy, the program would not end when its terminal closes.
                _signals = [.. _signals, Handle(PosixSignal.SIGHUP)];
            }

            var work = new AutoResetEvent(false);
            var pause = new VelaPause();

            // A timer needs a thread of the pool, and the tasks of a program can keep all of them busy.
            new Thread(() => WriteInTime(work, pause)) { IsBackground = true, Name = "Vela output" }.UnsafeStart();
            _work = work;
        }

        _isWatched = true;
        _work.Set();

        PosixSignalRegistration Handle(PosixSignal signal) => PosixSignalRegistration.Create(signal, _ => Stop());
    }

    private void WriteInTime(AutoResetEvent work, VelaPause pause)
    {
        var fullWrites = 0;
        while (true)
        {
            work.WaitOne();
            var isFilling = false;
            bool isWatched;
            do
            {
                pause.Wait(isFilling ? DelayMilliseconds / 2.0 : DelayMilliseconds);

                // While the program fills the buffer again and again, what waits is recent. To write it here would only make
                // the program wait for the lock. After the long pause of an old Windows it is not so recent.
                var before = fullWrites;
                fullWrites = Volatile.Read(ref _fullWrites);
                isWatched = isFilling = pause.IsPrecise && fullWrites != before;
                if (!isFilling)
                {
                    lock (_gate)
                    {
                        isWatched = _isWatched = _count > 0;
                        SettleLocked();
                    }
                }
            }
            while (isWatched);
        }
    }

    /// <summary>
    /// Waits until what waits is written, because a signal arrived. The next text or <see cref="WriteInTime"/> writes it.
    /// The signal then does what it does without this.
    /// </summary>
    internal void Stop()
    {
        _immediate = true;

        // From here on, a thread that prints sees the change, or this one sees its text.
        Interlocked.MemoryBarrierProcessWide();

        // While a program prints without a pause there is almost always a text here. The next write has all that waited.
        var write = Volatile.Read(ref _endedWrites);
        SpinWait.SpinUntil(() => Volatile.Read(ref _count) == 0 || Volatile.Read(ref _endedWrites) != write, StalledMilliseconds);
    }
}
