namespace Vela.Runtime.Tests;

public sealed class JsonIterationTests
{
    [Fact]
    public void VisitsRawValuesWithoutSplittingNestedArraysOrEscapedText()
    {
        var values = new List<string>();
        var count = VelaJson.Each("""[ "ñ😀", {"key":[1, "a\"b"]}, null, -1.2e3 ]""", value =>
        {
            values.Add(value);
            return true;
        });
        Assert.Equal(4, count);
        Assert.Equal(["\"ñ😀\"", """{"key":[1, "a\"b"]}""", "null", "-1.2e3"], values);
        Assert.Equal(0, VelaJson.Each("[]", _ => throw new InvalidOperationException()));
        Assert.Equal(1, VelaJson.Each("[true, invalid]", _ => false));
    }

    [Theory]
    [InlineData("[] []")]
    [InlineData("{}")]
    [InlineData("[1,]")]
    [InlineData("[[true]")]
    public void FullTraversalRejectsIncompleteOrTrailingInput(string input)
    {
        const string Site = "load.vela:9:2";
        var error = Assert.Throws<VelaFormatException>(() => VelaJson.Each(input, _ => true, Site));
        Assert.Equal(Site, error.SourceLocation);
    }
}
