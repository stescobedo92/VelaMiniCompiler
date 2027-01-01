using System.Globalization;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>
/// The conversions between numbers and texts, and from <c>Double</c> to whole numbers, have a short way for the usual values.
/// The results have to be the ones of .NET, which these tests call directly.
/// </summary>
public sealed class NumberConversionTests
{
    private const string Location = "test.vela:1:1";
    private const int Rounds = 20_000;

    // The limits of each short way, the limits of each type, and halves that a Double stores a little above or below.
    private static readonly double[] Edges =
    [
        0d, 1e-5, 1e-4, 0.005, 0.49999999999999994, 0.5, 1d, 1.005, 1.5, 2.5, 2.675, 123456789.123456, 999999999.999999, 1e9, 1e9 + 0.01, 9999999999999.99, 1e13,
        999999999999999d, 1e15, 1e16, 1e22, 1e23, int.MaxValue, int.MaxValue + 1d, int.MaxValue + 2d, uint.MaxValue, uint.MaxValue + 1d,
        9007199254740992d, 9223372036854774784d, 9223372036854775808d, double.Epsilon, 2.2250738585072014E-308, double.MaxValue, double.PositiveInfinity, double.NaN
    ];

    [Fact]
    public void DoublesAreWrittenAsDotNetDoes()
    {
        foreach (var value in Doubles())
        {
            Assert.Equal(value.ToString("R", CultureInfo.InvariantCulture), VelaTextOperations.FromDouble(value));
        }
    }

    [Fact]
    public void DoublesInsideATextAreWrittenAsDotNetDoes()
    {
        Span<char> room = stackalloc char[24];
        var almostFull = new string('x', 220);
        foreach (var value in Doubles())
        {
            var expected = value.ToString(CultureInfo.InvariantCulture);
            Assert.Equal(expected, VelaNumberText.Of(value));
            Assert.Equal("n" + expected, VelaNumberText.Join("n", new VelaReal(value)));
            Assert.Equal($"{expected};{expected}.", string.Create(CultureInfo.InvariantCulture, $"{new VelaReal(value)};{new VelaReal(value)}."));
            Assert.Equal(expected, new VelaReal(value).ToString());

            // A printed line asks again with more room when the number does not fit in the usual one.
            VelaLine line = $"{new VelaReal(value)};{almostFull}{new VelaReal(value)}{new VelaReal(value)}.";
            Assert.Equal($"{expected};{almostFull}{expected}{expected}.", line.Text.ToString());
            line.Free();

            Assert.True(new VelaReal(value).TryFormat(room[..expected.Length], out var written, default, null));
            Assert.Equal(expected, room[..written]);
            Assert.False(new VelaReal(value).TryFormat(room[..(expected.Length - 1)], out written, default, null));
            Assert.Equal(0, written);
        }
    }

