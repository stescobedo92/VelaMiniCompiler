using Vela.Runtime.Interop;

namespace Vela.Runtime.Tests;

public sealed class VelaTaskHandleTableTests
{
    [Fact]
    public async Task ReleasingIncompleteTaskRequestsCancellation()
    {
        using var tasks = new VelaTaskHandleTable(ownerId: 7);
        var started = new ManualResetEventSlim(false);
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = tasks.Create(async token =>
        {
            started.Set();
            using var registration = token.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), observed);
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        });

        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(tasks.Release(handle).IsSuccess);
        await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
    }

    [Fact]
    public async Task ReleasingStaleHandleDoesNotCancelTaskThatReusedTheSlot()
    {
        using var tasks = new VelaTaskHandleTable(ownerId: 7);
        var first = tasks.Create(static _ => Task.CompletedTask);
        Assert.True(tasks.Release(first).IsSuccess);

        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = tasks.Create(async token =>
        {
            using var registration = token.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), cancelled);
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(true);

        Assert.Equal(first.Slot, second.Slot);
        Assert.Equal(VelaAbiStatus.StaleHandle, tasks.Release(first).Status);
        Assert.False(cancelled.Task.IsCompleted);

        Assert.True(tasks.Release(second).IsSuccess);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
    }
}
