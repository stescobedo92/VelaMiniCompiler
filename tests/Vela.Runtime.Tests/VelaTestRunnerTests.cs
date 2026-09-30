using Vela.Runtime;
using Xunit;

namespace Vela.Runtime.Tests;

public sealed class VelaTestRunnerTests
{
    private static readonly VelaTestCase[] Cases =
    [
        new("adds_numbers", "math.vela:3:4", static () => { }),
        new("rejects_negative", "math.vela:8:4", static () => Contract.Fail("value must be positive", "math.vela:9:5")),
        new("parses_text", "math.vela:12:4", static () => throw new FormatException("bad digit")),
    ];

    [Fact]
    public void RunsEveryTestAndReportsFailuresWithTheirLocation()
    {
        using var output = new StringWriter();

        var exitCode = VelaTestRunner.Run([], Cases, output);

        var text = output.ToString();
        Assert.Equal(1, exitCode);
        Assert.Contains("running 3 tests", text, StringComparison.Ordinal);
        Assert.Contains("test adds_numbers ... ok (", text, StringComparison.Ordinal);
        Assert.Contains("test rejects_negative ... FAILED (", text, StringComparison.Ordinal);
        Assert.Contains("  rejects_negative (math.vela:8:4)", text, StringComparison.Ordinal);
        Assert.Contains("    value must be positive (at math.vela:9:5)", text, StringComparison.Ordinal);
        Assert.Contains("    FormatException: bad digit", text, StringComparison.Ordinal);
        Assert.Contains("test result: FAILED. 1 passed; 2 failed; 0 filtered out; finished in ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FilterSelectsTestsByNameIgnoringCase()
    {
        using var output = new StringWriter();

        var exitCode = VelaTestRunner.Run(["--filter", "ADDS"], Cases, output);

        var text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("running 1 test", text, StringComparison.Ordinal);
        Assert.DoesNotContain("rejects_negative", text, StringComparison.Ordinal);
        Assert.Contains("test result: ok. 1 passed; 0 failed; 2 filtered out;", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AggregateExceptionsAreUnwrapped()
    {
        using var output = new StringWriter();
        VelaTestCase[] cases = [new("waits", "a.vela:1:1", static () => throw new AggregateException(new InvalidOperationException("inner")))];

        Assert.Equal(1, VelaTestRunner.Run([], cases, output));
        Assert.Contains("InvalidOperationException: inner", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FailCarriesTheSourceLocation()
    {
        var exception = Assert.Throws<VelaContractException>(static () => Contract.Fail("boom", "app.vela:4:9"));

        Assert.Equal("app.vela:4:9", exception.Location);
        Assert.Equal("boom (at app.vela:4:9)", exception.Message);
    }
}
