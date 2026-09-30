using System.Text;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class TufCanonicalJsonTests
{
    [Fact]
    public void EncodeSignedPortion_WritesNonAsciiAsRawUtf8()
    {
        var canonical = Encode("""{"signed":{"name":"aįb","emoji":"😀"}}""");

        byte[] expected =
        [
            .. "{\"emoji\":\""u8, 0xF0, 0x9F, 0x98, 0x80,
            .. "\",\"name\":\"a"u8, 0xC4, 0xAF, .. "b\"}"u8
        ];
        Assert.Equal(expected, canonical);
        Assert.Equal(
            "{\"emoji\":\"\U0001F600\",\"name\":\"aįb\"}",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(canonical));
    }

    [Fact]
    public void EncodeSignedPortion_DistinguishesNonAsciiFromTruncatedAscii()
    {
        Assert.NotEqual(
            Encode("""{"signed":{"name":"aįb"}}"""),
            Encode("""{"signed":{"name":"a/b"}}"""));
    }

    [Fact]
    public void EncodeSignedPortion_EscapesOnlyQuoteAndBackslash()
    {
        var canonical = Encode("""{"signed":{"s":"q\"b\\n\nt\u0001"}}""");

        Assert.Equal("{\"s\":\"q\\\"b\\\\n\nt\u0001\"}"u8.ToArray(), canonical);
    }

    [Theory]
    [InlineData("""{"signed":{"s":"a\ud800b"}}""")]
    [InlineData("""{"signed":{"a\udc00b":"s"}}""")]
    public void EncodeSignedPortion_RejectsLoneSurrogates(string json)
    {
        Assert.Throws<TufVerificationException>(() => Encode(json));
    }

    private static byte[] Encode(string json) => TufCanonicalJson.EncodeSignedPortion(Encoding.UTF8.GetBytes(json));
}
