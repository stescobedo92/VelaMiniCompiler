using Vela.Core.Syntax;
using Xunit;

namespace Vela.Core.Tests;

public sealed class DeepSyntaxTests
{
    [Fact]
    public void AWalkInsideAnotherOneStaysOnItsThread()
    {
        var (outer, inner) = DeepSyntax.RunOnOwnThread(static () =>
            (Environment.CurrentManagedThreadId, DeepSyntax.RunOnOwnThread(static () => Environment.CurrentManagedThreadId)));

        Assert.NotEqual(Environment.CurrentManagedThreadId, outer);
        Assert.Equal(outer, inner);
    }

    [Fact]
    public void TheCallerReceivesTheErrorOfAWalk()
    {
        var error = Assert.Throws<InvalidOperationException>(static () => DeepSyntax.RunOnOwnThread(FailingWalk));
        Assert.Equal("walk", error.Message);
        Assert.Contains(nameof(FailingWalk), error.StackTrace, StringComparison.Ordinal);
    }

    private static int FailingWalk() => throw new InvalidOperationException("walk");
}
