using System.Globalization;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Validated by the package resolver before a generated project may reference the package.</summary>
public sealed record VelaNuGetReference
{
    internal VelaNuGetReference(string id, string version)
    {
        Id = id;
        Version = version;
    }

    public string Id { get; }
    public string Version { get; }
}

internal sealed partial class CSharpEmitter
{
    // One method for each package method and list of types. It turns the exceptions of the package into Vela failures.
    private readonly Dictionary<string, string> _managedCalls = new(StringComparer.Ordinal);

    private ExpressionResult EmitNuGetCall(CallExpressionSyntax call, MemberAccessExpressionSyntax member, Scope scope)
    {
        if (member.Member.Text != "call" || call.TypeArguments.Count != 1 || call.Arguments.Count < 2 ||
            call.Arguments.Any(a => a.IsNamed) ||
            call.Arguments[0].Expression is not LiteralExpressionSyntax { LiteralToken.Value: string package } ||
            call.Arguments[1].Expression is not LiteralExpressionSyntax { LiteralToken.Value: string method })
        {
            Report("VEL3046", call.Span, "Use nuget.call<ResultType>(\"Package.Id\", \"Namespace.Type.Method\", args...).");
            return new(VelaType.Unknown, "default");
        }

        var parts = method.Split('.');
        var index = -1;
        for (var i = 0; i < _options.NuGet.Count; i++)
        {
            if (package.Equals(_options.NuGet[i].Id, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        if (index < 0 || parts.Length < 3 || parts.Any(part => part.Length == 0 || !char.IsAsciiLetter(part[0])
                || !part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')))
        {
            Report("VEL3046", call.Span, "Declare the exact package in [nuget] and specify a fully qualified static method.");
            return new(VelaType.Unknown, "default");
        }

        var type = ResolveType(call.TypeArguments[0], CurrentGenericNames, call.Span);
        var args = call.Arguments.Skip(2).Select(a => EmitExpression(a.Expression, scope)).ToArray();
        if (!Scalar(type) || args.Any(a => !Scalar(a.Type)))
        {
            Report("VEL3046", call.Span, "A NuGet binding requires scalar parameter and return types.");
            return new(VelaType.Unknown, "default");
        }

        var name = string.Join(".", parts.Select(p => "@" + p));
        // C# converts a literal to a smaller type, such as byte, and never a parameter. A literal therefore stays in the call.
        var parameters = args.Select((a, i) => IsLiteral(a.Code) ? null : $"{CSharpType(a.Type)} value{i.ToString(CultureInfo.InvariantCulture)}").ToArray();
        var values = args.Select((a, i) => parameters[i] is null ? a.Code : $"value{i.ToString(CultureInfo.InvariantCulture)}");
        var signature = string.Join(", ", parameters.OfType<string>().Append("string sourceLocation"));
        var body = $"({signature}) {{ try {{ return VelaData.ManagedResult<{CSharpType(type)}>(VelaPackage{index}::{name}({string.Join(", ", values)}), sourceLocation); }} " +
            $"catch (Exception error) when (VelaData.ManagedFailure({QuoteString(method)}, error, sourceLocation) is {{ }} failure) {{ throw failure; }} }}";
        var key = CSharpType(type) + body;
        if (!_managedCalls.TryGetValue(key, out var wrapper))
        {
            wrapper = $"Call{_managedCalls.Count.ToString(CultureInfo.InvariantCulture)}";
            _managedCalls.Add(key, wrapper);
        }

        _sharedUses++;
        var passed = args.Where((_, i) => parameters[i] is not null).Select(a => a.Code).Append(SourceLocationCode(call));
        return new(type, $"__VelaManagedCalls.{wrapper}({string.Join(", ", passed)})");

        static bool IsLiteral(string code) => code.TrimStart('(', '-') is { Length: > 0 } digits && char.IsAsciiDigit(digits[0]) && digits.TrimEnd(')').All(char.IsAsciiLetterOrDigit);

        static bool Scalar(VelaType t) => t.IsNumeric || t.Name is "Text" or "Bool" or "Uuid" or "Date";
    }

    private void EmitManagedCalls()
    {
        if (_managedCalls.Count == 0)
        {
            return;
        }

        _writer.WriteLine("internal static class __VelaManagedCalls");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var (code, name) in _managedCalls)
        {
            var start = code.IndexOf('(', StringComparison.Ordinal);
            _writer.WriteLine($"internal static {code[..start]} {name}{code[start..]}");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }
}
