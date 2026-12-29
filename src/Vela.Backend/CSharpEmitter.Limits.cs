using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Vela.Backend.Semantics;
using Vela.Core.Diagnostics;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Limits the code that the compiler repeats: the names of types, the default values of calls and the constants.</summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>The most characters of the name of a type.</summary>
    private const int MaximumTypeLength = 8 * 1024;

    /// <summary>The most characters of all the long pieces of code that the compiler repeats.</summary>
    private const int MaximumLongCode = 4 * 1024 * 1024;

    /// <summary>The most characters of the default values of one expression, counted once for each level that copies them.</summary>
    private const int MaximumCopiedDefaults = 128 * 1024 * 1024;

    /// <summary>The most characters of the code that reads and writes types as JSON, YAML, GraphQL, Protobuf and rows of a database.</summary>
    private const int MaximumContractCode = 8 * 1024 * 1024;

    /// <summary>The most fields that the searches in the types of the whole program follow. A generic type can have other ones without an end.</summary>
    private const int MaximumFollowedFields = 256 * 1024;

    /// <summary>The most levels of the default values that are inside one another, which is also the limit of the levels of a source.</summary>
    private const int MaximumDefaultLevels = VelaParser.MaxDepth;

    /// <summary>The longest code of a constant that each use repeats.</summary>
    private const int MaximumRepeatedConstant = 128;

    /// <summary>The most characters of the texts that the compiler joins. .NET stores 16 MB in UTF-16 for all the texts of a program.</summary>
    private const int MaximumJoinedTexts = 8_000_000;

    /// <summary>The class of the generated program that has the constants with long code.</summary>
    private const string LongConstantsClass = "VelaConstants";

    /// <summary>What is before the name of a constant with long code. A member of a type can have the name of the class.</summary>
    private const string LongConstants = "global::Vela.Generated." + LongConstantsClass + ".";

    /// <summary>What the name of a constant starts with when the program computes it, because C# cannot or should not.</summary>
    private const string ComputedConstant = "Computed_";

    private readonly HashSet<string> _endlessTypes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _finiteTypes = new(StringComparer.Ordinal);
    private readonly HashSet<ExpressionSyntax> _openDefaults = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ExpressionSyntax, int> _defaultLevels = new(ReferenceEqualityComparer.Instance);
    private int _openLevels;

    // The expressions that are open now, and how many of them are outside the default value that is open.
    private int _expressionLevels;
    private int _firstCopyLevel;

    // The code of the default values of the outermost expression, counted once for each level that copies it.
    private long _copiedDefaults;
    private readonly Dictionary<ExpressionSyntax, Diagnostic> _failedDefaults = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Diagnostic, int> _defaultDiagnostics = [];
    private readonly List<Action> _nextContracts = [];
    private bool _isWritingContracts;
    private readonly Dictionary<string, (string Declaration, string Code)> _longConstants = new(StringComparer.Ordinal);
    private (TextSpan Span, string Message, string Help)? _sizeError;
    private long _longCode;
    private long _contractCode;
    private int _followedFields;
    private long _joinedTexts;

    /// <summary>Returns whether the generated code can have the name of <paramref name="type"/> once more.</summary>
    private bool AcceptsType(VelaType type, TextSpan span)
    {
        if (type.Size <= VelaType.LongName)
        {
            return true;
        }

        if (type.Size > MaximumTypeLength)
        {
            ReportSize(span, "This type is too large.", "Declare a record for some of the values.");
        }

        return AcceptsLongCode(type.Size, span);
    }

    /// <summary>Returns the type of a field with the type arguments of its record, or an unknown one when it is too large.</summary>
    private VelaType FieldType(TypeSyntax syntax, string[] genericNames, Dictionary<string, VelaType> substitutions)
    {
        var type = ResolveType(syntax, genericNames, syntax.Span).Substitute(substitutions);
        return AcceptsType(type, syntax.Span) ? type : VelaType.Unknown;
    }

    /// <summary>Counts the code that reads or writes a type in the whole program. Each generic type can contain several new ones.</summary>
    private void CountContract(VelaType type, int length, TextSpan span)
    {
        if (type.TypeArguments.Count != 0)
        {
            CountContract(length, span);
        }
    }

    /// <summary>Counts the code that one call needs to read or write its type, which a short call repeats, and returns that code.</summary>
    private string CountContract(string code, TextSpan span)
    {
        if (code.Length > VelaType.LongName)
        {
            CountContract(code.Length, span);
        }

        return code;
    }

    private void CountContract(int length, TextSpan span)
    {
        // A stored body would not count this code again.
        _sharedUses++;
        _contractCode += length;
        if (_contractCode > MaximumContractCode)
        {
            ReportContract(span);
        }
    }

    private void ReportContract(TextSpan span)
    {
        ReportSize(
            span,
            "The program needs too much code to read and write its types.",
            "Read or write each large type in one function, and use the same type arguments in the fields that have another generic type.");
    }

    /// <summary>
    /// Runs <paramref name="write"/>, which writes the code of a contract, at once or after the contract that is being
    /// written. The types of the fields need their own code too, and a long chain of them does not fit in the call stack.
    /// </summary>
    private void WriteContract(Action write)
    {
        _nextContracts.Add(write);
        if (_isWritingContracts)
        {
            return;
        }

        _isWritingContracts = true;
        var pending = new Stack<Action>();
        while (_sizeError is null)
        {
            // The types of the first field go before the ones of the next field, as in the source.
            _nextContracts.Reverse();
            _nextContracts.ForEach(pending.Push);
            _nextContracts.Clear();
            if (!pending.TryPop(out var next))
            {
                break;
            }

            next();
        }

        _nextContracts.Clear();
        _isWritingContracts = false;
    }

    /// <summary>Returns whether every value of <paramref name="type"/> contains another one of the same type, or of a larger one each time.</summary>
    private bool RequiresItself(VelaType type, TextSpan span)
    {
        var target = CSharpType(type);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var open = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<(VelaType Type, string Code, bool IsEnd)>([(type, target, false)]);
        var isFinite = true;
        while (pending.TryPop(out var next))
        {
            if (next.IsEnd)
            {
                _ = open.Remove(next.Code);
                continue;
            }

            if (next.Code == target && visited.Count > 0)
            {
                return true;
            }

            if (!_records.TryGetValue(next.Type.Name, out var record) || _finiteTypes.Contains(next.Code))
            {
                continue;
            }

            if (!visited.Add(next.Code))
            {
                isFinite &= !open.Contains(next.Code);
                continue;
            }

            if (HasMoreLevels(next.Type, MaximumTypeLevels))
            {
                return true;
            }

            _ = open.Add(next.Code);
            pending.Push(next with { IsEnd = true });
            var substitutions = CreateGenericSubstitutions(record.GenericNames, [.. next.Type.TypeArguments]);
            foreach (var field in record.Syntax.Members.OfType<RecordFieldSyntax>())
            {
                if (++_followedFields > MaximumFollowedFields)
                {
                    ReportContract(span);
                    return false;
                }

                var fieldType = FieldType(field.Type, record.GenericNames, substitutions);
                pending.Push((fieldType, CSharpType(fieldType), false));
            }
        }

        if (isFinite)
        {
            // None of these types can reach itself, so the next searches do not follow them.
            _finiteTypes.UnionWith(visited);
        }

        return false;
    }

    /// <summary>
    /// Emits a default value, which can be inside other ones. The parser limits the levels of each one, but a short program
    /// can have many of them in a chain, whose levels together need more stack.
    /// </summary>
    private ExpressionResult EmitNestedDefault(ExpressionSyntax value, Scope scope, VelaType? expected)
    {
        if (!_openDefaults.Add(value))
        {
            Report("VEL3023", value.Span, "The default value of a parameter uses itself.", "Pass the argument in the call that the default value has.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var levels = LevelsOf(value);
        var firstCopyLevel = _firstCopyLevel;
        _firstCopyLevel = _expressionLevels;
        _openLevels += levels;
        try
        {
            // The parser already limits the levels of the first one.
            if (_openLevels > MaximumDefaultLevels && _openLevels > levels)
            {
                ReportSize(value.Span, "The default values are inside too many other ones.", "Pass the argument in the call that a default value has.");
                return new ExpressionResult(VelaType.Unknown, "default");
            }

            return EmitExpression(value, scope, expected);
        }
        finally
        {
            _openLevels -= levels;
            _firstCopyLevel = firstCopyLevel;
            _ = _openDefaults.Remove(value);
        }
    }

    /// <summary>
    /// Counts the code of the default values of a call. Each level of the expression around the call copies that code,
    /// which is not in the source, and a default value that contains the call only counts the levels inside itself.
    /// </summary>
    private bool AcceptsDefaults(long length, TextSpan span)
    {
        _copiedDefaults += length * (_expressionLevels - _firstCopyLevel);
        if (_copiedDefaults > MaximumCopiedDefaults)
        {
            ReportSize(
                span,
                "The default values of this expression need too much code.",
                "Store the results of some calls in variables, or call a function in the long default values.");
        }

        return _sizeError is null;
    }

    /// <summary>Returns the levels of the syntax tree of a default value.</summary>
    private int LevelsOf(ExpressionSyntax value)
    {
        if (!_defaultLevels.TryGetValue(value, out var levels))
        {
            var pending = new Stack<(SyntaxNode Node, int Level)>([(value, 1)]);
            while (pending.TryPop(out var next))
            {
                levels = Math.Max(levels, next.Level);
                foreach (var child in OperationTree.Children(next.Node))
                {
                    if (child is not null)
                    {
                        pending.Push((child, next.Level + 1));
                    }
                }
            }

            _defaultLevels.Add(value, levels);
        }

        return levels;
    }

    /// <summary>Returns whether the program already has the error of a default value, so that its other copies do not need code.</summary>
    private bool HasReportedError(ExpressionSyntax value)
    {
        if (!_failedDefaults.TryGetValue(value, out var error) || !IsReported(error))
        {
            return false;
        }

        // The body has no error of its own, but its code is not complete.
        _sharedUses++;
        return true;
    }

    /// <summary>
    /// Returns whether the program has a problem of a default value. An optimization that gives up its work removes the
    /// problems that it found.
    /// </summary>
    private bool IsReported(Diagnostic problem) =>
        _defaultDiagnostics.TryGetValue(problem, out var index) && index < _diagnostics.Items.Count && _diagnostics.Items[index] == problem;

    /// <summary>Keeps the problems after the first <paramref name="start"/>, which a default value has, only once for all its copies.</summary>
    private void KeepDefaultDiagnostics(ExpressionSyntax value, int start)
    {
        if (_diagnostics.Items.Count == start)
        {
            return;
        }

        // A stored body would not report them again when the other copy is not there.
        _sharedUses++;
        Diagnostic[] problems = [.. _diagnostics.Items.Skip(start)];
        _diagnostics.Truncate(start);
        foreach (var problem in problems)
        {
            if (!IsReported(problem))
            {
                _defaultDiagnostics[problem] = _diagnostics.Items.Count;
                _diagnostics.AddRange([problem]);
            }

            if (problem.Severity == DiagnosticSeverity.Error)
            {
                _failedDefaults[value] = problem;
            }
        }
    }

    /// <summary>Reports, once for each generic type, that it contains itself with a larger type each time.</summary>
    private void ReportEndlessType(string code, VelaType type, TextSpan span, string message, string? help = null)
    {
        if (_endlessTypes.Add(type.Name) || !_diagnostics.HasErrors)
        {
            Report(code, span, message, help);
        }
    }

    /// <summary>
    /// Counts a long piece of code that the compiler repeats, and returns whether the program can have it. Only the first one
    /// that it cannot have is an error, and the rest of the emission must not repeat long code.
    /// </summary>
    private bool AcceptsLongCode(long length, TextSpan span)
    {
        // A stored body would not count its long code again.
        _sharedUses++;
        _longCode += length;
        if (_longCode > MaximumLongCode)
        {
            ReportSize(
                span,
                "The long types and default values of the program need too much code.",
                "Declare records for the types with many parts, and call a function in the long default values.");
        }

        return _sizeError is null;
    }

    /// <summary>Reports that the program is too large. The compiler does not emit the rest of the expressions after that error.</summary>
    private void ReportSize(TextSpan span, string message, string help)
    {
        Report("VEL3055", span, message, help);
        _sizeError ??= (span, message, help);
    }

    /// <summary>
    /// Reports the error about a size again when an optimization that gave up its work removed it. The compiler does not
    /// find it twice, and the code after it is not complete.
    /// </summary>
    private void KeepSizeError()
    {
        if (_sizeError is { } error && _diagnostics.Items.All(static item => item.Code != "VEL3055"))
        {
            _diagnostics.ReportError("VEL3055", error.Span, error.Message, error.Help);
        }
    }

    private static ExpressionResult EmitTextLiteral(string value) =>
        new(VelaType.Text, QuoteString(value), IsConstant: true) { TextLength = value.Length };

    /// <summary>Emits the sum of two texts. The C# compiler computes it when both are constants.</summary>
    private ExpressionResult Concatenate(ExpressionResult left, ExpressionResult right, BinaryExpressionSyntax source)
    {
        var isConstant = left.IsConstant && right.IsConstant;
        var length = isConstant ? left.TextLength + right.TextLength : 0;
        if (length > VelaType.LongName)
        {
            // The program only stores the result of a whole sum, and not the ones of its parts.
            _sharedUses++;
            _joinedTexts += length - JoinedLength(source.Left, left) - JoinedLength(source.Right, right);
            if (_joinedTexts > MaximumJoinedTexts)
            {
                ReportSize(
                    source.Span,
                    $"The constant texts that the compiler joins have more than {MaximumJoinedTexts.ToString("N0", CultureInfo.InvariantCulture)} characters.",
                    "Join long texts when the program runs, or read them from a file.");
            }

            if (_sizeError is not null)
            {
                return EmitTextLiteral(string.Empty);
            }
        }

        return isConstant
            ? new ExpressionResult(VelaType.Text, $"{left.Code} + {right.Code}", IsConstant: true) { TextLength = length }
            : new ExpressionResult(VelaType.Text, $"{SeparateText(left)} + {SeparateText(right)}");
    }

    /// <summary>
    /// Returns the code of a part of a sum that the program computes. C# joins the constants that are next to each other in
    /// it, so the program reads a long one from a field.
    /// </summary>
    private string SeparateText(ExpressionResult value) =>
        value.IsConstant && value.TextLength > VelaType.LongName ? NameConstant(value, isComputed: true).Code : value.Code;

    /// <summary>Returns how many characters of <paramref name="part"/> are already counted, because it is a sum too.</summary>
    private static int JoinedLength(ExpressionSyntax part, ExpressionResult value)
    {
        while (part is ParenthesizedExpressionSyntax group)
        {
            part = group.Expression;
        }

        return part is BinaryExpressionSyntax && value.TextLength > VelaType.LongName ? value.TextLength : 0;
    }

    /// <summary>
    /// Declares a constant with long code in C#, so that each use only repeats its name. The name depends on the value, and
    /// the code of a function that uses the constant stays correct while the value does not change.
    /// </summary>
    private ExpressionResult NameConstant(ExpressionResult constant, bool isComputed = false)
    {
        // The code of a function that declares the constant is only correct next to that declaration.
        _sharedUses++;
        var type = CSharpType(constant.Type);
        var code = constant.Code;

        // A conversion between numbers can call the runtime, which C# does not accept in a constant.
        isComputed |= IsComputed(constant);
        var digest = SHA256.HashData(MemoryMarshal.AsBytes(code.AsSpan()));
        var name = $"{(isComputed ? ComputedConstant : string.Empty)}{type}_{Convert.ToHexString(digest.AsSpan(0, 16))}";
        _ = _longConstants.TryAdd(name, ($"internal {(isComputed ? "static readonly" : "const")} {type} {name} = {code};", code));
        return constant with { Code = LongConstants + name };
    }

    /// <summary>Returns whether the program computes a number, with the position of the constant in the code or in its name.</summary>
    private static bool IsComputed(ExpressionResult constant) => constant.Type.IsNumeric
        && (constant.Code.Contains("VelaNumeric.", StringComparison.Ordinal) || constant.Code.Contains(LongConstants + ComputedConstant, StringComparison.Ordinal));

    /// <summary>Returns what identifies a value in the cases of a <c>match</c>: a constant with a name is equal to its literal.</summary>
    private string CaseKey(ExpressionResult value) =>
        value.Code.StartsWith(LongConstants, StringComparison.Ordinal) && _longConstants.TryGetValue(value.Code[LongConstants.Length..], out var constant)
            ? constant.Code
            : value.Code;

    private void EmitLongConstants()
    {
        if (_longConstants.Count == 0)
        {
            return;
        }

        _writer.WriteLine($"internal static class {LongConstantsClass}");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var (declaration, _) in _longConstants.Values)
        {
            _writer.WriteLine(declaration);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }
}
