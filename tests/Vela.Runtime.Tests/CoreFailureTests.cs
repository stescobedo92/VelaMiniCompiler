using System.Text;
using Vela.Runtime;
using Vela.Runtime.Interop;

namespace Vela.Runtime.Tests;

/// <summary>Every expected failure of a core module is a Vela failure with the line of the program.</summary>
public sealed partial class CoreFailureTests : IDisposable
{
    private const string Line = "core.vela:3:5";
    private readonly string _folder = Directory.CreateTempSubdirectory("vela-core-failures-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void JsonKeepsLettersAndEscapesWhatHtmlReads()
    {
        Assert.Equal("\"Añil 漢 \\u003Cb\\u003E\\u0027\\u0026\\u0027\\u003C/b\\u003E\"", Write("Añil 漢 <b>'&'</b>"));
        Assert.Equal("\"Añil \\u003C\\u0022\"", VelaJson.Quote("Añil <\"", Line));
        Assert.Equal("""{"a":"ñ\u003C"}""", VelaJson.Compact("""{ "a": "\u00f1<" }""", Line));
        Assert.Contains("ñ", VelaJson.Pretty("""{"a":"ñ"}""", Line), StringComparison.Ordinal);
    }

    [Fact]
    public void JsonKeepsTheLettersOfAFieldName()
    {
        var map = new VelaHashMap<string, int>();
        map.Set("año", 2027);

        Assert.Equal("""{"año":2027}""", VelaJson.Serialize<VelaHashMap<string, int>, VelaJsonMap<int, VelaJsonInt>>(map, Line));
        Assert.Equal("año", VelaJson.Names("año")[0].Value);
    }

    [Fact]
    public void ATextOfJsonIsWholeAfterAFailureAndAfterALongText()
    {
        var failure = Assert.Throws<VelaFormatException>(() => VelaJson.Serialize<double, VelaJsonDouble>(double.NaN, Line));
        Assert.EndsWith($"({Line})", failure.Message, StringComparison.Ordinal);
        var text = new string('x', 200_000);

        Assert.Equal(text.Length + 2, Write(text).Length);
        Assert.Equal("\"y\"", Write("y"));
    }

    [Fact]
    public void JsonRejectsHalfOfACharacterAsWrongInput()
    {
        Assert.Throws<VelaFormatException>(() => VelaJson.Quote("\ud800", Line));
        Assert.Contains("\\uFFFD", Write("\ud800"), StringComparison.Ordinal);
        Assert.Throws<VelaFormatException>(() => VelaJson.Compact("\"\ud800\"", Line));
        Assert.False(VelaJson.IsValid("\"\ud800\""));
        Assert.True(VelaJson.Deserialize<string, VelaJsonText>("\"\ud800\"").IsNone);
    }

    [Theory]
    [InlineData("""{"a":"\ud800"}""")]
    [InlineData("""{"a":"\udc00\ud800"}""")]
    [InlineData("""{"\ud800":1,"a":"x"}""")]
    [InlineData("""["\ud800x"]""")]
    [InlineData("""  "\uD83D" """)]
    public void AnEscapeWithHalfOfACharacterIsWrongInput(string json)
    {
        Assert.False(VelaJson.IsValid(json));
        Assert.Equal(Line, Assert.Throws<VelaFormatException>(() => VelaJson.Compact(json, Line)).SourceLocation);
        Assert.Equal(Line, Assert.Throws<VelaFormatException>(() => VelaJson.Pretty(json, Line)).SourceLocation);
    }

    [Theory]
    [InlineData('1', 0, true)]
    [InlineData('€', 1, false)]
    [InlineData('€', 100, false)]
    public void AnEnormousTextIsValidWhenItsBytesFitInAnArray(char character, int more, bool expected)
    {
        // Three bytes for each character do not fit in an array. The first text and its bytes use 2.1 GB. The others use
        // 1.4 GB, and need a little less and a little more than the 2 GB that .NET can count.
        if (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 8L * 1024 * 1024 * 1024)
        {
            return;
        }

        Assert.Equal(expected, VelaJson.IsValid(new string(character, Array.MaxLength / 3 + more)));
    }

    [Fact]
    public void AnEscapeWithHalfOfACharacterOnlyMattersToTheReadProperty()
    {
        const string Json = """{"a":"\ud800","b":1,"c":true,"d":"\ud83d\ude00"}""";

        Assert.Equal(Line, Assert.Throws<VelaFormatException>(() => VelaJson.TryGetText(Json, "a", Line)).SourceLocation);
        Assert.Equal(Option.Some(1), VelaJson.TryGetInt(Json, "b", Line));
        Assert.Equal(Option.Some(true), VelaJson.TryGetBool(Json, "c", Line));
        Assert.Equal(Option.Some("😀"), VelaJson.TryGetText(Json, "d", Line));
        Assert.True(VelaJson.TryGetText(Json, "b", Line).IsNone);
        Assert.True(VelaJson.TryGetInt("[1]", "b", Line).IsNone);
        Assert.Throws<VelaFormatException>(() => VelaJson.TryGetInt("""{"\ud800x":1}""", "ab", Line));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData(" null ", true)]
    [InlineData("1e999", true)]
    [InlineData("""{"a":[1,{"b":"\ud83d\ude00 \n \\ud800"}],"a":""}""", true)]
    [InlineData("", false)]
    [InlineData("1 2", false)]
    [InlineData("[1,]", false)]
    [InlineData("""{"a":1""", false)]
    [InlineData("// a\n1", false)]
    public void IsValidAcceptsOneCompleteValue(string json, bool expected) => Assert.Equal(expected, VelaJson.IsValid(json));

    [Fact]
    public void IsValidAcceptsTheLevelsThatTheOtherOperationsRead()
    {
        foreach (var (levels, expected) in new[] { (64, true), (65, false) })
        {
            var json = new string('[', levels) + new string(']', levels);
            Assert.Equal(expected, VelaJson.IsValid(json));
            if (expected)
            {
                Assert.Equal(json, VelaJson.Compact(json, Line));
            }
        }
    }

    [Fact]
    public void FilesHaveNoMark()
    {
        var path = Path.Combine(_folder, "text.txt");

        VelaIo.WriteText(path, "ñ", Line);
        VelaIo.AppendText(path, "é", Line);
        Assert.Equal("ñé"u8.ToArray(), File.ReadAllBytes(path));
        VelaIo.WriteLines(path, ["ñ"], Line);
        Assert.Equal(Encoding.UTF8.GetBytes("ñ" + Environment.NewLine), File.ReadAllBytes(path));
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, (byte)'a']);
        Assert.Equal("a", VelaIo.ReadText(path, Line));
    }

    [Fact]
    public void AFailureOfAFileNamesTheLine()
    {
        var missing = Path.Combine(_folder, "missing", "text.txt");
        Action[] operations =
        [
            () => VelaIo.ReadText(missing, Line), () => VelaIo.WriteText(missing, "", Line), () => VelaIo.AppendText(missing, "", Line),
            () => VelaIo.ReadLines(missing, Line), () => VelaIo.WriteLines(missing, [], Line), () => VelaIo.DeleteFile(missing, Line),
            () => VelaIo.CopyFile(missing, "x", true, Line), () => VelaIo.MoveFile(missing, "x", true, Line), () => VelaIo.FileSize(missing, Line),
            () => VelaIo.CreateDirectory("", Line), () => VelaIo.DeleteDirectory(missing, true, Line), () => VelaIo.ListFiles(missing, Line),
            () => VelaIo.ListDirectories(missing, Line), () => VelaIo.FullPath("", Line), () => VelaData.OpenStream(missing, false, Line)
        ];

        Assert.All(operations, static operation =>
        {
            var failure = Assert.Throws<VelaIoException>(operation);
            Assert.EndsWith($"({Line})", failure.Message, StringComparison.Ordinal);
            Assert.NotNull(failure.InnerException);
            Assert.DoesNotContain("Parameter", failure.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task AFailureOfAStreamNamesTheLine()
    {
        var path = Path.Combine(_folder, "bytes.bin");
        await using (var stream = VelaData.OpenStream(path, create: true, Line))
        {
            Assert.Equal($"A read takes from 1 to 16777216 bytes. ({Line})", Assert.Throws<VelaIoException>(() => VelaData.Read(stream, 0, Line)).Message);
        }

        Assert.Throws<VelaIoException>(() => VelaData.OpenStream(path, create: true, Line));
        var closed = VelaData.OpenStream(path, create: false, Line);
        Assert.Throws<VelaIoException>(() => VelaData.Write(closed, new byte[1], Line));
        using var cancelled = VelaCancellation.Create();
        cancelled.Cancel();
        await Assert.ThrowsAsync<VelaCancellationException>(() => VelaData.ReadAsync(closed, 1, cancelled, Line));
        VelaData.Close(closed, Line);
        using var cancellation = VelaCancellation.Create();

        Assert.Equal($"The stream is closed. ({Line})", Assert.Throws<VelaIoException>(() => VelaData.Read(closed, 1, Line)).Message);
        Assert.Throws<VelaIoException>(() => VelaData.Length(closed, Line));
        Assert.Throws<VelaIoException>(() => VelaData.Rewind(closed, Line));
        await Assert.ThrowsAsync<VelaIoException>(() => VelaData.ReadAsync(closed, 1, cancellation, Line));
        await Assert.ThrowsAsync<VelaIoException>(() => VelaData.WriteAsync(closed, new byte[1], cancellation, Line));
    }

    [Fact]
    public void AWrongArgumentIsAVelaFailure()
    {
        ReadOnlyMemory<byte> bytes = "abc"u8.ToArray();

        Assert.Equal("bc"u8.ToArray(), VelaData.Slice(bytes, 1, 2, Line).ToArray());
        Assert.Equal('c', VelaData.Get(bytes, 2, Line));
        Assert.Throws<VelaIndexOutOfRangeException>(() => VelaData.Slice(bytes, 2, 2, Line));
        Assert.Throws<VelaIndexOutOfRangeException>(() => VelaData.Slice(bytes, 1, -1, Line));
        Assert.Throws<VelaIndexOutOfRangeException>(() => VelaData.Get(bytes, 3, Line));
        Assert.Throws<VelaIndexOutOfRangeException>(() => VelaData.Get(bytes, -1, Line));
        Assert.Throws<VelaFormatException>(() => VelaData.Encode("\ud800", Line));
        Assert.Throws<VelaOverflowException>(() => VelaData.AddDays(DateOnly.MaxValue, 1, Line));
        Assert.Throws<VelaArithmeticException>(() => VelaMath.Clamp(1, 3, 2, Line));
        Assert.Throws<VelaArithmeticException>(() => VelaMath.Clamp(1d, 3d, 2d, Line));
        Assert.Equal(4, Contract.Capacity(4, 0, Line));
        Assert.Equal($"A capacity cannot be less than 1, but received 0. ({Line})", Assert.Throws<VelaFormatException>(() => Contract.Capacity(0, 1, Line)).Message);
        Assert.Throws<VelaFormatException>(() => Contract.Capacity(long.MaxValue, 0, Line));
    }

    [Fact]
    public async Task AWrongUseOfConcurrencyIsAVelaFailure()
    {
        using var guard = VelaRwLock.Create();
        using var cancellation = VelaCancellation.Create();
        guard.ReadLock(Line);

        Assert.Throws<VelaConcurrencyException>(() => guard.ReadLock(Line));
        Assert.Throws<VelaConcurrencyException>(() => guard.WriteLock(Line));
        guard.ReadUnlock(Line);
        await Assert.ThrowsAsync<VelaConcurrencyException>(() => VelaConcurrency.SleepAsync(-1, cancellation, Line));
    }

    [Fact]
    public async Task AValueThatStoppedArrivingIsNotACancellation()
    {
        using var cancellation = VelaCancellation.Create();
        var channel = new VelaChannel<int>();
        channel.Fail(new IOException("The connection ended."));

        var failure = await Assert.ThrowsAsync<VelaConcurrencyException>(() => channel.NextAsync(cancellation, Line));
        Assert.Equal($"The values of the channel stopped: The connection ended. ({Line})", failure.Message);
    }

    [Fact]
    public void AServiceGivesTheFailureOfItsConstructor()
    {
        var services = new VelaServiceCollection();
        services.AddSingleton<Note>(static _ => throw new VelaDatabaseException("No database.", VelaDatabaseException.Unavailable, "14", "note.vela:1:1"));
        services.AddSingleton<Year>(static _ => throw new InvalidOperationException("odd"));
        var provider = services.BuildServiceProvider();

        Assert.Throws<VelaDatabaseException>(() => provider.GetRequiredService<Note>(Line));
        VelaRuntimeException failure = Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredService<Year>(Line));
        Assert.EndsWith($"({Line})", failure.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(failure.InnerException);
        failure = Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredService<string>(Line));
        Assert.Equal(Line, failure.SourceLocation);
        provider.Dispose();
        Assert.Equal($"The service provider is closed. ({Line})", Assert.Throws<VelaDependencyInjectionException>(() => provider.CreateScope(Line)).Message);
    }

    [Fact]
    public void AStatusCrossesTheBoundaryOfALibrary()
    {
        Assert.Equal((int)VelaAbiStatus.Cancelled, VelaAbiFailure.StatusOf(new VelaCancellationException()));
        Assert.Equal((int)VelaAbiStatus.TimedOut, VelaAbiFailure.StatusOf(new VelaNetworkException("late", null, new TimeoutException())));
        Assert.Equal((int)VelaAbiStatus.TimedOut, VelaAbiFailure.StatusOf(new VelaNetworkException("late", null, new TaskCanceledException())));
        Assert.Equal((int)VelaAbiStatus.InvalidArgument, VelaAbiFailure.StatusOf(new ArgumentException("no")));
        Assert.Equal((int)VelaAbiStatus.InvalidUtf8, VelaAbiFailure.StatusOf(new DecoderFallbackException()));
        Assert.Equal((int)VelaAbiStatus.InternalError, VelaAbiFailure.StatusOf(new VelaAssertionException("no")));
        Assert.IsType<VelaCancellationException>(VelaAbiFailure.Create((int)VelaAbiStatus.Cancelled, Line));
        Assert.Equal($"The native library reported the status 255 (InternalError). ({Line})", Assert.IsType<VelaIoException>(VelaAbiFailure.Create(255, Line)).Message);
    }

    [Fact]
    public void AnExceptionOfAPackageIsAVelaFailure()
    {
        Assert.Equal($"Pdf.Read failed: bad page ({Line})", Assert.IsType<VelaIoException>(VelaData.ManagedFailure("Pdf.Read", new InvalidOperationException("bad page"), Line)).Message);
        Assert.IsType<VelaCancellationException>(VelaData.ManagedFailure("Pdf.Read", new OperationCanceledException(), Line));
        Assert.Null(VelaData.ManagedFailure("Pdf.Read", new InsufficientMemoryException(), Line));
        Assert.Null(VelaData.ManagedFailure("Pdf.Read", new VelaIoException("no"), Line));
        Assert.Throws<VelaIoException>(() => VelaData.ManagedResult<string>(null!, Line));
    }

    [Fact]
    public void TheFailuresOfSeveralResourcesAreAllVisible()
    {
        IDisposable[] resources = [new Broken("first"), new Broken("second")];

        var failure = Assert.Throws<VelaCleanupException>(() => Disposal.DisposeAll(resources));

        Assert.Equal("second", failure.PrimaryException.Message);
        Assert.Equal("first", Assert.Single(failure.CleanupExceptions).Message);
    }

    private static string Write(string text) => VelaJson.Serialize<string, VelaJsonText>(text, Line);

    internal sealed record Note;

    internal sealed record Year;

    private sealed class Broken(string message) : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException(message);
    }
}
