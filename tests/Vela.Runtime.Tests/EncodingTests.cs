using System.Text;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>Base64, the text of a URL and the text of HTML.</summary>
public sealed class EncodingTests
{
    private const string Line = "core.vela:3:5";

    [Theory]
    // RFC 4648, section 10.
    [InlineData("", "", "")]
    [InlineData("f", "Zg==", "Zg")]
    [InlineData("fo", "Zm8=", "Zm8")]
    [InlineData("foo", "Zm9v", "Zm9v")]
    [InlineData("foob", "Zm9vYg==", "Zm9vYg")]
    [InlineData("fooba", "Zm9vYmE=", "Zm9vYmE")]
    [InlineData("foobar", "Zm9vYmFy", "Zm9vYmFy")]
    [InlineData("ûï¾ÿ", "w7vDr8K+w78=", "w7vDr8K-w78")]
    public void Base64HasTwoForms(string text, string standard, string url)
    {
        var bytes = Encoding.UTF8.GetBytes(text);

        Assert.Equal(url, VelaBytes.ToBase64Url(bytes));
        Assert.Equal(bytes, VelaBytes.FromBase64(standard).Value.ToArray());
        Assert.Equal(bytes, VelaBytes.FromBase64Url(url).Value.ToArray());
        Assert.Equal(bytes, VelaBytes.FromBase64Url(standard.Replace('+', '-').Replace('/', '_')).Value.ToArray());
    }

    [Theory]
    [InlineData("Zm9v\nYg==\n", "foob")]
    [InlineData(" Zg = = ", "f")]
    public void Base64CanHaveLines(string text, string expected) =>
        Assert.Equal(expected, Encoding.UTF8.GetString(VelaBytes.FromBase64(text).Value.Span));

    [Theory]
    [InlineData("Zg")]
    [InlineData("Zg=")]
    [InlineData("Z")]
    [InlineData("=")]
    [InlineData("====")]
    [InlineData("Zm9v!A==")]
    [InlineData("w7vDr8K-w78=")]
    [InlineData("ñ")]
    public void WrongBase64IsNone(string text) => Assert.True(VelaBytes.FromBase64(text).IsNone);

    [Theory]
    [InlineData("Z")]
    [InlineData("Zm9vY")]
    [InlineData("w7vDr8K+w78")]
    [InlineData("a/b=")]
    [InlineData("ñañañ")]
    public void WrongBase64OfAUrlIsNone(string text) => Assert.True(VelaBytes.FromBase64Url(text).IsNone);

    [Fact]
    public void BytesJoin()
    {
        Assert.Equal("foobar"u8.ToArray(), VelaBytes.Concat("foo"u8.ToArray(), "bar"u8.ToArray(), Line).ToArray());
        Assert.Equal(0, VelaBytes.Concat(default, default, Line).Length);
    }

    [Theory]
    [InlineData("coffee & tea", "coffee%20%26%20tea")]
    [InlineData("a/b?c=d#e+f", "a%2Fb%3Fc%3Dd%23e%2Bf")]
    [InlineData("ñ漢😀", "%C3%B1%E6%BC%A2%F0%9F%98%80")]
    [InlineData("AZaz09-._~", "AZaz09-._~")]
    [InlineData("100%", "100%25")]
    [InlineData("", "")]
    public void TheTextOfAUrlGoesBothWays(string text, string expected)
    {
        Assert.Equal(expected, VelaEncoding.UrlEncode(text));
        Assert.Equal(text, VelaEncoding.UrlDecode(expected, Line));
    }

    [Theory]
    [InlineData("a+b", "a+b")]
    [InlineData("%c3%b1x", "ñx")]
    [InlineData("ñ%20ñ", "ñ ñ")]
    [InlineData("%2520", "%20")]
    public void OnlyThePercentSignsAreRead(string text, string expected) => Assert.Equal(expected, VelaEncoding.UrlDecode(text, Line));

    [Theory]
    [InlineData("%")]
    [InlineData("100%")]
    [InlineData("%2")]
    [InlineData("%zz")]
    [InlineData("% 41")]
    public void APercentSignAloneIsAFailureOfVela(string text) =>
        Assert.Equal($"A percent sign needs two hexadecimal digits after it. ({Line})",
            Assert.Throws<VelaFormatException>(() => VelaEncoding.UrlDecode(text, Line)).Message);

    [Theory]
    [InlineData("%FF")]
    [InlineData("%C3")]
    [InlineData("%C0%AF")]
    public void WrongBytesOfAUrlAreAFailureOfVela(string text) =>
        Assert.Equal($"Encoded bytes are not valid UTF-8 text. ({Line})",
            Assert.Throws<VelaFormatException>(() => VelaEncoding.UrlDecode(text, Line)).Message);

    [Theory]
    [InlineData("<script>alert(\"x\")</script>", "&lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt;")]
    [InlineData("' & \"", "&#x27; &amp; &quot;")]
    [InlineData("&lt;", "&amp;lt;")]
    [InlineData("Añil 漢", "Añil 漢")]
    [InlineData("", "")]
    public void HtmlShowsTheText(string text, string expected) => Assert.Equal(expected, VelaEncoding.HtmlEncode(text));
}
