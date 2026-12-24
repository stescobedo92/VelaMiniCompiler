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
            if (route is null && !attributes.Any(static a => a.Name.Text is "role" or "policy" or "anonymous"))
            {
                continue;
            }

            if (route?.Arguments is not [LiteralExpressionSyntax { LiteralToken.Value: string verb },
                    LiteralExpressionSyntax { LiteralToken.Value: string path }]
                || attributes.Count(a => a.Name.Text == "route") != 1
                || path.IndexOfAny(['?', '#']) >= 0 || verb is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE") || (path.Length > 0 && !path.StartsWith('/'))
                || method.Parameters is not [{ Type: NamedTypeSyntax { Qualifier: null, Identifier.Text: "HttpRequest", QuestionToken: null, TypeArguments.Count: 0 } }]
                || method.ReturnType is not NamedTypeSyntax { Qualifier: null, Identifier.Text: "HttpResponse", QuestionToken: null, TypeArguments.Count: 0 }
                || method.GenericParameters.Count != 0 || method.Visibility?.Text is "private" or "internal")
            {
                Report("VEL3026", method.Identifier.Span, "Expected @route(\"GET\", \"/path\") on a public (HttpRequest) -> HttpResponse method.",
                    "Start the path with '/', or write \"\" for the path of the controller itself.");
                continue;
            }

            if (RouteAccess(controller.Syntax, attributes) is not { } authorization)
            {
                continue;
            }

            var register = method.AsyncKeyword is null ? "Route" : "RouteAsync";
            var fullPath = prefix.TrimEnd('/') + path;
            registrations.Add($"s.{register}({QuoteString(verb)}, {QuoteString(fullPath.Length == 0 ? "/" : fullPath)}, c.{EscapeIdentifier(method.Identifier.Text)}{authorization});");
        }

        if (registrations.Count == 0)
        {
            Report("VEL3026", call.Span, "A controller must declare at least one valid @route.");
        }

        return EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, arguments[1].Type],
            v => $"{v[0]}.Controller({v[1]}, static (s, c) => {{ {string.Join(" ", registrations)} }})");
    }

    /// <summary>Writes who can call a route, as the last argument of its registration. It returns null after an error.</summary>
    private string? RouteAccess(ObjectDeclarationSyntax controller, IReadOnlyList<AttributeSyntax> attributes)
    {
        var role = attributes.FirstOrDefault(static a => a.Name.Text == "role");
        var policy = attributes.FirstOrDefault(static a => a.Name.Text == "policy");
        if (attributes.FirstOrDefault(static a => a.Name.Text == "anonymous") is { } anonymous)
        {
            if (role is null && policy is null)
            {
                return ", VelaRouteAccess.Anonymous";
            }

            Report("VEL3026", anonymous.Span, "@anonymous cannot be combined with @role or @policy.", "Remove one of them: the first answers anybody, and the others need to know the user.");
            return null;
        }

        if (role is null && policy is null)
        {
            return "";
        }

        var arguments = new List<string> { "null" };
        if (role is not null)
        {
            if (role.Arguments is not [LiteralExpressionSyntax { LiteralToken.Value: string name }] || string.IsNullOrWhiteSpace(name))
            {
                Report("VEL3026", role.Span, "@role requires a non-empty role name.");
                return null;
            }

            arguments[0] = QuoteString(name);
        }

        foreach (var argument in policy?.Arguments ?? [])
        {
            var method = argument is NameExpressionSyntax { Identifier.Text: var called }
                ? controller.Members.OfType<ObjectMethodSyntax>().FirstOrDefault(member => member.Function.Identifier.Text == called)?.Function : null;
            if (method is not { Visibility: null or { Text: not "private" }, GenericParameters.Count: 0,
                    Parameters: [{ Type: NamedTypeSyntax { Qualifier: null, Identifier.Text: "HttpRequest", QuestionToken: null, TypeArguments.Count: 0 } }],
                    ReturnType: NamedTypeSyntax { Qualifier: null, Identifier.Text: "Bool", QuestionToken: null, TypeArguments.Count: 0 } })
            {
                Report("VEL3026", argument.Span, "@policy requires the name of a method of this controller that takes an HttpRequest and returns Bool.",
                    "Declare it as 'fn can_read(req: HttpRequest) -> Bool', or with 'async fn' when it waits. It cannot be private.");
                return null;
            }

            arguments.Add($"VelaRouteAccess.{(method.AsyncKeyword is null ? "Policy" : "PolicyAsync")}(c.{EscapeIdentifier(method.Identifier.Text)})");
        }

        return $", VelaRouteAccess.For({string.Join(", ", arguments)})";
    }
}
