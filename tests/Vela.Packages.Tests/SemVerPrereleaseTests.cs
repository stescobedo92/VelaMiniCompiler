using Vela.Packages;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class SemVerPrereleaseTests
{
    [Fact]
    public void Precedence_FollowsTheSpecificationExample()
    {
        string[] ascending =
        [
            "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0",
            "1.0.1-0", "1.0.1"
        ];
        var shuffled = ascending.Reverse().Select(SemVer.Parse).Order().Select(version => version.ToString());
        Assert.Equal(ascending, shuffled);
    }

    [Fact]
    public void NumericIdentifiers_CompareWithoutOverflow()
    {
        Assert.True(SemVer.Parse("1.0.0-99999999999999999999") < SemVer.Parse("1.0.0-100000000000000000000"));
        Assert.True(SemVer.Parse("1.0.0-9") < SemVer.Parse("1.0.0-a"));
    }

    [Theory]
    [InlineData("1.0.0-beta.1", "1.0.0-beta.1")]
    [InlineData("1.0.0-beta.1+build.5", "1.0.0-beta.1")]
    [InlineData("1.0.0+20260101", "1.0.0")]
    [InlineData("1.0.0-x-y.0", "1.0.0-x-y.0")]
    public void ToString_KeepsPrereleaseAndDropsBuildMetadata(string text, string expected) =>
        Assert.Equal(expected, SemVer.Parse(text).ToString());

    [Theory]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0-01")]
    [InlineData("1.0.0-a..b")]
    [InlineData("1.0.0-a_b")]
    [InlineData("1.0.0-a/b")]
    [InlineData("1.0.0+")]
    [InlineData("1.0.0+a+b")]
    [InlineData("1.0")]
    public void TryParse_RejectsMalformedVersions(string text) => Assert.False(SemVer.TryParse(text, out _));

    [Theory]
    [InlineData("1.0.0-beta.2", "*", false)]
    [InlineData("1.0.0-beta.2", "latest", false)]
    [InlineData("1.1.0-beta.1", "^1.0.0", false)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.2", true)]
    [InlineData("1.0.0-beta.2", "^1.0.0-beta.1", true)]
    [InlineData("1.0.0-alpha.9", "^1.0.0-beta.1", false)]
    [InlineData("1.1.0-beta.1", "^1.0.0-beta.1", false)]
    [InlineData("1.1.0", "^1.0.0-beta.1", true)]
    [InlineData("1.0.0-rc.1", ">=1.0.0-beta.1 <2.0.0", true)]
    [InlineData("1.0.0-rc.1", "1.0.0-beta.1 - 1.0.0", true)]
    public void Prerelease_NeedsARangeThatNamesOne(string version, string range, bool expected) =>
        Assert.Equal(expected, SemVer.Satisfies(SemVer.Parse(version), range));

    [Theory]
    [InlineData("1.2.0", true)]
    [InlineData("2.0.0 || 1.2.0", true)]
    [InlineData("^1.2.0", false)]
    [InlineData(">=1.2.0", false)]
    [InlineData("*", false)]
    [InlineData("1.2.1", false)]
    public void NamesExactly_IgnoresOperatorsAndWildcards(string range, bool expected)
    {
        Assert.True(SemVer.TryParseCanonical("1.2.0", out var version));
        Assert.Equal(expected, SemVer.NamesExactly(version, range));
    }
}
