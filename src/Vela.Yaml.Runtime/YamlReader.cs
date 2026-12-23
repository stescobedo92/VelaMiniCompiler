using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Vela.Yaml;

/// <summary>
/// Reads the documents of a YAML text. It looks for the scalar at a path, or writes a document as JSON. An alias reads its
/// node again, so it copies nothing.
/// </summary>
internal sealed partial class YamlReader(string[] path, bool nested, Utf8JsonWriter? writer) : IDisposable
{
    private const int MaximumText = 1_048_576;
    private const int MaximumDepth = 32;

    // The nodes and characters that aliases can add. A few lines of aliases to aliases can describe billions of
    // them, so they cannot add more than a text without aliases can have. All the documents of a text share the limit.
    private const int MaximumExpansion = MaximumText;
    private const string StandardTag = "tag:yaml.org,2002:";

    private readonly List<int> _documents = [];

    // A list of this size goes to the heap of large objects, and each one that is left there costs a full collection.
    private Node[] _nodes = ArrayPool<Node>.Shared.Rent(64);
    private int _count;
    private int _aliasLevel;
    private int _expansion;

    private enum NodeKind : byte
    {
        /// <summary>A scalar without a tag or quotes. Its text decides its type.</summary>
        Plain,

        /// <summary>The key <c>&lt;&lt;</c> without a tag or quotes. As a value it is a text.</summary>
        Merge,
        Text,
        Integer,
        Float,
        Boolean,
        Null,
        Alias,
        Mapping,
        Sequence,
        End
    }

    /// <summary>Gets the number of documents.</summary>
    public int Documents => _documents.Count;

    /// <summary>Gets the scalar at the path, after <see cref="Read"/>.</summary>
    public string? Hit { get; private set; }

