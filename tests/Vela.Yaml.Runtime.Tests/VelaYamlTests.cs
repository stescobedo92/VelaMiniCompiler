using System.Text;
using System.Text.Json;
using Xunit;

namespace Vela.Yaml.Runtime.Tests;

public sealed class VelaYamlTests
{
    /// <summary>Reads one document as JSON, or null when the text is rejected.</summary>
    private static string? Json(string yaml) =>
        VelaYaml.Deserialize(yaml, static element => element.GetRawText()) is { HasValue: true } value ? value.Value : null;

    private static string[]? JsonOfAll(string yaml) =>
        VelaYaml.DeserializeAll(yaml, static element => element.GetRawText()) is { HasValue: true } values ? [.. values.Value] : null;

    [Theory]
    [InlineData("a: 1", """{"a":1}""")]
    [InlineData("[~, null, true, False, 1.5, -2e3, 07, '1', x]", """[null,null,true,false,1.5,-2e3,"07","1","x"]""")]
    [InlineData("--- a\n...", "\"a\"")]
    [InlineData("a: 1\na: 2", null)]
    [InlineData("a: [", null)]
    [InlineData("? [a]\n: 1", null)]
    [InlineData("a: {b: - z}", null)]
    [InlineData("", null)]
    public void ADocumentIsReadAsItsValues(string yaml, string? expected) => Assert.Equal(expected, Json(yaml));

    [Theory]
    [InlineData("a: &x {b: 1}\nc: *x", """{"a":{"b":1},"c":{"b":1}}""")]
    [InlineData("[&n 42, *n, &n 7, *n]", "[42,42,7,7]")]
    [InlineData("a: &x [1, 2]\nb: {c: *x}", """{"a":[1,2],"b":{"c":[1,2]}}""")]
    [InlineData("[*later, &later 1]", null)]
    [InlineData("&a [*a]", null)]
    [InlineData("a: &a {b: *a}", null)]
    public void AnAliasRepeatsItsNode(string yaml, string? expected) => Assert.Equal(expected, Json(yaml));

    [Theory]
    // The keys of the mapping win over the merged ones, also when they come first.
    [InlineData("base: &b {x: 1, y: 2}\nc: {y: 3, <<: *b}", """{"base":{"x":1,"y":2},"c":{"y":3,"x":1}}""")]
    [InlineData("base: &b {x: 1, y: 2}\nc: {<<: *b, y: 3}", """{"base":{"x":1,"y":2},"c":{"y":3,"x":1}}""")]
    // The first mapping of a list wins over the next ones.
    [InlineData("- &a {x: 1}\n- &b {x: 2, y: 2}\n- {<<: [*a, *b]}", """[{"x":1},{"x":2,"y":2},{"x":1,"y":2}]""")]
    [InlineData("- &a {x: 1}\n- &b {<<: *a, y: 2}\n- {<<: *b, z: 3}", """[{"x":1},{"y":2,"x":1},{"z":3,"y":2,"x":1}]""")]
    [InlineData("{<<: {x: 1}}", """{"x":1}""")]
    [InlineData("{'<<': 1}", """{"\u003C\u003C":1}""")]
    [InlineData("[<<]", """["\u003C\u003C"]""")]
    [InlineData("{<<: 1}", null)]
    [InlineData("{<<: [[{x: 1}]]}", null)]
    [InlineData("{<<: {x: 1}, <<: {y: 1}}", null)]
    [InlineData("{<<: {x: 1, x: 2}}", null)]
    [InlineData("a: &a {<<: *a}", null)]
    public void AMergedMappingAddsTheKeysThatAreMissing(string yaml, string? expected) => Assert.Equal(expected, Json(yaml));

    [Theory]
    [InlineData("!!str 42", "\"42\"")]
    [InlineData("! 42", "\"42\"")]
    [InlineData("!!int '42'", "42")]
    [InlineData("!!float 1", "1")]
    [InlineData("!!bool 'true'", "true")]
    [InlineData("!!null ''", "null")]
    [InlineData("!!map {a: !!seq [1]}", """{"a":[1]}""")]
    [InlineData("!<tag:yaml.org,2002:str> 1", "\"1\"")]
    [InlineData("%TAG !y! tag:yaml.org,2002:\n---\n!y!str 1", "\"1\"")]
    [InlineData("!!int 1.5", null)]
    [InlineData("!!int x", null)]
    [InlineData("!!bool 1", null)]
    [InlineData("!!null x", null)]
    [InlineData("!!map [1]", null)]
    [InlineData("!!seq {a: 1}", null)]
    [InlineData("!!str {a: 1}", null)]
    [InlineData("!!binary aGk=", null)]
    [InlineData("!System.Diagnostics.Process {a: 1}", null)]
    public void AStandardTagChoosesTheTypeAndOthersAreRejected(string yaml, string? expected) => Assert.Equal(expected, Json(yaml));

