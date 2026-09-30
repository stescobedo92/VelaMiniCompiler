using System.Text.Json;
using Vela.Backend.Semantics;
using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>Language feature requests: hover, navigation, highlights, completion, rename and document symbols.</summary>
/// <remarks>
/// Requests read the workspace's shared per-version analysis, so a version compiles at most once whether the
/// diagnostics loop or a request gets to it first. Handlers run one at a time on the message loop, which lets them
/// reuse the result buffers below; each response is written before the next message is read.
/// </remarks>
public sealed partial class LspServer
{
    private const int InvalidParams = -32602;
    private const int RequestFailed = -32803;

    private readonly List<Occurrence> _occurrences = [];
    private readonly List<CompletionEntry> _completions = [];
    private readonly Dictionary<string, int> _completionIndex = new(StringComparer.Ordinal);

    private enum Feature
    {
        None,
        Hover,
        Definition,
        References,
        DocumentHighlight,
        Completion,
        PrepareRename,
        Rename,
        DocumentSymbol,
    }

    private static Feature GetFeature(JsonElement method)
    {
        if (method.ValueEquals("textDocument/hover"u8))
        {
            return Feature.Hover;
        }

        if (method.ValueEquals("textDocument/definition"u8))
        {
            return Feature.Definition;
        }

        if (method.ValueEquals("textDocument/references"u8))
        {
            return Feature.References;
        }

        if (method.ValueEquals("textDocument/documentHighlight"u8))
        {
            return Feature.DocumentHighlight;
        }

        if (method.ValueEquals("textDocument/completion"u8))
        {
            return Feature.Completion;
        }

        if (method.ValueEquals("textDocument/prepareRename"u8))
        {
            return Feature.PrepareRename;
        }

        if (method.ValueEquals("textDocument/rename"u8))
        {
            return Feature.Rename;
        }

        return method.ValueEquals("textDocument/documentSymbol"u8) ? Feature.DocumentSymbol : Feature.None;
    }

    private Task HandleFeatureAsync(Feature feature, JsonElement message, JsonElement id, CancellationToken cancellationToken)
    {
        if (!TryGetTextDocument(message, out var parameters, out var textDocument) || !TryGetString(textDocument, "uri"u8, out var uri))
        {
            return SendErrorAsync(id, InvalidParams, "Invalid params: textDocument.uri is required.", cancellationToken);
        }

        if (feature == Feature.DocumentSymbol)
        {
            return _workspace.TryGetView(uri, out var documentView)
                ? SendDocumentSymbolsAsync(id, documentView, cancellationToken)
                : SendNullResultAsync(id, cancellationToken);
        }

        if (!TryGetPosition(parameters, out var line, out var character))
        {
            return SendErrorAsync(id, InvalidParams, "Invalid params: position must hold non-negative line and character numbers.", cancellationToken);
        }

        string? newName = null;
        if (feature == Feature.Rename && !TryGetString(parameters, "newName"u8, out newName))
        {
            return SendErrorAsync(id, InvalidParams, "Invalid params: newName must be a string.", cancellationToken);
        }

        if (!_workspace.TryGetView(uri, out var view))
        {
            return SendNullResultAsync(id, cancellationToken);
        }

        var offset = LspPositions.ToOffset(view.Current, line, character);
        return feature switch
        {
            Feature.Hover => HandleHoverAsync(id, view, offset, cancellationToken),
            Feature.Definition => HandleDefinitionAsync(id, view, offset, cancellationToken),
            Feature.References => HandleReferencesAsync(id, view, offset, IncludesDeclaration(parameters), cancellationToken),
            Feature.DocumentHighlight => HandleDocumentHighlightAsync(id, view, offset, cancellationToken),
            Feature.Completion => HandleCompletionAsync(id, view, offset, cancellationToken),
            Feature.PrepareRename => HandlePrepareRenameAsync(id, view, offset, cancellationToken),
            _ => HandleRenameAsync(id, view, offset, newName!, cancellationToken),
        };
    }

