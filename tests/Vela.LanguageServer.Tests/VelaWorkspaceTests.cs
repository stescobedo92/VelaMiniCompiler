using Xunit;
using static Vela.LanguageServer.Tests.LspTestHost;

namespace Vela.LanguageServer.Tests;

public sealed class VelaWorkspaceTests
{
    private const string Uri = "file:///C:/vela/tests/cache.vela";

    [Fact]
    public void EachVersionCompilesOnceForDiagnosticsAndRequests()
    {
        var workspace = new VelaWorkspace();
        var document = workspace.OpenDocument(Uri, ValidSource, 1);

        var analysis = workspace.Analyze(document);

        Assert.NotNull(analysis?.Model);
        Assert.Same(analysis, workspace.Analyze(document));
        Assert.True(workspace.TryGetView(Uri, out var view));
        Assert.True(view.IsExact);
        Assert.Same(analysis, view.Analysis);
        Assert.Same(analysis.Compilation, workspace.CompileDocument(Uri));
    }

    [Fact]
    public async Task ConcurrentCallersShareOneCompile()
    {
        var workspace = new VelaWorkspace();
        var document = workspace.OpenDocument(Uri, ValidSource, 1);

        var analyses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => workspace.Analyze(document))));

        Assert.All(analyses, analysis => Assert.Same(analyses[0], analysis));
    }

    [Fact]
    public void UnparsedVersionsServeTheLastModelAndSupersededSnapshotsAreSkipped()
    {
        var workspace = new VelaWorkspace();
        var first = workspace.OpenDocument(Uri, ValidSource, 1);
        var parsed = workspace.Analyze(first);
        var second = workspace.ChangeDocument(Uri, ValidSource + "fn broken( {", 2)!;

        Assert.Null(workspace.Analyze(first));
        Assert.True(workspace.TryGetView(Uri, out var view));
        Assert.Same(second, view.Document);
        Assert.Same(parsed, view.Analysis);
        Assert.True(view.HasModel);
        Assert.False(view.IsExact);
        Assert.Null(workspace.Analyze(second)!.Model);

        // A reopened document starts without the previous session's model.
        workspace.CloseDocument(Uri);
        Assert.False(workspace.TryGetView(Uri, out _));
        workspace.OpenDocument(Uri, "fn main( {", 1);
        Assert.True(workspace.TryGetView(Uri, out var reopened));
        Assert.False(reopened.HasModel);
    }
}
