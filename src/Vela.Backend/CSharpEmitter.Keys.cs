namespace Vela.Backend;

/// <summary>Writes the hash of the values that can be a key of a map or a set, which depends on a secret of the process.</summary>
internal sealed partial class CSharpEmitter
{
    // A field of the type can have the name of the class.
    private const string RuntimeHash = "global::Vela.Runtime.VelaHash";

    /// <summary>The comparers of the types of tuples that are keys, by their C# type.</summary>
    private readonly Dictionary<string, string> _tupleComparers = new(StringComparer.Ordinal);

    /// <summary>Writes the hash of a type with fields, which C# would compute without a secret.</summary>
    private void EmitHash((string Code, VelaType Type)[] fields)
    {
        if (fields.Length != 0)
        {
            _writer.WriteLine($"public override int GetHashCode() => {CombineHashes(Array.ConvertAll(fields, field => HashOf(field.Code, field.Type)))};");
        }
    }

    private string HashOf(string code, VelaType type)
    {
        if (type.Name == "Tuple")
        {
            return CombineHashes([.. type.TypeArguments.Select((element, index) => HashOf($"{code}.Item{index + 1}", element))]);
        }

        AddTupleComparers(type);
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
    /// Writes a comparer for a tuple that is a key, or that an <c>Option</c> or a <c>Result</c> contains. One whose types are
    /// only known when a generic function is called uses a slower comparer of the runtime.
    /// </summary>
    private void AddTupleComparers(VelaType type)
    {
        if (type.Name is "Option" or "Result")
        {
            foreach (var argument in type.TypeArguments)
            {
                AddTupleComparers(argument);
            }
        }
        else if (type.Name == "Tuple" && !HasGenericParameter(type))
        {
            // The comparer is outside the text of the body that needs it.
            _sharedUses++;
            var tuple = CSharpType(type);
            if (!_tupleComparers.ContainsKey(tuple))
            {
                _tupleComparers.Add(tuple, HashOf("key", type));
            }
        }
    }

    private bool HasGenericParameter(VelaType type) => type.IsUnknown || IsGenericParameter(type) || type.TypeArguments.Any(HasGenericParameter);

    private void EmitTupleComparers()
    {
        if (_tupleComparers.Count == 0)
        {
            return;
        }

        var index = 0;
        foreach (var (tuple, hash) in _tupleComparers)
        {
            _writer.WriteLine($"internal sealed class __VelaTupleComparer{index++} : global::Vela.Runtime.VelaTupleComparer<{tuple}>");
            _writer.WriteLine("{");
            _writer.WriteLine($"    public override int GetHashCode({tuple} key) => {hash};");
            _writer.WriteLine("}");
            _writer.WriteLine();
        }

        _writer.WriteLine("internal static class __VelaTupleComparers");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine("[global::System.Runtime.CompilerServices.ModuleInitializer]");
        _writer.WriteLine("internal static void Add()");
        _writer.WriteLine("{");
        for (index = 0; index < _tupleComparers.Count; index++)
        {
            _writer.WriteLine($"    {RuntimeHash}.Add(new __VelaTupleComparer{index}());");
        }

        _writer.WriteLine("}");
        _writer.Unindent();
        _writer.WriteLine("}");
    }
}
