using Vela.Packages;

namespace Vela.Registry.Server;

/// <summary>Finds package names that a person can take for one another.</summary>
internal static class SimilarNames
{
    /// <summary>
    /// Returns the form that names have in common when only their separators differ: <c>acme-http</c>, <c>acme__http</c> and
    /// <c>acme.http_</c> all give <c>acme.http</c>.
    /// </summary>
    public static string Fold(string name)
    {
        var folded = name.Length <= VelaPackageName.MaxLength ? stackalloc char[VelaPackageName.MaxLength] : new char[name.Length];
        var length = 0;
        foreach (var character in name)
        {
            if (character is not ('.' or '-' or '_'))
            {
                folded[length++] = character;
            }
            else if (length != 0 && folded[length - 1] != '.')
            {
                folded[length++] = '.';
            }
        }

        return folded[..length].TrimEnd('.').ToString();
    }
}
