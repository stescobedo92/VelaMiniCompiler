using System.Text;

namespace Vela.Http.Graphql;

/// <summary>Writes a schema in the schema definition language, for code generators and for review.</summary>
internal static class GraphqlSdl
{
    public static string Write(GraphqlModel model)
    {
        var output = new StringBuilder();
        GraphqlType?[] roots = [model.Query, model.Mutation, model.Subscription];
        foreach (var type in roots.Concat(model.Types.Except(roots)))
        {
            if (type is null || type.Name!.StartsWith("__", StringComparison.Ordinal) || GraphqlScalars.IsStandard(type))
            {
                continue;
            }

            if (output.Length != 0)
            {
                output.Append('\n');
            }

            Describe(output, type.Description, "");
            switch (type.Kind)
            {
                case GraphqlKind.Scalar:
                    output.Append("scalar ").Append(type.Name).Append('\n');
                    break;
                case GraphqlKind.Union:
                    output.Append("union ").Append(type.Name).Append(" = ").AppendJoin(" | ", type.Members!.Value.Select(static member => member.Name)).Append('\n');
                    break;
                case GraphqlKind.Enum:
                    output.Append("enum ").Append(type.Name).Append(" {\n");
                    foreach (var value in type.Values)
                    {
                        Describe(output, value.Description, "  ");
                        output.Append("  ").Append(value.Name);
                        Deprecate(output, value.Deprecation);
                        output.Append('\n');
                    }

                    output.Append("}\n");
                    break;
                case GraphqlKind.InputObject:
                    output.Append("input ").Append(type.Name).Append(" {\n");
                    foreach (var field in type.Inputs!.Value)
                    {
                        Describe(output, field.Description, "  ");
                        output.Append("  ").Append(field.Name).Append(": ").Append(field.Type);
                        Deprecate(output, field.Deprecation);
                        output.Append('\n');
                    }

                    output.Append("}\n");
                    break;
                default:
                    output.Append("type ").Append(type.Name).Append(" {\n");
                    foreach (var field in model.FieldsOf(type))
                    {
                        WriteField(output, field);
                    }

                    output.Append("}\n");
                    break;
            }
        }

        return output.ToString();
    }

    private static void WriteField(StringBuilder output, GraphqlField field)
    {
        Describe(output, field.Description, "  ");
        output.Append("  ").Append(field.Name);
        if (field.Arguments.Length != 0)
        {
            // Documented arguments need a line each.
            var hasLines = field.Arguments.Any(static argument => argument.Description is not null);
            output.Append(hasLines ? "(\n" : "(");
            for (var index = 0; index < field.Arguments.Length; index++)
            {
                var argument = field.Arguments[index];
                if (hasLines)
                {
                    Describe(output, argument.Description, "    ");
                    output.Append("    ");
                }
                else if (index != 0)
                {
                    output.Append(", ");
                }

                output.Append(argument.Name).Append(": ").Append(argument.Type);
                Deprecate(output, argument.Deprecation);
                output.Append(hasLines ? "\n" : "");
            }

            output.Append(hasLines ? "  )" : ")");
        }

        output.Append(": ").Append(field.Type);
        Deprecate(output, field.Deprecation);
        output.Append('\n');
    }

    private static void Describe(StringBuilder output, string? description, string indentation)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return;
        }

        output.Append(indentation).Append("\"\"\"\n");
        foreach (var line in description.Trim().ReplaceLineEndings("\n").Split('\n'))
        {
            output.Append(line.Length == 0 ? "" : indentation).Append(line.Replace("\"\"\"", "\\\"\"\"", StringComparison.Ordinal)).Append('\n');
        }

        output.Append(indentation).Append("\"\"\"\n");
    }

    private static void Deprecate(StringBuilder output, string? reason)
    {
        if (reason is null)
        {
            return;
        }

        using var text = new GraphqlResponse("");
        text.String(reason);
        output.Append(" @deprecated(reason: ").Append(Encoding.UTF8.GetString(text.Content.Span)).Append(')');
    }
}
