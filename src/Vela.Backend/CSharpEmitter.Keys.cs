namespace Vela.Backend;

/// <summary>Writes the hash of the values that can be a key of a map or a set, which depends on a secret of the process.</summary>
internal sealed partial class CSharpEmitter
{
    // The program can declare a type or a field with one of these names.
    private const string RuntimeHash = "global::Vela.Runtime.VelaHash";
    private const string Equatable = "global::System.IEquatable";
    private const string Comparer = "global::System.Collections.Generic.EqualityComparer";

    /// <summary>The calls that prepare the comparers of the tuples that are keys, for the start of the program.</summary>
    private readonly SortedSet<string> _tupleKeys = new(StringComparer.Ordinal);

    /// <summary>Writes the hash of a type with fields, which C# would compute without a secret.</summary>
    private void EmitHash((string Code, VelaType Type)[] fields)
    {
        if (fields.Length != 0)
        {
            _writer.WriteLine($"public override int GetHashCode() => {CombineHashes(Array.ConvertAll(fields, field => HashOf(field.Code, field.Type)))};");
        }
    }

    /// <summary>
    /// Writes the equality of a struct and its hash. A struct that only has the hash is compared by reflection. The method is
    /// explicit because the struct can declare another <c>Equals</c>.
    /// </summary>
    private void EmitStructEquality(string name, (string Code, VelaType Type)[] fields)
    {
        var comparisons = fields.Select(field => $"{Comparer}<{CSharpType(field.Type)}>.Default.Equals(this.{field.Code}, other.{field.Code})");
        _writer.WriteLine($"bool {Equatable}<{name}>.Equals({name} other) => {string.Join(" && ", comparisons)};");
        _writer.WriteLine();
        _writer.WriteLine($"public override bool Equals(object obj) => obj is {name} other && {Comparer}<{name}>.Default.Equals(this, other);");
        _writer.WriteLine();
        EmitHash(fields);
    }

    /// <summary>Writes the hash of a variant. The case is the first position, because the fields of two cases can have the same values.</summary>
    private string HashOfVariant(AlgebraicVariant variant)
    {
        const int MaximumFields = 3;
        const string Case = "(int)__velaCase";
        var fields = variant.SlotNames.Select((slot, index) => HashOf(slot, variant.FieldTypes[index])).ToArray();
        return CombineHashes(fields.Length > MaximumFields ? [Case, CombineHashes(fields)] : [Case, .. fields]);
    }

    private string HashOf(string code, VelaType type)
    {
        if (type.Name == "Tuple")
        {
            return CombineHashes([.. type.TypeArguments.Select((element, index) => HashOf($"{code}.Item{index + 1}", element))]);
        }

        _ = AddTupleKeys(type);
        return $"{RuntimeHash}.Hash({code})";
    }

    private static string CombineHashes(ReadOnlySpan<string> values)
    {
        const int MaximumValues = 4;
        var code = string.Empty;
        while (!values.IsEmpty)
        {
            var count = Math.Min(values.Length, code.Length == 0 ? MaximumValues : MaximumValues - 1);
            var part = string.Join(", ", values[..count]!);
            code = $"{RuntimeHash}.Combine({(code.Length == 0 ? part : $"{code}, {part}")})";
            values = values[count..];
        }

        return code;
    }

    /// <summary>
    /// Prepares the comparers of the tuples in the type of a key when the program starts. Returns the calls for the ones that
    /// contain a parameter of a generic declaration, which only its code can make.
    /// </summary>
    private List<string> AddTupleKeys(VelaType type)
    {
        var calls = new List<string>();
        Add(type);
        return calls;

        void Add(VelaType key)
        {
            var isTuple = key.Name == "Tuple";
            if (!isTuple && key.Name is not ("Option" or "Result") && !_records.ContainsKey(key.Name) && !_enums.ContainsKey(key.Name) && !_objects.ContainsKey(key.Name))
            {
                return;
            }

            foreach (var argument in key.TypeArguments)
            {
                Add(argument);
            }

            if (!isTuple)
            {
                return;
            }

            var call = $"{RuntimeHash}.AddTuple<{string.Join(", ", key.TypeArguments.Select(CSharpType))}>()";
            if (HasGenericParameter(key))
            {
                calls.Add(call);
                return;
            }

            // The call is outside the text of the body that needs it.
            _sharedUses++;
            _tupleKeys.Add(call);
        }
    }

    /// <summary>Writes the creation of a collection after the calls that its keys need.</summary>
    private string CreateWithKeys(VelaType key, string creation) =>
        AddTupleKeys(key) is { Count: > 0 } calls ? $"({string.Join(" && ", calls)} ? {creation} : null!)" : creation;

    private bool HasGenericParameter(VelaType type) => type.IsUnknown || IsGenericParameter(type) || type.TypeArguments.Any(HasGenericParameter);

    private void EmitTupleKeys()
    {
        if (_tupleKeys.Count == 0)
        {
            return;
        }

        _writer.WriteLine("internal static class __VelaTupleKeys");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine("[global::System.Runtime.CompilerServices.ModuleInitializer]");
        _writer.WriteLine("internal static void Add()");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var call in _tupleKeys)
        {
            _writer.WriteLine(call + ";");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.Unindent();
        _writer.WriteLine("}");
    }
}
