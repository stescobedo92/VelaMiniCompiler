using Vela.Backend.Semantics;
using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>
/// What a request sees of one document: its current text plus the newest semantic model of that document. The
/// model is exact when the current text parsed; otherwise it belongs to the last version that did, and
/// <see cref="Delta"/> maps offsets between the two texts.
/// </summary>
internal readonly struct SemanticView
{
    public SemanticView(DocumentState document, SourceText current, DocumentAnalysis? analysis, TextDelta delta)
    {
        Document = document;
        Current = current;
        Analysis = analysis;
        Delta = delta;
    }

    public DocumentState Document { get; }

    /// <summary>Gets the text the client sees, with its line index.</summary>
    public SourceText Current { get; }

    /// <summary>Gets the analysis that owns the model, or <see langword="null"/> when no version ever parsed.</summary>
    public DocumentAnalysis? Analysis { get; }

    public TextDelta Delta { get; }

    public bool HasModel => Analysis?.Model is not null;

    /// <summary>Gets whether the model was built from the current text.</summary>
    public bool IsExact => HasModel && Delta.IsIdentity;

    public VelaSemanticModel Model => Analysis!.Model!;

    public SymbolIndex Index => Analysis!.Index;

    /// <summary>Gets the text the model was built from.</summary>
    public string ModelText => Analysis!.Source.Text;
}
