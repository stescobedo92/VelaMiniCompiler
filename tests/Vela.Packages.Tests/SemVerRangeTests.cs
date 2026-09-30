using Vela.Packages;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class SemVerRangeTests
{
    [Theory]
    [InlineData("1.2.0", ">1.1.0", true)]
    [InlineData("1.1.0", ">1.1.0", false)]
    [InlineData("1.1.0", ">=1.1.0", true)]
    [InlineData("1.0.0", "<1.1.0", true)]
    [InlineData("1.1.0", "<1.1.0", false)]
    [InlineData("1.1.0", "<=1.1.0", true)]
    [InlineData("1.2.0", "1.2.0 - 1.3.0", true)]
    [InlineData("1.4.0", "1.2.0 - 1.3.0", false)]
    [InlineData("1.5.0", ">=1.0.0 <2.0.0", true)]
    [InlineData("2.0.0", ">=1.0.0 <2.0.0", false)]
    [InlineData("1.5.0", ">=1.0.0 <2.0.0 || >=3.0.0 <4.0.0", true)]
    [InlineData("2.5.0", ">=1.0.0 <2.0.0 || >=3.0.0 <4.0.0", false)]
    [InlineData("3.1.0", ">=1.0.0 <2.0.0 || >=3.0.0 <4.0.0", true)]
    public void Satisfies_AdvancedRanges(string version, string range, bool expected)
    {
        Assert.Equal(expected, SemVer.Satisfies(SemVer.Parse(version), range));
    }

    [Theory]
    [InlineData("1.2.3", "^1.2.3", true)]
    [InlineData("1.9.9", "^1.2.3", true)]
    [InlineData("1.2.2", "^1.2.3", false)]
    [InlineData("2.0.0", "^1.2.3", false)]
    [InlineData("0.2.3", "^0.2.3", true)]
    [InlineData("0.2.9", "^0.2.3", true)]
    [InlineData("0.2.2", "^0.2.3", false)]
    [InlineData("0.3.0", "^0.2.3", false)]
    [InlineData("0.9.0", "^0.2.3", false)]
    [InlineData("1.0.0", "^0.2.3", false)]
    [InlineData("0.0.3", "^0.0.3", true)]
    [InlineData("0.0.4", "^0.0.3", false)]
    [InlineData("0.1.0", "^0.0.3", false)]
    [InlineData("0.0.2", "^0.0.3", false)]
    [InlineData("0.0.0", "^0.0.0", true)]
    [InlineData("0.0.1", "^0.0.0", false)]
    [InlineData("2147483647.5.0", "^2147483647.0.0", true)]
    [InlineData("0.2.5", "^0.2.3 || ^1.0.0", true)]
    [InlineData("0.5.0", "^0.2.3 || ^1.0.0", false)]
    [InlineData("1.4.0", "^0.2.3 || ^1.0.0", true)]
    public void Satisfies_CaretFixesLeftMostNonZeroComponent(string version, string range, bool expected)
    {
        Assert.Equal(expected, SemVer.Satisfies(SemVer.Parse(version), range));
    }

    [Theory]
    [InlineData("1.2.3", "~1.2.3", true)]
    [InlineData("1.2.9", "~1.2.3", true)]
    [InlineData("1.2.2", "~1.2.3", false)]
    [InlineData("1.3.0", "~1.2.3", false)]
    [InlineData("0.2.3", "~0.2.3", true)]
    [InlineData("0.2.9", "~0.2.3", true)]
    [InlineData("0.3.0", "~0.2.3", false)]
    [InlineData("1.2.0", "~0.2.3", false)]
    public void Satisfies_TildeAllowsPatchUpdatesOnly(string version, string range, bool expected)
    {
        Assert.Equal(expected, SemVer.Satisfies(SemVer.Parse(version), range));
    }

    [Theory]
    [InlineData("^")]
    [InlineData("^1.2")]
    [InlineData(">=01.0.0")]
    [InlineData("1.0.0 - x")]
    public void Satisfies_RejectsMalformedRanges(string range)
    {
        Assert.Throws<FormatException>(() => SemVer.Satisfies(SemVer.Parse("1.0.0"), range));
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("1.2.3\n")]
    [InlineData(" 1.2.3")]
    [InlineData("a.b.c")]
    public void TryParse_RejectsMalformedVersions(string text)
    {
        Assert.False(SemVer.TryParse(text, out _));
    }

    [Fact]
    public void Satisfies_PreservesExistingRangeForms()
    {
        Assert.True(SemVer.Satisfies(SemVer.Parse("1.2.5"), "^1.2.0"));
        Assert.True(SemVer.Satisfies(SemVer.Parse("1.2.3"), "~1.2.3"));
        Assert.True(SemVer.Satisfies(SemVer.Parse("9.9.9"), "*"));
        Assert.True(SemVer.Satisfies(SemVer.Parse("9.9.9"), "latest"));
        Assert.True(SemVer.Satisfies(SemVer.Parse("1.2.3"), "1.2.3"));
    }

    [Theory]
    [InlineData("99999999999.0.0")]
    [InlineData("1.99999999999.0")]
    [InlineData("1.0.99999999999")]
    [InlineData("2147483648.0.0")]
    public void TryParse_RejectsComponentsThatOverflowInt32(string text)
    {
        Assert.False(SemVer.TryParse(text, out var version));
        Assert.Null(version);
        Assert.Throws<FormatException>(() => SemVer.Parse(text));
    }

    [Fact]
    public void Parse_AcceptsInt32MaxComponent()
    {
        Assert.Equal(int.MaxValue, SemVer.Parse("2147483647.0.0").Major);
    }
}
