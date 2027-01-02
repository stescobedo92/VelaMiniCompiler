using System.Globalization;
using System.Text;
using Vela.Backend.Emission;
using Vela.Backend.Semantics;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    // Every type is public in C#, because Vela checks access itself (VEL3043) and C# rejects a public record that has a
    // field of an internal type.
    private void EmitEnum(EnumDeclarationSyntax declaration)
    {
        BeginDeclaration();
        ValidateAttributes(declaration.Attributes ?? [], AttributeTarget.Type);
        var symbol = _enums[_modules.TypeKey(declaration.Identifier)];
        if (symbol.IsAlgebraic)
        {
            ValidateMemberNames(declaration, declaration.Identifier);
            EmitAlgebraicEnum(declaration, symbol);
            return;
        }

        WriteLineDirective(declaration);
        _writer.WriteLine($"public enum {EscapeIdentifier(symbol.Key)}");
        _writer.WriteLine("{");
        _writer.Indent();
        for (var index = 0; index < declaration.Members.Count; index++)
        {
            var member = declaration.Members[index];
            ValidateAttributes(member.Attributes ?? [], AttributeTarget.EnumMember);
            var suffix = index == declaration.Members.Count - 1 ? string.Empty : ",";
            _writer.WriteLine(EscapeIdentifier(member.Identifier.Text) + suffix);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    /// <summary>
    /// Emits an enum with data as a readonly struct: a one-byte tag (four bytes from 256 variants) and shared field slots,
    /// static factories per variant, value equality, hashing, and a readable ToString. Values never allocate.
    /// </summary>
    private void EmitAlgebraicEnum(EnumDeclarationSyntax declaration, EnumSymbol symbol)
    {
        var layout = GetAlgebraicLayout(symbol);
        var name = EscapeIdentifier(symbol.Key);

        // When every value of the tag is a variant, C# rejects the last arm of a switch over it because nothing reaches it.
        var tagType = declaration.Members.Count <= byte.MaxValue ? "byte" : "int";
        WriteLineDirective(declaration);
        _writer.WriteLine($"public readonly struct {name} : IEquatable<{name}>{(declaration.Members.Any(member => ContainsValueRecord(member.Fields ?? [], [])) ? ", IVelaNeedsValue" : string.Empty)}");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"internal enum __VelaCase : {tagType}");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var member in declaration.Members)
        {
            ValidateAttributes(member.Attributes ?? [], AttributeTarget.Variant);
            _writer.WriteLine(EscapeIdentifier(member.Identifier.Text) + ",");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.WriteLine("internal readonly __VelaCase __velaCase;");
        foreach (var (csharpType, slotName) in layout.Slots)
        {
            _writer.WriteLine($"internal readonly {csharpType} {slotName};");
        }

        _writer.WriteLine();
        var constructorParameters = string.Join(string.Empty, layout.Slots.Select(static slot => $", {slot.CSharpType} {slot.Name}"));
        _writer.WriteLine($"private {name}(__VelaCase velaCase{constructorParameters})");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine("__velaCase = velaCase;");
        foreach (var (_, slotName) in layout.Slots)
        {
            _writer.WriteLine($"this.{slotName} = {slotName};");
        }

        _writer.Unindent();
        _writer.WriteLine("}");

        foreach (var member in declaration.Members)
        {
            var variant = layout.Variants[member.Identifier.Text];
            var variantName = EscapeIdentifier(member.Identifier.Text);
            var slotArguments = string.Join(string.Empty, layout.Slots.Select(slot =>
            {
                var fieldIndex = Array.IndexOf(variant.SlotNames, slot.Name);
                return ", " + (fieldIndex < 0 ? "default" : EscapeIdentifier(variant.Fields[fieldIndex].Identifier.Text));
            }));
            _writer.WriteLine();
            if (variant.Fields.Count == 0)
            {
                _writer.WriteLine($"public static {name} {variantName} => new(__VelaCase.{variantName}{slotArguments});");
                continue;
            }

            var parameters = string.Join(", ", variant.Fields.Select((field, index) => $"{CSharpType(variant.FieldTypes[index])} {EscapeIdentifier(field.Identifier.Text)}"));
            _writer.WriteLine($"public static {name} {variantName}({parameters}) => new(__VelaCase.{variantName}{slotArguments});");
        }

        _writer.WriteLine();
        _writer.WriteLine($"public bool Equals({name} other)");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine("if (__velaCase != other.__velaCase)");
        _writer.WriteLine("{");
        _writer.WriteLine("    return false;");
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.WriteLine("switch (__velaCase)");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var variant in layout.Variants.Values.Where(static variant => variant.Fields.Count > 0))
        {
            var comparisons = string.Join(" && ", variant.SlotNames.Select((slot, index) => $"EqualityComparer<{CSharpType(variant.FieldTypes[index])}>.Default.Equals({slot}, other.{slot})"));
            _writer.WriteLine($"case __VelaCase.{EscapeIdentifier(variant.Member.Identifier.Text)}: return {comparisons};");
        }

        _writer.WriteLine("default: return true;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.WriteLine($"public override bool Equals(object obj) => obj is {name} other && Equals(other);");
        _writer.WriteLine();
        _writer.WriteLine("public override int GetHashCode() => __velaCase switch");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var variant in layout.Variants.Values.Where(static variant => variant.Fields.Count > 0))
        {
            _writer.WriteLine($"__VelaCase.{EscapeIdentifier(variant.Member.Identifier.Text)} => {HashOfVariant(variant)},");
        }

        _writer.WriteLine($"_ => {CombineHashes(["(int)__velaCase", "0"])}");
        _writer.Unindent();
        _writer.WriteLine("};");
        _writer.WriteLine();
        _writer.WriteLine($"public static bool operator ==({name} left, {name} right) => left.Equals(right);");
        _writer.WriteLine();
        _writer.WriteLine($"public static bool operator !=({name} left, {name} right) => !left.Equals(right);");
        _writer.WriteLine();
        _writer.WriteLine("public override string ToString() => __velaCase switch");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var variant in layout.Variants.Values)
        {
            var variantName = EscapeIdentifier(variant.Member.Identifier.Text);
            if (variant.Fields.Count == 0)
            {
                _writer.WriteLine($"__VelaCase.{variantName} => {QuoteString(variant.Member.Identifier.Text)},");
                continue;
            }

            var text = string.Join(", ", variant.Fields.Select((field, index) => $"{field.Identifier.Text}: {{{variant.SlotNames[index]}}}"));
            _writer.WriteLine($"__VelaCase.{variantName} => string.Create({InvariantCulture}, $\"{variant.Member.Identifier.Text}({text})\"),");
        }

        _writer.WriteLine("_ => string.Empty");
        _writer.Unindent();
        _writer.WriteLine("};");
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitRecord(RecordDeclarationSyntax record)
    {
        BeginDeclaration();
        ValidateAttributes(record.Attributes ?? [], AttributeTarget.Type);
        var outerGenericContext = EnterGenericContext(record.GenericParameters);
        try
        {
            EmitRecordCore(record, _records[_modules.TypeKey(record.Identifier)]);
        }
        finally
        {
            _genericContext = outerGenericContext;
        }
    }

    private void EmitRecordCore(RecordDeclarationSyntax record, RecordSymbol symbol)
    {
        var genericNames = symbol.GenericNames;
        var fields = record.Members.OfType<RecordFieldSyntax>().ToArray();
        ValidateMemberNames(record, record.Identifier);
        foreach (var field in fields)
        {
            ValidateAttributes(field.Attributes ?? [], AttributeTarget.Field);
            if (field.Type is not NamedTypeSyntax { Qualifier: null, Identifier.Text: "Text" }
                && (field.Attributes ?? []).Any(static a => a.Name.Text is "required" or "max_length"))
            {
                Report("VEL3026", field.Span, "@required and @max_length require a Text field.");
            }
        }

        var methods = record.Members.OfType<RecordMethodSyntax>().ToArray();

        WriteLineDirective(record);
        var genericSuffix = FormatGenericParameterNames(genericNames);
        var values = Array.ConvertAll(fields, field =>
        {
            var fieldType = ResolveType(field.Type, genericNames, field.Type.Span);
            SetMemberType(symbol.Key, field.Identifier.Text, fieldType);
            return (Code: EscapeIdentifier(field.Identifier.Text), Type: fieldType);
        });
        var parameters = string.Join(", ", values.Select(value => $"{CSharpType(value.Type)} {value.Code}"));
        var isValue = IsValueRecord(symbol.ToType([]));
        var header = $"public {(isValue ? "readonly record struct" : "sealed record")} {EscapeIdentifier(symbol.Key)}{genericSuffix}({parameters}){FormatWhereClauses(record.GenericParameters)}{(isValue ? " : IVelaNeedsValue" : string.Empty)}";
        var isRenamed = symbol.Key != record.Identifier.Text;
        if (fields.Length == 0 && methods.Length == 0 && !isRenamed)
        {
            _writer.WriteLine(header + ";");
            return;
        }

        _writer.WriteLine(header);
        _writer.WriteLine("{");
        _writer.Indent();
        if (isRenamed)
        {
            // The generated C# name differs from the declared one, which is the name that printing a record shows.
            _writer.WriteLine($"public override string ToString() {{ var text = new StringBuilder({QuoteString(record.Identifier.Text + " { ")}); if (PrintMembers(text)) {{ text.Append(' '); }} return text.Append('}}').ToString(); }}");
        }

        EmitHash(values);
        var instance = new Scope(null);
        var type = symbol.ToType(genericNames.Select(n => new VelaType(n)).ToArray());

        // C# does not let the functions inside a method use the struct itself, so they use a copy.
        instance.TryAdd("self", new VariableSymbol(type, false, isValue ? SelfCopy : "this"));
        _currentRecord = symbol.Key;
        try
        {
            foreach (var method in methods)
            {
                EmitObjectMethod(method.Function, record.Identifier.Text, symbol, genericNames, instance);
            }
        }
        finally
        {
            _currentRecord = null;
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitObject(ObjectDeclarationSyntax declaration)
    {
        BeginDeclaration();
        var symbol = _objects[_modules.TypeKey(declaration.Identifier)];
        ValidateAttributes(declaration.Attributes ?? [], AttributeTarget.Type);
        var outerGenericContext = EnterGenericContext(declaration.GenericParameters);
        try
        {
            EmitObjectCore(declaration, symbol);
        }
        finally
        {
            _genericContext = outerGenericContext;
        }
    }

    private void EmitObjectCore(ObjectDeclarationSyntax declaration, ObjectSymbol symbol)
    {
        ValidateMemberNames(declaration, declaration.Identifier);
        var genericNames = symbol.GenericNames;
        var whereClauses = FormatWhereClauses(declaration.GenericParameters);
        var genericSuffix = FormatGenericParameterNames(genericNames);
        var implementedTypes = declaration.ImplementedInterfaces
            .Select(type => ResolveType(type, genericNames, type.Span))
            .Select(CSharpType)
            .ToArray();

        if (declaration.Kind == ObjectDeclarationKind.Interface)
        {
            if (declaration.ImplementsKeyword is not null)
            {
                Report("VEL3006", declaration.ImplementsKeyword.Span, "An interface cannot implement another interface.", "List inherited interfaces after the interface name in a future language version.");
            }

            _writer.WriteLine($"public interface {EscapeIdentifier(symbol.Key)}{genericSuffix}{whereClauses}");
            _writer.WriteLine("{");
            _writer.Indent();
            foreach (var method in declaration.Members.OfType<InterfaceMethodSyntax>())
            {
                ValidateAttributes(method.Attributes ?? [], AttributeTarget.Method);
                var outerGenericContext = EnterGenericContext(method.GenericParameters);
                EmitInterfaceMethod(method, symbol);
                _genericContext = outerGenericContext;
            }

            _writer.Unindent();
            _writer.WriteLine("}");
            return;
        }

        ValidateImplementedInterfaces(symbol);
        var kind = declaration.Kind == ObjectDeclarationKind.Struct ? "struct" : "class";
        if (declaration.Kind == ObjectDeclarationKind.Struct && ContainsValueRecord(symbol.Parameters, genericNames))
        {
            implementedTypes = [.. implementedTypes, "IVelaNeedsValue"];
        }

        if (declaration.Kind == ObjectDeclarationKind.Struct && declaration.Members.OfType<ObjectFieldSyntax>().Any())
        {
            implementedTypes = [.. implementedTypes, $"{Equatable}<{EscapeIdentifier(symbol.Key)}{genericSuffix}>"];
        }

        var suffix = implementedTypes.Length == 0 ? string.Empty : " : " + string.Join(", ", implementedTypes);
        _writer.WriteLine($"public {kind} {EscapeIdentifier(symbol.Key)}{genericSuffix}{suffix}{whereClauses}");
        _writer.WriteLine("{");
        _writer.Indent();

        var fields = declaration.Members.OfType<ObjectFieldSyntax>().ToArray();
        var constructorParameters = declaration.ConstructorParameters;
        var constructorScope = new Scope(null);
        var methodConstructorScope = new Scope(null);
        var capturedParameters = new HashSet<string>(StringComparer.Ordinal);
        if (declaration.Kind == ObjectDeclarationKind.Class)
        {
            var defaults = CreateDefaultsScope(constructorParameters);
            foreach (var parameter in constructorParameters)
            {
                var parameterType = ResolveType(parameter.Type, genericNames, parameter.Type.Span);
                ValidateParameterDefault(parameter, parameterType, defaults);
                var constructorParameter = new VariableSymbol(parameterType, false);
                _ = defaults?.TryAdd(parameter.Identifier.Text, constructorParameter);
                _bindingScope = declaration.Span;
                AddVariable(constructorScope, parameter.Identifier.Text, constructorParameter, parameter.Identifier.Span, BindingKind.Parameter);
                var captureName = ConstructorCaptureName(parameter.Identifier.Text);
                var captured = new VariableSymbol(parameterType, false, $"this.{captureName}");
                AddVariable(methodConstructorScope, parameter.Identifier.Text, captured, parameter.Identifier.Span, BindingKind.Synthetic);
                captured.Semantic = constructorParameter.Semantic;

                // Every object pays for its fields, so a parameter that no method names is not stored.
                if (IsNamedInMethods(declaration, parameter.Identifier.Text))
                {
                    capturedParameters.Add(parameter.Identifier.Text);
                    _writer.WriteLine($"private readonly {CSharpType(parameterType)} {captureName};");
                }
            }

            if (capturedParameters.Count > 0)
            {
                _writer.WriteLine();
            }
        }

        foreach (var field in fields)
        {
            ValidateAttributes(field.Attributes ?? [], AttributeTarget.Field);
            var modifier = field.IsMutable ? "public" : "public readonly";
            var fieldType = ResolveType(field.Type, genericNames, field.Type.Span);
            SetMemberType(symbol.Key, field.Identifier.Text, fieldType);
            if (IsCompactOption(fieldType))
            {
                // Null already means "no value" for a reference, so the field does not need the flag of an Option.
                var storage = CompactFieldName(field.Identifier.Text);
                var content = CSharpType(fieldType.TypeArguments[0]);
                var setter = field.IsMutable ? $" set => {storage} = global::Vela.Runtime.Option.ToNullable(value);" : string.Empty;

                // A struct can change in the element of a list, which needs the variable itself.
                var access = declaration.Kind == ObjectDeclarationKind.Struct ? "internal" : "private";
                _writer.WriteLine($"{access} {(field.IsMutable ? string.Empty : "readonly ")}{content} {storage};");
                _writer.WriteLine($"public {CSharpType(fieldType)} {EscapeIdentifier(field.Identifier.Text)} {{ get => global::Vela.Runtime.Option.FromNullable({storage});{setter} }}");
                continue;
            }

            if (IsSharedField(field, declaration, fieldType))
            {
                var storage = CompactFieldName(field.Identifier.Text);
                _writer.WriteLine($"private {SharedType(fieldType)} {storage};");
                _writer.WriteLine($"public {CSharpType(fieldType)} {EscapeIdentifier(field.Identifier.Text)} {{ get => {storage}.Value; set => {storage}.Value = value; }}");
                continue;
            }

            _writer.WriteLine($"{modifier} {CSharpType(fieldType)} {EscapeIdentifier(field.Identifier.Text)};");
        }

        if (declaration.Kind == ObjectDeclarationKind.Class)
        {
            if (fields.Length > 0 || constructorParameters.Count > 0)
            {
                _writer.WriteLine();
            }

            var parameters = string.Join(", ", constructorParameters.Select(parameter =>
                $"{CSharpType(ResolveType(parameter.Type, genericNames, parameter.Type.Span))} {ParameterName(parameter)}"));
            _writer.WriteLine($"public {EscapeIdentifier(symbol.Key)}({parameters})");
            _writer.WriteLine("{");
            _writer.Indent();
            _bodyTupleKeys.Clear();
            var start = _writer.Length;
            foreach (var parameter in constructorParameters.Where(parameter => capturedParameters.Contains(parameter.Identifier.Text)))
            {
                _writer.WriteLine($"this.{ConstructorCaptureName(parameter.Identifier.Text)} = {ParameterName(parameter)};");
            }

            _caller = ConstructorBody(symbol.Key);
            foreach (var field in fields)
            {
                var fieldType = ResolveType(field.Type, genericNames, field.Type.Span);
                if (field.Initializer is null)
                {
                    Report("VEL3021", field.Identifier.Span, $"Class field '{field.Identifier.Text}' must have an initializer.", "Initialize the field from a primary constructor parameter or another expression.");
                    _writer.WriteLine($"{FieldInitialization(field, fieldType, DefaultValue(fieldType))};");
                    continue;
                }

                _isInConstructor = true;
                var initializer = EmitExpression(field.Initializer, constructorScope, fieldType);
                _isInConstructor = false;
                _writer.WriteLine($"{FieldInitialization(field, fieldType, ConvertCode(fieldType, initializer, field.Initializer))};");
            }

            WriteBodyTupleKeys(start);
            _writer.Unindent();
            _writer.WriteLine("}");
        }
        else if (fields.Length > 0)
        {
            _writer.WriteLine();
            foreach (var field in fields.Where(static field => field.Initializer is not null))
            {
                Report("VEL3021", field.Initializer!.Span, "Struct fields cannot declare initializers in this language version.", "Pass field values when constructing the struct.");
            }

            var values = Array.ConvertAll(fields, field => (Code: EscapeIdentifier(field.Identifier.Text), Type: ResolveType(field.Type, genericNames, field.Type.Span)));
            var parameters = string.Join(", ", values.Select(value => $"{CSharpType(value.Type)} {value.Code}"));
            _writer.WriteLine($"public {EscapeIdentifier(symbol.Key)}({parameters})");
            _writer.WriteLine("{");
            _writer.Indent();
            foreach (var (field, value) in fields.Zip(values))
            {
                _writer.WriteLine($"{FieldInitialization(field, value.Type, value.Code)};");
            }

            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine();
            EmitStructEquality(EscapeIdentifier(symbol.Key) + genericSuffix, values);
        }

        if (symbol.Key != declaration.Identifier.Text)
        {
            // .NET would show the name that the type has in C#.
            _writer.WriteLine();
            _writer.WriteLine($"public override string ToString() => typeof({EscapeIdentifier(symbol.Key)}{genericSuffix}).ToString().Replace({QuoteString(symbol.Key)}, {QuoteString(declaration.Identifier.Text)});");
        }

        var previousObject = _currentObject;
        _currentObject = symbol;
        try
        {
            foreach (var method in declaration.Members.OfType<ObjectMethodSyntax>())
            {
                _writer.WriteLine();
                EmitObjectMethod(method.Function, declaration.Identifier.Text, symbol, genericNames, methodConstructorScope);
            }
        }
        finally
        {
            _currentObject = previousObject;
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    /// <summary>Whether the text of a method contains the name. It may be another use of the same word, which only costs a field.</summary>
    private bool IsNamedInMethods(ObjectDeclarationSyntax declaration, string name)
    {
        foreach (var method in declaration.Members.OfType<ObjectMethodSyntax>())
        {
            if (_source.Text.AsSpan(method.Span.Start, method.Span.Length).Contains(name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a class stores an optional field as a nullable reference, which takes half the space of an Option.</summary>
    private bool IsCompactOption(VelaType type) => type is { IsOptional: true, TypeArguments: [var content] }
        && (content.IsSameAs(VelaType.Text)
            || (content.Name is "List" or "Array" or "HashMap" or "HashSet" && !content.IsUnknown)
            || (_records.ContainsKey(content.Name) && !IsValueRecord(content))
            || (_objects.TryGetValue(content.Name, out var declared) && declared.Syntax.Kind != ObjectDeclarationKind.Struct));

    private static string CompactFieldName(string name) => "__velaField_" + name;

    private string FieldInitialization(ObjectFieldSyntax field, VelaType type, string value) => IsCompactOption(type)
        ? $"this.{CompactFieldName(field.Identifier.Text)} = global::Vela.Runtime.Option.ToNullable<{CSharpType(type.TypeArguments[0])}>({value})"
        : $"this.{EscapeIdentifier(field.Identifier.Text)} = {value}";

    private void EmitInterfaceMethod(InterfaceMethodSyntax method, ObjectSymbol symbol)
    {
        var ownNames = method.GenericParameters.Select(static parameter => parameter.Identifier.Text).ToArray();
        string[] genericNames = [.. ownNames, .. symbol.GenericNames];
        var defaults = CreateDefaultsScope(method.Parameters);
        var parameters = new List<string>(method.Parameters.Count);
        foreach (var parameter in method.Parameters)
        {
            var parameterType = ResolveType(parameter.Type, genericNames, parameter.Type.Span);
            ValidateParameterDefault(parameter, parameterType, defaults);
            _ = defaults?.TryAdd(parameter.Identifier.Text, new VariableSymbol(parameterType, false));
            parameters.Add($"{CSharpType(parameterType)} {ParameterName(parameter)}");
        }

        var returnType = ResolveType(method.ReturnType, genericNames, method.Identifier.Span, VelaType.Unit, allowVoid: true);
        SetMemberType(symbol.Key, method.Identifier.Text, returnType);
        var emittedReturnType = method.AsyncKeyword is null ? CSharpType(returnType) : CSharpTaskType(returnType);
        _writer.WriteLine($"{emittedReturnType} {EscapeIdentifier(method.Identifier.Text)}{FormatGenericParameterNames(ownNames)}({string.Join(", ", parameters)}){FormatWhereClauses(method.GenericParameters)};");
    }

    private void EmitObjectMethod(
        FunctionDeclarationSyntax function,
        string owner,
        TypeSymbol container,
        string[] objectGenericNames,
        Scope constructorScope)
    {
        if (TryReuse(function, owner, container, out var mark))
        {
            return;
        }

        ValidateAttributes(function.Attributes ?? [], AttributeTarget.Method);
        foreach (var policy in (function.Attributes ?? []).Where(static item => item.Name.Text == "policy").SelectMany(static item => item.Arguments).OfType<NameExpressionSyntax>())
        {
            // The editor finds and renames the method together with the policies that name it.
            ReferenceMember(policy.Identifier, container.Key);
        }

        var outerGenericContext = EnterGenericContext(function.GenericParameters);
        try
        {
            BeginFunctionStructs(function.Identifier.Text, function.Span, _genericContext.Count > 0 || objectGenericNames.Length > 0);
            EmitObjectMethodCore(function, container, objectGenericNames, constructorScope);
            WriteFunctionStructs();
        }
        finally
        {
            _genericContext = outerGenericContext;
        }

        EndBody(mark, function.Body);
    }

    private void EmitObjectMethodCore(
        FunctionDeclarationSyntax function,
        TypeSymbol container,
        string[] objectGenericNames,
        Scope constructorScope)
    {
        var genericNames = function.GenericParameters.Select(static parameter => parameter.Identifier.Text).ToArray();
        var returnType = ResolveType(function.ReturnType, genericNames.Concat(objectGenericNames).ToArray(), function.Identifier.Span, VelaType.Unit, allowVoid: true);
        SetMemberType(container.Key, function.Identifier.Text, returnType);
        var parameters = new List<string>();
        var scope = new Scope(constructorScope);
        var defaults = CreateDefaultsScope(function.Parameters);
        _bindingScope = function.Span;
        InspectBody(function.Body.Span);
        _staysCall = StaysCall(function, container);
        InspectStatements(function.Body.Statements, scope);
        FindTextViews(function.Parameters, function.Body.Statements, function.AsyncKeyword is not null, returnType, function.Identifier.Text);

        foreach (var parameter in function.Parameters)
        {
            var parameterType = ResolveType(parameter.Type, genericNames.Concat(objectGenericNames).ToArray(), parameter.Type.Span);
            ValidateParameterDefault(parameter, parameterType, defaults);
            var symbol = new VariableSymbol(parameterType, false);
            _ = defaults?.TryAdd(parameter.Identifier.Text, symbol);
            AddVariable(scope, parameter.Identifier.Text, symbol, parameter.Identifier.Span, BindingKind.Parameter);
            parameters.Add($"{CSharpType(parameterType)} {ParameterName(parameter)}");
            if (function is { Identifier.Text: "Equals", Parameters.Count: 1, GenericParameters.Count: 0 }
                && (parameterType.IsSameAs(VelaType.Any) || (container is RecordSymbol && parameterType.IsSameAs(container.ToType([.. objectGenericNames.Select(static name => new VelaType(name))])))))
            {
                // It would replace how the fields are compared but not their hash, so a set could keep two equal values.
                Report("VEL3000", function.Identifier.Span, $"'Equals' cannot be a method of '{container.DisplayName}' that receives a value of type '{parameterType}'.", "It would replace the way in which the values of the type are compared. Choose another name.");
            }
        }

        if (function is { Identifier.Text: "Equals" or "ReferenceEquals", Parameters.Count: 2, GenericParameters.Count: 0 }
            && function.Parameters.All(parameter => scope.TryLookup(parameter.Identifier.Text, out var variable) && variable.Type.IsSameAs(VelaType.Any)))
        {
            Report("VEL3000", function.Identifier.Span, $"'{function.Identifier.Text}' cannot be a method of '{container.DisplayName}' that receives two values of type 'Any'.", "Every type already has a method with this name and these parameters. Choose another name.");
        }

        if (function.AsyncKeyword is not null && function.FfiKeyword is not null)
        {
            Report("VEL3019", function.AsyncKeyword.Span, "An async function cannot be exported through the native FFI.", "Expose a synchronous ABI-safe wrapper instead.");
        }

        WriteLineDirective(function);
        var asyncModifier = function.AsyncKeyword is null ? string.Empty : "async ";
        var emittedReturnType = function.AsyncKeyword is null ? CSharpType(returnType) : CSharpTaskType(returnType);
        WriteInliningHint(function, container);
        var header = $"public {asyncModifier}{emittedReturnType} {EscapeIdentifier(function.Identifier.Text)}";
        MarkDeclaration(header);
        _writer.WriteLine($"{header}{FormatGenericParameterNames(genericNames)}({string.Join(", ", parameters)}){FormatWhereClauses(function.GenericParameters)}");
        _writer.WriteLine("{");
        _writer.Indent();
        if (_options.Profile)
        {
            WriteTiming(function, container.DisplayName + "." + function.Identifier.Text);
        }

        if (container is RecordSymbol && IsValueRecord(container.ToType([])) && Mentions(function.Body.Span, "self"))
        {
            _writer.WriteLine($"var {SelfCopy} = this;");
        }

        BeginReused();
        foreach (var parameter in scope.Declared)
        {
            DeclareItems(parameter);
        }

        var previousAsyncContext = _isEmittingAsyncFunction;
        _isEmittingAsyncFunction = function.AsyncKeyword is not null;
        bool alwaysReturns;
        try
        {
            alwaysReturns = EmitBlock(function.Body, scope, returnType, isTailBlock: true);
        }
        finally
        {
            _isEmittingAsyncFunction = previousAsyncContext;
            WriteReused();
        }
        if (!alwaysReturns && !returnType.IsSameAs(VelaType.Unit))
        {
            Report("VEL3007", function.Identifier.Span, $"Method '{function.Identifier.Text}' does not return {returnType} on every path.", "Return a value explicitly or end every control-flow branch with an expression.");
            _writer.WriteLine($"return {DefaultValue(returnType)};");
        }
        else if (!alwaysReturns)
        {
            _writer.WriteLine("return;");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        MarkDeclarationEnd();
    }

    private void ValidateImplementedInterfaces(ObjectSymbol symbol)
    {
        var seenInterfaces = new HashSet<string>(StringComparer.Ordinal);
        foreach (var typeSyntax in symbol.Syntax.ImplementedInterfaces)
        {
            var implementedType = ResolveType(typeSyntax, symbol.GenericNames, typeSyntax.Span);
            if (!seenInterfaces.Add(CSharpType(implementedType)))
            {
                Report("VEL3022", typeSyntax.Span, $"Interface '{implementedType}' is implemented more than once.", "Remove the duplicate interface from the implements list.");
                continue;
            }

            if (!_objects.TryGetValue(implementedType.Name, out var interfaceSymbol)
                || interfaceSymbol.Syntax.Kind != ObjectDeclarationKind.Interface)
            {
                Report("VEL3022", typeSyntax.Span, $"Unknown interface '{implementedType}'.", "Declare the interface before implementing it and verify the generic arguments.");
                continue;
            }

            var interfaceSubstitutions = CreateGenericSubstitutions(interfaceSymbol.GenericNames, implementedType.TypeArguments.ToArray());

            foreach (var required in interfaceSymbol.Syntax.Members.OfType<InterfaceMethodSyntax>())
            {
                var implementation = symbol.Syntax.Members.OfType<ObjectMethodSyntax>()
                    .Select(static method => method.Function)
                    .FirstOrDefault(candidate => candidate.Identifier.Text == required.Identifier.Text
                        && candidate.GenericParameters.Count == required.GenericParameters.Count
                        && candidate.Parameters.Count == required.Parameters.Count);
                if (implementation is null)
                {
                    Report("VEL3022", symbol.Syntax.Identifier.Span, $"Class '{symbol.Syntax.Identifier.Text}' does not implement '{interfaceSymbol.Syntax.Identifier.Text}.{FormatInterfaceSignature(required)}'.", "Add a method with exactly the required parameters, return type, generic arity, and async modifier.");
                    continue;
                }

                _callGraph.Add(MethodBody(interfaceSymbol.Key, required.Identifier.Text), MethodBody(symbol.Key, implementation.Identifier.Text), isInLoop: false);
                if (implementation.Visibility?.Text is "private" or "internal")
                {
                    Report("VEL3043", implementation.Identifier.Span, "Interface implementations must be publicly accessible.");
                }

                if ((required.AsyncKeyword is not null) != (implementation.AsyncKeyword is not null))
                {
                    Report("VEL3022", implementation.Identifier.Span, $"Method '{implementation.Identifier.Text}' does not match the async contract required by '{interfaceSymbol.Syntax.Identifier.Text}'.", "Mark both declarations async or make both synchronous.");
                }

                // The type parameters of both methods are the same ones, whatever their names.
                string[] requiredNames = [.. required.GenericParameters.Select(static parameter => parameter.Identifier.Text), .. interfaceSymbol.GenericNames];
                string[] implementationNames = [.. implementation.GenericParameters.Select(static parameter => parameter.Identifier.Text), .. symbol.GenericNames];
                var substitutions = interfaceSubstitutions;
                if (required.GenericParameters.Count > 0)
                {
                    substitutions = new Dictionary<string, VelaType>(interfaceSubstitutions, StringComparer.Ordinal);
                    for (var index = 0; index < required.GenericParameters.Count; index++)
                    {
                        substitutions[requiredNames[index]] = new VelaType(implementationNames[index]);
                    }

                    ValidateImplementedConstraints(required, implementation, interfaceSymbol, requiredNames, implementationNames, substitutions);
                }

                var expectedReturn = ResolveType(required.ReturnType, requiredNames, required.Identifier.Span, VelaType.Unit, allowVoid: true).Substitute(substitutions);
                var actualReturn = ResolveType(implementation.ReturnType, implementationNames, implementation.Identifier.Span, VelaType.Unit, allowVoid: true);
                if (!expectedReturn.IsSameAs(actualReturn))
                {
                    Report("VEL3022", implementation.ReturnType?.Span ?? implementation.Identifier.Span, $"Method '{implementation.Identifier.Text}' returns {actualReturn}, but interface '{interfaceSymbol.Syntax.Identifier.Text}' requires {expectedReturn}.", "Use the exact return type declared by the interface.");
                }

                for (var index = 0; index < required.Parameters.Count; index++)
                {
                    var expected = ResolveType(required.Parameters[index].Type, requiredNames, required.Parameters[index].Type.Span).Substitute(substitutions);
                    var actual = ResolveType(implementation.Parameters[index].Type, implementationNames, implementation.Parameters[index].Type.Span);
                    if (!expected.IsSameAs(actual))
                    {
                        Report("VEL3022", implementation.Parameters[index].Type.Span, $"Parameter '{implementation.Parameters[index].Identifier.Text}' has type {actual}, but interface '{interfaceSymbol.Syntax.Identifier.Text}' requires {expected}.", "Use the exact parameter type declared by the interface.");
                    }
                }
            }
        }
    }

    private void ValidateImplementedConstraints(
        InterfaceMethodSyntax required, FunctionDeclarationSyntax implementation, ObjectSymbol interfaceSymbol,
        string[] requiredNames, string[] implementationNames, Dictionary<string, VelaType> substitutions)
    {
        var expected = GetConstraints(required.GenericParameters, requiredNames);
        var actual = GetConstraints(implementation.GenericParameters, implementationNames);
        for (var index = 0; index < required.GenericParameters.Count; index++)
        {
            var parameter = implementation.GenericParameters[index];
            var (first, second) = (expected[requiredNames[index]], actual[implementationNames[index]]);
            var matches = first.Kind == second.Kind
                && (first.InterfaceType is null || first.InterfaceType.Substitute(substitutions).IsSameAs(second.InterfaceType!));
            if (!matches)
            {
                Report("VEL3022", parameter.Span, $"The type parameter '{parameter.Identifier.Text}' of '{implementation.Identifier.Text}' does not have the constraint that interface '{interfaceSymbol.Syntax.Identifier.Text}' requires.", $"Write the same constraint as '{FormatInterfaceSignature(required)}' in the interface.");
            }
        }
    }

    private string FormatInterfaceSignature(InterfaceMethodSyntax method) =>
        $"{method.Identifier.Text}{(method.GenericParameters.Count == 0 ? string.Empty : $"<{string.Join(", ", method.GenericParameters.Select(DescribeSource))}>")}({string.Join(", ", method.Parameters.Select(parameter => DescribeSource(parameter.Type)))})";

    private void EmitFunction(FunctionDeclarationSyntax function)
    {
        if (TryReuse(function, null, null, out var mark))
        {
            return;
        }

        EmitFunctionBody(function);
        EndBody(mark, function.Body);
    }

    private void EmitFunctionBody(FunctionDeclarationSyntax function)
    {
        ValidateAttributes(function.Attributes ?? [], AttributeTarget.Function);
        if (IsTestFunction(function))
        {
            ValidateTestFunction(function);
        }

        var outerGenericContext = EnterGenericContext(function.GenericParameters);
        try
        {
            BeginFunctionStructs(_modules.FunctionKey(function.Identifier), function.Span, _genericContext.Count > 0);
            EmitFunctionCore(function);
            WriteFunctionStructs();
        }
        finally
        {
            _genericContext = outerGenericContext;
        }
    }

    private void EmitFunctionCore(FunctionDeclarationSyntax function)
    {
        var symbol = _functions[_modules.FunctionKey(function.Identifier)];
        var genericNames = symbol.GenericNames;
        var returnType = ResolveType(function.ReturnType, genericNames, function.Identifier.Span, defaultType: VelaType.Unit, allowVoid: true);
        SetTopLevelType(_modules.FunctionKey(function.Identifier), returnType);
        var parameters = new List<string>();
        var scope = new Scope(null);
        var defaults = CreateDefaultsScope(function.Parameters);
        _bindingScope = function.Span;
        InspectBody(function.Body.Span);
        _staysCall = StaysCall(function, null);
        InspectStatements(function.Body.Statements, scope);
        FindTextViews(function.Parameters, function.Body.Statements, function.AsyncKeyword is not null, returnType, function.Identifier.Text);
        var specialized = SpecializedParameters(function);
        var structs = new List<(int Index, VelaType Type)>();
        var structParameters = new List<string>();

        foreach (var (index, parameter) in function.Parameters.Index())
        {
            var parameterType = ResolveType(parameter.Type, genericNames, parameter.Type.Span);
            ValidateParameterDefault(parameter, parameterType, defaults);
            var structType = specialized.Contains(index) ? "__TFunction" + index.ToString(CultureInfo.InvariantCulture) : null;
            var variable = structType is null ? new VariableSymbol(parameterType, false) : StructParameter(parameterType, structType, ParameterName(parameter));
            _ = defaults?.TryAdd(parameter.Identifier.Text, variable);
            AddVariable(scope, parameter.Identifier.Text, variable, parameter.Identifier.Span, BindingKind.Parameter);
            parameters.Add($"{CSharpType(parameterType)} {ParameterName(parameter)}");
            structParameters.Add($"{structType ?? CSharpType(parameterType)} {ParameterName(parameter)}");
            if (structType is not null)
            {
                structs.Add((index, parameterType));
            }
        }

        if (function.AsyncKeyword is not null && function.FfiKeyword is not null)
        {
            Report("VEL3019", function.AsyncKeyword.Span, "An async function cannot be exported through the native FFI.", "Expose a synchronous ABI-safe wrapper instead.");
        }

        WriteLineDirective(function);
        var asyncModifier = function.AsyncKeyword is null ? string.Empty : "async ";
        var emittedReturnType = function.AsyncKeyword is null ? CSharpType(returnType) : CSharpTaskType(returnType);
        var emittedName = EscapeIdentifier(_modules.FunctionKey(function.Identifier));
        var levels = UnrolledLevels(function);
        var functionStart = _writer.Length;
        _unrolled = levels > 0 ? function : null;
        if (structs.Count > 0)
        {
            WriteDelegateVersion(emittedReturnType, emittedName, genericNames, parameters, function, structs);
            WriteLineDirective(function);
            var typeNames = genericNames.Concat(structs.Select(static item => "__TFunction" + item.Index.ToString(CultureInfo.InvariantCulture))).ToArray();
            var constraints = structs.Select(item => $" where __TFunction{item.Index.ToString(CultureInfo.InvariantCulture)} : struct, {FunctionInterface(item.Type, "IVela")}");
            _writer.WriteLine($"internal static {emittedReturnType} {emittedName}{SpecializedSuffix}{FormatGenericParameterNames(typeNames)}({string.Join(", ", structParameters)}){FormatWhereClauses(function.GenericParameters)}{string.Concat(constraints)}");
        }
        else
        {
            WriteInliningHint(function, null);
            var header = $"internal static {asyncModifier}{emittedReturnType} {(levels > 0 ? SelfNamePlaceholder : emittedName)}";
            if (levels == 0)
            {
                MarkDeclaration(header);
            }

            _writer.WriteLine($"{header}{FormatGenericParameterNames(genericNames)}({string.Join(", ", parameters)}){FormatWhereClauses(function.GenericParameters)}");
        }

        _writer.WriteLine("{");
        _writer.Indent();
        if (_options.Profile)
        {
            WriteTiming(function, _modules.FunctionKey(function.Identifier));
        }

        BeginReused();
        _tailFunction = structs.Count == 0 && AllowsTailJump(function) ? function : null;
        _canUseStack = _optimize && Mentions(_body, "Array") && !OperationTree.Walk(function.Body).Any(static node =>
            node is CallExpressionSyntax and not { Callee: NameExpressionSyntax { Identifier.Text: "Array" or "print" or "Int" or "Long" } });
        _hasTailJump = false;
        var tailStart = _writer.Length;
        foreach (var parameter in scope.Declared)
        {
            DeclareItems(parameter);
        }

        var previousAsyncContext = _isEmittingAsyncFunction;
        _isEmittingAsyncFunction = function.AsyncKeyword is not null;
        bool alwaysReturns;
        try
        {
            alwaysReturns = EmitBlock(function.Body, scope, returnType, isTailBlock: true);
        }
        finally
        {
            _tailFunction = null;
            if (_hasTailJump)
            {
                _writer.Insert(tailStart, "        __velaTail: ;" + Environment.NewLine);
            }

            _isEmittingAsyncFunction = previousAsyncContext;
            WriteReused();
        }
        if (!alwaysReturns && !returnType.IsSameAs(VelaType.Unit))
        {
            Report("VEL3007", function.Identifier.Span, $"Function '{function.Identifier.Text}' does not return {returnType} on every path.", "Return a value explicitly or end every control-flow branch with an expression.");
            _writer.WriteLine($"return {DefaultValue(returnType)};");
        }
        else if (!alwaysReturns && returnType.IsSameAs(VelaType.Unit))
        {
            _writer.WriteLine("return;");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        MarkDeclarationEnd();
        _unrolled = null;
        if (levels > 0)
        {
            WriteUnrolled(functionStart, emittedName, levels);
        }
    }
}
