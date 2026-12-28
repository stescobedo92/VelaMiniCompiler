using System.Reflection;
using System.Runtime.CompilerServices;

namespace Vela.Runtime.Tests;

/// <summary>The short ways to create a text give the one of an interpolated string of .NET.</summary>
public sealed class NumberTextTests
{
    [Fact]
    public void ANumberBetweenTextsIsTheOneOfAnInterpolatedString()
    {
        Check(0);
        Check(int.MinValue);
        Check(int.MaxValue);
        Check(uint.MaxValue);
        Check(long.MinValue);
        Check(long.MaxValue);
        Check(-0.0f);
        Check(float.Epsilon);
        Check(float.MinValue);
        Check(-1.1754944E-38f);
        Check(float.NaN);
        Check(0.1);
        Check(-0.0);
        Check(double.MinValue);
        Check(-2.2250738585072014E-308);
        Check(double.NegativeInfinity);
        Check(double.NaN);
        Check(1.50m);
        Check(decimal.MinValue);
        Check(-0.1234567890123456789012345678m);
        var random = new Random(7);
        for (var index = 0; index < 2000; index++)
        {
            Check(random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(64));
            Check(BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)));
            Check(BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue)));
            Check(new decimal(random.Next(), random.Next(), random.Next(), random.Next(2) == 0, (byte)random.Next(29)));
        }
    }

    [Fact]
    public void ADecimalAloneHasNoCulture() => Assert.Equal("-1234567.50", VelaNumberText.Of(-1234567.50m));

    private static void Check<T>(T number)
        where T : struct, ISpanFormattable
    {
        foreach (var (a, b, c) in new[] { ("a", ": ", "é😀"), ("", "", ""), (new string('x', 300), "", "z"), (null!, "b", null!) })
        {
            Assert.Equal(Text($"{number}{a}"), VelaNumberText.Join(number, a));
            Assert.Equal(Text($"{a}{number}"), VelaNumberText.Join(a, number));
            Assert.Equal(Text($"{number}{a}{b}"), VelaNumberText.Join(number, a, b));
            Assert.Equal(Text($"{a}{number}{b}"), VelaNumberText.Join(a, number, b));
            Assert.Equal(Text($"{a}{b}{number}"), VelaNumberText.Join(a, b, number));
            Assert.Equal(Text($"{number}{a}{b}{c}"), VelaNumberText.Join(number, a, b, c));
            Assert.Equal(Text($"{a}{number}{b}{c}"), VelaNumberText.Join(a, number, b, c));
            Assert.Equal(Text($"{a}{b}{number}{c}"), VelaNumberText.Join(a, b, number, c));
            Assert.Equal(Text($"{a}{b}{c}{number}"), VelaNumberText.Join(a, b, c, number));
            Assert.Equal(Text($"{number}{a}{number}"), VelaNumberText.Join(number, a, number));
            Assert.Equal(Text($"{number}{b}{-7L}"), VelaNumberText.Join(number, b, -7L));
            Assert.Equal(Text($"{a}{number}{b}{number}"), VelaNumberText.Join(a, number, b, number));
            Assert.Equal(Text($"{a}{1.5m}{b}{number}"), VelaNumberText.Join(a, 1.5m, b, number));
        }

        static string Text(FormattableString text) => FormattableString.Invariant(text);
    }

    [Fact]
    public void ATextOfAnyLengthIsComplete()
    {
        for (var length = 0; length < 260; length++)
        {
            var text = new string('x', length);
            Assert.Equal($"{long.MaxValue}{text}12", VelaNumberText.Join(long.MaxValue, text, 12));
            Assert.Equal($"n{long.MaxValue}{text}12", VelaNumberText.Join("n", long.MaxValue, text, 12));
            Assert.Equal($"{text}{long.MaxValue}n12", VelaNumberText.Join(text, long.MaxValue, "n", 12));
        }
    }

    [Fact]
    public void ANumberThatDoesNotFitIsCompleteToo()
    {
        var digits = new string('9', 100);
        Assert.Equal("n" + digits, VelaNumberText.Join("n", new LongNumber()));
        Assert.Equal($"{digits},{digits}", VelaNumberText.Join(new LongNumber(), ",", new LongNumber()));
        Assert.Equal($"n{digits},7", VelaNumberText.Join("n", new LongNumber(), ",", 7));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(128)]
    [InlineData(1000)]
    public void EachNumberIsWrittenOnce(int length)
    {
        // A long text must not start on the stack and then start again.
        var text = new string('x', length);
        var writes = new StrongBox<int>();
        Assert.Equal($"7{text}7", VelaNumberText.Join(new CountedNumber(writes), text, new CountedNumber(writes)));
        Assert.Equal(2, writes.Value);
        Assert.Equal($"{text}7,7", VelaNumberText.Join(text, new CountedNumber(writes), ",", new CountedNumber(writes)));
        Assert.Equal(4, writes.Value);
    }

    [Fact]
    public void ATextThatIsTooLongFailsAsAnyOther()
    {
        // Three times this text, which uses 1.4 GB, is more than an Int can count.
        if (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 8L * 1024 * 1024 * 1024)
        {
            return;
        }

        var text = new string('x', (int.MaxValue / 3) + 1);
        Assert.Throws<OutOfMemoryException>(() => VelaNumberText.Join(1, text, text, text));
        Assert.Throws<OutOfMemoryException>(() => VelaNumberText.Join(text, 1, text, text));
        Assert.Throws<OutOfMemoryException>(() => VelaNumberText.Join(text, text, 1, text));
        Assert.Throws<OutOfMemoryException>(() => VelaNumberText.Join(text, text, text, 1));
    }

    [Fact]
    public void TheRoomForTheCharactersStaysOutOfTheCaller() =>
        Assert.All(
            typeof(VelaNumberText).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly),
            static method => Assert.True(method.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoInlining), method.ToString()));

    private readonly struct CountedNumber(StrongBox<int> writes) : ISpanFormattable
    {
        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        {
            writes.Value++;
            return 7.TryFormat(destination, out charsWritten, format, provider);
        }

        public string ToString(string? format, IFormatProvider? formatProvider) => "7";
    }

    private readonly struct LongNumber : ISpanFormattable
    {
        private static readonly string Digits = new('9', 100);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        {
            var fits = Digits.TryCopyTo(destination);
            charsWritten = fits ? Digits.Length : 0;
            return fits;
        }

        public string ToString(string? format, IFormatProvider? formatProvider) => Digits;
    }
}
