using System.Text;
using Xunit;
using static Vela.LanguageServer.Tests.LspTestHost;

namespace Vela.LanguageServer.Tests;

public sealed class LspMessageReaderTests
{
    [Fact]
    public async Task ReadsSmallAndLargeFramesDeliveredOneByteAtATime()
    {
        var large = new string('x', LspMessageReader.ReadBufferSize * 2);
        using var reader = new LspMessageReader(new TrickleStream([.. Frame("{}"), .. Frame(large)]));

        Assert.Equal("{}", await ReadBodyAsync(reader));
        Assert.Equal(large, await ReadBodyAsync(reader));
        Assert.Equal(LspFrameKind.EndOfStream, (await reader.ReadAsync(CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task SkipsHeaderLinesLongerThanTheBuffer()
    {
        var junk = new string('a', LspMessageReader.ReadBufferSize * 2);
        using var reader = new LspMessageReader(new MemoryStream(Raw($"X-Junk: {junk}\r\nContent-Length: 2\r\n\r\n{{}}")));

        Assert.Equal("{}", await ReadBodyAsync(reader));
    }

    [Fact]
    public async Task IgnoresBlankLinesBetweenFrames()
    {
        using var reader = new LspMessageReader(new MemoryStream([.. Raw("\r\n\r\n"), .. Frame("[1]"), .. Raw("\r\n"), .. Frame("[2]")]));

        Assert.Equal("[1]", await ReadBodyAsync(reader));
        Assert.Equal("[2]", await ReadBodyAsync(reader));
    }

    [Fact]
    public async Task OversizedFrameIsSkippedUpToTheNextFrame()
    {
        using var reader = new LspMessageReader(
            new MemoryStream([.. Raw("Content-Length: 40\r\n\r\n"), .. Raw(new string('z', 40)), .. Frame("{}")]),
            maxContentLength: 16);

        var skipped = await reader.ReadAsync(CancellationToken.None);
        Assert.Equal(LspFrameKind.ContentTooLarge, skipped.Kind);
        Assert.Equal(40, skipped.ContentLength);
        Assert.Equal("{}", await ReadBodyAsync(reader));
    }

    [Theory]
    [InlineData("Content-Length: 10\r\n\r\n{}")]
    [InlineData("Content-Length: 10\r\n")]
    [InlineData("Content-Len")]
    public async Task TruncatedInputEndsTheStream(string input)
    {
        using var reader = new LspMessageReader(new MemoryStream(Raw(input)));

        Assert.Equal(LspFrameKind.EndOfStream, (await reader.ReadAsync(CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task PrefixedHeaderNameIsNotMistakenForContentLength()
    {
        using var reader = new LspMessageReader(new MemoryStream(Raw("X-Content-Length: 2\r\n\r\n{}")));

        Assert.Equal(LspFrameKind.InvalidContentLength, (await reader.ReadAsync(CancellationToken.None)).Kind);
    }

    private static async Task<string> ReadBodyAsync(LspMessageReader reader)
    {
        var frame = await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(LspFrameKind.Message, frame.Kind);
        return Encoding.UTF8.GetString(frame.Body.Span);
    }
}
