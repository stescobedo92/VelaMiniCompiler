using System.Globalization;
using Vela.Runtime;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Vela.Yaml;

public static class VelaYaml
{
    public static Option<string> Get(string yaml, string key) => Read(yaml, [key], nested: false);

    public static Option<string> GetPath(string yaml, string path) =>
        path.Length is 0 or > 4096 ? Option.None<string>() : Read(yaml, path.Split('.'), nested: true);

    // Validate the entire document, even after a hit. Do not materialize objects, tags or aliases.
    private static Option<string> Read(string yaml, string[] path, bool nested)
    {
        if (yaml.Length > 1_048_576 || path.Length > 32 || (nested && path.Any(string.IsNullOrEmpty)))
        {
            return Option.None<string>();
        }

        using var reader = new StringReader(yaml);
        var parser = new Parser(reader);
        string? result = null;
        try
        {
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            if (!parser.Accept<MappingStart>(out _) || !ReadNode(0, true))
            {
                return Option.None<string>();
            }

            parser.Consume<DocumentEnd>();
            parser.Consume<StreamEnd>();
            return result is null ? Option.None<string>() : Option.Some(result);
        }
        catch (YamlException)
        {
            return Option.None<string>();
        }

        bool ReadNode(int depth, bool matches)
        {
            if (depth > 32 || parser.Current is not NodeEvent node || !node.Anchor.IsEmpty || !node.Tag.IsEmpty)
            {
                return false;
            }

            if (parser.TryConsume<Scalar>(out var scalar))
            {
                if (matches && depth == path.Length)
                {
                    result = scalar.Value;
                }

                return true;
            }

            if (depth != 0 && !nested)
            {
                return false;
            }

            if (parser.TryConsume<MappingStart>(out _))
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var key = parser.Consume<Scalar>();
                    if (!key.Anchor.IsEmpty || !key.Tag.IsEmpty || !keys.Add(key.Value) ||
                        !ReadNode(depth + 1, matches && depth < path.Length && key.Value == path[depth]))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (!parser.TryConsume<SequenceStart>(out _))
            {
                return false;
            }

            var index = 0;
            while (!parser.TryConsume<SequenceEnd>(out _))
            {
                if (!ReadNode(depth + 1, matches && depth < path.Length && index.ToString(CultureInfo.InvariantCulture) == path[depth]))
                {
                    return false;
                }

                index++;
            }

            return true;
        }
    }
}
