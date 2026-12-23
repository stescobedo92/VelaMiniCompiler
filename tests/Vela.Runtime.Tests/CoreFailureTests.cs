using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        var json = VelaJson.Serialize(new Note("Añil 漢 <b>'&'</b>", 1.5), NoteContext.Default, Line);

        Assert.Equal("""{"text":"Añil 漢 \u003Cb\u003E\u0027\u0026\u0027\u003C/b\u003E","size":1.5}""", json);
        Assert.Equal("\"Añil \\u003C\\u0022\"", VelaJson.Quote("Añil <\"", Line));
        Assert.Equal("""{"a":"ñ\u003C"}""", VelaJson.Compact("""{ "a": "\u00f1<" }""", Line));
        Assert.Contains("ñ", VelaJson.Pretty("""{"a":"ñ"}""", Line), StringComparison.Ordinal);
    }

    [Fact]
    public void JsonKeepsTheLettersOfAFieldName()
    {
        var context = new NoteContext(VelaJson.KeepLetters(NoteContext.Default.Options));

        Assert.Equal("""{"año":2027}""", VelaJson.Serialize(new Year(2027), context, Line));
    }

    [Fact]
    public void ATextOfJsonIsWholeAfterAFailureAndAfterALongText()
    {
        var failure = Assert.Throws<VelaFormatException>(() => VelaJson.Serialize(new Note("x", double.NaN), NoteContext.Default, Line));
        Assert.EndsWith($"({Line})", failure.Message, StringComparison.Ordinal);
        var text = new string('x', 200_000);

        Assert.Equal(text.Length + 20, VelaJson.Serialize(new Note(text, 1), NoteContext.Default, Line).Length);
        Assert.Equal("""{"text":"y","size":2}""", VelaJson.Serialize(new Note("y", 2), NoteContext.Default, Line));
    }

    [Fact]
    public void JsonRejectsHalfOfACharacterAsWrongInput()
    {
        Assert.Throws<VelaFormatException>(() => VelaJson.Quote("\ud800", Line));
        Assert.Contains("\\uFFFD", VelaJson.Serialize(new Note("\ud800", 1), NoteContext.Default, Line), StringComparison.Ordinal);
        Assert.Throws<VelaFormatException>(() => VelaJson.Compact("\"\ud800\"", Line));
        Assert.False(VelaJson.IsValid("\"\ud800\""));
        Assert.True(VelaJson.Deserialize<Note>("\"\ud800\"", NoteContext.Default, static _ => true).IsNone);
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
    public void TheFailuresOfSeveralResourcesAreAllVisible()
    {
        IDisposable[] resources = [new Broken("first"), new Broken("second")];

        var failure = Assert.Throws<VelaCleanupException>(() => Disposal.DisposeAll(resources));

        Assert.Equal("second", failure.PrimaryException.Message);
        Assert.Equal("first", Assert.Single(failure.CleanupExceptions).Message);
    }

    internal sealed record Note(string text, double size);

    internal sealed record Year(int año);

    [JsonSerializable(typeof(Note))]
    [JsonSerializable(typeof(Year))]
    internal sealed partial class NoteContext : JsonSerializerContext;

    private sealed class Broken(string message) : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException(message);
    }
}
