using Vela.Ui;

namespace Vela.Ui.Runtime.Tests;

public sealed class AdvancedGuiTests
{
    public AdvancedGuiTests() => VelaGui.Headless = true;

    [Fact]
    public void PanelsAndTabs_ComposeControlsAndReportSelection()
    {
        var form = VelaGuiComponents.CreateForm("Workspace", 720, 480);
        var tabs = VelaGuiComponents.AddTabs(form, 0, 0, 680, 400);
        var general = VelaGuiComponents.AddPanel(form, "column", 8, 0, 0, 640, 320);
        var advanced = VelaGuiComponents.AddGroupBox(form, "Advanced", 0, 0, 640, 320);
        var label = VelaGuiComponents.AddLabel(form, "Name", 0, 0);
        var selected = -1;
        VelaGuiComponents.OnTabChanged(tabs, index => selected = index);

        VelaGuiComponents.PanelAdd(general, label);
        VelaGuiComponents.TabsAdd(tabs, "General", general);
        VelaGuiComponents.TabsAdd(tabs, "Advanced", advanced);

        Assert.Equal(0, VelaGuiComponents.TabsSelected(tabs));
        Assert.True(VelaGuiComponents.TabsSelect(tabs, 1));
        Assert.Equal(1, selected);
        Assert.False(VelaGuiComponents.TabsSelect(tabs, 99));
        Assert.Throws<InvalidOperationException>(() => VelaGuiComponents.PanelAdd(general, general));
    }

    [Fact]
    public void Tree_SupportsPathsSelectionExpansionAndRemoval()
    {
        var form = VelaGuiComponents.CreateForm("Explorer", 640, 420);
        var tree = VelaGuiComponents.AddTree(form, 0, 0, 260, 360);
        string? selected = null;
        VelaGuiComponents.OnTreeSelected(tree, path => selected = path);
        VelaGuiComponents.TreeAdd(tree, "src/main.vela");
        VelaGuiComponents.TreeAdd(tree, "src/lib.vela");
        VelaGuiComponents.TreeAdd(tree, "docs/index.md");

        Assert.True(VelaGuiComponents.TreeExpand(tree, "src"));
        Assert.True(VelaGuiComponents.TreeSelect(tree, "src/lib.vela"));
        Assert.Equal("src/lib.vela", selected);
        Assert.Equal("src/lib.vela", VelaGuiComponents.TreeSelected(tree));
        Assert.True(VelaGuiComponents.TreeRemove(tree, "src/lib.vela"));
        Assert.Equal(string.Empty, VelaGuiComponents.TreeSelected(tree));
        Assert.False(VelaGuiComponents.TreeSelect(tree, "src/lib.vela"));
        VelaGuiComponents.TreeClear(tree);
        Assert.False(VelaGuiComponents.TreeExpand(tree, "src"));
    }

    [Fact]
    public void TimerClipboardConfirmAndInvoke_WorkHeadless()
    {
        var form = VelaGuiComponents.CreateForm("Utilities", 520, 320);
        var timer = VelaGuiComponents.AddTimer(form, 250);
        var ticks = 0;
        VelaGuiComponents.OnTimerTick(timer, () => ticks++);
        VelaGuiComponents.TimerStart(timer);
        Assert.True(VelaGuiComponents.TimerIsRunning(timer));
        timer.ScriptTimerTick();
        Assert.Equal(1, ticks);
        VelaGuiComponents.TimerSetInterval(timer, 100);
        VelaGuiComponents.TimerStop(timer);
        Assert.False(VelaGuiComponents.TimerIsRunning(timer));

        VelaGuiComponents.ClipboardSet(form, "copied from Vela");
        Assert.Equal("copied from Vela", VelaGuiComponents.ClipboardGet(form));
        Assert.False(VelaGuiComponents.Confirm(form, "Delete?", "This cannot be undone."));
        var invoked = false;
        VelaGuiComponents.Invoke(form, () => invoked = true);
        Assert.True(invoked);
    }

    [Fact]
    public void StylingAndDockOperations_AcceptHeadlessControls()
    {
        var form = VelaGuiComponents.CreateForm("Styled", 520, 320);
        var dock = VelaGuiComponents.AddPanel(form, "dock", 0, 0, 0, 480, 260);
        var header = VelaGuiComponents.AddLabel(form, "Header", 0, 0);
        VelaGuiComponents.SetDock(header, "top");
        VelaGuiComponents.PanelAdd(dock, header);
        VelaGuiComponents.SetToolTip(header, "Workspace title");
        VelaGuiComponents.SetBounds(header, 0, 0, 480, 32);
        VelaGuiComponents.SetMargin(header, 8, 4, 8, 4);
        VelaGuiComponents.SetFontSize(header, 18);
        VelaGuiComponents.SetForeground(header, "#1D4ED8");
        VelaGuiComponents.SetBackground(dock, "#EFF6FF");
        VelaGuiComponents.Focus(header);
        Assert.Equal("Header", VelaGuiComponents.GetText(header));
    }
}
