using Vela.Backend.Optimization;

namespace Vela.Backend;

/// <summary>Writes the text builders that only one variable can reach with the free ones that each thread keeps for its next texts.</summary>
internal sealed partial class CSharpEmitter
{
    private const string NewTextBuilder = "new global::System.Text.StringBuilder()";

    // The C# names of the variables whose text builder comes from the free ones of the thread, by the position of their names.
    private readonly Dictionary<int, string> _takenBuilders = [];
    private BuilderEnds _builderEnds = BuilderEnds.None;

    /// <summary>Declares a variable with a free text builder of the thread when the function gives it back.</summary>
    /// <returns>Whether the variable is declared.</returns>
    private bool TryDeclareBuilder(int position, VariableSymbol symbol, ExpressionResult value)
    {
        if (value.Code != NewTextBuilder || !symbol.Type.IsSameAs(value.Type) || !_builderEnds.Has(position))
        {
            return false;
        }

        FlushGroup();
        _writer.WriteLine($"{CSharpType(symbol.Type)} {symbol.CSharpCode} = VelaTextBuilders.Take();");
        _takenBuilders[position] = symbol.CSharpCode;
        return true;
    }

    /// <summary>
    /// Returns the code of a call of <c>to_text</c> that also gives back the text builder, or null when something can use it later.
    /// </summary>
    /// <param name="method">The position of the name of the method.</param>
    private string? LastTextOf(int method) =>
        !_builderEnds.IsLastText(method, out var variable) || !_takenBuilders.TryGetValue(variable, out var name) ? null
        : _builderEnds.CanEndEarly(variable) ? $"VelaTextBuilders.Finish({name}, {name} = null!)"
        : $"VelaTextBuilders.Finish({name})";

    /// <summary>Gives back the text builders that nothing uses from here.</summary>
    /// <param name="variables">The positions of the names of the variables.</param>
    private void GiveBuilders(IReadOnlyList<int> variables)
    {
        foreach (var variable in variables)
        {
            if (_takenBuilders.TryGetValue(variable, out var name))
            {
                FlushGroup();
                _writer.WriteLine($"{(_builderEnds.CanEndEarly(variable) ? $"if ({name} is not null) " : string.Empty)}VelaTextBuilders.Give({name});");
            }
        }
    }
}
