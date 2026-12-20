using Vela.Backend;
using Vela.Core.Diagnostics;
using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>Tracks open Vela documents as immutable snapshots; safe to use from several threads.</summary>
/// <remarks>
/// Each snapshot is compiled at most once, with the semantic model, and the result is shared by the diagnostics loop
/// and by requests on that version. The newest analysis that produced a model is kept per document so requests can
/// still be answered while the current text does not parse.
/// </remarks>
public sealed class VelaWorkspace
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DocumentEntry> _documents = new(StringComparer.Ordinal);

    public DocumentState OpenDocument(string uri, string text, int version)
    {
        var document = new DocumentState(uri, text, version);
        lock (_gate)
        {
            // A reopened document starts over: a model from the previous session no longer describes it.
            _documents[uri] = new DocumentEntry(document);
        }

        return document;
    }

    /// <returns>The new snapshot, or <see langword="null"/> when the document is not open.</returns>
    public DocumentState? ChangeDocument(string uri, string text, int version)
    {
        lock (_gate)
        {
            if (!_documents.TryGetValue(uri, out var entry))
            {
                return null;
            }

            var document = new DocumentState(uri, text, version);
            entry.Current = new LazyDocumentAnalysis(document);
            entry.Index = null;
            return document;
        }
    }

    public void CloseDocument(string uri)
    {
        lock (_gate)
        {
            _documents.Remove(uri);
        }
    }

    internal Dictionary<string, DocumentState> SnapshotFiles()
    {
        var files = new Dictionary<string, DocumentState>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var entry in _documents.Values)
            {
                var document = entry.Current.Document;
                files[DocumentPath.FromUri(document.Uri)] = document;
            }
        }

        return files;
    }

    public bool TryGetDocument(string uri, out DocumentState document)
    {
        lock (_gate)
        {
            if (_documents.TryGetValue(uri, out var entry))
            {
                document = entry.Current.Document;
                return true;
            }

            document = null!;
            return false;
        }
    }

    /// <summary>Gets the syntactic document index for the current snapshot, building and caching it on first use.</summary>
    public bool TryGetIndex(string uri, out VelaDocumentIndex index)
    {
        DocumentEntry entry;
        DocumentState document;
        lock (_gate)
        {
            if (!_documents.TryGetValue(uri, out entry!))
            {
                index = null!;
                return false;
            }

            if (entry.Index is not null)
            {
                index = entry.Index;
                return true;
            }

            document = entry.Current.Document;
        }

        var built = VelaDocumentIndex.Build(new SourceText(document.Text, DocumentPath.FromUri(uri)));
        lock (_gate)
        {
            if (!_documents.TryGetValue(uri, out var currentEntry)
                || !ReferenceEquals(currentEntry, entry)
                || !ReferenceEquals(currentEntry.Current.Document, document))
            {
                index = null!;
                return false;
            }

            entry.Index = built;
            index = built;
            return true;
        }
    }

    /// <summary>Whether <paramref name="document"/> is still the open snapshot of its URI (not closed or superseded).</summary>
    public bool IsCurrent(DocumentState document)
    {
        ArgumentNullException.ThrowIfNull(document);
        lock (_gate)
        {
            return _documents.TryGetValue(document.Uri, out var entry) && ReferenceEquals(entry.Current.Document, document);
        }
    }

    /// <summary>Returns the shared compilation of the current snapshot of <paramref name="uri"/>.</summary>
    public VelaCompilation CompileDocument(string uri)
    {
        LazyDocumentAnalysis current;
        lock (_gate)
        {
            if (!_documents.TryGetValue(uri, out var entry))
            {
                throw new InvalidOperationException($"Document '{uri}' is not open.");
            }

            current = entry.Current;
        }

        return Analyze(current).Compilation;
    }

    /// <summary>
    /// Returns the shared analysis of <paramref name="document"/>, compiling it on first use, or
    /// <see langword="null"/> when the snapshot was superseded or closed (its result would be discarded anyway).
    /// </summary>
    internal DocumentAnalysis? Analyze(DocumentState document)
    {
        ArgumentNullException.ThrowIfNull(document);
        LazyDocumentAnalysis current;
        lock (_gate)
        {
            if (!_documents.TryGetValue(document.Uri, out var entry) || !ReferenceEquals(entry.Current.Document, document))
            {
                return null;
            }

            current = entry.Current;
        }

        return Analyze(current);
    }

    /// <summary>
    /// Returns what a request on <paramref name="uri"/> sees: the current text plus the newest semantic model, which
    /// is stale when the current text does not parse.
    /// </summary>
    internal bool TryGetView(string uri, out SemanticView view)
    {
        LazyDocumentAnalysis current;
        lock (_gate)
        {
            if (!_documents.TryGetValue(uri, out var entry))
            {
                view = default;
                return false;
            }

            current = entry.Current;
        }

        var analysis = Analyze(current);
        if (analysis.Model is not null)
        {
            view = new SemanticView(current.Document, analysis.Source, analysis, TextDelta.Identity);
            return true;
        }

        DocumentAnalysis? lastModel;
        lock (_gate)
        {
            lastModel = _documents.TryGetValue(uri, out var entry) ? entry.LastModel : null;
        }

        var delta = lastModel is null ? TextDelta.Identity : TextDelta.Between(lastModel.Source.Text, current.Document.Text);
        view = new SemanticView(current.Document, analysis.Source, lastModel, delta);
        return true;
    }

    /// <summary>Compiles outside the workspace lock, then records the model if the snapshot is still current.</summary>
    /// <remarks>Recording only current snapshots keeps <see cref="DocumentEntry.LastModel"/> moving forward.</remarks>
    private DocumentAnalysis Analyze(LazyDocumentAnalysis lazy)
    {
        var analysis = lazy.GetValue();
        if (analysis.Model is not null)
        {
            lock (_gate)
            {
                if (_documents.TryGetValue(lazy.Document.Uri, out var entry) && ReferenceEquals(entry.Current, lazy))
                {
                    entry.LastModel = analysis;
                }
            }
        }

        return analysis;
    }

    /// <summary>Compiles <paramref name="document"/> afresh, without a semantic model and without caching.</summary>
    public static VelaCompilation Compile(DocumentState document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var source = new SourceText(document.Text, DocumentPath.FromUri(document.Uri));
        return VelaCompiler.Compile(source);
    }

    public static VelaCompilation CompileFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        var source = new SourceText(File.ReadAllText(fullPath), fullPath);
        return VelaCompiler.Compile(source);
    }

    public static IReadOnlyList<DiagnosticReport> BuildDiagnosticReports(VelaCompilation compilation)
    {
        var reports = new List<DiagnosticReport>(compilation.Diagnostics.Count);
        foreach (var diagnostic in compilation.Diagnostics)
        {
            var mapped = compilation.MapDiagnostic(diagnostic);
            reports.Add(DiagnosticReport.FromMapped(mapped));
        }

        return reports;
    }

    /// <summary>The open state of one URI. Mutated only under <see cref="_gate"/>.</summary>
    private sealed class DocumentEntry(DocumentState document)
    {
        /// <summary>Gets or sets the current snapshot together with its compile-once analysis.</summary>
        public LazyDocumentAnalysis Current { get; set; } = new(document);

        /// <summary>Gets or sets the newest analysis of this document that produced a semantic model.</summary>
        public DocumentAnalysis? LastModel { get; set; }

        /// <summary>Gets or sets the lazily built syntactic index for the current snapshot.</summary>
        public VelaDocumentIndex? Index { get; set; }
    }
}

public sealed record DocumentState(string Uri, string Text, int Version);

public sealed record DiagnosticReport(
    string Code,
    string Severity,
    string Message,
    string File,
    int Line,
    int Column,
    int EndLine,
    int EndColumn)
{
    public static DiagnosticReport FromMapped(VelaMappedDiagnostic mapped)
    {
        var start = mapped.Source.GetLocation(mapped.Diagnostic.Span.Start);
        var end = mapped.Source.GetLocation(Math.Max(mapped.Diagnostic.Span.Start, mapped.Diagnostic.Span.End));
        var severity = mapped.Diagnostic.Severity == DiagnosticSeverity.Error ? "error" : "warning";
        return new DiagnosticReport(
            mapped.Diagnostic.Code,
            severity,
            mapped.Diagnostic.Message,
            mapped.Source.FilePath,
            start.Line,
            start.Column,
            end.Line,
            end.Column);
    }
}

internal static class DocumentPath
{
    public static string FromUri(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile)
        {
            return parsed.LocalPath;
        }

        return uri;
    }
}
