using System.Diagnostics;
using System.Runtime.Versioning;

namespace Vela.Runtime.Tests;

/// <summary>Neither an argument nor the current folder can make a program start another one.</summary>
public sealed class ProcessTests : IDisposable
{
    internal const string Here = "app.vela:2:5";

    // The limit of a program that ends without it. PowerShell can need more than 30 seconds to start on a busy computer, and
    // other tests can leave no thread to read the output for some seconds.
    private const int EndsAlone = 120_000;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vela process ");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("a&echo INJECTED")]
    [InlineData("a|echo INJECTED")]
    [InlineData("a & echo INJECTED")]
    [InlineData("^&echo INJECTED")]
    [InlineData("(a) <b> !USERNAME! ^c")]
    [InlineData("a,b;c=d")]
    [InlineData("C:\\folder with spaces\\")]
    [InlineData("")]
    [InlineData("ñ €")]
    public void ABatchFileReceivesEachArgumentAsItIs(string argument)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var batch = Write("show me.cmd", "@chcp 65001 >nul\r\n@set \"value=%~1\"\r\n@set value\r\n@echo [%~2]\r\n");

        var result = RunToEnd(batch, [argument, "second"], 4096);

        // cmd.exe has no variables without a value.
        var last = argument.EndsWith('\\') ? argument + "\\" : argument;
        Assert.Equal(argument.Length == 0 ? "[second]\r\n" : $"value={last}\r\n[second]\r\n", result.StandardOutput);
    }

    [Theory]
    [InlineData("\"&echo INJECTED&rem ")]
    [InlineData("%USERNAME%")]
    [InlineData("a\r\necho INJECTED")]
    public void ABatchFileRefusesTheArgumentsThatItWouldRun(string argument)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var name in new[] { "show.cmd", "show.BAT" })
        {
            var batch = Write(name, "@echo RAN %1\r\n");
            foreach (var path in new[] { batch, batch + ".", batch + " " })
            {
                var failure = Assert.Throws<VelaProcessException>(() => VelaSystem.Exec(path, [argument], EndsAlone, 4096, Here));
                Assert.Equal(Here, failure.SourceLocation);
            }
        }
    }

    [Fact]
    public void ANameOnlyStartsAProgramOfThePath()
    {
        var name = $"vela-{Guid.NewGuid():N}";
        var path = Write(OperatingSystem.IsWindows() ? name + ".cmd" : name, OperatingSystem.IsWindows() ? "@echo STARTED" : "#!/bin/sh\necho STARTED\n");
        if (!OperatingSystem.IsWindows())
        {
            MakeExecutable(path);
        }

        Assert.False(VelaSystem.Which(name).HasValue);
        var failure = Assert.Throws<VelaProcessException>(() => VelaSystem.Exec(name, [], EndsAlone, 4096, Here));
        Assert.Contains(name, failure.Message, StringComparison.Ordinal);
        Assert.Contains("STARTED", RunToEnd(path, [], 4096).StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void AProgramReceivesItsArgumentsAsTheyAre()
    {
        var shell = OperatingSystem.IsWindows() ? "powershell" : "sh";
        string[] arguments = OperatingSystem.IsWindows()
            ? ["-NoProfile", "-Command", "Write-Output 'a%b & \"c\"'"]
            : ["-c", "printf '%s\\n' \"$1\"", "sh", "a%b & \"c\""];

        var result = RunToEnd(shell, arguments, 4096);

        Assert.Contains("a%b &", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOutputOfAProcessInTheBackgroundIsCapturedWithinTheTimeLimit()
    {
        var result = Shell("(sleep 1; echo 127.0.0.1) & echo started", "start /b ping -n 2 127.0.0.1 & echo started", 20_000);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("started", result.StandardOutput, StringComparison.Ordinal);

        // Windows writes the address at the start, in both answers and in the summary.
        Assert.Equal(OperatingSystem.IsWindows() ? 4 : 1, result.StandardOutput.Split("127.0.0.1").Length - 1);
    }

    [Fact]
    public void AByteOrderMarkIsNotPartOfTheOutput()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal("é", RunToEnd("printf", ["\\357\\273\\277é"], 100).StandardOutput);
        Assert.Equal("é", RunToEnd("printf", ["\\377\\376\\351\\000"], 100).StandardOutput);
    }

    [Fact]
    public void ACutOutputHasNoGaps()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var result = RunToEnd("sh", ["-c", "printf 'ééé'; sleep 0.3; printf z"], 5);

        Assert.True(result.Truncated);
        Assert.Equal("éé", result.StandardOutput);
    }

    [Theory]
    [InlineData(4098, 0)]
    [InlineData(4099, 1)]
    [InlineData(4102, 1)]
    [InlineData(4103, 2)]
    public void ACutOutputHasWholeCharacters(int maximumBytes, int characters)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The output is read in blocks of about 4096 bytes, and the first one ends in the middle of a character.
        var ones = new string('1', 4095);
        var result = RunToEnd("printf", ["%s", ones + "😀😀"], maximumBytes);

        Assert.Equal(characters < 2, result.Truncated);
        Assert.Equal(ones + string.Concat(Enumerable.Repeat("😀", characters)), result.StandardOutput);
    }

    /// <summary>Runs a program that ends without the time limit.</summary>
    internal static VelaProcessResult RunToEnd(string program, string[] arguments, int maximumBytes)
    {
        var result = VelaSystem.Exec(program, arguments, EndsAlone, maximumBytes, Here);
        Assert.False(result.TimedOut);
        return result;
    }

    internal static VelaProcessResult Shell(string command, string windowsCommand, int timeoutMilliseconds) => OperatingSystem.IsWindows()
        ? VelaSystem.Exec("cmd", ["/d", "/s", "/c", windowsCommand], timeoutMilliseconds, 4096, Here)
        : VelaSystem.Exec("sh", ["-c", command], timeoutMilliseconds, 4096, Here);

    [UnsupportedOSPlatform("windows")]
    private static void MakeExecutable(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder.FullName, name);
        File.WriteAllText(path, text);
        return path;
    }
}

