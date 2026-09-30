using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vela.Backend;
using Vela.Core.Diagnostics;
using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>Tracks open Vela documents as immutable snapshots; safe to use from several threads.</summary>
public sealed class VelaWorkspace
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DocumentState> _documents = new(StringComparer.Ordinal);

    public DocumentState OpenDocument(string uri, string text, int version)
    {
        var document = new DocumentState(uri, text, version);
        lock (_gate)
        {
            _documents[uri] = document;
        }

        return document;
    }

    /// <returns>The new snapshot, or <see langword="null"/> when the document is not open.</returns>
    public DocumentState? ChangeDocument(string uri, string text, int version)
    {
        lock (_gate)
        {
            ref var slot = ref CollectionsMarshal.GetValueRefOrNullRef(_documents, uri);
            if (Unsafe.IsNullRef(ref slot))
            {
                return null;
            }

            slot = new DocumentState(uri, text, version);
            return slot;
        }
    }

    public void CloseDocument(string uri)
    {
        lock (_gate)
        {
            _documents.Remove(uri);
        }
    }

    public bool TryGetDocument(string uri, out DocumentState document)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out document!);
        }
    }

    /// <summary>Whether <paramref name="document"/> is still the open snapshot of its URI (not closed or superseded).</summary>
    public bool IsCurrent(DocumentState document)
    {
        ArgumentNullException.ThrowIfNull(document);
        lock (_gate)
        {
            return _documents.TryGetValue(document.Uri, out var current) && ReferenceEquals(current, document);
        }
    }

    public VelaCompilation CompileDocument(string uri)
    {
        if (!TryGetDocument(uri, out var document))
        {
            throw new InvalidOperationException($"Document '{uri}' is not open.");
        }

        return Compile(document);
    }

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
