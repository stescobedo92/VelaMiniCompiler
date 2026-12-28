using System.IO.Compression;

namespace Vela.Registry.Server;

/// <summary>
/// The passwords of the most used ones in breaches that the other rules accept. <c>eng/registry/common-passwords.mjs</c>
/// writes the list.
/// </summary>
internal static class CommonPasswords
{
    private static readonly Lazy<HashSet<string>> List = new(Load);

    /// <summary>Returns whether <paramref name="password"/> is in the list, in upper or lower case.</summary>
    public static bool Contains(string password) => List.Value.Contains(password);

    private static HashSet<string> Load()
    {
        using var resource = typeof(CommonPasswords).Assembly.GetManifestResourceStream("CommonPasswords.txt.gz")!;
        using var reader = new StreamReader(new GZipStream(resource, CompressionMode.Decompress));
        var passwords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            // The license of the list is in lines that start with "# ". Some passwords start with "#" alone.
            if (line != "#" && !line.StartsWith("# ", StringComparison.Ordinal))
            {
                passwords.Add(line);
            }
        }

        return passwords;
    }
}
