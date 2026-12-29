using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Vela.Runtime.Tests;

/// <summary>The lines that wait go out before something that others can see. The console is one for the process.</summary>
[Collection(Name)]
public sealed class ConsoleOutputTests : IDisposable
{
    public const string Name = "Console output";

    private readonly OutputWriterTests.Writes _stream = new();

    public ConsoleOutputTests()
    {
        // Only what the test does can write the line that waits.
        VelaConsole.Output = new VelaOutputWriter(_stream, Encoding.UTF8) { DelayMilliseconds = 3_600_000 };
        OutputWriterTests.WriteUntilALineWaits(VelaConsole.Output, _stream);
        Before = _stream.All.Length;
    }

    private int Before { get; }

    public void Dispose() => VelaConsole.Output = null;

    [Fact]
    public void ALineGoesWithoutItsTextOnlyToThisWriter()
    {
        var text = new string('x', 100);
        var console = Console.Out;
        var package = new PackageWriter();
        try
        {
            using var output = new VelaOutputWriter(Stream.Null, Encoding.UTF8);
            Console.SetOut(output);
            VelaConsole.SharedOutput = Console.Out;
            VelaConsole.WriteLine($"{text}");
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                VelaConsole.WriteLine($"{text}");
            }

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100 * text.Length);

            // The writer of a package can handle only texts.
            Console.SetOut(package);
            VelaConsole.WriteLine($"{text}{1}");
        }
        finally
        {
            VelaConsole.SharedOutput = null;
            Console.SetOut(console);
        }

        Assert.Equal([text + "1"], package.Lines);
    }

    [Fact]
    public void TheyGoOutBeforeAnotherProcess()
    {
        var result = OperatingSystem.IsWindows()
            ? VelaSystem.Exec("cmd.exe", ["/d", "/c", "exit"], 60_000, 100, "test")
            : VelaSystem.Exec("sh", ["-c", "exit"], 60_000, 100, "test");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Before + 1, _stream.All.Length);
    }

    [Fact]
    public void TheyGoOutBeforeTheInputIsRead()
    {
        if (OperatingSystem.IsWindows())
        {
            // There the first read changes the reader of the console.
            return;
        }

        var input = Console.In;
        var writes = new List<int>();
        try
        {
            foreach (var read in new Action[] { static () => VelaConsole.ReadAll("test"), static () => VelaConsole.ReadLine("", "test") })
            {
                OutputWriterTests.WriteUntilALineWaits(VelaConsole.Output!, _stream);
                var before = _stream.All.Length;
                Console.SetIn(new Reader(() => writes.Add(_stream.All.Length - before)));
                read();
            }
        }
        finally
        {
            Console.SetIn(input);
        }

        Assert.Equal([1, 1], writes);
    }

    [Fact]
    public async Task TheyGoOutBeforeADebuggerStops()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Environment.SetEnvironmentVariable("VELA_DEBUG_PORT", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture));
        try
        {
            var program = Task.Run(static () => VelaDebugger.Statement("app.vela:1:1"));
            using var client = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(30));
            using var reader = new StreamReader(client.GetStream());
            await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
            Assert.Contains("hello", await reader.ReadLineAsync(), StringComparison.Ordinal);
            await writer.WriteLineAsync("""{"breakpoints":[],"stopOnEntry":true}""");
            Assert.Contains("stopped", await reader.ReadLineAsync(), StringComparison.Ordinal);

            Assert.Equal(Before + 1, _stream.All.Length);
            await writer.WriteLineAsync("""{"command":"disconnect"}""");
            await program;
        }
        finally
        {
            Environment.SetEnvironmentVariable("VELA_DEBUG_PORT", null);
        }
    }

    private sealed class PackageWriter : TextWriter
    {
        public List<string?> Lines { get; } = [];

        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value) => Lines.Add(value);
    }

    private sealed class Reader(Action read) : StringReader("")
    {
        public override string? ReadLine()
        {
            read();
            return base.ReadLine();
        }

        public override string ReadToEnd()
        {
            read();
            return base.ReadToEnd();
        }
    }

    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class Group;
}
