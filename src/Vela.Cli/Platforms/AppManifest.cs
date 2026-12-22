using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AppManifest(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("fields")] string[] Fields,
    [property: JsonPropertyName("actions")] string[] Actions)
{
    internal static AppManifest Parse(string json)
    {
        var app = JsonSerializer.Deserialize(json, PlatformJsonContext.Default.AppManifest);
        if (app?.Id is not { Length: >= 3 and <= 128 } id || !id.Contains('.', StringComparison.Ordinal) ||
            id.Split('.').Any(part => part.Length == 0 || !char.IsAsciiLetterLower(part[0]) ||
                part.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_')))
        {
            throw new InvalidDataException("Expected a lowercase application id such as org.example.panel in .app.json.");
        }

        if (!Valid(app.Title) || app.Fields is not { Length: >= 1 and <= 6 } ||
            app.Actions is not { Length: >= 1 and <= 8 } || !app.Fields.All(Valid) || !app.Actions.All(Valid))
        {
            throw new InvalidDataException("Expected title, 1-6 fields and 1-8 actions with nonempty, single-line labels up to 36 characters.");
        }

        return app;

        static bool Valid(string text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 36 && !text.Any(char.IsControl);
    }

    internal string ToJson() => JsonSerializer.Serialize(this, PlatformJsonContext.Default.AppManifest);

    internal string DesktopSource(string program)
    {
        static string Quote(string text) => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        var source = new StringBuilder("include vela.core.gui as vela_gui;\ninclude vela.core.text as vela_text;\n");
        source.AppendLine(program);
        source.AppendLine("fn main() -> Int {");
        var height = 110 + Fields.Length * 34 + Actions.Length * 52;
        source.AppendLine(CultureInfo.InvariantCulture, $"    let form = vela_gui.create_form({Quote(Title)}, 480, {height});");
        source.AppendLine("    var state: Int = initial();");
        var refresh = new StringBuilder();
        for (var i = 0; i < Fields.Length; i++)
        {
            var label = string.Create(CultureInfo.InvariantCulture, $"{Quote(Fields[i] + "  ")} + vela_text.from_int(view(state, {i}))");
            source.AppendLine(CultureInfo.InvariantCulture, $"    let field{i} = vela_gui.add_label(form, {label}, 0, 0);");
            refresh.AppendLine(CultureInfo.InvariantCulture, $"        vela_gui.set_text(field{i}, {label});");
        }

        for (var i = 0; i < Actions.Length; i++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"    let action{i} = vela_gui.add_button(form, {Quote(Actions[i])}, 0, 0, 380, 40);");
            source.AppendLine(CultureInfo.InvariantCulture, $"    vela_gui.on_click(action{i}, fn() -> Void {{");
            source.AppendLine(CultureInfo.InvariantCulture, $"        state = update(state, {i});");
            source.Append(refresh);
            source.AppendLine("    });");
        }

        return source.AppendLine("    return vela_gui.run(form);\n}").ToString();
    }
}
