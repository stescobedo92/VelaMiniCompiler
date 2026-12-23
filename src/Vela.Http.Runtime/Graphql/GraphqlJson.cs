using System.Text;
using System.Text.Json;

namespace Vela.Http.Graphql;

/// <summary>Converts between JSON and the values of a request.</summary>
internal static class GraphqlJson
{
    /// <summary>Reads a JSON variable. Text can still turn out to be the name of an enum value.</summary>
    public static GraphqlValue Read(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return new GraphqlValue(GraphqlValueKind.String, element.GetString()!, default);
            case JsonValueKind.Number:
                var number = element.GetRawText();
                return new GraphqlValue(number.AsSpan().IndexOfAny('.', 'e', 'E') < 0 ? GraphqlValueKind.Int : GraphqlValueKind.Float, number, default);
            case JsonValueKind.True:
                return new GraphqlValue(GraphqlValueKind.Boolean, "true", default);
            case JsonValueKind.False:
                return new GraphqlValue(GraphqlValueKind.Boolean, "false", default);
            case JsonValueKind.Array:
                var items = new List<GraphqlValue>(element.GetArrayLength());
                foreach (var item in element.EnumerateArray())
                {
                    items.Add(Read(item));
                }

                return new GraphqlValue(GraphqlValueKind.List, "", default) { Items = items };
            case JsonValueKind.Object:
                var fields = new List<GraphqlArgument>();
                foreach (var property in element.EnumerateObject())
                {
                    fields.Add(new GraphqlArgument(property.Name, Read(property.Value), default));
                }

                return new GraphqlValue(GraphqlValueKind.Object, "", default) { Fields = fields };
            default:
                return GraphqlValue.Null;
        }
    }

    /// <summary>Writes arguments as the JSON object that untyped handlers receive.</summary>
    public static string WriteArguments(List<GraphqlArgument> arguments, GraphqlContext context)
    {
        using var output = new GraphqlResponse("");
        WriteObject(output, arguments, context);
        return Encoding.UTF8.GetString(output.Content.Span);
    }

    private static void WriteObject(GraphqlResponse output, List<GraphqlArgument> fields, GraphqlContext context)
    {
        output.Byte((byte)'{');
        var isFirst = true;
        foreach (var field in fields)
        {
            if (context.Resolve(field.Value) is not { } value)
            {
                continue;
            }

            if (!isFirst)
            {
                output.Byte((byte)',');
            }

            isFirst = false;
            output.String(field.Name);
            output.Byte((byte)':');
            WriteValue(output, value, context);
        }

        output.Byte((byte)'}');
    }

    private static void WriteValue(GraphqlResponse output, GraphqlValue value, GraphqlContext context)
    {
        switch (value.Kind)
        {
            case GraphqlValueKind.String or GraphqlValueKind.Enum:
                output.String(value.Text);
                break;
            case GraphqlValueKind.Object:
                WriteObject(output, value.Fields, context);
                break;
            case GraphqlValueKind.List:
                output.Byte((byte)'[');
                for (var index = 0; index < value.Items.Count; index++)
                {
                    if (index != 0)
                    {
                        output.Byte((byte)',');
                    }

                    WriteValue(output, context.Resolve(value.Items[index]) ?? GraphqlValue.Null, context);
                }

                output.Byte((byte)']');
                break;
            default:
                // Numbers, true, false, and null are written alike in both languages.
                output.Raw(Encoding.UTF8.GetBytes(value.Text));
                break;
        }
    }

    /// <summary>Writes the text of an untyped handler: JSON as it is, and any other text as a string.</summary>
    public static bool Write(GraphqlResponse response, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            response.Raw("null"u8);
            return true;
        }

        var start = response.Length;
        response.Raw(Encoding.UTF8.GetBytes(text.Trim()));
        try
        {
            var reader = new Utf8JsonReader(response.Content.Span[start..]);
            while (reader.Read())
            {
            }

            return true;
        }
        catch (JsonException)
        {
            response.Truncate(start);
            return response.String(text.Trim());
        }
    }
}