    [Fact]
    public void EachDocumentIsOneValue()
    {
        Assert.Equal(["1", """{"a":2}""", "null"], JsonOfAll("1\n---\na: 2\n---\n")!);
        Assert.Equal([], JsonOfAll("# Only a comment")!);
        Assert.Null(JsonOfAll("1\n---\n[1"));
        Assert.Null(JsonOfAll("a: 1\n---\n{a: 1, a: 2}"));
        // An anchor belongs to its document.
        Assert.Null(JsonOfAll("&a 1\n---\n*a"));
        Assert.Null(Json("1\n---\n2"));
        // The second document is YAML, but the reader of the type rejects it.
        Assert.False(VelaYaml.DeserializeAll("1\n---\nx", static element => element.ValueKind == JsonValueKind.Number ? element.GetInt32() : throw new JsonException()).HasValue);
    }

    [Theory]
    [InlineData("a: &x {b: [1, hello]}\nc: *x", "c.b.1", "hello")]
    [InlineData("d: &d {port: 80, host: a}\nweb: {<<: *d, host: b}", "web.host", "b")]
    [InlineData("d: &d {port: 80, host: a}\nweb: {<<: *d, host: b}", "web.port", "80")]
    [InlineData("a: 1\n---\na: 2", "a", null)]
    [InlineData("a: {b: 1, b: 2}\nc: 3", "c", null)]
    public void APathGoesThroughAliasesAndMergedMappings(string yaml, string path, string? expected)
    {
        var value = VelaYaml.GetPath(yaml, path);
        Assert.Equal(expected, value.HasValue ? value.Value : null);
    }

    [Fact]
    public void AFlatDocumentHasOnlyScalars()
    {
        Assert.Equal("1", VelaYaml.Get("a: &x 1\nb: *x", "b").Value);
        Assert.False(VelaYaml.Get("a: 1\nb: {c: 1}", "a").HasValue);
        Assert.False(VelaYaml.Get("[1]", "0").HasValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasesCannotGrowADocumentWithoutLimit(bool isMerge)
    {
        // Each line has nine times the nodes of the previous one: 20 lines describe more than 10^18.
        var yaml = new StringBuilder("l0: &l0 {x: 1}\n");
        for (var line = 1; line < 20; line++)
        {
            var items = string.Join(", ", Enumerable.Repeat($"*l{line - 1}", 9));
            yaml.Append(System.Globalization.CultureInfo.InvariantCulture, $"l{line}: &l{line} {(isMerge ? $"{{<<: [{items}]}}" : $"[{items}]")}\n");
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(Json(yaml.ToString()));
        Assert.False(VelaYaml.GetPath(yaml.ToString(), "l0.x").HasValue);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 100_000_000, $"{allocated} bytes");
    }

    [Fact]
    public void TheDocumentsOfATextShareTheLimitOfTheAliases()
    {
        // Each document adds more than 600,000 characters, so one is accepted and two are not.
        var document = $"a: &a {new string('x', 1000)}\nb: [{string.Join(", ", Enumerable.Repeat("*a", 600))}]\n";
        Assert.Single(JsonOfAll(document)!);
        Assert.Null(JsonOfAll(document + "---\n" + document));
    }

    [Fact]
    public void TheDepthAndTheLengthHaveALimit()
    {
        Assert.NotNull(Json(new string('[', 32) + new string(']', 32)));
        Assert.Null(Json(new string('[', 34) + new string(']', 34)));
        Assert.Null(Json(new string('[', 100_000)));
        Assert.Null(Json(new string('a', 1_048_577)));
        // An alias adds the levels of its node to its own.
        var nested = $"a: &a {new string('[', 20)}{new string(']', 20)}\nb: ";
        Assert.NotNull(Json(nested + new string('[', 10) + "*a" + new string(']', 10)));
        Assert.Null(Json(nested + new string('[', 13) + "*a" + new string(']', 13)));
    }
}