    [Fact]
    public void FixedDecimalsAreTheOnesOfTheRoundedNumber()
    {
        var random = new Random(51);
        foreach (var value in Doubles())
        {
            Check(value, random.Next(16));
        }

        foreach (var value in Edges)
        {
            for (var decimals = 0; decimals <= 15; decimals++)
            {
                Check(value, decimals);
                Check(-value, decimals);
            }
        }

        static void Check(double value, int decimals)
        {
            var expected = (Math.Round(value, decimals, MidpointRounding.AwayFromZero) + 0d).ToString("F" + decimals, CultureInfo.InvariantCulture);
            Assert.Equal(expected, VelaTextOperations.FormatDouble(value, decimals, Location));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("+")]
    [InlineData(".")]
    [InlineData("-.")]
    [InlineData("--1")]
    [InlineData("1-")]
    [InlineData("5.")]
    [InlineData(".5")]
    [InlineData("-.5")]
    [InlineData("1.2.3")]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("-0.0")]
    [InlineData("+7")]
    [InlineData(" 7")]
    [InlineData("7 ")]
    [InlineData("-12.5\r")]
    [InlineData("\t 12.5\v\f\r\n")]
    [InlineData(" +0.5 ")]
    [InlineData(" -0.5")]
    [InlineData("- 7")]
    [InlineData("7 7")]
    [InlineData("  ")]
    [InlineData("7\0")]
    [InlineData("7 \0")]
    [InlineData("7\0 ")]
    [InlineData("7\u00a0")]
    [InlineData("\u20037")]
    [InlineData("7\u0001")]
    [InlineData("\u00007")]
    [InlineData("1,000")]
    [InlineData("1_000")]
    [InlineData("0x10")]
    [InlineData("1/2")]
    [InlineData("1:2")]
    [InlineData("\u0663")]
    [InlineData("\uff11\uff12")]
    [InlineData("\u22125")]
    [InlineData("1e5")]
    [InlineData("1E+5")]
    [InlineData("-1.5e-7")]
    [InlineData("1.e5")]
    [InlineData(".5e1")]
    [InlineData("0e999")]
    [InlineData("-0e5")]
    [InlineData("1e22")]
    [InlineData("1e23")]
    [InlineData("1e-22")]
    [InlineData("1e-23")]
    [InlineData("9007199254740992e22")]
    [InlineData("1e0000000000000000001")]
    [InlineData("1e-999999999999999999")]
    [InlineData("1E400")]
    [InlineData("e5")]
    [InlineData(".e5")]
    [InlineData("1e")]
    [InlineData("1e+")]
    [InlineData("1e+-5")]
    [InlineData("1e--5")]
    [InlineData("1e 5")]
    [InlineData("1e00022")]
    [InlineData("1e-0005")]
    [InlineData("1e4294967301")]
    [InlineData("1e5.0")]
    [InlineData("1e5 ")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("+nan ")]
    [InlineData("\u221e")]
    [InlineData("price")]
    [InlineData("2026-12-28")]
    [InlineData("999999999")]
    [InlineData("-999999999")]
    [InlineData("0000000001")]
    [InlineData("2147483647")]
    [InlineData("-2147483648")]
    [InlineData("2147483648")]
    [InlineData("999999999999999999")]
    [InlineData("-999999999999999999")]
    [InlineData("9223372036854775807")]
    [InlineData("-9223372036854775808")]
    [InlineData("9223372036854775808")]
    [InlineData("9999999999999999999")]
    [InlineData("99999999999999999999")]
    [InlineData("9007199254740992")]
    [InlineData("9007199254740993")]
    [InlineData("-9007199254740993")]
    [InlineData("9007199254740993e1")]
    [InlineData("90071992547409.93")]
    [InlineData("900.7199254740993")]
    [InlineData("0.1234567890123456")]
    [InlineData("1.234567890123456")]
    [InlineData("1.234567890123456\r")]
    [InlineData("12.34567890123456 \r")]
    [InlineData("900719925474099.3")]
    [InlineData("0.000000000000000001")]
    [InlineData("0.0000000000000000001")]
    [InlineData("12345678901234567.89")]
    [InlineData("12345678901234567890123456789e-12")]
    [InlineData("0.00000000000000000000000000000000000000000001")]
    public void TextsAreReadAsDotNetDoes(string text) => CheckRead(text);

    [Theory]
    [InlineData("{0}")]
    [InlineData("{0}5")]
    [InlineData("5{0}")]
    [InlineData("-{0}5")]
    [InlineData(" {0}5")]
    [InlineData("5 {0}")]
    [InlineData("1.{0}5")]
    [InlineData("1e{0}5")]
    [InlineData("1e5{0}")]
    public void EveryCharacterIsReadAsDotNetDoes(string format)
    {
        for (var character = 0; character <= char.MaxValue; character++)
        {
            CheckRead(string.Format(CultureInfo.InvariantCulture, format, (char)character));
        }
    }

    [Fact]
    public void RandomTextsAreReadAsDotNetDoes()
    {
        const string signs = "-+.0123456789 eE,\t\r\0\u00a0";
        var random = new Random(51);
        foreach (var value in Doubles())
        {
            CheckRead(value.ToString(CultureInfo.InvariantCulture));
            CheckRead(value.ToString("F" + random.Next(8), CultureInfo.InvariantCulture));
            CheckRead(value.ToString("E" + random.Next(18), CultureInfo.InvariantCulture));

            // Most of the characters are digits, so that many of the texts are a number.
            var characters = new char[random.Next(23)];
            for (var index = 0; index < characters.Length; index++)
            {
                characters[index] = random.Next(12) == 0 ? signs[random.Next(signs.Length)] : (char)('0' + random.Next(10));
            }

            CheckRead(new string(characters));
        }
    }

