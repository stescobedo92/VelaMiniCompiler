namespace Vela.Runtime;

/// <summary>Reads the name that a program gives to a type.</summary>
internal static class VelaTypeName
{
    private const string Prefix = "__t";

    /// <summary>
    /// Returns the name of <paramref name="type"/> without what the compiler writes before it when that name is repeated or is taken
    /// in C#: the length of its module and the module, as in <c>__t0__Task</c> and <c>__t8_my_ustock_Item</c> for <c>my_stock</c>.
    /// </summary>
    public static string Of(Type type)
    {
        var name = type.Name;
        if (!name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return name;
        }

        var position = Prefix.Length;
        var length = 0;
        while (position < name.Length && char.IsAsciiDigit(name[position]))
        {
            length = (length * 10) + name[position++] - '0';
        }

        if (position == Prefix.Length || position == name.Length || name[position] != '_')
        {
            return name;
        }

        // A point or an underscore of the module is two characters here. There is another underscore on each side.
        for (position++; length > 0 && position < name.Length; length--)
        {
            position += name[position] == '_' ? 2 : 1;
        }

        position++;
        return position < name.Length ? name[position..] : name;
    }
}