/// <summary>
/// <see cref="ABusyServerKeepsTheTimeLimit"/> takes all the threads of the pool, and the others need a free one to read the
/// output before a time limit. So no other test can run at the same time.
/// </summary>
[CollectionDefinition(nameof(BusyProcessTests), DisableParallelization = true)]
[Collection(nameof(BusyProcessTests))]
public sealed class BusyProcessTests
{
    [Fact]
    public void ABusyServerKeepsTheTimeLimit()
    {
        ThreadPool.GetMinThreads(out var minimum, out var minimumPorts);
        ThreadPool.GetMaxThreads(out var maximum, out var maximumPorts);
        using var release = new ManualResetEventSlim();

        // The limit of the test is another thread, because a timer also needs the pool.
        var limit = new Thread(() => release.Wait(TimeSpan.FromSeconds(8))) { IsBackground = true };
        try
        {
            Assert.True(ThreadPool.SetMaxThreads(minimum, maximumPorts));
            limit.Start();
            for (var item = 0; item < minimum * 2; item++)
            {
                ThreadPool.UnsafeQueueUserWorkItem(_ => limit.Join(), null);
            }

            // The items that no thread can start are still waiting.
            Thread.Sleep(500);
            Assert.InRange(ThreadPool.PendingWorkItemCount, minimum, int.MaxValue);
            var watch = Stopwatch.StartNew();

            var result = OperatingSystem.IsWindows()
                ? VelaSystem.Exec("cmd", ["/d", "/s", "/c", "ping -n 20 127.0.0.1 >nul"], 100, 4096, "app.vela:2:5")
                : VelaSystem.Exec("sh", ["-c", "sleep 20"], 100, 4096, "app.vela:2:5");

            Assert.True(result.TimedOut);
            Assert.InRange(watch.ElapsedMilliseconds, 90, 4_000);
        }
        finally
        {
            release.Set();
            limit.Join();
            ThreadPool.SetMinThreads(minimum, minimumPorts);
            ThreadPool.SetMaxThreads(maximum, maximumPorts);
        }
    }

    [Fact]
    public void AProcessInTheBackgroundDoesNotExtendTheTimeLimit()
    {
        var watch = Stopwatch.StartNew();

        var result = ProcessTests.Shell("sleep 20 & echo started", "start /b ping -n 20 127.0.0.1 & echo started", 3_000);

        Assert.InRange(watch.ElapsedMilliseconds, 2_900, 15_000);
        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("started", result.StandardOutput, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2_048)]
    [InlineData(2_049)]
    [InlineData(6_144)]
    public void TheOutputBeforeTheTimeLimitIsComplete(int characters)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The output is still open at the limit. All but the second one end with a whole block of 4096 bytes.
        var text = new string('é', characters);
        var result = VelaSystem.Exec("sh", ["-c", "printf %s \"$1\"; sleep 20 &", "sh", text], 3_000, 100_000, ProcessTests.Here);

        Assert.True(result.TimedOut);
        Assert.False(result.Truncated);
        Assert.Equal(text, result.StandardOutput);
    }
}
