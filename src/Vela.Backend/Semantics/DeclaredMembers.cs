using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>The names that a type declares, which are also names in the C# type that it becomes.</summary>
internal static class DeclaredMembers
{
    /// <summary>Returns each field, method and variant, with its parameter count. A field or a variant without data has none.</summary>
    public static IEnumerable<(SyntaxToken Name, int? ParameterCount)> Of(StatementSyntax declaration) => declaration switch
    {
        RecordDeclarationSyntax record => record.Members.Select(static member => member switch
        {
            RecordFieldSyntax field => (field.Identifier, (int?)null),
            RecordMethodSyntax method => (method.Function.Identifier, method.Function.Parameters.Count),
            _ => throw new InvalidOperationException($"Unknown record member '{member.GetType().Name}'.")
        }),
        ObjectDeclarationSyntax type => type.Members.Select(static member => member switch
        {
            ObjectFieldSyntax field => (field.Identifier, (int?)null),
            ObjectMethodSyntax method => (method.Function.Identifier, method.Function.Parameters.Count),
            InterfaceMethodSyntax method => (method.Identifier, method.Parameters.Count),
            _ => throw new InvalidOperationException($"Unknown member '{member.GetType().Name}'.")
        }),
        EnumDeclarationSyntax type => type.Members.Select(static member => (member.Identifier, member.HasFields ? member.Fields!.Count : (int?)null)),
        _ => []
    };

    /// <summary>Returns whether a member has the name of its type, which C# does not allow.</summary>
    public static bool HasNameOfType(StatementSyntax declaration, string name)
    {
        foreach (var member in Of(declaration))
        {
            if (member.Name.Text == name)
            {
                return true;
            }
        }

        return false;
    }
}
