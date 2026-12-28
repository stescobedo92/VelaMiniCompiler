using System.Diagnostics;
using Xunit;

namespace Vela.Packages.Tests;

/// <summary>Several ranges at the same time, and the syntax that a dependency may use.</summary>
public sealed class VersionRangesTests
{
    [Theory]
    [InlineData("1.2.4", true, "^1.0.0", "~1.2.0")]
    [InlineData("1.5.0", false, "^1.0.0", "~1.2.0")]
    [InlineData("1.5.0-rc.2", false, "^1.0.0", ">=1.5.0-rc.1")]
    [InlineData("1.5.0-rc.2", false, ">=1.5.0-rc.1", "*")]
    [InlineData("1.5.0-rc.2", true, ">=1.5.0-rc.1", "1.5.0-rc.2")]
    [InlineData("2.1.0", true, "1.2.0 || ^2.0.0", "^1.0.0 || ^2.1.0")]
    [InlineData("2.0.0", false, "1.2.0 || ^2.0.0", "^1.0.0 || ^2.1.0")]
    [InlineData("1.4.0", true, "1.0.0 - 1.4.0", ">=1.2.0")]
    public void EachRangeCountsOnItsOwn(string version, bool expected, params string[] ranges)
    {
        Assert.Equal(expected, new VelaVersionRanges(ranges).Accept(SemVer.Parse(version)));
        Assert.Equal(expected, new VelaVersionRanges(ranges.Reverse()).Accept(SemVer.Parse(version)));
    }

    [Fact]
    public void RepeatedRangesCountOnce()
    {
        var ranges = new VelaVersionRanges("^1.0.0", "~1.2.0", "^1.0.0");

        Assert.Equal("'^1.0.0' and '~1.2.0'", ranges.ToString());
        Assert.Equal(new VelaVersionRanges("^1.0.0", "~1.2.0"), ranges);
        Assert.Equal(new VelaVersionRanges("^1.0.0", "~1.2.0").GetHashCode(), ranges.GetHashCode());
        Assert.NotEqual(new VelaVersionRanges("^1.0.0"), ranges);
        Assert.Throws<ArgumentException>(() => new VelaVersionRanges("^1.0.0", " "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VelaVersionRanges([]));
    }

    [Theory]
    [InlineData("^1.0.0", true)]
    [InlineData(" >=1.0.0  <2.0.0 || latest ", true)]
    [InlineData("1.0.0 - 1.4.0 || *", true)]
    [InlineData("1.0.0-beta.1", true)]
    [InlineData("^1.0.0 || nonsense", false)]
    [InlineData("* nonsense", false)]
    [InlineData("^9.0.0 nonsense", false)]
    [InlineData("1.0.0 - ", false)]
    [InlineData("1.0.0 - ^2.0.0", false)]
    [InlineData("^", false)]
    [InlineData(" ", false)]
    [InlineData("^1.0.0\\n", false)]
    [InlineData("^1.0.0\\u001b[2J", false)]
    public void ADependencyNeedsAWholeRangeThatCanBeRead(string range, bool expected) =>
        Assert.Equal(expected, VelaPackageDependencySpec.TryParse($"\"{range}\"", out _));

    [Theory]
    [InlineData("1.1.0", "1.1.0", true)]
    [InlineData("1.1.0", "2.0.0 ||  1.1.0", true)]
    [InlineData("1.1.0", "^1.1.0", false)]
    [InlineData("1.1.0", "=1.1.0", false)]
    [InlineData("1.1.0", ">=1.1.0 <=1.1.0", false)]
    [InlineData("1.1.0-rc.1", "1.1.0", false)]
    public void OnlyAnExactVersionNamesIt(string version, string range, bool expected)
    {
        Assert.Equal(expected, new VelaVersionRanges("*", range).NameExactly(SemVer.Parse(version)));
        Assert.Equal(expected, SemVer.NamesExactly(SemVer.Parse(version), range));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ARestoreExplainsARangeThatCannotBeRead(string range)
    {
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.GetTempPath()), TestRegistry.Options(Path.GetTempPath()));

        var failure = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.demo", range, "https://registry.example/"));

        Assert.Contains($"'{range}' is not a range of versions", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARangeHasALimitedLength()
    {
        Assert.True(VelaPackageDependencySpec.TryParse($"\"{string.Join(" || ", Enumerable.Repeat("^1.0.0", 25))}\"", out _));

        var huge = string.Join("||", Enumerable.Range(0, 200_000).Select(static number => $"^{number}.0.0"));
        var clock = Stopwatch.StartNew();
        Assert.False(VelaPackageDependencySpec.TryParse($"\"{huge}\"", out _));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }
}
