using System.Diagnostics.CodeAnalysis;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Resolves the names of types and constants, which each module declares in its own namespace.</summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>
    /// The C# types that generated code names without a namespace. A Vela type with one of these names gets its own
    /// name in C#, because it would hide the type that the generated code needs.
    /// </summary>
    private static readonly HashSet<string> HostTypes = new(StringComparer.Ordinal)
    {
        "Action", "App", "AppContext", "AppResponse", "AppScope", "AppTest", "Array", "Attribute", "BitSet", "Boolean",
        "Console", "Contract", "Convert", "DateOnly", "DBNull", "Decimal", "Double", "Enum", "Environment", "EqualityComparer",
        "Exception", "FormattableString", "Func", "GraphqlEnum", "GraphqlEnumInput", "GraphqlInputObject",
        "GraphqlNoArguments", "GraphqlObject", "GraphqlOutput", "GraphqlProperty", "GraphqlRoot", "GraphqlScalars",
        "GraphqlSubscription", "GraphqlUnion", "GraphqlVariant", "GrpcCall", "GrpcClient", "GrpcCodec",
        "GrpcDefinition", "GrpcEndpoint", "GrpcError", "GrpcKind", "GrpcServer", "GrpcStreamCall", "Guid", "GuiControl",
        "GuiForm", "HashCode", "HashSet", "HttpServer", "IEquatable", "IVelaJson", "IVelaKeys", "Index",
        "InvalidOperationException", "Lazy", "LinkedList", "List", "Math", "Memory", "Object", "Option",
        "PriorityQueue", "Progress", "ProtoBytes", "ProtoEmpty",
        "ProtoException", "ProtoFields", "ProtoMessage", "ProtoReader", "ProtoWire", "ProtoWriter", "Program", "Queue",
        "Range", "ReadOnlyMemory", "ReadOnlySpan", "Result", "RingBuffer", "SortedSet", "Span", "Stack", "String", "StringBuilder",
        "StringComparer", "System", "Task", "TcpConnection", "Tuple", "Type", "ValueType", "View", "Void",

        // The members of the struct that does the work of a function value.
        "Invoke", "InvokeBoth", "IsSmall",

        // The generated code discards values with it.
        "_"
    };

    /// <summary>The members that every C# type inherits, so a member of a Vela type cannot have the same name and form.</summary>
    private static readonly HashSet<string> InheritedMembers = new(StringComparer.Ordinal)
    {
        "Equals", "Finalize", "GetHashCode", "GetType", "MemberwiseClone", "ReferenceEquals", "ToString"
    };

    /// <summary>The members that C# adds to a record.</summary>
    private static readonly HashSet<string> RecordMembers = new(StringComparer.Ordinal)
    {
        "Clone", "Deconstruct", "EqualityContract", "PrintMembers"
    };

    /// <summary>
    /// Whether a type, a function or a variable needs another name in C#: the generated code uses this one, or C# gives a
    /// member with it to every type or record, which cannot be inside a type with the same name.
    /// </summary>
    internal static bool IsHostType(string name) =>
        HostTypes.Contains(name) || InheritedMembers.Contains(name) || RecordMembers.Contains(name)
        || name.StartsWith("Vela", StringComparison.Ordinal) || name.StartsWith("IVela", StringComparison.Ordinal)
        || name.StartsWith("__vela", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reports the members of a type that repeat a name, or that hide a member that C# gives to every type.</summary>
    private void ValidateMemberNames(StatementSyntax declaration, SyntaxToken type)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, parameterCount) in DeclaredMembers.Of(declaration))
        {
            if (!names.Add(name.Text))
            {
                Report("VEL3000", name.Span, $"Duplicate member '{name.Text}' in '{type.Text}'.", "Give each field and method of a type a different name.");
            }
            else if ((InheritedMembers.Contains(name.Text) && parameterCount is null or 0)
                || (declaration is RecordDeclarationSyntax && RecordMembers.Contains(name.Text)))
            {
                Report("VEL3000", name.Span, $"'{name.Text}' cannot be the name of a member of '{type.Text}'.", "Every type already has a member with this name. Choose another one.");
            }
        }
    }

    /// <summary>The C# name of a parameter. Calls with named arguments use it, so it cannot depend on the scope.</summary>
    private static string ParameterName(ParameterSyntax parameter) =>
        IsHostType(parameter.Identifier.Text) ? $"{parameter.Identifier.Text}__2" : EscapeIdentifier(parameter.Identifier.Text);

    private TypeSymbol? FindDeclaredType(string key) =>
        _records.TryGetValue(key, out var record) ? record
        : _objects.TryGetValue(key, out var declaration) ? declaration
        : _enums.GetValueOrDefault(key);

    private VelaType DeclaredType(SyntaxToken declaration) =>
        new(_modules.TypeKey(declaration), displayName: _modules.DisplayName(declaration));

    /// <summary>Returns the key named by <c>Type</c> or <c>alias.Type</c>, or its text when no module declares it.</summary>
    private string DeclaredTypeKey(NamedTypeSyntax named) =>
        named.Qualifier is null ? _modules.TypeKey(named.Identifier)
        : _modules.ResolveAlias(named.Qualifier) is { } module ? _modules.TypeKey(module, named.Identifier) ?? string.Empty
        : string.Empty;

    private VelaType? ResolveDeclaredType(NamedTypeSyntax named, string key, VelaType[] arguments)
    {
        if (FindDeclaredType(key) is not { } symbol)
        {
            return null;
        }

        ReferenceType(named.Identifier, key);
        return symbol.ToType(arguments);
    }

    private VelaType ResolveQualifiedType(NamedTypeSyntax named, VelaType[] arguments)
    {
        var alias = named.Qualifier!;
        if (_modules.ResolveAlias(alias) is not { } module)
        {
            Report("VEL3044", alias.Span, $"Unknown module '{alias.Text}'.", "Include the module in this file and qualify the type with its alias.");
            return VelaType.Unknown;
        }

        if (_modules.TypeKey(module, named.Identifier) is { } key && ResolveDeclaredType(named, key, arguments) is { } type)
        {
            return type;
        }

        Report("VEL3044", named.Identifier.Span, $"Module '{module}' has no type '{named.Identifier.Text}'.");
        return VelaType.Unknown;
    }

    /// <summary>Returns the module that <paramref name="receiver"/> names through an alias of this file, or null.</summary>
    private string? ResolveModule(ExpressionSyntax receiver, Scope scope) =>
        receiver is NameExpressionSyntax alias && !scope.TryLookup(alias.Identifier.Text, out _)
            ? _modules.ResolveAlias(alias.Identifier)
            : null;

    /// <summary>
    /// Whether a name before a call means a module of the library or a package. It does also when a variable has that name.
    /// </summary>
    private bool IsLibrary(ExpressionSyntax receiver) => receiver is NameExpressionSyntax { Identifier.Text: var alias }
        && (_coreModuleAliases.ContainsKey(alias) || _importsByAlias.ContainsKey(alias) || _sourcePackageAliases.ContainsKey(alias));

    /// <summary>Returns the enum that <c>Enum</c> or <c>alias.Enum</c> names before a member, or null.</summary>
    private EnumSymbol? ResolveEnum(ExpressionSyntax receiver, Scope scope, out SyntaxToken name)
    {
        string? key = null;
        switch (receiver)
        {
            case NameExpressionSyntax simple:
                name = simple.Identifier;

                // A local with that name is what the program means when several imports also declare it.
                key = scope.TryLookup(name.Text, out _) ? _modules.TypeKeyIfClear(name) : _modules.TypeKey(name);
                break;
            case MemberAccessExpressionSyntax qualified when ResolveModule(qualified.Receiver, scope) is { } module:
                name = qualified.Member;
                key = _modules.TypeKey(module, name);
                break;
            default:
                name = null!;
                break;
        }

        return key is null ? null : _enums.GetValueOrDefault(key);
    }

    /// <summary>
    /// Whether <paramref name="receiver"/> names an enum in a case. A case over an enum refers to the type of its value, so a
    /// variable or another enum with that name does not matter.
    /// </summary>
    private bool IsCaseQualifier(ExpressionSyntax receiver, EnumSymbol symbol, [NotNullWhen(true)] out SyntaxToken? name)
    {
        name = receiver switch
        {
            NameExpressionSyntax simple when simple.Identifier.Text == symbol.Syntax.Identifier.Text => simple.Identifier,
            MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax alias } qualified
                when _modules.ResolveAlias(alias.Identifier) is { } module && _modules.TypeKey(module, qualified.Member) == symbol.Key => qualified.Member,
            _ => null
        };
        return name is not null;
    }

    /// <summary>Whether a variable with the name of an enum is what <c>name.member</c> reads: it has the member, or only it can have it.</summary>
    private bool HidesEnum(VariableSymbol variable, EnumSymbol symbol, string member) =>
        !variable.Type.IsSameAs(symbol.ToType()) && (HasField(variable.Type, member) || symbol.Syntax.Members.All(candidate => candidate.Identifier.Text != member));

    private bool HasField(VelaType type, string name) =>
        _records.TryGetValue(type.Name, out var record) ? record.Syntax.Members.OfType<RecordFieldSyntax>().Any(field => field.Identifier.Text == name)
        : _objects.TryGetValue(type.Name, out var symbol) && symbol.Syntax.Members.OfType<ObjectFieldSyntax>().Any(field => field.Identifier.Text == name);

    /// <summary>Returns the enum of a value, or null. A type parameter can have the name of an enum.</summary>
    private EnumSymbol? EnumOf(VelaType type) => IsGenericParameter(type) ? null : _enums.GetValueOrDefault(type.Name);

    /// <summary>
    /// Returns the C# name of a member of an enum, or of the function that creates a variant. It starts at the root because
    /// a variable or a field can have the name of the enum, and C# would read a member of that value instead.
    /// </summary>
    private static string EnumMemberCode(EnumSymbol symbol, string member) => $"global::Vela.Generated.{EscapeIdentifier(symbol.Key)}.{EscapeIdentifier(member)}";

    /// <summary>Returns the C# name of the tag of a variant (see <see cref="EnumMemberCode"/>).</summary>
    private static string VariantTagCode(EnumSymbol symbol, string variant) => $"global::Vela.Generated.{EscapeIdentifier(symbol.Key)}.__VelaCase.{EscapeIdentifier(variant)}";

    private ExpressionResult EmitModuleMember(SyntaxToken name, string module, Scope scope, VelaType? expected)
    {
        if (_modules.ConstantKey(module, name) is { } key && _constants.TryGetValue(key, out var constant))
        {
            ReferenceConstant(name, key);
            return EvaluateConstant(constant);
        }

        var functionKey = _modules.Key(module, name.Text);
        if (name.Text != "main" && _functions.TryGetValue(functionKey, out var function))
        {
            return EmitFunctionName(name, functionKey, function, scope, expected);
        }

        Report("VEL3044", name.Span, $"Module '{module}' has no constant or function '{name.Text}'.", "Construct its types with parentheses.");
        return new ExpressionResult(VelaType.Unknown, "default");
    }

    /// <summary>Emits the construction of the record, class, or struct with <paramref name="key"/>, or returns null for any other name.</summary>
    private ExpressionResult? EmitConstruction(CallExpressionSyntax call, SyntaxToken name, string key, Scope scope)
    {
        if (_records.TryGetValue(key, out var record))
        {
            ReferenceType(name, key);
            return EmitRecordConstruction(call, record, scope);
        }

        if (_objects.TryGetValue(key, out var symbol) && symbol.Syntax.Kind != ObjectDeclarationKind.Interface)
        {
            ReferenceType(name, key);
            return EmitObjectConstruction(call, symbol, scope);
        }

        return null;
    }

    private void ReferenceType(SyntaxToken name, string key)
    {
        _modules.CheckType(name, key);
        ReferenceTopLevel(name, key);
    }

    private void ReferenceConstant(SyntaxToken name, string key)
    {
        _modules.CheckConstant(name, key);
        ReferenceTopLevel(name, key);
    }
}
