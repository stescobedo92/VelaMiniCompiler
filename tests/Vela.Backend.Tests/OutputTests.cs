using System.Diagnostics;
using System.Text;
using Vela.Backend;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>
/// What reaches a file or another program when a Vela program prints a lot: every line, in order and in time, however the
/// program ends.
/// </summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class OutputTests(OutputTests.Printer printer) : IClassFixture<OutputTests.Printer>, IDisposable
{
    private const string Source = """
        include vela.concurrent as concurrent;
        include vela.core.console as console;
        include vela.core.env as env;
        include vela.core.io as io;
        include vela.core.system as system;
        include vela.core.text as texts;

        fn deeper(level: Int) -> Int {
            print($"level {level}");
            return deeper(level + 1) + 1;
        }

        fn spin() -> Void {
            var i = 0;
            while i >= 0 { i = (i + 1) % 1000; }
        }

        fn show_writes() {
            console.write_error_line(io.read_text("/proc/self/io"));
        }

        async fn main() -> Int {
            let mode = env.get_or("MODE", "");
            if mode == "terminal" {
                for round in 0..50 {
                    for i in 0..200 { print($"{round} {i}"); }
                    console.write_error_line("next");
                    assert texts.ends_with(io.read_text(env.get_or("COPY", "")), $"{round} 199\n"), "A line of before is missing.";
                }
                return 0;
            }
            if mode == "overflow" { return deeper(0); }
            if mode == "await" {
                // More lines than a pipe has room for, on Linux and on Windows.
                let line = texts.repeat("x", 1000);
                for i in 0..70 { print($"{i} {line}"); }
                await concurrent.sleep_async(1, concurrent.create());
                console.write_error_line("next");
                return 0;
            }
            if mode == "tasks" {
                let cancellation = concurrent.create();
                let group = concurrent.task_group_create(cancellation);
                concurrent.task_group_spawn(group, fn() -> Void { for i in 0..20000 { print($"first {i} of the lines."); } });
                concurrent.task_group_spawn(group, fn() -> Void { for i in 0..20000 { print(i); } });
                concurrent.task_group_spawn(group, fn() -> Void { for i in 0..2000 { console.write_error_line($"error {i} of the lines."); } });
                await concurrent.task_group_join_async(group, cancellation);
                return 0;
            }
            if texts.starts_with(mode, "resumed") { await concurrent.sleep_async(1, concurrent.create()); }
            for i in 0..20000 {
                print($"línea {i}");
                if mode == "errors" && i % 7 == 0 { console.write_error_line($"error {i}"); }
            }

            if mode == "count" { show_writes(); }
            if mode == "late" { return 7; }
            if mode == "event" {
                print("RAISE");
                show_writes();
                for i in 0..1000 { print(i); }
                show_writes();
            }
            if mode == "busy" {
                let cancellation = concurrent.create();
                let group = concurrent.task_group_create(cancellation);
                for i in 0..100 { concurrent.task_group_spawn(group, fn() -> Void { spin(); }); }
                await concurrent.task_group_join_async(group, cancellation);
            }
            if mode == "sleep" { await concurrent.sleep_async(120000, concurrent.create()); }
            if texts.ends_with(mode, "ask") { print("answer " + console.read_line("question?").value); }
            if mode == "child" { print(system.exec("sh", ["-c", "cat < \"$COPY\" | wc -l"], 60000, 100).stdout); }
            if mode == "fail" { assert false, "boom"; }
            return 0;
        }
        """;

    private static readonly string[] AwaitedLines = [.. Enumerable.Range(0, 70).Select(static i => $"{i} {new string('x', 1000)}")];

    private static readonly string[] Lines = [.. Enumerable.Range(0, 20000).Select(static i => $"línea {i}")];

    private static readonly int SizeOfLines = Lines.Sum(static line => Encoding.UTF8.GetByteCount(line) + 1);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vela output ");

    private string File => Path.Combine(_folder.FullName, "output.txt");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task EveryLineReachesAFileWithFewWrites()
    {
        var (exitCode, error) = await RunInShellAsync(OperatingSystem.IsLinux() ? "count" : "", $"> \"{File}\"");

        Assert.Equal(0, exitCode);
        Assert.Equal(Lines, await ReadLinesAsync());
        if (OperatingSystem.IsLinux())
        {
            // Linux counts the writes of a process. One for each line would be 20,000.
            Assert.InRange(ReadWrites(error).Single(), 1, 10_000);
        }
    }

    [Fact]
    public async Task AFileThatReceivesBothOutputsHasThemInOrder()
    {
        var (exitCode, _) = await RunInShellAsync("errors", $"> \"{File}\" 2>&1");

        Assert.Equal(0, exitCode);
        Assert.Equal(Lines.SelectMany(static (line, i) => i % 7 == 0 ? [line, $"error {i}"] : new[] { line }), await ReadLinesAsync());
    }

    [Fact]
    public async Task APipeThatSeveralShareHasWholeLines()
    {
        // Each program has three tasks that print to both outputs.
        using var process = StartWithOnePipe("tasks", twice: true);

        // The pipe gets full, and then each program writes where the other one was.
        await Task.Delay(1000);
        var lines = await ReadAsync(process, 2 * 42_000);

        Assert.Equal(2 * 42_000, lines.Count);
        var counts = lines.CountBy(static line => line).ToDictionary();
        for (var i = 0; i < 20_000; i++)
        {
            Assert.Equal(2, counts[$"first {i} of the lines."]);
            Assert.Equal(2, counts[$"{i}"]);
            Assert.True(i >= 2000 || counts[$"error {i} of the lines."] == 2);
        }

        await process.WaitForExitAsync();
    }

    [Fact]
    public async Task AnErrorAfterAnAwaitWaitsForTheLinesOfBefore()
    {
        // The reader pauses for longer than another thread would wait, and the task goes on in another thread.
        using var process = StartWithOnePipe("await");
        await Task.Delay(2000);

        Assert.Equal([.. AwaitedLines, "next"], await ReadAsync(process, AwaitedLines.Length + 2));
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task AFailureKeepsTheLinesOfBefore()
    {
        var (exitCode, _) = await RunInShellAsync("fail", $"> \"{File}\" 2>&1");

        Assert.Equal(1, exitCode);
        var lines = await ReadLinesAsync();
        Assert.Equal(Lines, lines[..^1]);
        Assert.StartsWith("error: boom (", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATerminalShowsAnErrorAfterTheLinesOfBefore()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        // The program looks at its own file after each error.
        Assert.Equal(Enumerable.Repeat("next", 50), await RunInTerminalAsync("terminal"));
    }

    [Fact]
    public async Task ATerminalDoesNotStopTasksThatPrintToBothOutputs()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Assert.Equal(Enumerable.Range(0, 2000).Select(static i => $"error {i} of the lines."), await RunInTerminalAsync("tasks"));
        Assert.Equal(40_000, (await ReadLinesAsync()).Length);
    }

    [Fact]
    public async Task ALateFailureChangesTheExitCode()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var (exitCode, error) = await RunInShellAsync("late", $"> \"{File}\"", before: LimitFile(SizeOfLines - 1));

        Assert.Equal(1, exitCode);
        Assert.StartsWith("error: IOException: File too large", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("resumed", 2)]
    [InlineData("resumed ask", 1)]
    public async Task AFailureThatEndsTheProgramIsToldOnce(string mode, int part)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        // After the wait the program prints in a thread of the pool, where the end tells the failure of a line that waited.
        // The question hears of the last lines, and its failure has another type.
        var (exitCode, error) = await RunInShellAsync(mode, $"> \"{File}\"", before: LimitFile((SizeOfLines - 1) / part));

        Assert.Equal(1, exitCode);
        Assert.Contains("File too large", error, StringComparison.Ordinal);
        Assert.Equal(error.IndexOf("error:", StringComparison.Ordinal), error.LastIndexOf("error:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NothingWaitsAfterAFailureThatNobodyCatches()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var (exitCode, error) = await RunInShellAsync("event", $"> \"{File}\"");

        Assert.Equal(0, exitCode);
        var writes = ReadWrites(error);
        Assert.InRange(writes[1] - writes[0], 1000, int.MaxValue);
    }

    [Fact]
    public async Task ARunningProgramShowsItsLastLine()
    {
        using var process = Start("sleep");
        try
        {
            Assert.Equal(Lines, await ReadAsync(process, Lines.Length));
            Assert.False(process.HasExited);
        }
        finally
        {
            process.Kill();
        }
    }

    [Fact]
    public async Task AQuestionComesAfterTheLinesOfBefore()
    {
        using var process = Start("ask");
        var question = new char["question?".Length];
        var error = process.StandardError.ReadBlockAsync(question, 0, question.Length);

        Assert.Equal(Lines, await ReadAsync(process, Lines.Length));
        await error;
        Assert.Equal("question?", new string(question));
        await process.StandardInput.WriteLineAsync("yes");
        Assert.Equal(["answer yes"], await ReadAsync(process, 1));
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task AnotherProcessFindsTheLinesOfBefore()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var (exitCode, _) = await RunInShellAsync("child", $"> \"{File}\"");

        Assert.Equal(0, exitCode);
        Assert.Equal("20000", (await ReadLinesAsync())[Lines.Length].Trim());
    }

    [Fact]
    public async Task ARecursionWithoutEndKeepsItsLines()
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows shows a window for a program that stops this way.
            return;
        }

        var (exitCode, _) = await RunInShellAsync("overflow", $"> \"{File}\"");

        Assert.NotEqual(0, exitCode);
        var lines = await ReadLinesAsync();
        Assert.Equal(Enumerable.Range(0, lines.Length).Select(static level => $"level {level}"), lines);

        // The process stops when it has no room for another call, and a call of this function takes less than 1 KB.
        Assert.InRange(lines.Length, 5000, int.MaxValue);
    }

    [Fact]
    public async Task ADiskWithoutSpaceIsAFailure()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var (exitCode, error) = await RunInShellAsync("", "> /dev/full");

        Assert.Equal(1, exitCode);
        Assert.StartsWith("error: IOException: No space left on device", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReaderThatLeavesIsNotAFailure()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The shell writes the exit code of the program, because the one of the pipe is that of the reader.
        var (_, error) = await RunInShellAsync("", $"| head -n 1 > \"{File}\"", "; echo \"exit $?\" >&2");

        Assert.Equal("exit 0", error.TrimEnd());
        Assert.Equal([Lines[0]], await ReadLinesAsync());
    }

    [Theory]
    [InlineData("INT", 2)]
    [InlineData("QUIT", 3)]
    [InlineData("HUP", 1)]
    [InlineData("TERM", 15)]
    public async Task ASignalEndsTheProgramAsBefore(string signal, int number)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var process = Start("sleep", signals: true);
        Assert.Equal(Lines, await ReadAsync(process, Lines.Length));
        using var kill = Process.Start("kill", ["-" + signal, process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(128 + number, process.ExitCode);
    }

    [Theory]
    [InlineData("HUP", 1)]
    [InlineData("TERM", 15)]
    public async Task ASignalEndsAProgramWithoutAFreeThread(string signal, int number)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var process = Start("busy", signals: true);
        try
        {
            Assert.Equal(Lines, await ReadAsync(process, Lines.Length));

            // The tasks are more than the threads that .NET adds in this time.
            await Task.Delay(500);
            using var kill = Process.Start("kill", ["-" + signal, process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));

            Assert.Equal(128 + number, process.ExitCode);
        }
        finally
        {
            process.Kill();
        }
    }

    /// <summary>Reads how many times the program asked the system to write, each time that it said so.</summary>
    private static int[] ReadWrites(string error) =>
        [.. error.Split('\n').Where(static line => line.StartsWith("syscw: ", StringComparison.Ordinal)).Select(static line => int.Parse(line[7..], System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>Runs the program with its lines in the file and its errors in a terminal, which "script" gives it.</summary>
    /// <returns>What the terminal shows.</returns>
    private async Task<List<string>> RunInTerminalAsync(string mode)
    {
        var start = CreateStart(mode, "script");
        start.ArgumentList.Add("-qec");
        start.ArgumentList.Add($"dotnet exec \"{printer.Path}\" > \"{File}\"");
        start.ArgumentList.Add("/dev/null");
        start.RedirectStandardInput = true;
        using var process = StartAndRead(start);
        try
        {
            var lines = await ReadAsync(process, int.MaxValue);
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            return lines;
        }
        finally
        {
            process.Kill(entireProcessTree: true);
        }
    }

    private static async Task<List<string>> ReadAsync(Process process, int count)
    {
        var lines = new List<string>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (lines.Count < count && await process.StandardOutput.ReadLineAsync(limit.Token) is { } line)
        {
            lines.Add(line);
        }

        return lines;
    }

    private Task<string[]> ReadLinesAsync() => System.IO.File.ReadAllLinesAsync(File);

    /// <param name="mode">What the program does.</param>
    /// <param name="signals">Whether a signal ends the program although this process ignores it, as after <c>nohup</c>.</param>
    private Process Start(string mode, bool signals = false)
    {
        var start = CreateStart(mode, signals && OperatingSystem.IsLinux() ? "env" : "dotnet");
        if (signals && OperatingSystem.IsLinux())
        {
            start.ArgumentList.Add("--default-signal");
            start.ArgumentList.Add("dotnet");
        }

        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(printer.Path);
        start.RedirectStandardInput = true;
        return StartAndRead(start);
    }

    /// <summary>Runs the program with a pipe that receives both outputs, or two programs that share it.</summary>
    private Process StartWithOnePipe(string mode, bool twice = false)
    {
        var command = $"dotnet exec \"{printer.Path}\" 2>&1";
        var start = CreateStart(mode, OperatingSystem.IsWindows() ? "cmd.exe" : "sh");
        if (OperatingSystem.IsWindows())
        {
            start.Arguments = twice ? $"/d /s /c \"start /b {command} & {command}\"" : $"/d /s /c \"{command}\"";
        }
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(twice ? $"{command} & {command}; wait" : command);
        }

        return StartAndRead(start);
    }

    /// <summary>Starts a program whose output is a pipe with UTF-8, also where .NET would use the code page of the terminal.</summary>
    private static Process StartAndRead(ProcessStartInfo start)
    {
        start.RedirectStandardOutput = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        return Process.Start(start)!;
    }

    /// <summary>Gives the commands that limit a file as a disk without space does. Only the shell of Linux has them.</summary>
    private static string LimitFile(int bytes)
    {
        // The limit comes in blocks of 512 bytes, and .NET protects its own code with a longer file.
        return $"trap '' XFSZ; ulimit -f {bytes / 512}; DOTNET_EnableWriteXorExecute=0 ";
    }

    /// <summary>Runs the program with the redirection of the shell, which gives the same file to both outputs.</summary>
    private async Task<(int ExitCode, string Error)> RunInShellAsync(string mode, string redirection, string after = "", string before = "")
    {
        var command = $"{before}dotnet exec \"{printer.Path}\"{after} {redirection}";
        var start = CreateStart(mode, OperatingSystem.IsWindows() ? "cmd.exe" : "sh");
        if (OperatingSystem.IsWindows())
        {
            start.Arguments = $"/d /s /c \"{command}\"";
        }
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(after.Length > 0 ? $"{{ dotnet exec \"{printer.Path}\"{after}; }} {redirection}" : command);
        }

        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, error);
    }

    private ProcessStartInfo CreateStart(string mode, string program)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false
        };
        start.Environment["MODE"] = mode;
        start.Environment["COPY"] = File;
        start.Environment.Remove("VELA_BACKTRACE");
        return start;
    }

    /// <summary>Builds the program once for all the tests.</summary>
    public sealed class Printer : IAsyncLifetime
    {
        private VelaRunPreparation? _build;

        public string Path { get; private set; } = "";

        public async Task InitializeAsync()
        {
            var service = new VelaBuildService(RuntimeFailureTests.RuntimeProject("Vela.Runtime"));

            // Vela has no thread of its own whose failure nobody catches, so the C# code tells .NET that there was one.
            var program = RuntimeFailureTests.Compile(Source);
            const string Raise = "System.Console.WriteLine(\"RAISE\");";
            Assert.Contains(Raise, program.GeneratedSource, StringComparison.Ordinal);
            program = program with
            {
                GeneratedSource = program.GeneratedSource!.Replace(Raise, "System.Runtime.ExceptionServices.ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent(new System.InvalidOperationException());", StringComparison.Ordinal)
            };
            var prepared = await service.PrepareRunAsync(program, "Printer", "output-tests");
            _build = prepared;
            Assert.True(prepared.Succeeded, prepared.BuildOutput.StandardOutput + prepared.BuildOutput.StandardError);
            Path = prepared.EntryAssemblyPath!;
        }

        public Task DisposeAsync()
        {
            _build?.Dispose();
            return Task.CompletedTask;
        }
    }
}
