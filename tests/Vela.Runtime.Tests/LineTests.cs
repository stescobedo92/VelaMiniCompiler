using System.Globalization;

namespace Vela.Runtime.Tests;

/// <summary>A line has the characters of its interpolated string, and its thread uses their room again.</summary>
public sealed class LineTests
{
    private enum Color
    {
        Red
    }

    private static readonly IFormatProvider Invariant = CultureInfo.InvariantCulture;

    [Fact]
    public void ALineHasTheTextOfItsInterpolatedString()
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "minus ";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo.CurrentCulture = culture;
        try
        {
            string? nothing = null;
            object? noObject = null;
            int? maybe = null;
            var date = new DateTime(2026, 12, 28);
            Check($"", string.Create(Invariant, $""));
            Check($"{-7} {long.MinValue};{uint.MaxValue}{ulong.MaxValue}", string.Create(Invariant, $"{-7} {long.MinValue};{uint.MaxValue}{ulong.MaxValue}"));
            Check($"{-1.5} {double.NaN} {double.NegativeInfinity} {1e300} {0.1f}", string.Create(Invariant, $"{-1.5} {double.NaN} {double.NegativeInfinity} {1e300} {0.1f}"));
            Check($"{decimal.MinValue} {-0.1234567890123456789012345678m}", string.Create(Invariant, $"{decimal.MinValue} {-0.1234567890123456789012345678m}"));
            Check($"{true}{'ñ'}{"😀"}{"text".AsSpan(1)}{Color.Red}{(Color)9}", string.Create(Invariant, $"{true}{'ñ'}{"😀"}{"text".AsSpan(1)}{Color.Red}{(Color)9}"));
            Check($"<{nothing}{noObject}{maybe}{(int?)5}{(object)-2.5}>", string.Create(Invariant, $"<{nothing}{noObject}{maybe}{(int?)5}{(object)-2.5}>"));
            Check($"{date} {new Version(1, 2)} {new List<int>()}", string.Create(Invariant, $"{date} {new Version(1, 2)} {new List<int>()}"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(254)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(511)]
    [InlineData(16_384)]
    [InlineData(100_000)]
    public void ALineCanHaveAnyLength(int length)
    {
        var text = new string('x', length);

        // The part that does not fit is a character, a text, some characters or a number.
        Check($"{text},", text + ",");
        Check($"{text}{text}", text + text);
        Check($"{text}{text.AsSpan()}", text + text);
        Check($"{text}{int.MinValue}{text}{12}", text + "-2147483648" + text + "12");
        Check($"short", "short");
    }

    [Fact]
    public void AValueCanHaveALineOfItsOwn()
    {
        Check($"1 {Inner("2")} 3 {Inner("4")}", "1 [2] 3 [4]");

        static string Inner(string text)
        {
            VelaLine line = $"[{text}]";
            var result = line.Text.ToString();
            line.Free();
            return result;
        }
    }

    [Fact]
    public void ALineWhoseValueFailsLeavesNothing()
    {
        Assert.Throws<InvalidOperationException>(static () =>
        {
            VelaLine line = $"lost {Fail()}";
            line.Free();
        });
        Check($"next", "next");

        static int Fail() => throw new InvalidOperationException();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void ManyLinesCanBeOneInsideAnother(int depth)
    {
        // A thread keeps the room of a few of them.
        for (var i = 0; i < 3; i++)
        {
            Check($"{Nest(depth)}.", new string('<', depth) + new string('>', depth) + ".");
        }

        static string Nest(int depth)
        {
            if (depth == 0)
            {
                return "";
            }

            VelaLine line = $"<{Nest(depth - 1)}>";
            var text = line.Text.ToString();
            line.Free();
            return text;
        }
    }

    [Fact]
    public void AThreadKeepsTheRoomOfAFewLines()
    {
        _ = Nest(100);
        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = Nest(100);

        // The room of a line is 512 bytes, and 90 of these lines at least need a new one.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 90 * 512, 100 * 1024);

        static string? Nest(int depth)
        {
            VelaLine line = $"{(depth == 0 ? null : Nest(depth - 1))}";
            line.Free();
            return null;
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(20_000)]
    public void TheLinesOfAThreadShareTheirRoom(int length)
    {
        var text = new string('x', length);
        Print();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            Print();
        }

        // Other tests can take a long array of .NET from time to time.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100 * length);

        void Print()
        {
            VelaLine line = $"{text}, {Length($"{text}.")}{text}";
            line.Free();
        }

        static string? Length(VelaLine line)
        {
            line.Free();
            return null;
        }
    }

    private static void Check(VelaLine line, string expected)
    {
        Assert.Equal(expected, line.Text.ToString());
        line.Free();
    }
}
