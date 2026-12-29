using System.Globalization;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitYaml(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        if (call.TypeArguments.Count != 1 || arguments.Length != 1)
        {
            Report("VEL3006", call.Span, $"Expected yaml.{operation.Text}<T>(text).");
            return new(VelaType.Unknown, "default");
        }

        const string api = "global::Vela.Yaml.VelaYaml";
        var type = ResolveWrittenType(call.TypeArguments[0], call.Span);
        var nodes = 0;
        var isReported = false;
        var active = new HashSet<string>(StringComparer.Ordinal);
        var read = CountContract(Reader(type, "__root", 0), call.Span);
        // A text can have several documents, and each one is a value of the type.
        var (method, result) = operation.Text == "deserialize_all" ? ("DeserializeAll", new VelaType("List", [type])) : ("Deserialize", type);
        return EmitCoreFunction(call, operation, arguments, new VelaType("Option", [result]), [VelaType.Text],
            v => $"{api}.{method}<{CSharpType(type)}>({v[0]}, static __root => {read})");

        static bool Bounded(VelaType value)
        {
            var count = 0;
            bool Visit(VelaType type, int level) => ++count <= 2048 && level <= 32 &&
                type.TypeArguments.All(t => Visit(t, level + 1));
            return Visit(value, 0);
        }

        string Reader(VelaType current, string value, int depth, RecordFieldSyntax? member = null)
        {
            if (++nodes > 2048 || depth > 32 || _sizeError is not null || !Bounded(current))
            {
                if (!isReported)
                {
                    isReported = true;
                    Report("VEL3045", call.Span, "YAML contract exceeds 2048 nodes or 32 nested levels.");
                }

                return "default";
            }

            var arg = "__yaml" + depth.ToString(CultureInfo.InvariantCulture);
            var name = CSharpType(current);
            switch (current.Name)
            {
                case "Text":
                    var required = member?.Attributes?.Any(a => a.Name.Text == "required") == true;
                    var max = member?.Attributes?.Where(a => a.Name.Text == "max_length").Select(MaxLength).Min();
                    return $"{api}.Text({value}, {(required ? "true" : "false")}, {(max ?? int.MaxValue).ToString(CultureInfo.InvariantCulture)})";
                case "Int": case "Long": case "UInt": case "Double": case "Float": case "Decimal":
                case "Bool": case "Date": case "Instant": case "Uuid": case "Bytes": case "Secret":
                    return $"{api}.ReadScalar<{name}, {JsonFormat(current, call.Span)}>({value})";
                case "Option" when current.TypeArguments is [var inner]:
                    return $"{api}.Optional<{CSharpType(inner)}>({value}, static {arg} => {Reader(inner, arg, depth + 1, member)})";
                case "List" or "Array" when current.TypeArguments is [var item]:
                    return $"new {name}({api}.Sequence<{CSharpType(item)}>({value}, static {arg} => {Reader(item, arg, depth + 1)}))";
                case "HashMap" when current.TypeArguments is [{ Name: "Text" }, var mapped]:
                    return $"{api}.Map<{CSharpType(mapped)}>({value}, static {arg} => {Reader(mapped, arg, depth + 1)})";
            }

            if (!_records.TryGetValue(current.Name, out var record) || record.GenericNames.Length != current.TypeArguments.Count ||
                !active.Add(name))
            {
                Report("VEL3045", call.Span, $"Unsupported or recursive YAML type '{current}'.");
                return "default";
            }

            var substitutions = CreateGenericSubstitutions(record.GenericNames, current.TypeArguments.ToArray());
            var fields = new List<string>();
            foreach (var field in record.Syntax.Members.OfType<RecordFieldSyntax>())
            {
                if (field.Visibility?.Text is "private" or "internal")
                {
                    Report("VEL3045", field.Span, $"YAML cannot assign non-public field '{field.Identifier.Text}'.");
                }

                var fieldType = FieldType(field.Type, record.GenericNames, substitutions);
                fields.Add(Reader(fieldType, $"{arg}.Take({QuoteString(field.Identifier.Text)})", depth + 1, field));
            }

            active.Remove(name);
            return $"{api}.Record<{name}>({value}, static {arg} => new {name}({string.Join(", ", fields)}))";
        }
    }
}
