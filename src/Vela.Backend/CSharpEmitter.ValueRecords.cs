using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the small records as C# structs. A record never changes, so a program cannot tell a copy from the original, and a
/// list then has the fields themselves, one record after another, and not references to objects.
/// </summary>
/// <remarks>
/// A struct cannot be written in one step when it is larger than a register. A variable that other tasks can use keeps the
/// record in an object, because a program that publishes a record in a variable gets all of its fields.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // Reading a record of this size costs less than following a reference. With more fields .NET keeps the copies in
    // memory, and each reference that a list copies has a cost of its own.
    private const int MaximumRecordFields = 4;
    private const int MaximumRecordBytes = 32;
    private const int MaximumRecordReferences = 2;
    private const string SelfCopy = "__velaSelf";

    private readonly Dictionary<string, RecordLayout?> _recordLayouts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _endlessRecords = new(StringComparer.Ordinal);

    // The statements of the function that is being written, and the names that its function values use.
    private IReadOnlyList<StatementSyntax>? _statements;
    private HashSet<string>? _capturedNames;

    /// <summary>Gets whether this program has records without a reference. Its libraries and gRPC need objects.</summary>
    private bool UsesValueRecords => _optimize && !_libraryMode && _semantic is null && !_coreModuleAliases.ContainsValue("vela.core.grpc");

    private bool IsValueRecord(VelaType type) => _records.ContainsKey(type.Name) && LayoutOf(type.Name) is not null;

    /// <summary>Returns the space that a record takes, or null when it is an object.</summary>
    private RecordLayout? LayoutOf(string key)
    {
        if (_recordLayouts.TryGetValue(key, out var known))
        {
            return known;
        }

        var record = _records[key];
        if (!UsesValueRecords || record.GenericNames.Length > 0 || record.Parameters.Length is 0 or > MaximumRecordFields)
        {
            return _recordLayouts[key] = null;
        }

        // Only an object can have itself inside. A record that is found again before its fields end does, and so does each one
        // that reaches it, so the result does not depend on which record comes first.
        _recordLayouts[key] = null;
        _ = _endlessRecords.Add(key);
        var isEndless = false;
        RecordLayout? layout = new(0, 0, 0);
        foreach (var field in record.Parameters)
        {
            var type = ResolveType(field.Type, [], field.Type.Span);
            if (LayoutOf(type) is not { } part)
            {
                layout = null;
                break;
            }

            isEndless |= _endlessRecords.Contains(type.Name);
            layout = layout.With(part);
        }

        if (!isEndless)
        {
            _ = _endlessRecords.Remove(key);
        }

        return _recordLayouts[key] = !isEndless && layout is { Fields: <= MaximumRecordFields, Bytes: <= MaximumRecordBytes, References: <= MaximumRecordReferences }
            ? layout
            : null;
    }

    private RecordLayout? LayoutOf(VelaType type)
    {
        if (_records.ContainsKey(type.Name))
        {
            return LayoutOf(type.Name) ?? RecordLayout.Reference;
        }

        if (_enums.TryGetValue(type.Name, out var enumeration))
        {
            return enumeration.IsAlgebraic ? null : new RecordLayout(1, 4, 0);
        }

        if (_objects.ContainsKey(type.Name))
        {
            return IsStruct(type) ? null : RecordLayout.Reference;
        }

        return type.Name switch
        {
            "Bool" => new RecordLayout(1, 1, 0),
            "Int" or "UInt" or "Float" or "Date" => new RecordLayout(1, 4, 0),
            "Long" or "Double" or "Instant" => new RecordLayout(1, 8, 0),
            "Decimal" or "Uuid" => new RecordLayout(1, 16, 0),
            "Double4" or "Mask4" => new RecordLayout(1, 32, 0),
            "Text" or "List" or "Array" or "HashMap" or "HashSet" => RecordLayout.Reference,
            _ => null
        };
    }

    /// <summary>Whether a value contains the fields of a record, so the default of its C# type is not a value of the program.</summary>
    private bool ContainsValueRecord(VelaType type, HashSet<string>? visited = null)
    {
        if (IsValueRecord(type) || type.TypeArguments.Any(argument => type.Name is "Option" or "Result" or "Tuple" && ContainsValueRecord(argument, visited)))
        {
            return true;
        }

        visited ??= new HashSet<string>(StringComparer.Ordinal);
        return IsStruct(type) ? visited.Add(type.Name) && ContainsValueRecord(_objects[type.Name].Parameters, _objects[type.Name].GenericNames, visited)
            : _enums.TryGetValue(type.Name, out var declaration) && declaration.IsAlgebraic && visited.Add(type.Name)
                && declaration.Syntax.Members.Any(member => ContainsValueRecord(member.Fields ?? [], [], visited));
    }

    private bool ContainsValueRecord(IReadOnlyList<ParameterSyntax> fields, string[] genericNames, HashSet<string>? visited = null) =>
        UsesValueRecords && fields.Any(field => ContainsValueRecord(ResolveType(field.Type, genericNames, field.Type.Span), visited));

    /// <summary>Whether a class has to keep the record of a field in an object, because several tasks can use the field.</summary>
    private bool IsSharedField(ObjectFieldSyntax field, ObjectDeclarationSyntax declaration, VelaType type) =>
        field.IsMutable && declaration.Kind == ObjectDeclarationKind.Class && IsValueRecord(type);

    /// <summary>Declares a variable with a record that a function value can change or read later, or returns false.</summary>
    private bool TryDeclareShared(VariableSymbol symbol, string name, string variable, string value)
    {
        if (!symbol.Mutable || !_hasClosures || !IsValueRecord(symbol.Type) || !IsCaptured(name))
        {
            return false;
        }

        FlushGroup();
        _writer.WriteLine($"var {variable} = new {SharedType(symbol.Type)}({value});");
        symbol.Shared = variable;
        symbol.CSharpCode = variable + ".Value";
        return true;
    }

    private static string SharedType(VelaType type) => $"VelaShared<{CSharpType(type)}>";

    private bool IsCaptured(string name)
    {
        if (_statements is null)
        {
            return true;
        }

        _capturedNames ??= [.. _statements.SelectMany(static statement => OperationTree.Walk(statement)).OfType<LambdaExpressionSyntax>()
            .SelectMany(static lambda => OperationTree.Walk(lambda.Body)).OfType<NameExpressionSyntax>().Select(static used => used.Identifier.Text)];
        return _capturedNames.Contains(name);
    }

    /// <summary>Starts a function with these statements, and with a scope that has its parameters.</summary>
    private void InspectStatements(IReadOnlyList<StatementSyntax>? statements, Scope? scope)
    {
        _statements = statements;
        _capturedNames = null;
        _functionScope = scope;
        _bodyVariables = null;
    }

    /// <param name="Fields">The values that it has, also inside other records.</param>
    /// <param name="Bytes">Its size, without the space that aligns the last field.</param>
    /// <param name="References">How many of the values are references.</param>
    private sealed record RecordLayout(int Fields, int Bytes, int References)
    {
        public static readonly RecordLayout Reference = new(1, 8, 1);

        public RecordLayout With(RecordLayout next)
        {
            // Every value starts at a multiple of its size, up to eight.
            var alignment = next.Fields == 0 ? 1 : Math.Min(8, next.Bytes / next.Fields);
            return new RecordLayout(Fields + next.Fields, ((Bytes + alignment - 1) / alignment * alignment) + next.Bytes, References + next.References);
        }
    }
}
