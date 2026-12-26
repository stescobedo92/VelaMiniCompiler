using Vela.Runtime;
using Xunit;

namespace Vela.App.Runtime.Tests;

public sealed class ViewPerformanceTests
{
    [Fact]
    public void VisibleRowsAndDeferredContentOnlyBuildOnDemand()
    {
        var rows = new List<int>();
        var list = VelaView.VirtualList(int.MaxValue, int.MaxValue - 2, 100, index =>
        {
            rows.Add(index);
            return VelaView.Empty();
        });
        Assert.Equal([int.MaxValue - 2, int.MaxValue - 1], rows);
        Assert.Equal(2, list.Children!.Count);
        Assert.Equal(ViewKind.Empty, VelaView.Lazy(false, () => throw new InvalidOperationException()).Kind);
    }

    [Fact]
    public void BatchesRenderOnceAndMemoizationIsPerSession()
    {
        var renders = 0;
        var calls = 0;
        View Draw(int state)
        {
            renders++;
            return VelaView.Memo("rows", state, () =>
            {
                calls++;
                return VelaView.Column(new VelaVector<View>([VelaView.Text($"count={state}")]));
            }, "site");
        }

        static int Update(int state, int action, AppScope<int> ctx)
        {
            if (action == -1)
            {
                ctx.Batch(new VelaVector<int>([1, 2, 3]));
                return state;
            }

            return state + action;
        }

        var session = new AppSession<int, int>(0, Update, Draw, default);
        session.Dispatch(0);
        Assert.True(session.Tree.Patch.IsEmpty);
        Assert.Equal(1, calls);
        session.Dispatch(-1);
        Assert.Equal("count=6", session.Describe());
        Assert.Equal(3, renders);
        Assert.Equal(2, calls);
        _ = new AppSession<int, int>(6, Update, Draw, default);
        Assert.Equal(3, calls);
    }
}
