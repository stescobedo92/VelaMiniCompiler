using Vela.Runtime;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Vela.Yaml;

public static class VelaYaml
{
    // Only a single flat string mapping is accepted. Never materialize arbitrary CLR objects or resolve aliases.
    public static Option<string> Get(string yaml, string key)
    {
        if (yaml.Length > 1_048_576)
        {
            return Option.None<string>();
        }

        using var reader = new StringReader(yaml);
        var parser = new Parser(reader);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        string? result = null;
        try
        {
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            var mapping = parser.Consume<MappingStart>();
            if (!mapping.Anchor.IsEmpty || !mapping.Tag.IsEmpty)
            {
                return Option.None<string>();
            }

            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var field = parser.Consume<Scalar>();
                var value = parser.Consume<Scalar>();
                if (!field.Tag.IsEmpty || !value.Tag.IsEmpty || !field.Anchor.IsEmpty || !value.Anchor.IsEmpty ||
                    !keys.Add(field.Value))
                {
                    return Option.None<string>();
                }

                if (field.Value == key)
                {
                    result = value.Value;
                }
            }

            parser.Consume<DocumentEnd>();
            parser.Consume<StreamEnd>();
            return result is null ? Option.None<string>() : Option.Some(result);
        }
        catch (YamlException)
        {
            return Option.None<string>();
        }
    }
}