    [Fact]
    public void DoublesAreConvertedToWholeNumbersOnlyWhenTheyFit()
    {
        foreach (var value in Doubles())
        {
            // NaN is outside every range.
            Check(value > int.MinValue - 1d && value < int.MaxValue + 1d, "conversion to Int", () => (int)value, () => VelaNumeric.ToInt(value, Location));
            Check(value > -1d && value < uint.MaxValue + 1d, "conversion to UInt", () => (uint)value, () => VelaNumeric.ToUInt(value, Location));
            Check(value >= long.MinValue && value < 9223372036854775808d, "conversion to Long", () => (long)value, () => VelaNumeric.ToLong(value, Location));
        }

        static void Check<T>(bool fits, string operation, Func<T> expected, Func<T> convert)
        {
            if (fits)
            {
                Assert.Equal(expected(), convert());
                return;
            }

            var failure = Assert.Throws<VelaOverflowException>(() => convert());
            Assert.Equal(Location, failure.SourceLocation);
            Assert.Contains(operation, failure.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(12.5, 2, "12.50")]
    [InlineData(-0.004, 2, "0.00")]
    [InlineData(99999999.999, 3, "99999999.999")]
    [InlineData(1e15, 0, null)]
    [InlineData(1.5, 15, null)]
    [InlineData(double.NaN, 2, null)]
    [InlineData(double.NegativeInfinity, 2, null)]
    public void OnlyNumbersWithFewDigitsHaveAShortWay(double value, int decimals, string? expected) => Assert.Equal(expected, VelaRealText.TryFixed(value, decimals));

    [Theory]
    [InlineData(0d, true)]
    [InlineData(0.0001, true)]
    [InlineData(0.00009, false)]
    [InlineData(-123456789.123456, true)]
    [InlineData(0.1234567, false)]
    [InlineData(9999999999999.25, true)]
    [InlineData(1000000000.125, false)]
    [InlineData(1e13, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    public void OnlyNumbersWithFewDigitsAreWrittenInTheShortWay(double value, bool isShort) =>
        Assert.Equal(isShort, VelaRealText.Shortest(value, stackalloc char[18]).Length > 0);

    // The results are the same without the short way, so only this test sees that a text stops using it.
    [Theory]
    [InlineData("12.5", "Number")]
    [InlineData(" -12.5\r", "Number")]
    [InlineData("1.5e-7", "Number")]
    [InlineData("1e0022", "Number")]
    [InlineData("1234567890.123456", "Number")]
    [InlineData("-1234567890.123456\r", "Number")]
    [InlineData("9007199254740992", "Number")]
    [InlineData("", "NotANumber")]
    [InlineData("price", "NotANumber")]
    [InlineData("\u00fcber", "NotANumber")]
    [InlineData("2026-12-28", "NotANumber")]
    [InlineData("9007199254740993", "Unusual")]
    [InlineData("1e00022", "Unusual")]
    [InlineData("1e23", "Unusual")]
    [InlineData("0.1234567890123456", "Unusual")]
    [InlineData("12.5\0", "Unusual")]
    public void UsualTextsAreReadInTheShortWay(string text, string expected) =>
        Assert.Equal(expected, VelaRealReader.ReadUsual(text, out _).ToString());

    private static void CheckRead(string text)
    {
        // The bits are different for zero and for negative zero, which are equal.
        var isDouble = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var expected) && double.IsFinite(expected);
        var read = VelaTextOperations.TryParseDouble(text);
        Assert.Equal(isDouble, read.HasValue);
        Assert.Equal(isDouble ? BitConverter.DoubleToInt64Bits(expected) : 0L, isDouble ? BitConverter.DoubleToInt64Bits(read.Value) : 0L);
        Assert.Equal(read, VelaTextView.TryParseDouble(text));
    }

    private static IEnumerable<double> Doubles()
    {
        foreach (var edge in Edges)
        {
            foreach (var value in new[] { edge, Math.BitIncrement(edge), Math.BitDecrement(edge), edge - 0.5, edge + 0.5 })
            {
                yield return value;
                yield return -value;
            }
        }

        var random = new Random(20_260_051);
        for (var round = 0; round < Rounds; round++)
        {
            var sign = (random.Next(2) * 2) - 1;
            var power = Math.Pow(10d, random.Next(16));
            var digits = Math.Floor(random.NextDouble() * Math.Pow(10d, random.Next(1, 17)));
            yield return sign * (round % 6) switch
            {
                0 => BitConverter.Int64BitsToDouble(random.NextInt64()),
                1 => digits / power,
                2 => (digits + 0.5) / power,
                3 => Math.BitIncrement((digits + 0.5) / power),
                4 => Math.BitDecrement(digits / power),
                _ => Math.Pow(2d, random.Next(-1, 65)) * (1d + ((random.NextDouble() - 0.5) * Math.Pow(2d, -random.Next(53))))
            };
        }
    }
}
