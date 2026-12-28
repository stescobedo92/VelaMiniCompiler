using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private int _arenaLength;
    private bool _localStorage;
    private bool _canUseStack;

    // Local storage cannot be passed, returned, boxed, captured or shared with another thread. Inspect
    // every use after the declaration. A shadowing declaration can only make this test more conservative.
    private static bool OnlyIndexed(string name, ReadOnlySpan<HirStatement> following)
    {
        var seen = false;
        foreach (var statement in following)
        {
            foreach (var node in OperationTree.Walk(statement.Source))
            {
                if (node is LambdaExpressionSyntax or DeferStatementSyntax)
                {
                    return false;
                }

                if (node is IndexExpressionSyntax { Receiver: NameExpressionSyntax receiver } && receiver.Identifier.Text == name)
                {
                    seen = true;
                }

                if (node is IndexExpressionSyntax or MemberAccessExpressionSyntax { Member.Text: "length" })
                {
                    // An index expression can also read the variable as the index itself.
                    if (node is IndexExpressionSyntax { Index: NameExpressionSyntax index } && index.Identifier.Text == name)
                    {
                        return false;
                    }

                    continue;
                }

                foreach (var child in OperationTree.Children(node))
                {
                    if (child is NameExpressionSyntax read && read.Identifier.Text == name)
                    {
                        return false;
                    }
                }
            }
        }

        return seen;
    }

    private bool TryScratch(HirBinding local, VariableSymbol symbol, ExpressionResult value, ReadOnlySpan<HirStatement> following)
    {
        if (!_optimize || _semantic is not null || _hasClosures || _options.Profile || _options.DebugHooks || _options.Coverage
            || _loopDepth != 0 || _isEmittingAsyncFunction || _tailFunction is not null || symbol.Mutable
            || value.Type is not { Name: "Array", TypeArguments: [var element] }
            || !symbol.Type.IsSameAs(value.Type)
            || local.Initializer is not CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "Array" }, Arguments: [var length] }
            || element.Name is not ("Bool" or "Int") || !OnlyIndexed(local.Name.Text, following))
        {
            return false;
        }

        if (element.Name == "Bool")
        {
            const string prefix = "new VelaArray<bool>(";
            if (value.FixedLength is < 1024 || !value.Code.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            FlushGroup();
            symbol.IsPacked = true;
            _writer.WriteLine($"var {symbol.CSharpCode} = new VelaPackedFlags({value.Code[prefix.Length..]};");
            Decision(local.Syntax, true, "Packed a non-escaping Bool array into words");
        }
        else
        {
            if (length.Expression is not LiteralExpressionSyntax || value.FixedLength is not (>= 1 and <= 16384 and var count)
                || count + _arenaLength > 16384)
            {
                return false;
            }

            _arenaLength += count;
            FlushGroup();
            symbol.IsSpan = true;
            _writer.WriteLine($"var {symbol.CSharpCode} = __velaArena.Take({count.ToString(CultureInfo.InvariantCulture)});");
            Decision(local.Syntax, true, "Replaced an unaliased Int array with a scoped span");
        }

        _localStorage = true;
        return true;
    }
}
