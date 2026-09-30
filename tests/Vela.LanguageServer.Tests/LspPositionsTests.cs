using Vela.Core.Source;
using Xunit;

namespace Vela.LanguageServer.Tests;

public sealed class LspPositionsTests
{
    // 'é' is one UTF-16 unit (two UTF-8 bytes); '😀' is a surrogate pair (two UTF-16 units, four UTF-8 bytes).
    private const string MixedLine = "let s = \"é😀\"; target";

    [Fact]
    public void CharactersCountUtf16CodeUnitsNotBytesOrCodePoints()
    {
        var source = new SourceText("fn main() {\n" + MixedLine + "\n}\n");
        var offset = source.Text.IndexOf("target", StringComparison.Ordinal);

        // UTF-8 bytes would give 18 and code points 14; LSP's default UTF-16 encoding gives 15.
        Assert.Equal(new LspPosition(1, 15), LspPositions.ToPosition(source, offset));
        Assert.Equal(offset, LspPositions.ToOffset(source, 1, 15));
    }

    [Fact]
    public void EveryOffsetRoundTripsOnMixedLinesAndLineEndings()
    {
        var source = new SourceText("a😀b\r\n" + MixedLine + "\nx\ré\n");

        for (var offset = 0; offset <= source.Length; offset++)
        {
            if (offset > 0 && source.Text[offset - 1] == '\r' && offset < source.Length && source.Text[offset] == '\n')
            {
                continue;
            }

            var position = LspPositions.ToPosition(source, offset);
            Assert.Equal(offset, LspPositions.ToOffset(source, position.Line, position.Character));
        }
    }

    [Fact]
    public void PositionsAfterTheLineEndClampToTheLineEnd()
    {
        var source = new SourceText("ab\r\ncd\n");

        Assert.Equal(2, LspPositions.ToOffset(source, 0, 99));
        Assert.Equal(6, LspPositions.ToOffset(source, 1, 2));
        Assert.Equal(source.Length, LspPositions.ToOffset(source, 5, 0));
        Assert.Equal(new LspPosition(0, 2), LspPositions.ToPosition(source, 3));
        Assert.Equal(new LspPosition(2, 0), LspPositions.ToPosition(source, source.Length));
    }

    [Fact]
    public void TextDeltaMapsAroundASingleEdit()
    {
        const string before = "let a = 1;\nlet b = a;\n";
        const string after = "let a = 1;\nlet zz = origin.\nlet b = a;\n";
        var delta = TextDelta.Between(before, after);
        var editStart = "let a = 1;\nlet ".Length;

        Assert.False(delta.IsIdentity);
        Assert.Equal(4, delta.ToOld(4));
        Assert.Equal(-1, delta.ToOld(editStart + 3));
        Assert.Equal(editStart, delta.ToOldClamped(editStart + 3));

        var oldUse = before.LastIndexOf('a');
        Assert.True(delta.TryToNew(new TextSpan(oldUse, 1), out var newUse));
        Assert.Equal(after.LastIndexOf('a'), newUse.Start);
        Assert.Equal(oldUse, delta.ToOld(newUse.Start));

        // "b" touches the insertion but is still a whole word afterwards.
        Assert.True(delta.TryToNew(new TextSpan(before.IndexOf('b', StringComparison.Ordinal), 1), out var newB));
        Assert.Equal(after.IndexOf("b = a", StringComparison.Ordinal), newB.Start);
        Assert.True(TextDelta.Between(before, before).IsIdentity);
    }

    [Theory]
    [InlineData("origin;", "originX;", 0)]
    [InlineData("x = origin;", "x = zorigin;", 4)]
    public void TextDeltaRejectsSpansWhoseWordTheEditChanged(string before, string after, int start)
    {
        var delta = TextDelta.Between(before, after);

        Assert.False(delta.TryToNew(new TextSpan(start, "origin".Length), out _));
    }
}
