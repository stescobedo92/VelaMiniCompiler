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
        var invoke = $"VelaPackage{index}::{name}({string.Join(", ", args.Select(a => a.Code))})";
        return new(type, $"VelaData.ManagedResult<{CSharpType(type)}>({invoke})");

        static bool Scalar(VelaType t) => t.IsNumeric || t.Name is "Text" or "Bool" or "Uuid" or "Date";
    }
}
