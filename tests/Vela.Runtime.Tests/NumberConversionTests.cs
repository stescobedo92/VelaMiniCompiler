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
    private const int Rounds = 60_000;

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
    [InlineData(12.5, 2, "12.50")]
    [InlineData(-0.004, 2, "0.00")]
    [InlineData(99999999.999, 3, "99999999.999")]
    [InlineData(1e15, 0, null)]
    [InlineData(1.5, 15, null)]
    [InlineData(double.NaN, 2, null)]
    [InlineData(double.NegativeInfinity, 2, null)]
    public void OnlyNumbersWithFewDigitsHaveAShortWay(double value, int decimals, string? expected) => Assert.Equal(expected, VelaRealText.TryFixed(value, decimals));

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
