using System.Text.Json;
using Vela.Backend;
using Vela.Core.Source;

namespace Vela.LanguageServer;

public sealed partial class LspServer
{
    // The diagnostic worker and the message loop share a single recent project snapshot.
    private readonly Lock _projectGate = new();
    private readonly VelaSyntaxCache _projectSyntax = new();
    private List<VelaSourceDocument> _projectInputs = [];
    private VelaCompilation? _projectCompilation;

    private VelaCompilation? LoadProject(DocumentState current, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(current.Uri, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc)
        {
            return null;
        }

        var directory = Directory.GetParent(uri.LocalPath);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "vela.toml")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            return null;
        }

        var manifest = VelaPackageResolver.LoadManifest(directory.FullName);
        var files = VelaProjectSources.ReadPackage(manifest, includeTests: true);
        if (files.Count < 2)
        {
            return null;
        }

        var inputs = new List<VelaSourceDocument>(files.Count);
        var buffers = _workspace.SnapshotFiles();
        foreach (var file in files)
        {
            cancellation.ThrowIfCancellationRequested();
            var path = file.Source.FilePath;
            var buffer = buffers.GetValueOrDefault(path);
            inputs.Add(buffer is null ? file : new VelaSourceDocument(new SourceText(buffer.Text, path)));
        }

        lock (_projectGate)
        {
            return CompileSnapshot(inputs, manifest.NuGet);
        }
    }

    private VelaCompilation CompileSnapshot(List<VelaSourceDocument> inputs, IReadOnlyList<VelaNuGetReference> managed)
    {
        if (_projectCompilation is not null && _projectCompilation.NuGet.SequenceEqual(managed) && _projectInputs.Count == inputs.Count && _projectInputs.Zip(inputs).All(
                pair => pair.First.Source.FilePath == pair.Second.Source.FilePath &&
                        pair.First.Source.Text == pair.Second.Source.Text))
        {
            return _projectCompilation;
        }

        var result = VelaCompiler.Compile(inputs, options: new VelaCompileOptions(CollectSemanticModel: true)
        {
            NuGet = managed,
            SyntaxCache = _projectSyntax
        });
        _projectInputs = inputs;
        _projectCompilation = result;
        return result;
    }

    private Task? TryProjectRequest(JsonElement id, SemanticView view, int offset, Feature feature,
        string? newName, bool includeDeclaration, CancellationToken cancellation)
    {
        VelaCompilation? compilation;
        try
        {
            compilation = LoadProject(view.Document, cancellation);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or VelaPackageException or ArgumentException)
        {
            return feature is Feature.Rename or Feature.PrepareRename
                ? SendErrorAsync(id, RequestFailed, "Could not read all package sources for rename.", cancellation)
                : null;
        }

        if (compilation?.SourceBundle is not { } bundle)
        {
            return null;
        }

        var position = bundle.GetOffset(DocumentPath.FromUri(view.Document.Uri), offset);
        if (position < 0)
        {
            return null;
        }

        var model = compilation.SemanticModel;
        if (feature is Feature.Rename or Feature.PrepareRename && (compilation.HasErrors || model is null))
        {
            return SendErrorAsync(id, RequestFailed, "Resolve package diagnostics before renaming.", cancellation);
        }

        var symbol = model?.FindSymbol(position) ?? model?.FindSymbol(position - 1);
        if (model is null || symbol is null || symbol.Scope is not null)
        {
            return null;
        }

        var declaration = bundle.GetMappedSpan(symbol.Declaration);
        var spans = model.FindUses(symbol).Append(symbol.Declaration).Distinct().OrderBy(s => s.Start)
            .Where(s => compilation.Source.Text.AsSpan(s.Start, s.Length).SequenceEqual(symbol.Name))
            .ToArray();
        if (feature == Feature.Rename &&
            (newName is null || !Identifiers.IsValidName(newName) || symbol.Name == "main" ||
                model.Declarations.Any(d => d != symbol && d.Name == newName)))
        {
            return SendErrorAsync(id, RequestFailed, "Invalid, reserved or conflicting package name.", cancellation);
        }

        var target = spans.FirstOrDefault(s => position >= s.Start && position <= s.End);
        if (target.Length == 0)
        {
            return null;
        }

        var local = bundle.GetMappedSpan(target);
        var references = spans.Where(s => feature != Feature.References || includeDeclaration || s != symbol.Declaration)
            .Select(bundle.GetMappedSpan).ToArray();
        return SendAsync((id, feature, newName, declaration, local, symbol, references), static (writer, state) =>
        {
            WriteResponseStart(writer, state.id);
            switch (state.feature)
            {
                case Feature.Definition:
                    writer.WritePropertyName("result"u8);
                    WriteLocation(writer, new Uri(state.declaration.Source.FilePath).AbsoluteUri,
                        state.declaration.Source, state.declaration.Span);
                    break;
                case Feature.References:
                    writer.WriteStartArray("result"u8);
                    foreach (var r in state.references)
                    {
                        WriteLocation(writer, new Uri(r.Source.FilePath).AbsoluteUri, r.Source, r.Span);
                    }

                    writer.WriteEndArray();
                    break;
                case Feature.PrepareRename:
                    writer.WriteStartObject("result"u8);
                    WriteRange(writer, "range"u8, state.local.Source, state.local.Span);
                    writer.WriteString("placeholder"u8, state.symbol.Name);
                    writer.WriteEndObject();
                    break;
                case Feature.Rename:
                    writer.WriteStartObject("result"u8);
                    writer.WriteStartObject("changes"u8);
                    foreach (var group in state.references.GroupBy(r => r.Source.FilePath, StringComparer.Ordinal))
                    {
                        writer.WriteStartArray(new Uri(group.Key).AbsoluteUri);
                        foreach (var edit in group)
                        {
                            writer.WriteStartObject();
                            WriteRange(writer, "range"u8, edit.Source, edit.Span);
                            writer.WriteString("newText"u8, state.newName);
                            writer.WriteEndObject();
                        }

                        writer.WriteEndArray();
                    }

                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    break;
            }

            writer.WriteEndObject();
        }, cancellation);
    }
}
