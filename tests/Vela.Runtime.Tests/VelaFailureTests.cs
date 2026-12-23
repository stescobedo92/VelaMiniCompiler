using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class VelaFailureTests
{
    [Fact]
    public void AnAssertionIsARuntimeFailureThatAProgramCanCatch()
    {
        var failure = Assert.ThrowsAny<VelaRuntimeException>(static () => Contract.Fail("boom", "app.vela:4:9"));

        Assert.IsType<VelaAssertionException>(failure);
        Assert.Equal("app.vela:4:9", failure.SourceLocation);
        Assert.Equal("boom (app.vela:4:9)", failure.Message);
    }

    [Fact]
    public void ADatabaseFailureTellsItsKindAndTheCodeOfTheEngine()
    {
        var cause = new InvalidOperationException("engine");
        var failure = new VelaDatabaseException("The name is taken.", VelaDatabaseException.Unique, "2067", "app.vela:4:9", cause);

        Assert.Equal("unique", failure.Kind);
        Assert.Equal("2067", failure.Code);
        Assert.Equal("The name is taken. (app.vela:4:9)", failure.Message);
        Assert.Same(cause, failure.InnerException);
    }

    [Fact]
    public void ReportWritesOneLineAndReturnsOne()
    {
        var (exitCode, text) = Report(new VelaIoException("first\r\nsecond", "app.vela:4:9"), backtrace: false);

        Assert.Equal(1, exitCode);
        Assert.Equal("error: first second (app.vela:4:9)" + Environment.NewLine, text);
    }

    [Fact]
    public void ReportAddsTheStackTraceOnRequest()
    {
        var (_, text) = Report(Catch(static () => Contract.Fail("boom", "app.vela:4:9")), backtrace: true);

        Assert.StartsWith("error: boom (app.vela:4:9)" + Environment.NewLine, text, StringComparison.Ordinal);
        Assert.Contains("   at ", text, StringComparison.Ordinal);
        Assert.Contains(nameof(VelaAssertionException), text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportNamesTheTypeOfAFailureThatVelaDoesNotKnow()
    {
        var (_, text) = Report(new AggregateException(new InvalidOperationException("odd")), backtrace: false);

        Assert.Equal("error: InvalidOperationException: odd" + Environment.NewLine, text);
    }

    [Fact]
    public void ReportShowsTheFirstFailureWhenTheCleanupFailsToo()
    {
        var failure = new VelaCleanupException(new VelaIoException("no file", "app.vela:4:9"), [new VelaIoException("no close", "app.vela:3:5")]);

        Assert.Equal(
            "error: no file (app.vela:4:9) The cleanup failed too: no close (app.vela:3:5)" + Environment.NewLine,
            Report(failure, backtrace: false).Text);
    }

    [Fact]
    public void SeveralFailedCleanupsAreARuntimeFailure()
    {
        var scope = new VelaDeferScope();
        scope.Push(static () => throw new VelaIoException("second", "app.vela:2:5"));
        scope.Push(static () => throw new VelaIoException("first", "app.vela:3:5"));

        var failure = Assert.Throws<VelaCleanupException>(() => scope.Run(null));

        Assert.Equal("first (app.vela:3:5)", failure.PrimaryException.Message);
        Assert.Equal("second (app.vela:2:5)", Assert.Single(failure.CleanupExceptions).Message);
    }

    private static (int ExitCode, string Text) Report(Exception failure, bool backtrace)
    {
        using var output = new StringWriter();
        return (VelaFailure.Report(failure, output, backtrace), output.ToString());
    }

    private static Exception Catch(Action action)
    {
        try
        {
            action();
        }
        catch (Exception failure)
        {
            return failure;
        }

        throw new InvalidOperationException("The action did not fail.");
    }
}
