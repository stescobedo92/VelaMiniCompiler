using System.Text.Json;
using Vela.Backend.Semantics;
using Vela.Core.Diagnostics;
using Vela.Core.Formatting;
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
    private readonly List<InlayHintEntry> _inlayHints = [];
    private readonly List<int> _semanticTokens = [];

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
        SignatureHelp,
        CodeAction,
        InlayHint,
        SemanticTokens,
        Formatting,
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

        if (method.ValueEquals("textDocument/documentSymbol"u8))
        {
            return Feature.DocumentSymbol;
        }

        if (method.ValueEquals("textDocument/signatureHelp"u8))
        {
            return Feature.SignatureHelp;
        }

        if (method.ValueEquals("textDocument/codeAction"u8))
        {
            return Feature.CodeAction;
        }

        if (method.ValueEquals("textDocument/inlayHint"u8))
        {
            return Feature.InlayHint;
        }

        if (method.ValueEquals("textDocument/semanticTokens/full"u8))
        {
            return Feature.SemanticTokens;
        }

        return method.ValueEquals("textDocument/formatting"u8) ? Feature.Formatting : Feature.None;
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

        // These requests carry a range (or no position at all) instead of a single position.
        if (feature is Feature.CodeAction or Feature.InlayHint or Feature.SemanticTokens or Feature.Formatting)
        {
            if (!_workspace.TryGetView(uri, out var rangeView))
            {
                return SendNullResultAsync(id, cancellationToken);
            }

            return feature switch
            {
                Feature.CodeAction => HandleCodeActionAsync(id, rangeView, parameters, cancellationToken),
                Feature.InlayHint => HandleInlayHintAsync(id, rangeView, parameters, cancellationToken),
                Feature.SemanticTokens => HandleSemanticTokensAsync(id, rangeView, cancellationToken),
                _ => HandleFormattingAsync(id, rangeView, cancellationToken),
            };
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
        if (feature is Feature.Definition or Feature.References or Feature.PrepareRename or Feature.Rename
            && TryProjectRequest(id, view, offset, feature, newName, IncludesDeclaration(parameters), cancellationToken) is { } projectReply)
        {
            return projectReply;
        }

        return feature switch
        {
            Feature.Hover => HandleHoverAsync(id, view, offset, cancellationToken),
            Feature.Definition => HandleDefinitionAsync(id, view, offset, cancellationToken),
            Feature.References => HandleReferencesAsync(id, view, offset, IncludesDeclaration(parameters), cancellationToken),
            Feature.DocumentHighlight => HandleDocumentHighlightAsync(id, view, offset, cancellationToken),
            Feature.Completion => HandleCompletionAsync(id, view, offset, cancellationToken),
            Feature.SignatureHelp => HandleSignatureHelpAsync(id, view, offset, cancellationToken),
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

    private Task HandleSignatureHelpAsync(JsonElement id, SemanticView view, int offset, CancellationToken cancellationToken)
    {
        if (!AdvancedLanguageFeatures.TryGetSignatureHelp(view, offset, out var info))
        {
            return SendNullResultAsync(id, cancellationToken);
        }

        return SendAsync((Id: id, Info: info), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartObject("result"u8);
            writer.WriteStartArray("signatures"u8);
            writer.WriteStartObject();
            writer.WriteString("label"u8, state.Info.Label);
            writer.WriteStartArray("parameters"u8);
            foreach (var parameter in state.Info.Parameters)
            {
                writer.WriteStartObject();
                writer.WriteString("label"u8, parameter);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteNumber("activeSignature"u8, 0);
            writer.WriteNumber("activeParameter"u8, state.Info.ActiveParameter);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleInlayHintAsync(JsonElement id, SemanticView view, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (!TryGetRangeOffsets(parameters, view.Current, out var rangeStart, out var rangeEnd))
        {
            return SendErrorAsync(id, InvalidParams, "Invalid params: range must hold start and end positions.", cancellationToken);
        }

        AdvancedLanguageFeatures.CollectInlayHints(view, rangeStart, rangeEnd, _inlayHints);
        return SendAsync((Id: id, View: view, Hints: _inlayHints), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartArray("result"u8);
            foreach (var hint in state.Hints)
            {
                writer.WriteStartObject();
                WriteLspPosition(writer, "position"u8, LspPositions.ToPosition(state.View.Current, hint.Offset));
                writer.WriteString("label"u8, hint.Label);
                writer.WriteNumber("kind"u8, 1);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleSemanticTokensAsync(JsonElement id, SemanticView view, CancellationToken cancellationToken)
    {
        AdvancedLanguageFeatures.CollectSemanticTokens(view, _semanticTokens);
        return SendAsync((Id: id, Data: _semanticTokens), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartObject("result"u8);
            writer.WriteStartArray("data"u8);
            foreach (var value in state.Data)
            {
                writer.WriteNumberValue(value);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleFormattingAsync(JsonElement id, SemanticView view, CancellationToken cancellationToken)
    {
        var result = VelaFormatter.FormatWithDiagnostics(view.Current);
        var formatted = !result.HasErrors && result.IsChanged ? result.Text : null;
        return SendAsync((Id: id, View: view, Formatted: formatted), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartArray("result"u8);
            if (state.Formatted is not null)
            {
                writer.WriteStartObject();
                WriteRange(writer, "range"u8, state.View.Current, new TextSpan(0, state.View.Current.Length));
                writer.WriteString("newText"u8, state.Formatted);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private Task HandleCodeActionAsync(JsonElement id, SemanticView view, JsonElement parameters, CancellationToken cancellationToken)
    {
        var rangeStart = 0;
        var rangeEnd = view.Current.Length;
        if (parameters.TryGetProperty("range"u8, out _)
            && !TryGetRangeOffsets(parameters, view.Current, out rangeStart, out rangeEnd))
        {
            return SendErrorAsync(id, InvalidParams, "Invalid params: range must hold start and end positions.", cancellationToken);
        }

        var fixes = new List<QuickFix>();
        if (ContextAllows(parameters, "quickfix") && view.Analysis is { } analysis)
        {
            foreach (var diagnostic in analysis.Compilation.Diagnostics)
            {
                if (AdvancedLanguageFeatures.TryCreateQuickFix(view, diagnostic, _occurrences, out var fix)
                    && fix.DiagnosticSpan.Start <= rangeEnd
                    && fix.DiagnosticSpan.End >= rangeStart)
                {
                    fixes.Add(fix);
                }
            }
        }

        string? formatted = null;
        if (ContextAllows(parameters, "source.formatDocument"))
        {
            var result = VelaFormatter.FormatWithDiagnostics(view.Current);
            if (!result.HasErrors && result.IsChanged)
            {
                formatted = result.Text;
            }
        }

        return SendAsync((Id: id, View: view, Fixes: fixes, Formatted: formatted), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartArray("result"u8);
            foreach (var fix in state.Fixes)
            {
                writer.WriteStartObject();
                writer.WriteString("title"u8, fix.Title);
                writer.WriteString("kind"u8, "quickfix"u8);
                writer.WriteStartArray("diagnostics"u8);
                WriteCodeActionDiagnostic(writer, state.View.Current, fix);
                writer.WriteEndArray();
                writer.WriteStartObject("edit"u8);
                writer.WriteStartObject("changes"u8);
                writer.WriteStartArray(state.View.Document.Uri);
                foreach (var edit in fix.Edits)
                {
                    writer.WriteStartObject();
                    WriteRange(writer, "range"u8, state.View.Current, edit.Span);
                    writer.WriteString("newText"u8, edit.NewText);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            if (state.Formatted is not null)
            {
                writer.WriteStartObject();
                writer.WriteString("title"u8, "Format document"u8);
                writer.WriteString("kind"u8, "source.formatDocument"u8);
                writer.WriteStartObject("edit"u8);
                writer.WriteStartObject("changes"u8);
                writer.WriteStartArray(state.View.Document.Uri);
                writer.WriteStartObject();
                WriteRange(writer, "range"u8, state.View.Current, new TextSpan(0, state.View.Current.Length));
                writer.WriteString("newText"u8, state.Formatted);
                writer.WriteEndObject();
                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }, cancellationToken);
    }

    private static void WriteCodeActionDiagnostic(Utf8JsonWriter writer, SourceText source, QuickFix fix)
    {
        writer.WriteStartObject();
        WriteRange(writer, "range"u8, source, fix.DiagnosticSpan);
        writer.WriteNumber("severity"u8, fix.Diagnostic.Severity == DiagnosticSeverity.Error ? 1 : 2);
        writer.WriteString("code"u8, fix.Diagnostic.Code);
        writer.WriteString("source"u8, "vela"u8);
        writer.WriteString("message"u8, fix.Diagnostic.Message);
        writer.WriteEndObject();
    }

    /// <summary>Reads an LSP <c>range</c> parameter as current-text offsets.</summary>
    private static bool TryGetRangeOffsets(JsonElement parameters, SourceText source, out int start, out int end)
    {
        start = 0;
        end = 0;
        if (!parameters.TryGetProperty("range"u8, out var range) || range.ValueKind != JsonValueKind.Object
            || !TryReadPosition(range, "start"u8, out var startLine, out var startCharacter)
            || !TryReadPosition(range, "end"u8, out var endLine, out var endCharacter))
        {
            return false;
        }

        start = LspPositions.ToOffset(source, startLine, startCharacter);
        end = LspPositions.ToOffset(source, endLine, endCharacter);
        if (end < start)
        {
            (start, end) = (end, start);
        }

        return true;

        static bool TryReadPosition(JsonElement range, ReadOnlySpan<byte> name, out int line, out int character)
        {
            line = 0;
            character = 0;
            return range.TryGetProperty(name, out var position)
                && position.ValueKind == JsonValueKind.Object
                && TryGetNonNegativeInt(position, "line"u8, out line)
                && TryGetNonNegativeInt(position, "character"u8, out character);
        }
    }

    /// <summary>Whether a code-action request's <c>context.only</c> filter admits <paramref name="kind"/>.</summary>
    private static bool ContextAllows(JsonElement parameters, string kind)
    {
        if (!parameters.TryGetProperty("context"u8, out var context) || context.ValueKind != JsonValueKind.Object
            || !context.TryGetProperty("only"u8, out var only) || only.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        var any = false;
        foreach (var requested in only.EnumerateArray())
        {
            if (requested.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            any = true;
            var value = requested.GetString()!;
            if (string.Equals(value, kind, StringComparison.Ordinal)
                || kind.StartsWith(value + ".", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return !any;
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
        writer.WriteBoolean("documentFormattingProvider"u8, true);
        writer.WriteBoolean("inlayHintProvider"u8, true);
        writer.WriteStartObject("signatureHelpProvider"u8);
        writer.WriteStartArray("triggerCharacters"u8);
        writer.WriteStringValue("("u8);
        writer.WriteStringValue(","u8);
        writer.WriteEndArray();
        writer.WriteStartArray("retriggerCharacters"u8);
        writer.WriteStringValue(","u8);
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteStartObject("codeActionProvider"u8);
        writer.WriteStartArray("codeActionKinds"u8);
        writer.WriteStringValue("quickfix"u8);
        writer.WriteStringValue("source.formatDocument"u8);
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteStartObject("semanticTokensProvider"u8);
        writer.WriteStartObject("legend"u8);
        writer.WriteStartArray("tokenTypes"u8);
        foreach (var tokenType in AdvancedLanguageFeatures.SemanticTokenTypes)
        {
            writer.WriteStringValue(tokenType);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("tokenModifiers"u8);
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteBoolean("full"u8, true);
        writer.WriteEndObject();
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
