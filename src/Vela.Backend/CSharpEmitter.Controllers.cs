using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitController(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        if (arguments.Length != 2 || !_objects.TryGetValue(arguments[1].Type.Name, out var controller)
            || controller.Syntax.Kind != ObjectDeclarationKind.Class || controller.GenericNames.Length != 0
            || (controller.Syntax.Attributes ?? []).FirstOrDefault(a => a.Name.Text == "controller")?.Arguments
                is not [LiteralExpressionSyntax { LiteralToken.Value: string prefix }])
        {
            Report("VEL3026", call.Span, "Expected http.controller(server, instance) with an @controller class.");
            return new(VelaType.Unknown, "default");
        }

        if ((prefix.Length > 0 && !prefix.StartsWith('/')) || prefix.IndexOfAny(['?', '#']) >= 0 ||
            controller.Syntax.Attributes!.Count(a => a.Name.Text == "controller") != 1)
        {
            Report("VEL3026", call.Span, "Expected a single @controller with a path prefix.");
            return new(VelaType.Unknown, "default");
        }

        var registrations = new List<string>();
        foreach (var member in controller.Syntax.Members.OfType<ObjectMethodSyntax>())
        {
            var method = member.Function;
            var attributes = method.Attributes ?? [];
            var route = attributes.FirstOrDefault(a => a.Name.Text == "route");
            var role = attributes.FirstOrDefault(a => a.Name.Text == "role");
            if (route is null && role is null)
            {
                continue;
            }

            if (route?.Arguments is not [LiteralExpressionSyntax { LiteralToken.Value: string verb },
                    LiteralExpressionSyntax { LiteralToken.Value: string path }]
                || attributes.Count(a => a.Name.Text == "route") != 1 || attributes.Count(a => a.Name.Text == "role") > 1
                || path.IndexOfAny(['?', '#']) >= 0 || verb is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE") || !path.StartsWith('/')
                || method.Parameters is not [{ Type: NamedTypeSyntax { Qualifier: null, Identifier.Text: "HttpRequest", QuestionToken: null, TypeArguments.Count: 0 } }]
                || method.ReturnType is not NamedTypeSyntax { Qualifier: null, Identifier.Text: "HttpResponse", QuestionToken: null, TypeArguments.Count: 0 }
                || method.GenericParameters.Count != 0 || method.Visibility?.Text is "private" or "internal")
            {
                Report("VEL3026", method.Identifier.Span, "Expected @route(\"GET\", \"/path\") on a public (HttpRequest) -> HttpResponse method.");
                continue;
            }

            var authorization = "";
            if (role is not null)
            {
                if (role.Arguments is not [LiteralExpressionSyntax { LiteralToken.Value: string name }] || string.IsNullOrWhiteSpace(name))
                {
                    Report("VEL3026", role.Span, "@role requires a non-empty role name.");
                    continue;
                }

                authorization = $", {QuoteString(name)}";
            }

            var register = method.AsyncKeyword is null ? "Route" : "RouteAsync";
            registrations.Add($"s.{register}({QuoteString(verb)}, {QuoteString(prefix.TrimEnd('/') + path)}, c.{EscapeIdentifier(method.Identifier.Text)}{authorization});");
        }

        if (registrations.Count == 0)
        {
            Report("VEL3026", call.Span, "A controller must declare at least one valid @route.");
        }

        return EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, arguments[1].Type],
            v => $"{v[0]}.Controller({v[1]}, static (s, c) => {{ {string.Join(" ", registrations)} }})");
    }
}