    private Task HandleHoverAsync(JsonElement id, SemanticView view, int offset, CancellationToken cancellationToken)
    {
        string markdown;
        TextSpan span;
        if (LanguageFeatures.TryFindSymbol(view, offset, out var symbol, out span))
        {
            markdown = LanguageFeatures.BuildHover(symbol);
        }
        else if (LanguageFeatures.TryFindBuiltin(view, offset, out var builtin, out span)
            || (offset > 0 && LanguageFeatures.TryFindBuiltin(view, offset - 1, out builtin, out span)))
        {
            markdown = LanguageFeatures.BuildHover(builtin);
        }
        else
        {
            return SendNullResultAsync(id, cancellationToken);
        }

        return SendAsync((Id: id, Markdown: markdown, Source: view.Current, Span: span), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartObject("result"u8);
            writer.WriteStartObject("contents"u8);
            writer.WriteString("kind"u8, "markdown"u8);
            writer.WriteString("value"u8, state.Markdown);
            writer.WriteEndObject();
            WriteRange(writer, "range"u8, state.Source, state.Span);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleDefinitionAsync(JsonElement id, SemanticView view, int offset, CancellationToken cancellationToken)
    {
        if (!LanguageFeatures.TryFindSymbol(view, offset, out var symbol, out _)
            || !LanguageFeatures.TryGetDeclaration(view, symbol, out var declaration))
        {
            return SendNullResultAsync(id, cancellationToken);
        }

        return SendAsync((Id: id, View: view, Span: declaration), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WritePropertyName("result"u8);
            WriteLocation(writer, state.View.Document.Uri, state.View.Current, state.Span);
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleReferencesAsync(
        JsonElement id,
        SemanticView view,
        int offset,
        bool includeDeclaration,
        CancellationToken cancellationToken)
    {
        if (!LanguageFeatures.TryFindSymbol(view, offset, out var symbol, out _))
        {
            return SendNullResultAsync(id, cancellationToken);
        }

        LanguageFeatures.CollectOccurrences(view, symbol, includeDeclaration, _occurrences);
        return SendAsync((Id: id, View: view, Occurrences: _occurrences), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartArray("result"u8);
            foreach (var occurrence in state.Occurrences)
            {
                WriteLocation(writer, state.View.Document.Uri, state.View.Current, occurrence.Span);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleDocumentHighlightAsync(JsonElement id, SemanticView view, int offset, CancellationToken cancellationToken)
    {
        if (!LanguageFeatures.TryFindSymbol(view, offset, out var symbol, out _))
        {
            return SendNullResultAsync(id, cancellationToken);
        }

        LanguageFeatures.CollectOccurrences(view, symbol, includeDeclaration: true, _occurrences);
        return SendAsync((Id: id, View: view, Symbol: symbol, Occurrences: _occurrences), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartArray("result"u8);
            foreach (var occurrence in state.Occurrences)
            {
                writer.WriteStartObject();
                WriteRange(writer, "range"u8, state.View.Current, occurrence.Span);
                writer.WriteNumber("kind"u8, LanguageFeatures.GetHighlightKind(state.View.Current.Text, state.Symbol, occurrence));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleCompletionAsync(JsonElement id, SemanticView view, int offset, CancellationToken cancellationToken)
    {
        LanguageFeatures.CollectCompletions(view, offset, _completions, _completionIndex);
        return SendAsync((Id: id, Items: _completions), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartObject("result"u8);
            writer.WriteBoolean("isIncomplete"u8, false);
            writer.WriteStartArray("items"u8);
            foreach (var item in state.Items)
            {
                writer.WriteStartObject();
                writer.WriteString("label"u8, item.Label);
                writer.WriteNumber("kind"u8, item.Kind);
                if (item.Detail is not null)
                {
                    writer.WriteString("detail"u8, item.Detail);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandlePrepareRenameAsync(JsonElement id, SemanticView view, int offset, CancellationToken cancellationToken)
    {
        var rejection = LanguageFeatures.PrepareRename(view, offset, out var symbol, out var span);
        if (rejection == RenameRejection.NoIdentifier)
        {
            return SendNullResultAsync(id, cancellationToken);
        }

        if (rejection != RenameRejection.None)
        {
            return SendErrorAsync(id, RequestFailed, DescribeRejection(rejection, view.Current.Text, offset), cancellationToken);
        }

        return SendAsync((Id: id, Source: view.Current, Span: span, Placeholder: symbol.Name), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartObject("result"u8);
            WriteRange(writer, "range"u8, state.Source, state.Span);
            writer.WriteString("placeholder"u8, state.Placeholder);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleRenameAsync(JsonElement id, SemanticView view, int offset, string newName, CancellationToken cancellationToken)
    {
        var rejection = LanguageFeatures.PrepareRename(view, offset, out var symbol, out _);
        if (rejection != RenameRejection.None)
        {
            return SendErrorAsync(id, RequestFailed, DescribeRejection(rejection, view.Current.Text, offset), cancellationToken);
        }

        if (!Identifiers.IsValidName(newName))
        {
            return SendErrorAsync(id, RequestFailed, $"'{newName}' is not a valid Vela identifier.", cancellationToken);
        }

        LanguageFeatures.CollectRenameSpans(view, symbol, _occurrences);
        return SendAsync((Id: id, View: view, NewName: newName, Occurrences: _occurrences), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartObject("result"u8);
            writer.WriteStartObject("changes"u8);
            writer.WriteStartArray(state.View.Document.Uri);
            foreach (var occurrence in state.Occurrences)
            {
                writer.WriteStartObject();
                WriteRange(writer, "range"u8, state.View.Current, occurrence.Span);
                writer.WriteString("newText"u8, state.NewName);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task SendDocumentSymbolsAsync(JsonElement id, SemanticView view, CancellationToken cancellationToken)
        => SendAsync((Id: id, View: view), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartArray("result"u8);
            var view = state.View;
            if (view.HasModel)
            {
                var topLevel = view.Index.TopLevel;
                for (var i = 0; i < topLevel.Count; i++)
                {
                    var symbol = topLevel[i];
                    if (LanguageFeatures.TryGetDeclaration(view, symbol, out var span))
                    {
                        WriteDocumentSymbol(writer, view, symbol, span, view.Index.GetMembers(symbol.Name));
                    }
                }
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }, cancellationToken);

    private static void WriteDocumentSymbol(
        Utf8JsonWriter writer,
        in SemanticView view,
        VelaSymbol symbol,
        TextSpan span,
        IReadOnlyList<VelaSymbol> children)
    {
        writer.WriteStartObject();
        writer.WriteString("name"u8, symbol.Name);
        writer.WriteString("detail"u8, symbol.Detail);
        writer.WriteNumber("kind"u8, LanguageFeatures.ToSymbolKind(symbol.Kind));

        // The range covers the whole declaration (body included) and must contain the selection range.
        var range = symbol.Extent is { } extent ? view.Delta.MapEnclosing(extent) : span;
        range = TextSpan.FromBounds(Math.Min(range.Start, span.Start), Math.Max(range.End, span.End));
        WriteRange(writer, "range"u8, view.Current, range);
        WriteRange(writer, "selectionRange"u8, view.Current, span);
        if (children.Count > 0)
        {
            writer.WriteStartArray("children"u8);
            for (var i = 0; i < children.Count; i++)
            {
                if (LanguageFeatures.TryGetDeclaration(view, children[i], out var childSpan))
                {
                    WriteDocumentSymbol(writer, view, children[i], childSpan, []);
                }
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static string DescribeRejection(RenameRejection rejection, string text, int offset)
    {
        var word = Identifiers.TryGetWordAt(text, offset, out var start, out var end) ? text[start..end] : string.Empty;
        return rejection switch
        {
            RenameRejection.Keyword => $"'{word}' is a keyword and cannot be renamed.",
            RenameRejection.SyntaxErrors => "The document has syntax errors; fix them before renaming.",
            RenameRejection.BuiltIn => $"'{word}' is a built-in and cannot be renamed.",
            RenameRejection.Unresolved => $"'{word}' does not name a symbol of this document and cannot be renamed.",
            _ => "There is no symbol to rename at this position.",
        };
    }

    private static bool TryGetPosition(JsonElement parameters, out int line, out int character)
    {
        line = 0;
        character = 0;
        return parameters.TryGetProperty("position"u8, out var position)
            && position.ValueKind == JsonValueKind.Object
            && TryGetNonNegativeInt(position, "line"u8, out line)
            && TryGetNonNegativeInt(position, "character"u8, out character);
    }

    private static bool TryGetNonNegativeInt(JsonElement element, ReadOnlySpan<byte> name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out value)
            && value >= 0;
    }

    private static bool IncludesDeclaration(JsonElement parameters)
        => parameters.TryGetProperty("context"u8, out var context)
            && context.ValueKind == JsonValueKind.Object
            && context.TryGetProperty("includeDeclaration"u8, out var include)
            && include.ValueKind == JsonValueKind.True;

    private static bool ClientSupportsPrepareRename(JsonElement message)
        => message.TryGetProperty("params"u8, out var parameters)
            && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("capabilities"u8, out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object
            && capabilities.TryGetProperty("textDocument"u8, out var textDocument)
            && textDocument.ValueKind == JsonValueKind.Object
            && textDocument.TryGetProperty("rename"u8, out var rename)
            && rename.ValueKind == JsonValueKind.Object
            && rename.TryGetProperty("prepareSupport"u8, out var prepareSupport)
            && prepareSupport.ValueKind == JsonValueKind.True;

    private static void WriteCapabilities(Utf8JsonWriter writer, bool prepareRename)
    {
        writer.WriteStartObject("capabilities"u8);
        writer.WriteString("positionEncoding"u8, "utf-16"u8);
        writer.WriteNumber("textDocumentSync"u8, 1);
        writer.WriteBoolean("hoverProvider"u8, true);
        writer.WriteBoolean("definitionProvider"u8, true);
        writer.WriteBoolean("referencesProvider"u8, true);
        writer.WriteBoolean("documentHighlightProvider"u8, true);
        writer.WriteBoolean("documentSymbolProvider"u8, true);
        writer.WriteStartObject("completionProvider"u8);
        writer.WriteStartArray("triggerCharacters"u8);
        writer.WriteStringValue("."u8);
        writer.WriteEndArray();
        writer.WriteBoolean("resolveProvider"u8, false);
        writer.WriteEndObject();

        // RenameOptions may only be sent to clients that announced prepareSupport.
        if (prepareRename)
        {
            writer.WriteStartObject("renameProvider"u8);
            writer.WriteBoolean("prepareProvider"u8, true);
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteBoolean("renameProvider"u8, true);
        }

        writer.WriteEndObject();
    }

    private static void WriteLocation(Utf8JsonWriter writer, string uri, SourceText source, TextSpan span)
    {
        writer.WriteStartObject();
        writer.WriteString("uri"u8, uri);
        WriteRange(writer, "range"u8, source, span);
        writer.WriteEndObject();
    }

    private static void WriteRange(Utf8JsonWriter writer, ReadOnlySpan<byte> name, SourceText source, TextSpan span)
    {
        writer.WriteStartObject(name);
        WriteLspPosition(writer, "start"u8, LspPositions.ToPosition(source, span.Start));
        WriteLspPosition(writer, "end"u8, LspPositions.ToPosition(source, span.End));
        writer.WriteEndObject();
    }

    private static void WriteLspPosition(Utf8JsonWriter writer, ReadOnlySpan<byte> name, LspPosition position)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("line"u8, position.Line);
        writer.WriteNumber("character"u8, position.Character);
        writer.WriteEndObject();
    }
}
