using System.Globalization;
using System.Text;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class TextAndMathTests
{
    private const string Place = "text.vela:1:1";

    [Theory]
    [InlineData("a,b,,c", ",", "a|b||c")]
    [InlineData(",a,", ",", "|a|")]
    [InlineData("", ",", "")]
    [InlineData("a--b---c", "--", "a|b|-c")]
    [InlineData("STRASSE", "ß", "STRASSE")]
    public void SplitKeepsEveryPart(string value, string separator, string expected) =>
        Assert.Equal(expected.Split('|'), VelaTextOperations.Split(value, separator, Place));

    [Theory]
    [InlineData("", 0, "")]
    [InlineData("one", 1, "one")]
    [InlineData("one\n", 1, "one")]
    [InlineData("\n", 1, "")]
    [InlineData("a\r\nb\nc\rd", 4, "a|b|c|d")]
    [InlineData("a\r\r\n\n", 3, "a||")]
    [InlineData("a\u2028b\fc", 1, "a\u2028b\fc")]
    public void LinesAreTheOnesOfReadLines(string value, int count, string expected)
    {
        var lines = VelaTextOperations.Lines(value);

        Assert.Equal(count, lines.Count);
        Assert.Equal(expected, string.Join('|', lines));
        using var reader = new StringReader(value);
        foreach (var line in lines)
        {
            Assert.Equal(reader.ReadLine(), line);
        }

        Assert.Null(reader.ReadLine());
    }

    [Fact]
    public void LinesHasTheExactSize()
    {
        Assert.Equal(3, VelaTextOperations.Lines("a\r\nb\nc").Capacity);
        Assert.Equal(3, VelaTextOperations.Lines("a\r\nb\nc\n").Capacity);
        var whole = new string('x', 100);
        Assert.Same(whole, VelaTextOperations.Lines(whole)[0]);
    }

    [Fact]
    public void SearchesAreOrdinal()
    {
        // With a culture, the soft hyphen is ignored and the search finds the text at 0.
        Assert.False(VelaTextOperations.IndexOf("cooperate", "co\u00ADop").HasValue);
        Assert.Equal((1, 3), (VelaTextOperations.IndexOf("banana", "an").Value, VelaTextOperations.LastIndexOf("banana", "an").Value));
        Assert.Equal((0, 3), (VelaTextOperations.IndexOf("abc", "").Value, VelaTextOperations.LastIndexOf("abc", "").Value));
        Assert.False(VelaTextOperations.LastIndexOf("abc", "B").HasValue);
        Assert.Equal("x.x", VelaTextOperations.Replace("a.a", "a", "x", Place));
        Assert.Equal("aA", VelaTextOperations.Replace("aAb", "b", "", Place));
    }

    [Fact]
    public void TextsGrowToAWidth()
    {
        Assert.Equal("  7", VelaTextOperations.PadLeft("7", 3, " ", Place));
        Assert.Equal("7..", VelaTextOperations.PadRight("7", 3, ".", Place));
        Assert.Equal("long", VelaTextOperations.PadLeft("long", 2, " ", Place));
        foreach (var count in new[] { 0, 1, 2, 3, 7, 8, 9, 100 })
        {
            Assert.Equal(string.Concat(Enumerable.Repeat("abc", count)), VelaTextOperations.Repeat("abc", count, Place));
            Assert.Equal(new string('-', count), VelaTextOperations.Repeat("-", count, Place));
        }

        Assert.Equal("", VelaTextOperations.Repeat("", int.MaxValue, Place));
    }

    [Fact]
    public void WrongArgumentsFailWithTheirPlace()
    {
        CheckFailure("The separator cannot be empty.", static () => VelaTextOperations.Split("a", "", Place));
        CheckFailure("The text to replace cannot be empty.", static () => VelaTextOperations.Replace("a", "", "b", Place));
        CheckFailure("A text cannot be repeated -1 times.", static () => VelaTextOperations.Repeat("a", -1, Place));
        CheckFailure("The width of a text cannot be -2.", static () => VelaTextOperations.PadLeft("a", -2, " ", Place));
        CheckFailure("The text that fills must be one character, but it has 0.", static () => VelaTextOperations.PadRight("a", 2, "", Place));
        CheckFailure("The number of decimals must be between 0 and 28, but it is 29.", static () => VelaTextOperations.FormatDecimal(1m, 29, Place));
        CheckFailure("The number of decimals must be between 0 and 15, but it is -1.", static () => VelaTextOperations.FormatDouble(1d, -1, Place));
        Assert.Equal(Place, Assert.Throws<VelaIndexOutOfRangeException>(static () => VelaTextOperations.CodeAt("ab", 2, Place)).SourceLocation);
        Assert.Throws<VelaIndexOutOfRangeException>(static () => VelaTextOperations.CodeAt("", -1, Place));
    }

    [Fact]
    public void ATextThatWouldBeTooLongFailsBeforeUsingMemory()
    {
        const string message = "The result does not fit in a text, which has at most 1073741791 characters.";
        var part = new string('x', 1_000_000);
        var many = new VelaVector<string>(Enumerable.Repeat(part, 3000));

        CheckFailure(message, () => VelaTextOperations.Repeat(part, 1100, Place));
        CheckFailure(message, () => VelaTextOperations.PadLeft(part, int.MaxValue, " ", Place));
        CheckFailure(message, () => VelaTextOperations.Join(many, "", Place));
        CheckFailure(message, () => VelaTextOperations.Replace(part[..100_000], "x", part[..30_000], Place));
    }

    [Theory]
    [InlineData("0.125", 2, "0.13")]
    [InlineData("-0.125", 2, "-0.13")]
    [InlineData("2.5", 0, "3")]
    [InlineData("0.5", 0, "1")]
    [InlineData("-0.004", 2, "0.00")]
    [InlineData("3", 3, "3.000")]
    [InlineData("1234567.891", 1, "1234567.9")]
    [InlineData("2.675", 2, "2.68")]
    public void NumbersAreWrittenWithTheirDecimalsAndHalvesAwayFromZero(string number, int decimals, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal(expected, VelaTextOperations.FormatDouble(double.Parse(number, CultureInfo.InvariantCulture), decimals, Place));
            Assert.Equal(expected, VelaTextOperations.FormatDecimal(decimal.Parse(number, CultureInfo.InvariantCulture), decimals, Place));
            Assert.Equal(number, VelaTextOperations.FromDecimal(VelaTextOperations.TryParseDecimal(number).Value));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void DecimalTextIsReadWithoutTheCulture()
    {
        Assert.Equal(1.50m, VelaTextOperations.TryParseDecimal(" 1.50 ").Value);
        Assert.Equal("1.50", VelaTextOperations.FromDecimal(1.50m));
        Assert.All(["", "x", "1,5", "79228162514264337593543950336"], static text => Assert.False(VelaTextOperations.TryParseDecimal(text).HasValue));
    }

    [Fact]
    public void ABuilderCreatesTheTextOfItsParts()
    {
        var builder = new StringBuilder();
        builder.AddText("n=", Place);
        builder.AddInt(int.MinValue, Place);
        builder.AddLine(";", Place);
        builder.AddChar('é', Place);
        builder.AddChar(0x1F600, Place);

        Assert.Equal("n=-2147483648;\né😀", builder.ToString());
        CheckFailure("Unicode code point is outside the valid range.", () => builder.AddChar(-1, Place));
        CheckFailure("Unicode code point is outside the valid range.", () => builder.AddChar(0x110000, Place));

        // One half of a pair is a unit, so a program can copy a text unit by unit.
        var copy = new StringBuilder();
        foreach (var unit in "a😀")
        {
            copy.AddChar(unit, Place);
        }

        Assert.Equal("a😀", copy.ToString());
    }

    [Fact]
    public void ABuilderNumberDoesNotCreateAText()
    {
        var builder = new StringBuilder(1000);
        builder.AddInt(-12345, Place);
        var before = GC.GetAllocatedBytesForCurrentThread();
        builder.AddInt(-12345, Place);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void RoundingMovesHalvesAwayFromZeroOrToTheEvenNumber()
    {
        Assert.Equal((3d, -3d, 2d, 4d), (VelaMath.Round(2.5), VelaMath.Round(-2.5), VelaMath.RoundEven(2.5), VelaMath.RoundEven(3.5)));
        Assert.Equal((3f, 2f, 1.3f), (VelaMath.Round(2.5f), VelaMath.RoundEven(2.5f), VelaMath.Round(1.25f, 1, Place)));
        Assert.Equal((3m, 2m, 2.35m, 2.34m), (VelaMath.Round(2.5m), VelaMath.RoundEven(2.5m), VelaMath.Round(2.345m, 2, Place), VelaMath.RoundEven(2.345m, 2, Place)));
        Assert.Equal((-2d, -1d, -1d), (VelaMath.Floor(-1.5), VelaMath.Ceil(-1.5), VelaMath.Truncate(-1.5)));
        Assert.Equal((-2f, -1f, -1f), (VelaMath.Floor(-1.5f), VelaMath.Ceil(-1.5f), VelaMath.Truncate(-1.5f)));
        Assert.Equal((-2m, -1m, -1m), (VelaMath.Floor(-1.5m), VelaMath.Ceil(-1.5m), VelaMath.Truncate(-1.5m)));

        // The largest number below one half, which adding 0.5 would round up.
        Assert.Equal(0d, VelaMath.Round(0.49999999999999994));
        CheckFailure("The number of decimals must be between 0 and 6, but it is 7.", static () => VelaMath.Round(1f, 7, Place));
        CheckFailure("The number of decimals must be between 0 and 28, but it is 29.", static () => VelaMath.RoundEven(1m, 29, Place));
    }

    [Fact]
    public void FunctionsWithoutAFiniteResultFail()
    {
        Assert.Equal((0d, 1d, Math.PI / 4), (VelaMath.Sin(0, Place), VelaMath.Cos(0, Place), VelaMath.Atan2(1, 1, Place)));
        Assert.Equal((3d, 2d, 1d), (VelaMath.Log2(8, Place), VelaMath.Log10(100, Place), VelaMath.Log(Math.E, Place)));

        foreach (var function in new Func<double, string, double>[] { VelaMath.Log, VelaMath.Log2, VelaMath.Log10 })
        {
            Assert.Equal($"Invalid arithmetic operation 'logarithm of zero or a negative value'. ({Place})", Assert.Throws<VelaArithmeticException>(() => function(0, Place)).Message);
            Assert.Throws<VelaArithmeticException>(() => function(-1, Place));
            Assert.Throws<VelaOverflowException>(() => function(double.PositiveInfinity, Place));
        }

        Assert.Throws<VelaArithmeticException>(static () => VelaMath.Asin(1.0000001, Place));
        Assert.Throws<VelaArithmeticException>(static () => VelaMath.Acos(-2, Place));
        Assert.Throws<VelaOverflowException>(static () => VelaMath.Exp(710, Place));
        foreach (var function in new Func<double, string, double>[] { VelaMath.Sin, VelaMath.Cos, VelaMath.Tan, VelaMath.Atan })
        {
            Assert.Throws<VelaOverflowException>(() => function(double.NaN, Place));
        }
    }

    private static void CheckFailure(string message, Action action) =>
        Assert.Equal($"{message} ({Place})", Assert.Throws<VelaFormatException>(action).Message);

    private static void CheckFailure<T>(string message, Func<T> function) => CheckFailure(message, () => { _ = function(); });
}
