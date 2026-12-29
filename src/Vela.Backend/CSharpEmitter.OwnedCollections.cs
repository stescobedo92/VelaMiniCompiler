using System.Globalization;
using System.Text;
using Vela.Backend.Optimization;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the lists and arrays that only one variable can reach without an object for each one: a list of lists keeps the
/// inner ones itself, and a loop uses the same collection in all its iterations.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private readonly Dictionary<int, (string Type, string Name)> _reused = [];
    private OwnedCollections _owned = OwnedCollections.None;

    // Where the body of the function starts, or zero in a lambda.
    private int _functionStart;

    /// <summary>How a variable has its list.</summary>
    private enum ListPlace
    {
        /// <summary>The list is an object.</summary>
        Own,

        /// <summary>The list is an object that has its inner lists itself.</summary>
        Table,

        /// <summary>The list is inside a table, and the variable is its place.</summary>
        Row
    }

    /// <summary>Declares a variable whose collection nobody else has.</summary>
    /// <returns>Whether the variable is declared.</returns>
    private bool TryDeclareOwned(int position, VariableSymbol symbol, ExpressionResult value)
    {
        var name = symbol.CSharpCode;
        if (!symbol.Type.IsSameAs(value.Type) || symbol.Type is not { TypeArguments: [var element] })
        {
            return false;
        }

        if (_owned.Rows.Contains(position) && value.Place == ListPlace.Row)
        {
            FlushGroup();
            symbol.Place = ListPlace.Row;
            _writer.WriteLine($"ref VelaListRow<{CSharpType(element)}> {name} = ref {value.Code};");
            return true;
        }

        var construction = $"new {CSharpType(symbol.Type)}(";
        if (!value.Code.StartsWith(construction, StringComparison.Ordinal))
        {
            return false;
        }

        var arguments = value.Code[construction.Length..];
        if (_owned.Tables.Contains(position) && symbol.Type.Name == "List" && element is { Name: "List", TypeArguments: [var inner] })
        {
            FlushGroup();
            symbol.Place = ListPlace.Table;
            _writer.WriteLine($"VelaListTable<{CSharpType(inner)}> {name} = new VelaListTable<{CSharpType(inner)}>({arguments};");
            return true;
        }

        if (!_owned.Reused.Contains(position) || symbol.Type.Name is not ("List" or "Array") || !IsReusable(element))
        {
            return false;
        }

        FlushGroup();
        if (!_reused.TryGetValue(position, out var kept))
        {
            kept = (CSharpType(symbol.Type), "__velaReused" + _reused.Count.ToString(CultureInfo.InvariantCulture));
            _reused.Add(position, kept);
        }

        _writer.WriteLine($"{kept.Type} {name} = {kept.Name} = VelaReuse.{symbol.Type.Name}({kept.Name}{(arguments == ")" ? string.Empty : ", ")}{arguments};");
        DeclareItems(symbol);
        return true;
    }

    /// <summary>
    /// Whether a collection of a type is worth keeping. One of texts or objects would keep them in memory after the iteration
    /// that needs them.
    /// </summary>
    private static bool IsReusable(VelaType element) => HasRange(element) || IsReal(element) || element.IsSameAs(VelaType.UInt) || element.IsSameAs(VelaType.Bool);

    /// <summary>Starts a loop over the lists of a table, whose variable is the place of each one.</summary>
    /// <returns>Whether the loop has the lists of a table.</returns>
    private bool TryStartRowLoop(ExpressionResult collection, int position, VariableSymbol symbol)
    {
        if (symbol.Type is not { Name: "List", TypeArguments: [var element] } || collection.Place != ListPlace.Table || !_owned.Rows.Contains(position))
        {
            return false;
        }

        symbol.Place = ListPlace.Row;
        _writer.WriteLine($"foreach (ref VelaListRow<{CSharpType(element)}> {symbol.CSharpCode} in {collection.Code}.Rows)");
        _writer.WriteLine("{");
        _writer.Indent();
        return true;
    }

    /// <summary>Adds an empty list to a table without creating it first.</summary>
    private static ExpressionResult WithoutEmptyList(ExpressionResult operation, ExpressionResult receiver, ExpressionResult[] arguments) =>
        receiver.Place == ListPlace.Table && arguments is [var list] && list.Code == $"new {CSharpType(list.Type)}()"
            ? operation with { Code = receiver.Code + ".Append()" }
            : operation;

    private void BeginReused()
    {
        _arenaLength = 0;
        _localStorage = false;
        _canUseStack = false;
        _reused.Clear();
        _bodyTupleKeys.Clear();
        _takenBuilders.Clear();
        _functionStart = _writer.Length;
    }

    /// <summary>Declares the variables with the collections of the previous iterations, before everything else of the function.</summary>
    private void WriteReused()
    {
        WriteBodyTupleKeys(_functionStart);
        if (_arenaLength > 0)
        {
            var length = _arenaLength.ToString(CultureInfo.InvariantCulture);
            var buffer = _canUseStack && _arenaLength <= 128 ? $"stackalloc int[{length}]" : length;
            _writer.Insert(_functionStart, $"        using var __velaArena = new VelaIntArena({buffer});" + Environment.NewLine);
        }

        if (_reused.Count == 0)
        {
            return;
        }

        var declarations = new StringBuilder();
        foreach (var (type, name) in _reused.Values)
        {
            declarations.Append(CultureInfo.InvariantCulture, $"        {type} {name} = null;").AppendLine();
        }

        _writer.Insert(_functionStart, declarations.ToString());
        _reused.Clear();
    }
}