    /// <summary>Reads the structure of every document. It returns whether the text is YAML, its aliases exist and its tags are known.</summary>
    public bool Load(string yaml)
    {
        if (yaml.Length > MaximumText)
        {
            return false;
        }

        using var text = new StringReader(yaml);
        var parser = new Parser(text);
        var open = new Stack<int>();
        Dictionary<AnchorName, int>? anchors = null;
        try
        {
            while (parser.MoveNext())
            {
                var index = _count;
                Node node;
                switch (parser.Current)
                {
                    case DocumentStart:
                        // Each document has its own anchors.
                        anchors?.Clear();
                        _documents.Add(index);
                        continue;
                    case Scalar scalar when KindOf(scalar) is { } kind:
                        node = new(kind, 0, scalar.Value);
                        break;
                    case AnchorAlias alias when anchors is not null && anchors.TryGetValue(alias.Value, out var target):
                        // The same name can be declared again later, so the alias keeps the node that it means here.
                        node = new(NodeKind.Alias, target, null);
                        break;
                    case MappingStart mapping when IsStandard(mapping.Tag, "map") && open.Count <= MaximumDepth:
                        open.Push(index);
                        node = new(NodeKind.Mapping, 0, null);
                        break;
                    case SequenceStart sequence when IsStandard(sequence.Tag, "seq") && open.Count <= MaximumDepth:
                        open.Push(index);
                        node = new(NodeKind.Sequence, 0, null);
                        break;
                    case MappingEnd or SequenceEnd:
                        var start = open.Pop();
                        _nodes[start] = _nodes[start] with { Target = index };
                        node = new(NodeKind.End, 0, null);
                        break;
                    case NodeEvent or AnchorAlias:
                        return false;
                    default:
                        continue;
                }

                if (parser.Current is NodeEvent { Anchor.IsEmpty: false } anchored)
                {
                    (anchors ??= [])[anchored.Anchor] = index;
                }

                if (index == _nodes.Length)
                {
                    var larger = ArrayPool<Node>.Shared.Rent(index * 2);
                    _nodes.AsSpan().CopyTo(larger);
                    ArrayPool<Node>.Shared.Return(_nodes, clearArray: true);
                    _nodes = larger;
                }

                _nodes[_count++] = node;
            }

            return true;
        }
        // The parser uses the second one for some texts that are not YAML, such as "- - - z: '".
        catch (Exception exception) when (exception is YamlException or InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        // The pool would keep the texts of the document in memory.
        _nodes.AsSpan(0, _count).Clear();
        ArrayPool<Node>.Shared.Return(_nodes);
        (_nodes, _count) = ([], 0);
    }

    /// <summary>Reads one document. It returns whether every node of it is valid.</summary>
    public bool Read(int document)
    {
        var root = _documents[document];
        return (writer is not null || _nodes[root].Kind == NodeKind.Mapping) && ReadNode(root, 0, writer is null) >= 0;
    }

    /// <summary>Reads a node and returns the position after it, or -1 when it is not valid.</summary>
    private int ReadNode(int index, int depth, bool matches)
    {
        var node = _nodes[index];
        if (depth > MaximumDepth || (node.Kind is NodeKind.Mapping or NodeKind.Sequence && depth > 0 && !nested) || !Spend(1 + (node.Text?.Length ?? 0)))
        {
            return -1;
        }

        switch (node.Kind)
        {
            case NodeKind.Alias:
                _aliasLevel++;
                var end = ReadNode(node.Target, depth, matches);
                _aliasLevel--;
                return end < 0 ? -1 : index + 1;
            case NodeKind.Mapping:
                writer?.WriteStartObject();
                if (!ReadEntries(index, depth, matches, new HashSet<string>(StringComparer.Ordinal), null))
                {
                    return -1;
                }

                writer?.WriteEndObject();
                return node.Target + 1;
            case NodeKind.Sequence:
                writer?.WriteStartArray();
                index++;
                for (var item = 0; index < node.Target; item++)
                {
                    index = ReadNode(index, depth + 1, matches && depth < path.Length && item.ToString(CultureInfo.InvariantCulture) == path[depth]);
                    if (index < 0)
                    {
                        return -1;
                    }
                }

                writer?.WriteEndArray();
                return node.Target + 1;
            default:
                if (!WriteScalar(node.Kind, node.Text!))
                {
                    return -1;
                }

                if (matches && depth == path.Length)
                {
                    Hit = node.Text;
                }

                return index + 1;
        }
    }

    /// <summary>Reads the entries of a mapping. It returns whether they are valid.</summary>
    /// <param name="mapping">The position of the mapping.</param>
    /// <param name="depth">The level of the mapping.</param>
    /// <param name="matches">Whether the path goes through the mapping.</param>
    /// <param name="keys">The keys that the result already has.</param>
    /// <param name="own">The keys of a mapping that is merged into another one. Its repeated keys are errors, and the ones of the result are not.</param>
    private bool ReadEntries(int mapping, int depth, bool matches, HashSet<string> keys, HashSet<string>? own)
    {
        var end = _nodes[mapping].Target;
        var merged = -1;
        for (var index = mapping + 1; index < end;)
        {
            var (kind, _, key) = _nodes[index++];
            if (kind == NodeKind.Merge)
            {
                if (merged >= 0)
                {
                    return false;
                }

                merged = index;
                index = After(index);
            }
            else if (key is null || kind is not (NodeKind.Plain or NodeKind.Text) || !Spend(1 + key.Length) || own?.Add(key) == false)
            {
                return false;
            }
            else if (keys.Add(key))
            {
                writer?.WritePropertyName(key);
                index = ReadNode(index, depth + 1, matches && depth < path.Length && key == path[depth]);
                if (index < 0)
                {
                    return false;
                }
            }
            else if (own is not null)
            {
                index = After(index);
            }
            else
            {
                return false;
            }
        }

        // The keys of the mapping come first wherever "<<" is, because they replace the merged ones.
        return merged < 0 || Merge(merged, depth, matches, keys, 0);
    }

    /// <summary>Adds the entries of a mapping, or of a list of them, whose keys the result does not have.</summary>
    private bool Merge(int index, int depth, bool matches, HashSet<string> keys, int items)
    {
        // Everything that is merged counts as an expansion, because it is read again.
        if (++_aliasLevel > MaximumDepth || !Spend(1))
        {
            return false;
        }

        var node = _nodes[index];
        var isValid = node.Kind switch
        {
            NodeKind.Alias => Merge(node.Target, depth, matches, keys, items),
            NodeKind.Mapping => ReadEntries(index, depth, matches, keys, new HashSet<string>(StringComparer.Ordinal)),
            NodeKind.Sequence when items == 0 => MergeItems(index + 1, node.Target),
            _ => false
        };
        _aliasLevel--;
        return isValid;

        bool MergeItems(int item, int end)
        {
            for (; item < end; item = After(item))
            {
                if (!Merge(item, depth, matches, keys, 1))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private int After(int index) => _nodes[index] is { Kind: NodeKind.Mapping or NodeKind.Sequence } node ? node.Target + 1 : index + 1;

    private bool Spend(int cost) => _aliasLevel == 0 || (_expansion += cost) <= MaximumExpansion;

    /// <summary>Returns whether a node has no tag, or the one that says what it already is.</summary>
    private static bool IsStandard(TagName tag, string name) =>
        tag.IsEmpty || tag.IsNonSpecific || (tag.Value.StartsWith(StandardTag, StringComparison.Ordinal) && tag.Value.AsSpan(StandardTag.Length).SequenceEqual(name));

    /// <summary>Returns what the tag or the quotes of a scalar say, or null when the tag is not one of YAML.</summary>
    private static NodeKind? KindOf(Scalar scalar)
    {
        var tag = scalar.Tag;
        if (tag.IsEmpty)
        {
            return scalar.Style != ScalarStyle.Plain ? NodeKind.Text : scalar.Value == "<<" ? NodeKind.Merge : NodeKind.Plain;
        }

        return IsStandard(tag, "str") ? NodeKind.Text : IsStandard(tag, "int") ? NodeKind.Integer : IsStandard(tag, "float") ? NodeKind.Float
            : IsStandard(tag, "bool") ? NodeKind.Boolean : IsStandard(tag, "null") ? NodeKind.Null : null;
    }

    /// <summary>Writes a scalar. It returns false when the text is not a value of the type that its tag says.</summary>
    private bool WriteScalar(NodeKind kind, string text)
    {
        switch (kind)
        {
            case NodeKind.Null: return WriteNull(text);
            case NodeKind.Boolean: return WriteBoolean(text);
            case NodeKind.Float: return WriteNumber(text);
            case NodeKind.Integer: return text.AsSpan().IndexOfAny(".eE") < 0 && WriteNumber(text);
            case NodeKind.Plain when WriteNull(text) || WriteBoolean(text) || WriteNumber(text): return true;
            default:
                writer?.WriteStringValue(text);
                return true;
        }
    }

    private bool WriteNull(string text)
    {
        if (text is not ("" or "~" or "null" or "Null" or "NULL"))
        {
            return false;
        }

        writer?.WriteNullValue();
        return true;
    }

    private bool WriteBoolean(string text)
    {
        var isTrue = text is "true" or "True" or "TRUE";
        if (!isTrue && text is not ("false" or "False" or "FALSE"))
        {
            return false;
        }

        writer?.WriteBooleanValue(isTrue);
        return true;
    }

    private bool WriteNumber(string text)
    {
        // Most texts end here, without the regular expression.
        if (text.Length == 0 || (!char.IsAsciiDigit(text[0]) && text[0] != '-') || !JsonNumber().IsMatch(text))
        {
            return false;
        }

        writer?.WriteRawValue(text);
        return true;
    }

    [GeneratedRegex(@"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?\z", RegexOptions.NonBacktracking)]
    private static partial Regex JsonNumber();

    /// <param name="Kind">What the node is.</param>
    /// <param name="Target">The node of an alias, or the end of a mapping or a sequence.</param>
    /// <param name="Text">The text of a scalar.</param>
    private readonly record struct Node(NodeKind Kind, int Target, string? Text);
}
