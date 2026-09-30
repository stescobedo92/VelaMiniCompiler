using Xunit;

namespace Vela.LanguageServer.Tests;

public sealed class PendingDiagnosticsTests
{
    private const string First = "file:///first.vela";
    private const string Second = "file:///second.vela";

    [Fact]
    public void EnqueueKeepsOnlyTheNewestSnapshotPerUri()
    {
        var pending = new PendingDiagnostics();
        var newest = new DocumentState(First, "c", 3);
        pending.Enqueue(new DocumentState(First, "a", 1));
        pending.Enqueue(new DocumentState(Second, "b", 1));
        pending.Enqueue(new DocumentState(First, "b", 2));
        pending.Enqueue(newest);

        Assert.True(pending.TryDequeue(out var first));
        Assert.Same(newest, first);
        Assert.True(pending.TryDequeue(out var second));
        Assert.Equal(Second, second.Uri);
        Assert.False(pending.TryDequeue(out _));
    }

    [Fact]
    public void EnqueueSignalsOnlyAnIdleConsumer()
    {
        var pending = new PendingDiagnostics();

        Assert.True(pending.Enqueue(new DocumentState(First, "a", 1)));
        Assert.False(pending.Enqueue(new DocumentState(First, "b", 2)));
        Assert.False(pending.Enqueue(new DocumentState(Second, "a", 1)));

        while (pending.TryDequeue(out _))
        {
        }

        Assert.True(pending.Enqueue(new DocumentState(First, "c", 3)));
    }

    [Fact]
    public void RemovedDocumentIsNotDequeuedAndCanBeQueuedAgain()
    {
        var pending = new PendingDiagnostics();
        pending.Enqueue(new DocumentState(First, "a", 1));
        pending.Remove(First);

        Assert.False(pending.Contains(First));
        Assert.False(pending.TryDequeue(out _));

        var reopened = new DocumentState(First, "b", 2);
        pending.Enqueue(reopened);
        Assert.True(pending.TryDequeue(out var document));
        Assert.Same(reopened, document);
        Assert.False(pending.TryDequeue(out _));
    }

    [Fact]
    public void CompleteSignalsAnIdleConsumerOnce()
    {
        var pending = new PendingDiagnostics();

        Assert.True(pending.Complete());
        Assert.True(pending.IsCompleted);
        Assert.False(pending.Complete());
    }
}
