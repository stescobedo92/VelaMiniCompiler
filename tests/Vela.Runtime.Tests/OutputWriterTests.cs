using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Vela.Runtime.Tests;

/// <summary>The lines of a program share a write when many come together, and nobody waits for them.</summary>
public sealed class OutputWriterTests
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: true);

    // More than a program can write at once in the time of a slow test.
    private const int Many = 20_000;

    // The lines of a writer with this delay only go out when something else asks for them.
    private const int Never = 3_600_000;

    [Fact]
    public void ManyLinesShareAWriteThatHasWholeLines()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        var expected = new StringBuilder();
        for (var i = 0; i < Many; i++)
        {
            output.WriteLine($"línea {i}");
            expected.AppendLine(CultureInfo.InvariantCulture, $"línea {i}");
        }

        Assert.Null(output.Finish());

        Assert.Equal(expected.ToString(), stream.Text);
        Assert.All(stream.All, static write => Assert.EndsWith(Environment.NewLine, Encoding.UTF8.GetString(write), StringComparison.Ordinal));
        Assert.InRange(stream.All.Length, 1, Many / 2);
    }

    [Fact]
    public void TheFirstLinesDoNotWait()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        for (var i = 1; i <= VelaOutputWriter.ImmediateWrites; i++)
        {
            output.WriteLine("ready");
            Assert.Equal(i, stream.All.Length);
        }
    }

    [Fact]
    public void ALineGoesOutWithoutAnotherOne()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        var expected = new StringBuilder();

        // The second round finds the thread asleep and has to wake it up.
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 1000; i++)
            {
                output.WriteLine("log");
                expected.AppendLine("log");
            }

            Assert.True(SpinWait.SpinUntil(() => stream.Text.Length == expected.Length, 10_000), "The last line is still waiting.");
            Thread.Sleep(50);
        }

        Assert.Equal(expected.ToString(), stream.Text);
    }

    [Fact]
    public void ATextLongerThanTheBufferKeepsItsCharacters()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        var text = string.Concat(Enumerable.Repeat("a😀ñ", VelaOutputWriter.Capacity));

        output.Write("before ");
        output.WriteLine(text);
        output.Write(new string('x', VelaOutputWriter.Capacity));
        output.WriteLine();
        output.Finish();

        Assert.Equal("before " + text + Environment.NewLine + new string('x', VelaOutputWriter.Capacity) + Environment.NewLine, stream.Text);
    }

    [Fact]
    public void ACharacterCanComeInTwoTexts()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);

        output.Write("😀"[0]);
        output.Write("😀"[1].ToString());
        output.Write(['ñ', '-', 'x'], 0, 2);
        output.Write("€".AsSpan());
        output.WriteLine(7);

        Assert.Equal("😀ñ-€7" + Environment.NewLine, stream.Text);
    }

    [Fact]
    public void StandardErrorGoesAfterTheLinesOfBefore()
    {
        var file = new Writes();
        var output = new VelaOutputWriter(file, Utf8);
        var error = new VelaOutputWriter(file, Utf8, output);
        var expected = new StringBuilder();
        for (var i = 0; i < Many; i++)
        {
            output.WriteLine($"out {i}");
            expected.AppendLine(CultureInfo.InvariantCulture, $"out {i}");
            if (i % 100 == 0)
            {
                error.WriteLine($"error {i}");
                expected.AppendLine(CultureInfo.InvariantCulture, $"error {i}");
                Assert.Equal(expected.Length, file.Text.Length);
            }
        }

        output.Finish();
        Assert.Equal(expected.ToString(), file.Text);
    }

    [Fact]
    public void AFailureReachesTheNextTextOrTheEnd()
    {
        var full = new IOException("full");
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never };
        var error = new VelaOutputWriter(new Writes(), Utf8, output);

        WriteUntilALineWaits(output, stream);
        stream.Failure = full;
        error.WriteLine("Standard error still works.");
        Assert.Same(full, Assert.Throws<IOException>(() => output.WriteLine("next")));

        stream.Failure = null;
        WriteUntilALineWaits(output, stream);
        stream.Failure = full;
        Assert.Same(full, output.Finish());
        Assert.Null(output.Finish());

        // A question, another process and a native call flush, and print nothing.
        stream.Failure = null;
        output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never };
        WriteUntilALineWaits(output, stream);
        stream.Failure = full;
        output.Settle();
        Assert.Same(full, Assert.Throws<IOException>(output.Flush));

        stream.Failure = null;
        output.WriteLine("back");
        output.Finish();
        Assert.EndsWith("back" + Environment.NewLine, stream.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailureReachesOnlyTheThreadsWhoseTextIsLost(bool isSettled)
    {
        var full = new IOException("full");
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never };
        Exception? own = null;
        Exception? next = null;
        Exception? others = null;
        var printer = new Thread(() =>
        {
            WriteUntilALineWaits(output, stream);
            stream.Failure = full;
            if (isSettled)
            {
                output.Settle();
                stream.Failure = null;
            }

            var other = CreateApart(Thread.CurrentThread, () => others = Record.Exception(output.Flush));
            other.Start();
            other.Join();
            stream.Failure = null;
            own = Record.Exception(() => output.WriteLine("lost"));
            next = Record.Exception(() => output.WriteLine("next"));
        });
        printer.Start();
        printer.Join();

        // The other thread takes the failure of a write that it makes, but the line was not its own.
        Assert.Same(isSettled ? null : full, others);
        Assert.Same(full, own);
        Assert.Null(next);
        Assert.Null(output.Finish());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheEndAlsoTellsAFailureThatATaskTook(bool isSettled)
    {
        // The next task that runs in this thread of the pool can be another one.
        var full = new IOException("full");
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never };
        var failure = await Task.Run(() =>
        {
            WriteUntilALineWaits(output, stream);
            stream.Failure = full;
            if (isSettled)
            {
                output.Settle();
            }

            return Record.Exception(output.Flush);
        });

        Assert.Same(full, failure);
        Assert.Same(full, output.Finish());
        Assert.Null(output.Finish());
    }

    [Fact]
    public async Task TheEndDoesNotTellTheFailureOfATextThatDidNotWait()
    {
        var full = new IOException("full");
        var output = new VelaOutputWriter(new Writes { Failure = full }, Utf8);

        Assert.Same(full, await Task.Run(() => Record.Exception(() => output.WriteLine("line"))));
        Assert.Null(output.Finish());
    }

    public static TheoryData<Action<TextWriter>, string> Lines => new()
    {
        { static output => output.WriteLine(), "" },
        { static output => output.WriteLine(true), "True" },
        { static output => output.WriteLine('ñ'), "ñ" },
        { static output => output.WriteLine(-7), "-7" },
        { static output => output.WriteLine(7u), "7" },
        { static output => output.WriteLine(-7L), "-7" },
        { static output => output.WriteLine(7ul), "7" },
        { static output => output.WriteLine(0f), "0" },
        { static output => output.WriteLine(7d), "7" },
        { static output => output.WriteLine(7m), "7" },
        { static output => output.WriteLine("text"), "text" },
        { static output => output.WriteLine((string?)null), "" },
        { static output => output.WriteLine((object)7), "7" },
        { static output => output.WriteLine((char[]?)null), "" },
        { static output => output.WriteLine(['a', 'b']), "ab" },
        { static output => output.WriteLine(['a', 'b', 'c'], 1, 2), "bc" },
        { static output => output.WriteLine("abc".AsSpan(1)), "bc" },
        { static output => output.WriteLine("{0}-{1}", 1, 2), "1-2" },
        { static output => output.WriteLine(new StringBuilder("a").Append('b', 20_000)), "a" + new string('b', 20_000) }
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void ALineAndItsEndGoOutTogether(Action<TextWriter> write, string text)
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        output.Finish();

        write(output);

        // Another writer of the same file cannot go between the two, unless the line does not fit in the buffer.
        Assert.Equal(text + Environment.NewLine, stream.Text);
        Assert.Equal(text.Length > VelaOutputWriter.Capacity ? 2 : 1, stream.All.Length);
    }

    [Fact]
    public void ALineThatHasNoStackLeftDoesNotWait()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never };
        WriteUntilALineWaits(output, stream);
        var before = stream.All.Length;
        var after = 0;
        var thread = new Thread(() => Deeper(0));
        thread.Start();
        thread.Join();

        Assert.Equal(before + 1, after);

        int Deeper(int level)
        {
            if (RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                return Deeper(level + 1) + 1;
            }

            output.WriteLine("last");
            after = stream.All.Length;
            return level;
        }
    }

    [Fact]
    public void AStoppedReaderDoesNotStopAThreadThatPrintsNothing()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never, StalledMilliseconds = 50 };
        using var reads = new ManualResetEventSlim();
        using var first = new ManualResetEventSlim();
        using var waits = new ManualResetEventSlim();
        using var empty = new ManualResetEventSlim();
        var printer = new Thread(() =>
        {
            WriteUntilALineWaits(output, stream);
            waits.Set();
            empty.Wait();
            stream.Reads = reads;
            output.Flush();
        });
        var other = CreateApart(printer, () =>
        {
            // What it printed before is already out, and an empty text is nothing.
            output.WriteLine("first");
            first.Set();
            waits.Wait();
            output.Write("");
            empty.Set();
            Assert.True(SpinWait.SpinUntil(() => stream.IsBlocked, 30_000));

            // The first call waits a little, in case that the reader is only slow. If each one did, they would take 8 minutes.
            for (var i = 0; i < 10_000; i++)
            {
                output.Flush();
            }
        });
        other.Start();
        first.Wait();
        printer.IsBackground = true;
        printer.Start();

        var isFree = other.Join(30_000);
        reads.Set();
        printer.Join();
        Assert.True(isFree, "The thread waits for the lines of the other.");
        Assert.Null(output.Finish());
        Assert.EndsWith("line" + Environment.NewLine, stream.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AStalledWriteDoesNotChangeTheNextOnes()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never, StalledMilliseconds = 50 };
        for (var round = 0; round < 2; round++)
        {
            // The reader of the second round is only slow, and the thread waits for it.
            using var reads = new ManualResetEventSlim();
            var printer = new Thread(() =>
            {
                WriteUntilALineWaits(output, stream);
                stream.Reads = reads;
                output.Flush();
            });
            var time = TimeSpan.Zero;
            var other = CreateApart(printer, () =>
            {
                var watch = Stopwatch.StartNew();
                output.Flush();
                time = watch.Elapsed;
            });
            printer.IsBackground = true;
            printer.Start();
            Assert.True(SpinWait.SpinUntil(() => stream.IsBlocked, 30_000));
            other.Start();
            other.Join();
            reads.Set();
            printer.Join();
            stream.Reads = null;
            stream.IsBlocked = false;

            Assert.InRange(time.TotalMilliseconds, 40, 30_000);
        }
    }

    [Fact]
    public void ASlowReaderIsNotAStoppedOne()
    {
        const int Count = 30;
        var stream = new Writes { Pause = 50 };
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never, StalledMilliseconds = 1000 };

        // One text of many writes keeps the lock for longer than the limit, and each write ends before it.
        var printer = new Thread(() => output.Write(new string('x', Count * VelaOutputWriter.Capacity))) { IsBackground = true };
        printer.Start();
        Assert.True(SpinWait.SpinUntil(() => stream.IsBlocked, 30_000));

        output.Flush();

        Assert.Equal(Count, stream.All.Length);
        printer.Join();
    }

    [Fact]
    public void ALineDoesNotGoInTheMiddleOfAnError()
    {
        using var reads = new ManualResetEventSlim();
        var errors = new Writes { Reads = reads };
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        var error = new VelaOutputWriter(errors, Utf8, output);
        var first = new Thread(() => error.WriteLine("error")) { IsBackground = true };
        first.Start();
        Assert.True(SpinWait.SpinUntil(() => errors.IsBlocked, 30_000));
        var second = new Thread(() => output.WriteLine("line")) { IsBackground = true };
        second.Start();

        // Both can go to the same pipe, and it writes a long text in parts.
        Assert.False(second.Join(300));
        Assert.Empty(stream.All);
        reads.Set();
        first.Join();
        second.Join();
        Assert.Equal("line" + Environment.NewLine, stream.Text);
    }

    [Fact]
    public void TheEndDoesNotWaitForAnErrorThatNobodyReads()
    {
        using var reads = new ManualResetEventSlim();
        var errors = new Writes { Reads = reads };
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        var error = new VelaOutputWriter(errors, Utf8, output);
        output.WriteLine("line");
        var other = new Thread(() => error.WriteLine("error")) { IsBackground = true };
        other.Start();
        Assert.True(SpinWait.SpinUntil(() => errors.IsBlocked, 30_000));

        Exception? failure = null;
        var end = new Thread(() => failure = output.Finish()) { IsBackground = true };
        end.Start();

        var isFree = end.Join(30_000);
        reads.Set();
        other.Join();
        Assert.True(isFree, "The end waits for the error.");
        Assert.Null(failure);
        Assert.Equal("line" + Environment.NewLine, stream.Text);
    }

    [Fact]
    public void AThreadWaitsForItsOwnLines()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Never, StalledMilliseconds = 1 };
        using var reads = new ManualResetEventSlim();
        using var printed = new ManualResetEventSlim();
        using var blocked = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            WriteUntilALineWaits(output, stream);
            stream.Reads = reads;
            printed.Set();
            blocked.Wait();
            output.Flush();
        })
        { IsBackground = true };
        thread.Start();
        printed.Wait();
        var other = new Thread(output.Flush) { IsBackground = true };
        other.Start();
        Assert.True(SpinWait.SpinUntil(() => stream.IsBlocked, 30_000));
        blocked.Set();

        // What this thread does next, such as calling native code that prints, has to go after its lines.
        Assert.False(thread.Join(300));
        reads.Set();
        thread.Join();
        other.Join();
    }

    [Fact]
    public async Task TasksWriteWholeLines()
    {
        const int Tasks = 8;
        var stream = new Writes();
        var output = TextWriter.Synchronized(new VelaOutputWriter(stream, Utf8));
        var direct = new VelaOutputWriter(stream, Utf8);

        await Task.WhenAll(Enumerable.Range(0, Tasks).Select(task => Task.Run(() =>
        {
            for (var i = 0; i < 2000; i++)
            {
                (task % 2 == 0 ? output : direct).WriteLine($"{task}:{i}:{new string((char)('a' + task), i % 50)}");
            }
        })));
        output.Flush();
        direct.Flush();

        var lines = stream.Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(Tasks * 2000, lines.Length);
        foreach (var group in lines.Select(static line => line.Split(':')).GroupBy(static parts => parts[0]))
        {
            // The lines of a task keep their order.
            Assert.Equal(Enumerable.Range(0, 2000).Select(i => $"{i}:{new string((char)('a' + int.Parse(group.Key, CultureInfo.InvariantCulture)), i % 50)}"), group.Select(static parts => parts[1] + ":" + parts[2]));
        }
    }

    [Fact]
    public void NothingWaitsAfterTheEnd()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        output.Finish();

        Assert.Equal(1000, CountWrites(output, stream));
    }

    [Fact]
    public void TheOtherThreadDoesNotDisturbAProgramThatFillsTheBuffer()
    {
        const int Delay = 200;
        var line = new string('x', 1000);

        // The first look finds that a full buffer went out, so the last line is recent. The second one, half a delay later,
        // writes it. Other programs can keep the processors busy, so only the shortest time counts.
        Assert.InRange(Enumerable.Range(0, 5).Min(_ => Measure()), Delay * 5 / 4, Delay * 19 / 10);

        double Measure()
        {
            var stream = new Writes();
            var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = Delay };
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < 200; i++)
            {
                output.WriteLine(line);
            }

            return MeasureTheOtherThread(stream, WriteUntilALineWaits(output, stream), start);
        }
    }

    [Fact]
    public void ALineWaitsAboutAMillisecond()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        var waits = new List<double>();
        for (var i = 0; i < 40; i++)
        {
            var writes = WriteUntilALineWaits(output, stream);
            waits.Add(MeasureTheOtherThread(stream, writes, Stopwatch.GetTimestamp()));
        }

        // Most of the waits do not count, for the same reason. A pause of Windows without its precise timer would take up to
        // 16 milliseconds.
        waits.Sort();
        Assert.InRange(waits[10], 0, 5);
    }

    [Fact]
    public void ASignalWaitsForTheLinesOfBefore()
    {
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8) { DelayMilliseconds = 100, StalledMilliseconds = 60_000 };
        var expected = new StringBuilder();
        for (var i = 0; i < 1000; i++)
        {
            output.WriteLine("line");
            expected.AppendLine("line");
        }

        output.Stop();

        Assert.Equal(expected.ToString(), stream.Text);
        Assert.Equal(1000, CountWrites(output, stream));
    }

    [Fact]
    public void ASignalDoesNotWaitForAProgramThatPrintsWithoutAPause()
    {
        var stream = new Writes { Pause = 50 };
        var output = new VelaOutputWriter(stream, Utf8) { StalledMilliseconds = 60_000 };
        var ends = false;
        var printer = new Thread(() =>
        {
            while (!Volatile.Read(ref ends))
            {
                output.WriteLine("line");
            }
        });
        printer.Start();
        Assert.True(SpinWait.SpinUntil(() => stream.IsBlocked, 30_000));
        var before = stream.All.Length;

        output.Stop();

        // The write of what waited, and those that a busy machine adds. Waiting for an empty writer takes many more.
        Assert.InRange(stream.All.Length - before, 0, 10);
        Volatile.Write(ref ends, true);
        printer.Join();
    }

    [Fact]
    public void NothingWaitsAfterASignalToStop()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The test keeps its process alive, as a server that closes its connections first.
        using var alive = PosixSignalRegistration.Create(PosixSignal.SIGTERM, static context => context.Cancel = true);
        var stream = new Writes();
        var output = new VelaOutputWriter(stream, Utf8);
        Assert.InRange(CountWrites(output, stream), 1, 999);

        using var kill = Process.Start("kill", ["-TERM", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)]);
        kill.WaitForExit();

        Assert.True(SpinWait.SpinUntil(() => CountWrites(output, stream) == 1000, 10_000), "The signal did not change the output.");
    }

    /// <summary>With a delay of <see cref="Never"/> only the caller writes the line.</summary>
    /// <returns>How many writes there were before that line.</returns>
    internal static int WriteUntilALineWaits(VelaOutputWriter output, Writes stream)
    {
        int before;
        do
        {
            before = stream.All.Length;
            output.WriteLine("line");
        }
        while (stream.All.Length > before);
        return before;
    }

    /// <summary>Returns the milliseconds from <paramref name="start"/> to the write that comes after the first ones.</summary>
    private static double MeasureTheOtherThread(Writes stream, int writes, long start)
    {
        Assert.True(SpinWait.SpinUntil(() => stream.All.Length > writes, 30_000));
        return Stopwatch.GetElapsedTime(start, stream.LastWrite).TotalMilliseconds;
    }

    /// <summary>Creates a thread that the writer cannot take for <paramref name="thread"/>. It tells 64 threads apart.</summary>
    private static Thread CreateApart(Thread thread, ThreadStart action)
    {
        var threads = new List<Thread>();
        do
        {
            // The list keeps the others, so the next one has another number.
            threads.Add(new Thread(action) { IsBackground = true });
        }
        while (threads[^1].ManagedThreadId % 64 == thread.ManagedThreadId % 64);

        return threads[^1];
    }

    private static int CountWrites(VelaOutputWriter output, Writes stream)
    {
        var before = stream.All.Length;
        for (var i = 0; i < 1000; i++)
        {
            output.WriteLine("line");
        }

        output.Flush();
        return stream.All.Length - before;
    }

    /// <summary>Remembers each write that the system would receive.</summary>
    internal sealed class Writes : MemoryStream
    {
        private readonly List<byte[]> _writes = [];

        public Exception? Failure { get; set; }

        /// <summary>Lets the writes end, as a reader that reads.</summary>
        public ManualResetEventSlim? Reads { get; set; }

        public bool IsBlocked { get; set; }

        /// <summary>When the last write ended. A thread that waits for it sees it later, up to 16 milliseconds on Windows.</summary>
        public long LastWrite { get; private set; }

        /// <summary>The milliseconds that a write takes.</summary>
        public int Pause { get; init; }

        public byte[][] All
        {
            get
            {
                lock (_writes)
                {
                    return [.. _writes];
                }
            }
        }

        public string Text => Encoding.UTF8.GetString([.. All.SelectMany(static write => write)]);

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Failure is { } failure)
            {
                throw failure;
            }

            if (Reads is { } reads)
            {
                IsBlocked = true;
                reads.Wait();
            }

            if (Pause > 0)
            {
                IsBlocked = true;
                Thread.Sleep(Pause);
            }

            lock (_writes)
            {
                LastWrite = Stopwatch.GetTimestamp();
                _writes.Add(buffer.ToArray());
            }
        }
    }
}
