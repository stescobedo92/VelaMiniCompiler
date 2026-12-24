using System.Text;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The operations on a part of a text give the same results and failures as the ones on a text.</summary>
public sealed class TextViewTests
{
    private const string Location = "test.vela:1:1";

    // Spaces of several kinds, the ends of a line, digits and letters that need two units.
    private static readonly string[] Pieces =
        ["a", "b", "ab", ",", ",,", ";", " ", "\t", "\r", "\n", "\r\n", "\u00a0", "\u2003", "\u200b", "\0", "é", "e\u0301", "😀", "1", "-7", "+3", "3.5", "1e3", "true", "False", "2147483648", "NaN"];

    private static readonly string[] Searches = ["", "a", ",", ",,", " ", "\r", "\n", "\r\n", "é", "😀", "ab", "\0"];

    [Fact]
    public void OperationsAreTheOnesOfAText()
    {
        foreach (var text in Texts(4000))
        {
            // The view is in the middle of a longer text, so a wrong end reads the characters around it.
            var view = Middle(text);
            Assert.Equal(VelaTextOperations.Trim(text), VelaTextView.Trim(view).ToString());
            Assert.Equal(VelaTextOperations.TrimStart(text), VelaTextView.TrimStart(view).ToString());
            Assert.Equal(VelaTextOperations.TrimEnd(text), VelaTextView.TrimEnd(view).ToString());
            Assert.Equal(VelaTextOperations.Length(text), VelaTextView.Length(view));
            Assert.Equal(VelaTextOperations.TryParseInt(text), VelaTextView.TryParseInt(view));
            Assert.Equal(VelaTextOperations.TryParseLong(text), VelaTextView.TryParseLong(view));
            Assert.Equal(VelaTextOperations.TryParseDouble(text), VelaTextView.TryParseDouble(view));
            Assert.Equal(VelaTextOperations.TryParseBool(text), VelaTextView.TryParseBool(view));
            Assert.Equal(VelaTextOperations.TryParseDecimal(text), VelaTextView.TryParseDecimal(view));
            foreach (var search in Searches)
            {
                Assert.Equal(VelaTextOperations.Contains(text, search), VelaTextView.Contains(view, search));
                Assert.Equal(VelaTextOperations.StartsWith(text, search), VelaTextView.StartsWith(view, search));
                Assert.Equal(VelaTextOperations.EndsWith(text, search), VelaTextView.EndsWith(view, search));
                Assert.Equal(VelaTextOperations.IndexOf(text, search), VelaTextView.IndexOf(view, search));
                Assert.Equal(VelaTextOperations.LastIndexOf(text, search), VelaTextView.LastIndexOf(view, search));
                Assert.Equal(text == search, VelaTextView.Equal(view, search));
            }
        }
    }

    [Fact]
    public void PartsAndLinesAreTheOnesOfAText()
    {
        foreach (var text in Texts(4000).Append(string.Join(',', Enumerable.Range(0, 500))).Append(string.Concat(Enumerable.Repeat("x\r\n\ry\n", 200))))
        {
            foreach (var separator in Searches.Skip(1))
            {
                Check([.. VelaTextOperations.Split(text, separator, Location)], VelaTextParts.Split(Middle(text), separator, Location), VelaTextSequence.Split(Middle(text), separator, Location));
            }

            Check([.. VelaTextOperations.Lines(text)], VelaTextParts.SplitLines(Middle(text)), VelaTextSequence.Lines(Middle(text)));
        }

        static void Check(string[] expected, VelaTextParts parts, VelaTextSequence sequence)
        {
            Assert.Equal(expected.Length, parts.Count);
            Assert.Equal(expected.Length == 0, parts.IsEmpty);
            Assert.Equal(expected, parts.ToList());
            for (var index = 0; index < expected.Length; index++)
            {
                Assert.Equal(expected[index], parts.Get(index, Location).ToString());
            }

            var position = 0;
            foreach (var part in parts)
            {
                Assert.Equal(expected[position++], part.ToString());
            }

            Assert.Equal(expected.Length, position);
            position = 0;
            foreach (var part in sequence)
            {
                Assert.Equal(expected[position++], part.ToString());
            }

            Assert.Equal(expected.Length, position);
        }
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    [InlineData(0, 6)]
    [InlineData(6, 0)]
    [InlineData(5, 0)]
    [InlineData(2, 3)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void SlicesFailWithTheSameMessage(int start, int length) =>
        Assert.Equal(Outcome(() => VelaTextOperations.Slice("hello", start, length, Location)), Outcome(() => VelaTextView.Slice("hello", start, length, Location).ToString()));

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(3)]
    public void IndexesFailWithTheSameMessage(int index)
    {
        Assert.Equal(Outcome(() => VelaTextOperations.CodeAt("a,b", index, Location)), Outcome(() => VelaTextView.CodeAt("a,b", index, Location)));
        Assert.Equal(Outcome(() => VelaTextOperations.Split("a,b", ",", Location).Get(index, Location)), Outcome(() => VelaTextParts.Split("a,b", ",", Location).Get(index, Location).ToString()));
    }

    [Fact]
    public void AnEmptySeparatorFailsWithTheSameMessage()
    {
        var expected = Outcome(() => VelaTextOperations.Split("a", "", Location));
        Assert.Contains("cannot be empty", expected, StringComparison.Ordinal);
        Assert.Equal(expected, Outcome(() => VelaTextParts.Split("a", "", Location).Count));
        Assert.Equal(expected, Outcome(() => VelaTextSequence.Split("a", "", Location).MoveNext()));
    }

    [Fact]
    public void ABuilderAddsAPart()
    {
        var builder = new StringBuilder();
        builder.AddText(Middle("one"), Location);
        builder.AddLine(Middle("two"), Location);
        Assert.Equal("onetwo\n", builder.ToString());
    }

    [Fact]
    public void ReadingPartsAllocatesNothing()
    {
        var text = string.Join('\n', Enumerable.Repeat("12;name;34", 100));
        _ = Sum(text);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var total = Sum(text);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(100 * (12 + 34 + 4), total);

        static int Sum(string text)
        {
            var total = 0;
            foreach (var line in VelaTextSequence.Lines(text))
            {
                var fields = VelaTextParts.Split(line, ";", Location);
                total += VelaTextView.TryParseInt(fields.Get(0, Location)).Value + VelaTextView.TryParseInt(fields.Get(2, Location)).Value + fields.Get(1, Location).Length;
            }

            return total;
        }
    }

    private static ReadOnlySpan<char> Middle(string text) => ("\n,a1 " + text + " 1a,\r").AsSpan(5, text.Length);

    private static IEnumerable<string> Texts(int count)
    {
        yield return string.Empty;
        foreach (var piece in Pieces)
        {
            yield return piece;
        }

        var random = new Random(20261224);
        for (var number = 0; number < count; number++)
        {
            yield return string.Concat(Enumerable.Range(0, random.Next(1, 9)).Select(_ => Pieces[random.Next(Pieces.Length)]));
        }
    }

    private static string Outcome<T>(Func<T> operation)
    {
        try
        {
            return "value " + operation();
        }
        catch (VelaRuntimeException error)
        {
            return error.GetType().Name + " " + error.Message;
        }
    }
}
